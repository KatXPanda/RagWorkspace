using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.SemanticKernel.Text;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.DependencyInjection;
using RagWorkspace.Configuration;
using RagWorkspace.Data;
using RagWorkspace.Models;
using System.Text.Json;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

#pragma warning disable SKEXP0050

namespace RagWorkspace.Services;

public sealed class DocumentIngestionService
{
    public const long MaxFileSizeBytes = 10 * 1024 * 1024;

    private readonly ApplicationDbContext _dbContext;
    private readonly IWebHostEnvironment _environment;
    private readonly IConfiguration _configuration;
    private readonly IEmbeddingGenerator<string, Embedding<float>>? _embeddingGenerator;
    private readonly ILogger<DocumentIngestionService> _logger;
    private readonly AiOptions _aiOptions;

    public DocumentIngestionService(
        ApplicationDbContext dbContext,
        IWebHostEnvironment environment,
        IConfiguration configuration,
        IServiceProvider services,
        ILogger<DocumentIngestionService> logger,
        IOptions<AiOptions> aiOptions)
    {
        _dbContext = dbContext;
        _environment = environment;
        _configuration = configuration;
        // Semantic Kernel registers this connector as a keyed service (the default key is null).
        _embeddingGenerator = services.GetKeyedService<IEmbeddingGenerator<string, Embedding<float>>>(serviceKey: null);
        _logger = logger;
        _aiOptions = aiOptions.Value;
    }

    public async Task<Document> IngestAsync(
        Guid? projectId,
        string? projectTitle,
        IFormFile file,
        CancellationToken cancellationToken = default)
    {
        ValidateFile(file);

        var webRootPath = _environment.WebRootPath;
        if (string.IsNullOrWhiteSpace(webRootPath))
        {
            webRootPath = Path.Combine(_environment.ContentRootPath, "wwwroot");
        }

        var fullPath = string.Empty;
        try
        {
            var project = await GetOrCreateProjectAsync(projectId, projectTitle, file, cancellationToken);
            var uploadDirectory = Path.Combine(webRootPath, "uploads", project.Id.ToString("N"));
            Directory.CreateDirectory(uploadDirectory);

            var storedFileName = $"{Guid.NewGuid():N}{Path.GetExtension(file.FileName).ToLowerInvariant()}";
            fullPath = Path.Combine(uploadDirectory, storedFileName);
            var document = new Document
            {
                Id = Guid.NewGuid(),
                ProjectId = project.Id,
                FileName = Path.GetFileName(file.FileName),
                StoragePath = Path.GetRelativePath(webRootPath, fullPath).Replace('\\', '/'),
                FileSizeBytes = file.Length,
                ContentType = file.ContentType,
                UploadedAtUtc = DateTime.UtcNow
            };

            await using (var output = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await file.CopyToAsync(output, cancellationToken);
            }

            var chunks = await ExtractChunksAsync(document, fullPath, cancellationToken);
            if (chunks.Count == 0)
            {
                throw new ArgumentException("This PDF does not contain selectable text. Scanned or image-only PDFs are not supported.", nameof(file));
            }

            await GenerateEmbeddingsAsync(chunks, cancellationToken);

            await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
            _dbContext.Documents.Add(document);
            await _dbContext.SaveChangesAsync(cancellationToken);

            const int persistenceBatchSize = 16;
            var chunkList = chunks.ToList();
            for (var offset = 0; offset < chunkList.Count; offset += persistenceBatchSize)
            {
                var batch = chunkList.Skip(offset).Take(persistenceBatchSize).ToList();
                _dbContext.DocumentChunks.AddRange(batch);
                await _dbContext.SaveChangesAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);

            document.Chunks = chunks;
            return document;
        }
        catch
        {
            _dbContext.ChangeTracker.Clear();
            try
            {
                if (!string.IsNullOrEmpty(fullPath) && File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }
            }
            catch
            {
                // Preserve the original ingestion failure.
            }

            throw;
        }
    }

