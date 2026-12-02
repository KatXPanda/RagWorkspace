namespace RagWorkspace.Models;

public sealed class AuditLog
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public string UserEmail { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string? Details { get; set; }
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public Project Project { get; set; } = null!;
}
