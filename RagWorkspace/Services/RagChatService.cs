using System.Net.Http;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using RagWorkspace.Configuration;
using RagWorkspace.Data;
using RagChatMessage = RagWorkspace.Models.ChatMessage;
using RagMessageCitation = RagWorkspace.Models.MessageCitation;
using RagChatSession = RagWorkspace.Models.ChatSession;

namespace RagWorkspace.Services;

public sealed record RagChatResult(Guid SessionId, Guid UserMessageId, Guid AssistantMessageId, string Answer, IReadOnlyList<RagCitation> Citations);
public sealed record RagCitation(Guid ChunkId, int PageNumber, double Score, string Source, string Text);

public sealed class RagChatService
{
    private const int DefaultTopK = 5;
    private readonly ApplicationDbContext _db;
    private readonly IEmbeddingGenerator<string, Embedding<float>>? _embeddings;
    private readonly IChatCompletionService? _chat;
    private readonly AiOptions _options;
    private readonly ILogger<RagChatService> _logger;

    public RagChatService(
        ApplicationDbContext db,
        IServiceProvider services,
        IOptions<AiOptions> options,
        ILogger<RagChatService> logger)
    {
        _db = db;
        _embeddings = services.GetKeyedService<IEmbeddingGenerator<string, Embedding<float>>>(null);
        _chat = services.GetKeyedService<IChatCompletionService>(null);
        _options = options.Value;
        _logger = logger;
    }

    public async Task<RagChatResult> AskAsync(
        Guid userId,
        Guid projectId,
        string question,
        Guid? sessionId = null,
        int topK = DefaultTopK,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(question))
            throw new ArgumentException("A question is required.", nameof(question));
        if (_embeddings is null || _chat is null)
            throw new InvalidOperationException($"AI provider '{_options.Provider}' is not configured. Set Gemini:ApiKey in User Secrets.");

