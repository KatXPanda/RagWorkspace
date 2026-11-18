namespace RagWorkspace.Models;

public class ChatMessage
{
    public Guid Id { get; set; }
    public Guid ChatSessionId { get; set; }
    public string Role { get; set; } = string.Empty;
    public string Content { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;

    public ChatSession ChatSession { get; set; } = null!;
    public ICollection<MessageCitation> Citations { get; set; } = new List<MessageCitation>();
}