    private async Task GenerateEmbeddingsAsync(
        IReadOnlyCollection<DocumentChunk> chunks,
        CancellationToken cancellationToken)
    {
        if (chunks.Count == 0)
        {
            return;
        }

        if (_embeddingGenerator is null)
        {
            var message = $"AI embeddings are not configured for provider '{_aiOptions.Provider}'. Set Gemini:ApiKey using User Secrets or environment configuration.";
            _logger.LogError(message);
            throw new InvalidOperationException(message);
        }

        var chunkList = chunks.ToList();
        const int batchSize = 8;
        for (var offset = 0; offset < chunkList.Count; offset += batchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var batch = chunkList.Skip(offset).Take(batchSize).ToList();
                var embeddings = await _embeddingGenerator.GenerateAsync(
                    batch.Select(chunk => chunk.Content).ToArray(),
                    cancellationToken: cancellationToken);

                if (embeddings.Count != batch.Count)
                {
                    throw new InvalidOperationException($"The embedding provider returned {embeddings.Count} vectors for {batch.Count} chunks.");
                }

                for (var index = 0; index < batch.Count; index++)
                {
                    var embedding = embeddings[index];
                    if (embedding is null || embedding.Vector.IsEmpty)
                    {
                        throw new InvalidOperationException("Gemini returned an empty embedding vector.");
                    }

                    batch[index].EmbeddingJson = JsonSerializer.Serialize(embedding.Vector.ToArray());
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                var detail = GetEmbeddingFailureDetail(exception);
                var exceptionDetails = GetExceptionDetails(exception);
                _logger.LogError(
                    exception,
                    "Embedding generation failed for document chunk {ChunkId}. Provider: {Provider}, Model: {Model}. Detail: {Detail}. ExceptionDetails: {ExceptionDetails}",
                    chunkList[offset].Id,
                    _aiOptions.Provider,
                    _aiOptions.EmbeddingModel,
                    detail,
                    exceptionDetails);
                _logger.LogError(
                    "Full embedding exception for chunk {ChunkId}: {ExceptionText}",
                    chunkList[offset].Id,
                    exception.ToString());
                throw new InvalidOperationException(
                    $"Embedding generation failed for chunk {chunkList[offset].ChunkIndex}: {detail}",
                    exception);
            }
        }
    }

