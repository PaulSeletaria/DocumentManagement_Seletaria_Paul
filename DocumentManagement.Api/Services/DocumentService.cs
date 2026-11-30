using DocumentManagement.Api.Data;
using DocumentManagement.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace DocumentManagement.Api.Services;

public class DocumentService : IDocumentService
{
    public const long MaximumFileSizeBytes = 10 * 1024 * 1024;

    private static readonly IReadOnlyDictionary<string, string> SupportedTypes =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".pdf"] = "application/pdf",
            [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg"
        };

    private readonly ApplicationDbContext _dbContext;
    private readonly IFileStorageService _fileStorage;
    private readonly ILogger<DocumentService> _logger;

    public DocumentService(
        ApplicationDbContext dbContext,
        IFileStorageService fileStorage,
        ILogger<DocumentService> logger)
    {
        _dbContext = dbContext;
        _fileStorage = fileStorage;
        _logger = logger;
    }

    public async Task<Document> UploadAsync(
        Stream fileContents,
        string originalFileName,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileContents);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalFileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        cancellationToken.ThrowIfCancellationRequested();

        ValidateFileType(originalFileName, contentType);

        if (fileContents.CanSeek)
        {
            var remainingLength = fileContents.Length - fileContents.Position;
            if (remainingLength == 0)
            {
                throw new InvalidDataException("The uploaded file is empty.");
            }

            if (remainingLength > MaximumFileSizeBytes)
            {
                throw new DocumentTooLargeException();
            }
        }

        var limitedContents = new SizeLimitedReadStream(fileContents, MaximumFileSizeBytes);
        string storedFileName;
        try
        {
            storedFileName = await _fileStorage.StoreAsync(
                limitedContents,
                originalFileName,
                cancellationToken);
        }
        catch (FileSizeLimitExceededException)
        {
            throw new DocumentTooLargeException();
        }

        if (limitedContents.BytesRead == 0)
        {
            await TryDeleteStoredFileAsync(storedFileName);
            throw new InvalidDataException("The uploaded file is empty.");
        }

        var document = new Document
        {
            OriginalFileName = originalFileName,
            StoredFileName = storedFileName,
            ContentType = contentType,
            FileSize = limitedContents.BytesRead,
            UploadedAt = DateTime.UtcNow
        };

        try
        {
            _dbContext.Documents.Add(document);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            await TryDeleteStoredFileAsync(storedFileName);
            throw;
        }

        return document;
    }

    public async Task<IReadOnlyList<Document>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _dbContext.Documents
            .AsNoTracking()
            .OrderByDescending(document => document.UploadedAt)
            .ToListAsync(cancellationToken);
    }

    public Task<Document?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return _dbContext.Documents
            .AsNoTracking()
            .SingleOrDefaultAsync(document => document.Id == id, cancellationToken);
    }

    public async Task<DocumentDownload?> GetForDownloadAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var document = await _dbContext.Documents
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

        if (document is null)
        {
            return null;
        }

        if (!await _fileStorage.ExistsAsync(document.StoredFileName, cancellationToken))
        {
            throw new FileNotFoundException(
                $"The physical file for document '{id}' is missing.",
                document.StoredFileName);
        }

        var content = await _fileStorage.RetrieveAsync(document.StoredFileName, cancellationToken);
        return new DocumentDownload(document, content);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var document = await _dbContext.Documents
            .SingleOrDefaultAsync(item => item.Id == id, cancellationToken);

        if (document is null)
        {
            return false;
        }

        var physicalFileDeleted = false;
        if (await _fileStorage.ExistsAsync(document.StoredFileName, cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await _fileStorage.DeleteAsync(document.StoredFileName, cancellationToken);
                physicalFileDeleted = true;
            }
            catch (FileNotFoundException exception)
            {
                _logger.LogWarning(
                    exception,
                    "Physical file {StoredFileName} disappeared while deleting document {DocumentId}.",
                    document.StoredFileName,
                    id);
            }
        }
        else
        {
            _logger.LogWarning(
                "Physical file {StoredFileName} was missing while deleting document {DocumentId}; removing its metadata.",
                document.StoredFileName,
                id);
        }

        _dbContext.Documents.Remove(document);
        try
        {
            // Once file deletion or inconsistency repair starts, finish metadata cleanup even if the request is cancelled.
            await _dbContext.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            if (physicalFileDeleted)
            {
                _logger.LogError(
                    exception,
                    "Metadata deletion failed after physical file {StoredFileName} was deleted for document {DocumentId}.",
                    document.StoredFileName,
                    id);
            }

            throw;
        }

        return true;
    }

    private async Task TryDeleteStoredFileAsync(string storedFileName)
    {
        try
        {
            await _fileStorage.DeleteAsync(storedFileName, CancellationToken.None);
        }
        catch (Exception cleanupException)
        {
            _logger.LogError(
                cleanupException,
                "Failed to clean up stored file {StoredFileName} after the document operation failed.",
                storedFileName);
        }
    }

    private static void ValidateFileType(string originalFileName, string contentType)
    {
        var extension = Path.GetExtension(Path.GetFileName(originalFileName));
        if (!SupportedTypes.TryGetValue(extension, out var expectedContentType) ||
            !string.Equals(expectedContentType, contentType, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The file extension and content type are not supported or do not match.");
        }
    }

    private sealed class FileSizeLimitExceededException : IOException
    {
    }

    private sealed class SizeLimitedReadStream(Stream innerStream, long maximumBytes) : Stream
    {
        public long BytesRead { get; private set; }

        public override bool CanRead => innerStream.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => BytesRead;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var allowedCount = GetAllowedReadCount(count);
            var bytesRead = innerStream.Read(buffer, offset, allowedCount);
            TrackRead(bytesRead);
            return bytesRead;
        }

        public override int Read(Span<byte> buffer)
        {
            var allowedCount = GetAllowedReadCount(buffer.Length);
            var bytesRead = innerStream.Read(buffer[..allowedCount]);
            TrackRead(bytesRead);
            return bytesRead;
        }

        public override async Task<int> ReadAsync(
            byte[] buffer,
            int offset,
            int count,
            CancellationToken cancellationToken)
        {
            var allowedCount = GetAllowedReadCount(count);
            var bytesRead = await innerStream.ReadAsync(buffer, offset, allowedCount, cancellationToken);
            TrackRead(bytesRead);
            return bytesRead;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            var allowedCount = GetAllowedReadCount(buffer.Length);
            var bytesRead = await innerStream.ReadAsync(buffer[..allowedCount], cancellationToken);
            TrackRead(bytesRead);
            return bytesRead;
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        private int GetAllowedReadCount(int requestedCount)
        {
            var remainingPlusOne = Math.Min(maximumBytes - BytesRead + 1, int.MaxValue);
            return (int)Math.Min(requestedCount, remainingPlusOne);
        }

        private void TrackRead(int bytesRead)
        {
            if (BytesRead + bytesRead > maximumBytes)
            {
                throw new FileSizeLimitExceededException();
            }

            BytesRead += bytesRead;
        }
    }
}
