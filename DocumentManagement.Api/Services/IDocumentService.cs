using DocumentManagement.Api.Models;

namespace DocumentManagement.Api.Services;

public interface IDocumentService
{
    Task<Document> UploadAsync(
        Stream fileContents,
        string originalFileName,
        string contentType,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Document>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<Document?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<DocumentDownload?> GetForDownloadAsync(Guid id, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default);
}
