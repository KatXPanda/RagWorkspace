namespace RagWorkspace.Models;

public sealed class WorkspaceViewModel
{
    public Guid DefaultUserId { get; init; }
    public IReadOnlyList<WorkspaceProjectViewModel> Projects { get; init; } = [];
}

public sealed class WorkspaceProjectViewModel
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public DateTime CreatedAtUtc { get; init; }
    public string Role { get; init; } = "Owner";
    public IReadOnlyList<WorkspaceDocumentViewModel> Documents { get; init; } = [];
}

public sealed class WorkspaceDocumentViewModel
{
    public Guid Id { get; init; }
    public string FileName { get; init; } = string.Empty;
    public DateTime UploadedAtUtc { get; init; }
}
