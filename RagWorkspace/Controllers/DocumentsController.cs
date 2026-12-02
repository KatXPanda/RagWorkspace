using Microsoft.AspNetCore.Mvc;
using RagWorkspace.Services;
using RagWorkspace.Data;
using RagWorkspace.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;
using System.Security.Claims;

namespace RagWorkspace.Controllers;

[Route("[controller]")]
[Authorize]
public class DocumentsController : Controller
{
    private readonly DocumentIngestionService _documentIngestionService;
    private readonly DocumentManagementService _documentManagementService;
    private readonly WorkspaceManagementService _workspaceManagementService;
    private readonly IConfiguration _configuration;
    private readonly ApplicationDbContext _db;
    private readonly WorkspaceAccessService _access;

    public DocumentsController(DocumentIngestionService documentIngestionService, DocumentManagementService documentManagementService, WorkspaceManagementService workspaceManagementService, IConfiguration configuration, ApplicationDbContext db, WorkspaceAccessService access)
    {
        _documentIngestionService = documentIngestionService;
        _documentManagementService = documentManagementService;
        _workspaceManagementService = workspaceManagementService;
        _configuration = configuration;
        _db = db;
        _access = access;
    }

    [HttpPost("workspace")]
    public async Task<IActionResult> CreateWorkspace([FromForm] string name, CancellationToken cancellationToken)
    {
        if (!TryResolveUserId(out var userId) || string.IsNullOrWhiteSpace(name)) return BadRequest(new { error = "A workspace name is required." });
        var project = await _workspaceManagementService.CreateAsync(userId, name, cancellationToken);
        return Ok(new { project.Id, project.Name });
    }

    [HttpPost("upload")]
    [HttpPost("{projectId}/upload")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(DocumentIngestionService.MaxFileSizeBytes + 1024 * 1024)]
    public async Task<IActionResult> Upload(
        [FromRoute] string? projectId,
        [FromForm(Name = "projectId")] string? formProjectId,
        [FromForm(Name = "workspaceTitle")] string? workspaceTitle,
        [FromForm] IFormFile? file,
        CancellationToken cancellationToken)
    {
        try
        {
            var requestedProjectId = (string.IsNullOrWhiteSpace(projectId) ? formProjectId : projectId)?.Trim();
            var parsedProjectId = Guid.TryParse(requestedProjectId, out var value) ? value : (Guid?)null;
            if (!parsedProjectId.HasValue)
                return BadRequest(new { error = "Create a workspace before uploading a document." });
            if (!parsedProjectId.HasValue || !TryResolveUserId(out var userId))
                return Forbid();
            var access = await _access.GetAsync(userId, parsedProjectId.Value, cancellationToken);
            if (access is null)
                return NotFound(new { error = "Workspace was not found." });
            if (!access.CanUpload)
                return StatusCode(StatusCodes.Status403Forbidden, new { error = "Viewer access is read-only. Uploading documents is not allowed." });
            var document = await _documentIngestionService.IngestAsync(
                parsedProjectId,
                workspaceTitle,
                file!,
                cancellationToken);
            return Ok(new
            {
                document.Id,
                document.FileName,
                document.ProjectId,
                document.FileSizeBytes,
                document.StoragePath,
                document.UploadedAtUtc,
                ChunkCount = document.Chunks.Count
            });
        }
        catch (ArgumentException exception)
        {
            return BadRequest(new { error = exception.Message });
        }
        catch (InvalidOperationException exception) when
            (exception.Message.Contains("AI", StringComparison.OrdinalIgnoreCase) ||
             exception.Message.Contains("Gemini", StringComparison.OrdinalIgnoreCase) ||
             exception.Message.Contains("OpenAI", StringComparison.OrdinalIgnoreCase) ||
             exception.Message.Contains("embedding", StringComparison.OrdinalIgnoreCase))
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new { error = exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return NotFound(new { error = exception.Message });
        }
    }

    [HttpDelete("workspace/{projectId:guid}")]
    public async Task<IActionResult> DeleteWorkspace(Guid projectId, CancellationToken cancellationToken)
    {
        if (!TryResolveUserId(out var userId))
            return BadRequest(new { error = "Supply a valid X-User-Id header." });

        var access = await _access.GetAsync(userId, projectId, cancellationToken);
        if (access is null) return NotFound(new { error = "Workspace was not found." });
        if (!access.CanManage) return StatusCode(StatusCodes.Status403Forbidden, new { error = "Only the workspace owner can delete it." });
        var deleted = await _workspaceManagementService.DeleteAsync(userId, projectId, cancellationToken);
        return deleted ? NoContent() : NotFound(new { error = "Workspace was not found." });
    }

    [HttpDelete("{projectId:guid}/{documentId:guid}")]
    public async Task<IActionResult> Delete(Guid projectId, Guid documentId, CancellationToken cancellationToken)
    {
        if (!TryResolveUserId(out var userId))
            return BadRequest(new { error = "Supply a valid X-User-Id header." });

        var access = await _access.GetAsync(userId, projectId, cancellationToken);
        if (access is null) return NotFound(new { error = "Workspace was not found." });
        if (!access.CanManage) return StatusCode(StatusCodes.Status403Forbidden, new { error = "Only the workspace owner can delete documents." });
        var deleted = await _documentManagementService.DeleteAsync(userId, projectId, documentId, cancellationToken);
        return deleted ? NoContent() : NotFound(new { error = "Document was not found in this project." });
    }

    [HttpPost("workspace/{projectId:guid}/members")]
    public async Task<IActionResult> Share(Guid projectId, [FromForm] string email, [FromForm] string role, CancellationToken cancellationToken)
    {
        if (!TryResolveUserId(out var userId)) return Unauthorized();
        var access = await _access.GetAsync(userId, projectId, cancellationToken);
        if (access is null) return NotFound();
        if (!access.CanManage) return StatusCode(403, new { error = "Only the owner can manage members." });
        if (!WorkspaceAccessService.IsValidRole(role) || role.Equals("Owner", StringComparison.OrdinalIgnoreCase)) return BadRequest(new { error = "Choose Viewer or Contributor." });
        var invited = await _db.Users.SingleOrDefaultAsync(user => user.Email == email.Trim().ToLowerInvariant(), cancellationToken);
        if (invited is null) return NotFound(new { error = "That email is not registered." });
        var member = await _db.WorkspaceMembers.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.UserId == invited.Id, cancellationToken);
        if (member is null) _db.WorkspaceMembers.Add(new WorkspaceMember { Id = Guid.NewGuid(), ProjectId = projectId, UserId = invited.Id, Role = role });
        else member.Role = role;
        _db.AuditLogs.Add(new AuditLog { Id = Guid.NewGuid(), ProjectId = projectId, UserEmail = User.FindFirstValue(ClaimTypes.Email) ?? string.Empty, Action = "MemberShared", Details = $"{invited.Email} as {role}" });
        await _db.SaveChangesAsync(cancellationToken);
        return Ok();
    }

    [HttpGet("workspace/{projectId:guid}/activity")]
    public async Task<IActionResult> Activity(Guid projectId, CancellationToken cancellationToken)
    {
        if (!TryResolveUserId(out var userId)) return Unauthorized();
        if (await _access.GetAsync(userId, projectId, cancellationToken) is null) return NotFound();
        return Ok(await _db.AuditLogs.AsNoTracking().Where(log => log.ProjectId == projectId).OrderByDescending(log => log.CreatedAtUtc).Take(100).ToListAsync(cancellationToken));
    }

    private bool TryResolveUserId(out Guid userId)
    {
        return Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out userId) && userId != Guid.Empty;
    }
}
