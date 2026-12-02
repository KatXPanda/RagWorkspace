using Microsoft.EntityFrameworkCore;
using RagWorkspace.Data;
using RagWorkspace.Models;

namespace RagWorkspace.Services;

public sealed class WorkspaceManagementService
{
    private readonly ApplicationDbContext _db;
    private readonly IWebHostEnvironment _environment;

    public WorkspaceManagementService(ApplicationDbContext db, IWebHostEnvironment environment)
    {
        _db = db;
        _environment = environment;
    }

    public async Task<Project> CreateAsync(Guid userId, string name, CancellationToken cancellationToken = default)
    {
        var project = new Project { Id = Guid.NewGuid(), UserId = userId, Name = name.Trim(), CreatedAtUtc = DateTime.UtcNow };
        _db.Projects.Add(project);
        _db.AuditLogs.Add(new AuditLog { Id = Guid.NewGuid(), ProjectId = project.Id, UserEmail = await _db.Users.Where(user => user.Id == userId).Select(user => user.Email).SingleOrDefaultAsync(cancellationToken) ?? string.Empty, Action = "WorkspaceCreated", Details = project.Name });
        await _db.SaveChangesAsync(cancellationToken);
        return project;
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default)
    {
        var projectExists = await _db.Projects
            .AsNoTracking()
            .AnyAsync(item => item.Id == projectId && item.UserId == userId, cancellationToken);
        if (!projectExists) return false;

        var documents = await _db.Documents
            .AsNoTracking()
            .Where(document => document.ProjectId == projectId)
            .Select(document => new { document.Id, document.StoragePath })
            .ToListAsync(cancellationToken);
        var documentIds = documents.Select(document => document.Id).ToArray();

        var sessionIds = await _db.ChatSessions
            .AsNoTracking()
            .Where(session => session.ProjectId == projectId)
            .Select(session => session.Id)
            .ToArrayAsync(cancellationToken);

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        if (sessionIds.Length > 0)
        {
            await _db.MessageCitations
                .Where(citation => sessionIds.Contains(citation.ChatMessage.ChatSessionId))
                .ExecuteDeleteAsync(cancellationToken);
            await _db.ChatMessages
                .Where(message => sessionIds.Contains(message.ChatSessionId))
                .ExecuteDeleteAsync(cancellationToken);
            await _db.ChatSessions
                .Where(session => sessionIds.Contains(session.Id))
                .ExecuteDeleteAsync(cancellationToken);
        }

        if (documentIds.Length > 0)
        {
            await _db.MessageCitations
                .Where(citation => documentIds.Contains(citation.DocumentChunk.DocumentId))
                .ExecuteDeleteAsync(cancellationToken);
            await _db.DocumentChunks
                .Where(chunk => documentIds.Contains(chunk.DocumentId))
                .ExecuteDeleteAsync(cancellationToken);
            await _db.Documents
                .Where(document => documentIds.Contains(document.Id))
                .ExecuteDeleteAsync(cancellationToken);
        }

        await _db.Projects
            .Where(project => project.Id == projectId && project.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        foreach (var document in documents)
            DeleteStoredFile(document.StoragePath);

        return true;
    }

    private void DeleteStoredFile(string? storagePath)
    {
        if (string.IsNullOrWhiteSpace(storagePath)) return;

        var webRoot = string.IsNullOrWhiteSpace(_environment.WebRootPath)
            ? Path.Combine(_environment.ContentRootPath, "wwwroot")
            : _environment.WebRootPath;
        var fullPath = Path.GetFullPath(Path.Combine(webRoot, storagePath.Replace('/', Path.DirectorySeparatorChar)));
        var rootPath = Path.GetFullPath(webRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase)) return;
        if (File.Exists(fullPath)) File.Delete(fullPath);
    }
}
