namespace DocumentManagement.Api.Services;

public interface IFileStorageService
{
    Task<string> StoreAsync(
        Stream fileContents,
        string originalFileName,
        CancellationToken cancellationToken = default);

    Task<Stream> RetrieveAsync(
        string storedFileName,
        CancellationToken cancellationToken = default);

    Task<bool> ExistsAsync(
        string storedFileName,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        string storedFileName,
        CancellationToken cancellationToken = default);
}
