using Microsoft.EntityFrameworkCore;
using RagWorkspace.Data;
using RagWorkspace.Models;

namespace RagWorkspace.Services;

public sealed record WorkspaceAccess(Guid ProjectId, Guid UserId, string Role)
{
    public bool CanChat => Role is "Owner" or "Contributor" or "Viewer";
    public bool CanUpload => Role is "Owner" or "Contributor";
    public bool CanManage => Role == "Owner";
}

public sealed class WorkspaceAccessService
{
    private static readonly string[] Roles = ["Owner", "Contributor", "Viewer"];
    private readonly ApplicationDbContext _db;

    public WorkspaceAccessService(ApplicationDbContext db) => _db = db;

    public async Task<WorkspaceAccess?> GetAsync(Guid userId, Guid projectId, CancellationToken cancellationToken = default)
    {
        var owner = await _db.Projects.AsNoTracking().AnyAsync(project => project.Id == projectId && project.UserId == userId, cancellationToken);
        if (owner) return new WorkspaceAccess(projectId, userId, "Owner");
        var role = await _db.WorkspaceMembers.AsNoTracking().Where(member => member.ProjectId == projectId && member.UserId == userId).Select(member => member.Role).SingleOrDefaultAsync(cancellationToken);
        return role is null ? null : new WorkspaceAccess(projectId, userId, role);
    }

    public static bool IsValidRole(string role) => Roles.Contains(role, StringComparer.OrdinalIgnoreCase);
}
