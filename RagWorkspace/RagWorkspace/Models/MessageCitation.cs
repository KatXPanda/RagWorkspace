namespace RagWorkspace.Models;

public class MessageCitation
{
    public Guid Id { get; set; }
    public Guid ChatMessageId { get; set; }
    public Guid DocumentChunkId { get; set; }
    public string? QuotedText { get; set; }
    public double? RelevanceScore { get; set; }

    public ChatMessage ChatMessage { get; set; } = null!;
    public DocumentChunk DocumentChunk { get; set; } = null!;
}
