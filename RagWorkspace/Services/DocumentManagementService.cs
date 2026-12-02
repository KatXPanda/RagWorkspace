using Microsoft.EntityFrameworkCore;
using RagWorkspace.Data;

namespace RagWorkspace.Services;

public sealed class DocumentManagementService
{
    private readonly ApplicationDbContext _db;
    private readonly IWebHostEnvironment _environment;

    public DocumentManagementService(ApplicationDbContext db, IWebHostEnvironment environment)
    {
        _db = db;
        _environment = environment;
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid projectId, Guid documentId, CancellationToken cancellationToken = default)
    {
        var document = await _db.Documents
            .SingleOrDefaultAsync(document => document.Id == documentId && document.ProjectId == projectId && document.Project.UserId == userId, cancellationToken);

        if (document is null)
        {
            return false;
        }

        var storagePath = document.StoragePath;
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        var chunks = await _db.DocumentChunks
            .Where(chunk => chunk.DocumentId == documentId)
            .ToListAsync(cancellationToken);
        var chunkIds = chunks.Select(chunk => chunk.Id).ToList();

        if (chunkIds.Count > 0)
        {
            var citations = await _db.MessageCitations
                .Where(citation => chunkIds.Contains(citation.DocumentChunkId))
                .ToListAsync(cancellationToken);
            _db.MessageCitations.RemoveRange(citations);
            _db.DocumentChunks.RemoveRange(chunks);
        }

        _db.Documents.Remove(document);
        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        DeleteStoredFile(storagePath);
        return true;
    }

    private void DeleteStoredFile(string? storagePath)
    {
        if (string.IsNullOrWhiteSpace(storagePath)) return;

        var webRoot = _environment.WebRootPath;
        if (string.IsNullOrWhiteSpace(webRoot))
            webRoot = Path.Combine(_environment.ContentRootPath, "wwwroot");

        var fullPath = Path.GetFullPath(Path.Combine(webRoot, storagePath.Replace('/', Path.DirectorySeparatorChar)));
        var rootPath = Path.GetFullPath(webRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase)) return;
        if (File.Exists(fullPath)) File.Delete(fullPath);
    }
}