    private static string GetEmbeddingFailureDetail(Exception exception)
    {
        var text = exception.ToString();
        if (text.Contains("401", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("unauthorized", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("invalid api key", StringComparison.OrdinalIgnoreCase))
        {
            return "The AI service rejected the credentials (HTTP 401). Check Gemini:ApiKey in User Secrets or environment configuration.";
        }

        if (text.Contains("403", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("forbidden", StringComparison.OrdinalIgnoreCase))
        {
            return "The AI service denied access (HTTP 403). Check the key permissions, endpoint, and model access.";
        }

        if (text.Contains("429", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("rate limit", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("too many requests", StringComparison.OrdinalIgnoreCase))
        {
            return "The AI service rate limit was exceeded (HTTP 429). Retry later or review quota and billing.";
        }

        if (exception is TimeoutException || text.Contains("timed out", StringComparison.OrdinalIgnoreCase))
        {
            return "The AI service request timed out. Check network connectivity and endpoint availability.";
        }

        if (text.Contains("certificate", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("SSL", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("TLS", StringComparison.OrdinalIgnoreCase))
        {
            return "The TLS certificate could not be validated. Check the local certificate chain or HTTPS inspection proxy; do not disable certificate validation.";
        }

        return "The AI service returned an unexpected error. See the full exception chain in the Visual Studio Output window.";
    }

    private static string GetExceptionDetails(Exception exception)
    {
        var details = new List<string>();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            var statusCode = current.GetType().GetProperty("StatusCode")?.GetValue(current);
            var status = statusCode is null ? string.Empty : $" StatusCode={statusCode}.";
            details.Add($"Type={current.GetType().FullName}.{status} Message={current.Message}");
        }

        return string.Join(" --> ", details);
    }

    private async Task<Project> GetOrCreateProjectAsync(
        Guid? projectId,
        string? projectTitle,
        IFormFile file,
        CancellationToken cancellationToken)
    {
        if (projectId.HasValue)
        {
            var existingProject = await _dbContext.Projects
                .SingleOrDefaultAsync(project => project.Id == projectId.Value, cancellationToken);

            if (existingProject is not null)
            {
                return existingProject;
            }

            throw new InvalidOperationException($"Project '{projectId}' was not found.");
        }

        var defaultUserId = GetDefaultUserId();
        var defaultUser = await _dbContext.Users
            .SingleOrDefaultAsync(user => user.Id == defaultUserId, cancellationToken);

        if (defaultUser is null)
        {
            defaultUser = new User
            {
                Id = defaultUserId,
                UserName = "default@ragworkspace.local",
                Email = "default@ragworkspace.local",
                CreatedAtUtc = DateTime.UtcNow
            };
            _dbContext.Users.Add(defaultUser);
        }

        var project = new Project
        {
            Id = Guid.NewGuid(),
            UserId = defaultUser.Id,
            Name = GetProjectName(projectTitle, file.FileName),
            Description = "Automatically created during document upload",
            CreatedAtUtc = DateTime.UtcNow
        };

        _dbContext.Projects.Add(project);
        await _dbContext.SaveChangesAsync(cancellationToken);
        return project;
    }

    private static string GetProjectName(string? projectTitle, string fileName)
    {
        var title = string.IsNullOrWhiteSpace(projectTitle)
            ? Path.GetFileNameWithoutExtension(fileName)
            : projectTitle.Trim();

        return title.Length <= 200 ? title : title[..200];
    }

    private Guid GetDefaultUserId()
    {
        const string fallbackUserId = "11111111-1111-1111-1111-111111111111";
        return Guid.TryParse(_configuration["DefaultUserId"], out var configuredUserId)
            ? configuredUserId
            : Guid.Parse(fallbackUserId);
    }

    private static void ValidateFile(IFormFile file)
    {
        if (file is null || file.Length == 0)
        {
            throw new ArgumentException("A non-empty file is required.", nameof(file));
        }

        if (file.Length > MaxFileSizeBytes)
        {
            throw new ArgumentException("The file exceeds the 10 MB upload limit.", nameof(file));
        }

        var extension = Path.GetExtension(file.FileName);
        if (!string.Equals(extension, ".pdf", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Only PDF and TXT files are supported.", nameof(file));
        }
    }

    private static async Task<List<DocumentChunk>> ExtractChunksAsync(
        Document document,
        string fullPath,
        CancellationToken cancellationToken)
    {
        var chunks = new List<DocumentChunk>();
        var chunkIndex = 0;
        var extension = Path.GetExtension(document.FileName);

        if (string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase))
        {
            var text = await File.ReadAllTextAsync(fullPath, cancellationToken);
            AddPageChunks(document, text, 1, chunks, ref chunkIndex);
            return chunks;
        }

        using var pdf = PdfDocument.Open(fullPath);
        foreach (var page in pdf.GetPages())
        {
            cancellationToken.ThrowIfCancellationRequested();
            AddPageChunks(document, ContentOrderTextExtractor.GetText(page), page.Number, chunks, ref chunkIndex);
        }

        return chunks;
    }

    private static void AddPageChunks(
        Document document,
        string text,
        int pageNumber,
        ICollection<DocumentChunk> chunks,
        ref int chunkIndex)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var lines = text.Split(["\r\n", "\n", "\r"], StringSplitOptions.None);
        var pageChunks = TextChunker.SplitPlainTextParagraphs(lines, 500, 50);
        foreach (var content in pageChunks.Where(content => !string.IsNullOrWhiteSpace(content)))
        {
            chunks.Add(new DocumentChunk
            {
                Id = Guid.NewGuid(),
                DocumentId = document.Id,
                ChunkIndex = chunkIndex++,
                PageNumber = pageNumber,
                Content = content.Trim()
            });
        }
    }
}

#pragma warning restore SKEXP0050