        IReadOnlyList<Embedding<float>> query;
        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                query = await _embeddings.GenerateAsync([question], cancellationToken: cancellationToken);
                break;
            }
            catch (Microsoft.SemanticKernel.HttpOperationException exception) when (attempt < maxAttempts)
            {
                _logger.LogWarning(exception, "Transient Gemini embedding failure on attempt {Attempt}/{MaxAttempts}; retrying.", attempt, maxAttempts);
                await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), cancellationToken);
            }
            catch (HttpRequestException exception) when (attempt < maxAttempts)
            {
                _logger.LogWarning(exception, "Transient HTTP embedding failure on attempt {Attempt}/{MaxAttempts}; retrying.", attempt, maxAttempts);
                await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt), cancellationToken);
            }
            catch (Exception exception) when (attempt >= maxAttempts)
            {
                _logger.LogError(exception, "Gemini query embedding failed for project {ProjectId}.", projectId);
                if (IsRateLimit(exception))
                    throw new InvalidOperationException("Gemini rate limit reached while searching. Wait a moment and try again, or check your API quota.", exception);
                if (IsTransientProviderFailure(exception))
                    throw new InvalidOperationException("Gemini is temporarily unavailable or timed out while searching. Please try again in a moment.", exception);
                throw new InvalidOperationException("Gemini could not create a search embedding. Check the API key, model access, and application logs.", exception);
            }
        }
        var queryVector = query.FirstOrDefault()?.Vector.ToArray();
        if (queryVector is null || queryVector.Length == 0)
            throw new InvalidOperationException("The AI provider returned an empty question embedding.");

        var stored = await _db.DocumentChunks
            .AsNoTracking()
            .Include(chunk => chunk.Document)
            .Where(chunk => chunk.Document.ProjectId == projectId && chunk.EmbeddingJson != null)
            .ToListAsync(cancellationToken);

        var matches = stored
            .Select(chunk => (Chunk: chunk, Score: CosineSimilarity(queryVector, ParseVector(chunk.EmbeddingJson!))))
            .Where(item => !double.IsNaN(item.Score))
            .OrderByDescending(item => item.Score)
            .Take(Math.Clamp(topK, 1, 20))
            .ToList();

        const double minimumRelevantScore = 0.35;
        if (matches.Count == 0 || matches[0].Score < minimumRelevantScore)
        {
            const string groundedMessage = "The uploaded documents do not contain enough relevant information to answer that question.";
            return new RagChatResult(Guid.Empty, Guid.Empty, Guid.Empty, groundedMessage, []);
        }

        var context = string.Join("\n\n", matches.Select((item, index) =>
            $"[{index + 1}] Source: {item.Chunk.Document.FileName}, page {item.Chunk.PageNumber}\n{item.Chunk.Content}"));
        var prompt = $"You answer only from the supplied context. If the answer is not supported by the context, say so plainly. Do not invent facts. Cite supporting sources using markers such as [1] and [2], matching the context entries.\n\nCONTEXT:\n{context}\n\nQUESTION:\n{question}";

        try
        {
            var history = new ChatHistory();
            history.AddUserMessage(prompt);
            ChatMessageContent? response = null;
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    response = await _chat.GetChatMessageContentAsync(
                        history,
                        cancellationToken: cancellationToken);
                    break;
                }
                catch (Exception exception) when
                    (attempt < 3 &&
                     (exception is Microsoft.SemanticKernel.HttpOperationException or HttpRequestException ||
                      (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested)))
                {
                    _logger.LogWarning(
                        exception,
                        "Transient Gemini chat failure on attempt {Attempt}/3; retrying.",
                        attempt);
                    await Task.Delay(1500 * attempt, cancellationToken);
                }
            }

            if (response is null)
            {
                throw new InvalidOperationException(
                    "The AI provider did not return a chat response after 3 attempts.");
            }

            var answer = response.Content?.Trim();
            if (string.IsNullOrWhiteSpace(answer))
                throw new InvalidOperationException("The AI provider returned an empty chat response.");

            var session = sessionId.HasValue
                ? await _db.ChatSessions.SingleOrDefaultAsync(s => s.Id == sessionId.Value && s.UserId == userId && s.ProjectId == projectId, cancellationToken)
                : null;
            if (session is null)
            {
                session = new RagChatSession { Id = Guid.NewGuid(), UserId = userId, ProjectId = projectId, Title = question[..Math.Min(question.Length, 200)] };
                _db.ChatSessions.Add(session);
            }
            else if (string.IsNullOrWhiteSpace(session.Title) || session.Title == "New chat")
            {
                session.Title = CreateSessionTitle(question);
            }

            var userMessage = new RagChatMessage { Id = Guid.NewGuid(), ChatSessionId = session.Id, Role = "user", Content = question };
            var assistantMessage = new RagChatMessage { Id = Guid.NewGuid(), ChatSessionId = session.Id, Role = "assistant", Content = answer };
            _db.ChatMessages.AddRange(userMessage, assistantMessage);
            foreach (var item in matches)
            {
                _db.MessageCitations.Add(new RagMessageCitation
                {
                    Id = Guid.NewGuid(), ChatMessageId = assistantMessage.Id, DocumentChunkId = item.Chunk.Id,
                    QuotedText = item.Chunk.Content, RelevanceScore = item.Score
                });
            }
            session.UpdatedAtUtc = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);

            return new RagChatResult(session.Id, userMessage.Id, assistantMessage.Id, answer,
                matches.Select(item => new RagCitation(item.Chunk.Id, item.Chunk.PageNumber, item.Score, item.Chunk.Document.FileName, item.Chunk.Content)).ToList());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Grounded Gemini chat failed for project {ProjectId}.", projectId);
            if (IsRateLimit(exception))
                throw new InvalidOperationException("Gemini rate limit reached. Wait a moment and try again, or check your API quota.", exception);
            if (IsTransientProviderFailure(exception))
                throw new InvalidOperationException("Gemini is temporarily unavailable or timed out. Please try again in a moment.", exception);
            throw new InvalidOperationException("The AI chat request failed. Check Gemini:ApiKey, model access, quota, and application logs.", exception);
        }
    }

    private static bool IsRateLimit(Exception exception) =>
        exception.ToString().Contains("429", StringComparison.OrdinalIgnoreCase) ||
        exception.ToString().Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
        exception.ToString().Contains("quota", StringComparison.OrdinalIgnoreCase);

    private static bool IsTransientProviderFailure(Exception exception) =>
        exception is TimeoutException or TaskCanceledException or HttpRequestException ||
        exception.ToString().Contains("timeout", StringComparison.OrdinalIgnoreCase) ||
        exception.ToString().Contains("temporarily", StringComparison.OrdinalIgnoreCase);

    private static float[] ParseVector(string json) => JsonSerializer.Deserialize<float[]>(json) ?? [];

    private static string CreateSessionTitle(string question)
    {
        var title = string.Join(' ', question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return title.Length <= 80 ? title : $"{title[..77]}...";
    }

    private static double CosineSimilarity(float[] left, float[] right)
    {
        if (left.Length == 0 || left.Length != right.Length) return double.NaN;
        double dot = 0, leftLength = 0, rightLength = 0;
        for (var i = 0; i < left.Length; i++) { dot += left[i] * right[i]; leftLength += left[i] * left[i]; rightLength += right[i] * right[i]; }
        return leftLength == 0 || rightLength == 0 ? double.NaN : dot / (Math.Sqrt(leftLength) * Math.Sqrt(rightLength));
    }
}
