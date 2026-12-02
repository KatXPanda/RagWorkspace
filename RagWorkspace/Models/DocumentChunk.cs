namespace RagWorkspace.Models;

public class DocumentChunk
{
    public Guid Id { get; set; }
    public Guid DocumentId { get; set; }
    public int ChunkIndex { get; set; }
    public int PageNumber { get; set; }
    public string Content { get; set; } = string.Empty;
    public string? EmbeddingJson { get; set; }

    public Document Document { get; set; } = null!;
    public ICollection<MessageCitation> MessageCitations { get; set; } = new List<MessageCitation>();
}
