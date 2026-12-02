using Microsoft.EntityFrameworkCore;
using RagWorkspace.Data;
using RagWorkspace.Models;

namespace RagWorkspace.Services;

public sealed class ChatSessionService
{
    private readonly ApplicationDbContext _db;
    private readonly WorkspaceAccessService _access;

    public ChatSessionService(ApplicationDbContext db, WorkspaceAccessService access) { _db = db; _access = access; }

    public Task<List<ChatSession>> ListAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default) =>
        _db.ChatSessions.AsNoTracking()
            .Where(session => session.ProjectId == projectId)
            .OrderByDescending(session => session.UpdatedAtUtc)
            .ToListAsync(cancellationToken);

    public async Task<ChatSession?> CreateAsync(Guid userId, Guid projectId, string? title, CancellationToken cancellationToken = default)
    {
        if (await _access.GetAsync(userId, projectId, cancellationToken) is null) return null;

        var session = new ChatSession
        {
            Id = Guid.NewGuid(), UserId = userId, ProjectId = projectId,
            Title = string.IsNullOrWhiteSpace(title) ? "New chat" : title.Trim()[..Math.Min(title.Trim().Length, 200)]
        };
        _db.ChatSessions.Add(session);
        await _db.SaveChangesAsync(cancellationToken);
        return session;
    }

    public async Task<object?> GetMessagesAsync(Guid userId, Guid projectId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        var ownsSession = await _access.GetAsync(userId, projectId, cancellationToken) is not null && await _db.ChatSessions.AnyAsync(session => session.Id == sessionId && session.ProjectId == projectId, cancellationToken);
        if (!ownsSession) return null;

        return await _db.ChatMessages.AsNoTracking()
            .Where(message => message.ChatSessionId == sessionId)
            .OrderBy(message => message.CreatedAtUtc)
            .Select(message => new
            {
                message.Id, message.Role, message.Content, message.CreatedAtUtc,
                Citations = message.Citations.Select(citation => new
                {
                    citation.Id, citation.QuotedText, citation.RelevanceScore,
                    FileName = citation.DocumentChunk.Document.FileName,
                    PageNumber = citation.DocumentChunk.PageNumber
                })
            }).ToListAsync(cancellationToken);
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid projectId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        var session = await _db.ChatSessions.SingleOrDefaultAsync(item => item.Id == sessionId && item.UserId == userId && item.ProjectId == projectId, cancellationToken);
        if (session is null) return false;

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        var messages = await _db.ChatMessages.Where(message => message.ChatSessionId == sessionId).ToListAsync(cancellationToken);
        var messageIds = messages.Select(message => message.Id).ToList();
        var citations = await _db.MessageCitations.Where(citation => messageIds.Contains(citation.ChatMessageId)).ToListAsync(cancellationToken);
        _db.MessageCitations.RemoveRange(citations);
        _db.ChatMessages.RemoveRange(messages);
        _db.ChatSessions.Remove(session);
        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }
}
