namespace DocumentManagement.Api.Models;

public class Document
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public required string OriginalFileName { get; set; }

    public required string StoredFileName { get; set; }

    public required string ContentType { get; set; }

    public long FileSize { get; set; }

    public DateTime UploadedAt { get; set; } = DateTime.UtcNow;
}
