using DocumentManagement.Api.Data;
using DocumentManagement.Api.Models;
using DocumentManagement.Api.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DocumentManagement.Tests;

public class DocumentServiceTests
{
    private const string PdfContentType = "application/pdf";

    [Fact]
    public async Task UploadAsync_StoresFileAndCreatesMetadata()
    {
        await using var context = CreateContext();
        var storage = new FakeFileStorageService();
        var service = CreateService(context, storage);
        var content = new byte[] { 10, 20, 30 };
        await using var input = new MemoryStream(content);

        var document = await service.UploadAsync(input, "report.pdf", PdfContentType);

        Assert.NotEqual(Guid.Empty, document.Id);
        Assert.Equal("report.pdf", document.OriginalFileName);
        Assert.Equal((long)content.Length, document.FileSize);
        Assert.Equal(DateTimeKind.Utc, document.UploadedAt.Kind);
        Assert.Equal(content, storage.StoredFiles[document.StoredFileName]);
        Assert.True(Guid.TryParseExact(Path.GetFileNameWithoutExtension(document.StoredFileName), "N", out _));
        Assert.Equal(document.Id, Assert.Single(context.Documents).Id);
    }

    [Fact]
    public async Task UploadAsync_RejectsEmptyFile()
    {
        await using var context = CreateContext();
        var storage = new FakeFileStorageService();
        var service = CreateService(context, storage);
        await using var input = new MemoryStream();

        await Assert.ThrowsAsync<InvalidDataException>(() => service.UploadAsync(input, "empty.pdf", PdfContentType));

        Assert.Empty(storage.StoredFiles);
        Assert.Empty(context.Documents);
    }

    [Fact]
    public async Task UploadAsync_RejectsFileLargerThanTenMegabytes()
    {
        await using var context = CreateContext();
        var storage = new FakeFileStorageService();
        var service = CreateService(context, storage);
        await using var input = new MemoryStream(new byte[(int)DocumentService.MaximumFileSizeBytes + 1]);

        await Assert.ThrowsAsync<DocumentTooLargeException>(() => service.UploadAsync(input, "large.pdf", PdfContentType));

        Assert.Empty(storage.StoredFiles);
        Assert.Empty(context.Documents);
    }

    [Fact]
    public async Task UploadAsync_AcceptsFileExactlyTenMegabytes()
    {
        await using var context = CreateContext();
        var storage = new FakeFileStorageService();
        var service = CreateService(context, storage);
        await using var input = new MemoryStream(new byte[(int)DocumentService.MaximumFileSizeBytes]);

        var document = await service.UploadAsync(input, "exact-limit.pdf", PdfContentType);

        Assert.Equal(DocumentService.MaximumFileSizeBytes, document.FileSize);
        Assert.Single(storage.StoredFiles);
        Assert.Single(context.Documents);
    }

    [Fact]
    public async Task UploadAsync_EnforcesSizeLimitForNonSeekableStreams()
    {
        await using var context = CreateContext();
        var storage = new FakeFileStorageService();
        var service = CreateService(context, storage);
        await using var input = new NonSeekableMemoryStream(new byte[(int)DocumentService.MaximumFileSizeBytes + 1]);

        await Assert.ThrowsAsync<DocumentTooLargeException>(() => service.UploadAsync(input, "large.pdf", PdfContentType));

        Assert.Empty(storage.StoredFiles);
        Assert.Empty(context.Documents);
    }

    [Theory]
    [InlineData("file.exe", "application/octet-stream")]
    [InlineData("file.pdf", "image/png")]
    public async Task UploadAsync_RejectsUnsupportedOrMismatchedFileType(string fileName, string contentType)
    {
        await using var context = CreateContext();
        var storage = new FakeFileStorageService();
        var service = CreateService(context, storage);
        await using var input = new MemoryStream([1]);

        await Assert.ThrowsAsync<InvalidDataException>(() => service.UploadAsync(input, fileName, contentType));

        Assert.Empty(storage.StoredFiles);
        Assert.Empty(context.Documents);
    }

    [Fact]
    public async Task GetByIdAsync_ReturnsExistingMetadata()
    {
        await using var context = CreateContext();
        var document = await AddDocumentAsync(context);
        var service = CreateService(context, new FakeFileStorageService());

        var result = await service.GetByIdAsync(document.Id);

        Assert.NotNull(result);
        Assert.Equal(document.Id, result.Id);
        Assert.Equal(document.OriginalFileName, result.OriginalFileName);
    }

    [Fact]
    public async Task GetAllAsync_ReturnsMetadataForEveryDocument()
    {
        await using var context = CreateContext();
        var first = await AddDocumentAsync(context);
        var second = await AddDocumentAsync(context);
        var service = CreateService(context, new FakeFileStorageService());

        var documents = await service.GetAllAsync();

        Assert.Equal(2, documents.Count);
        Assert.Contains(documents, document => document.Id == first.Id);
        Assert.Contains(documents, document => document.Id == second.Id);
    }

    [Fact]
    public async Task GetByIdAsync_ReturnsNullForMissingDocument()
    {
        await using var context = CreateContext();
        var service = CreateService(context, new FakeFileStorageService());

        var result = await service.GetByIdAsync(Guid.NewGuid());

        Assert.Null(result);
    }

    [Fact]
    public async Task GetForDownloadAsync_ThrowsWhenPhysicalFileIsMissing()
    {
        await using var context = CreateContext();
        var document = await AddDocumentAsync(context);
        var service = CreateService(context, new FakeFileStorageService());

        await Assert.ThrowsAsync<FileNotFoundException>(() => service.GetForDownloadAsync(document.Id));
    }

    [Fact]
    public async Task GetForDownloadAsync_ReturnsMetadataAndStoredContent()
    {
        await using var context = CreateContext();
        var document = await AddDocumentAsync(context);
        var storage = new FakeFileStorageService();
        var content = new byte[] { 7, 8, 9 };
        storage.StoredFiles[document.StoredFileName] = content;
        var service = CreateService(context, storage);

        var download = await service.GetForDownloadAsync(document.Id);

        Assert.NotNull(download);
        Assert.Equal(document.Id, download.Metadata.Id);
        await using (download.Content)
        using (var output = new MemoryStream())
        {
            await download.Content.CopyToAsync(output);
            Assert.Equal(content, output.ToArray());
        }
    }

    [Fact]
    public async Task UploadAsync_PropagatesStorageFailureWithoutCreatingMetadata()
    {
        await using var context = CreateContext();
        var storage = new FakeFileStorageService
        {
            StoreException = new IOException("Storage write failed.")
        };
        var service = CreateService(context, storage);
        await using var input = new MemoryStream([1, 2, 3]);

        var exception = await Assert.ThrowsAsync<IOException>(
            () => service.UploadAsync(input, "report.pdf", PdfContentType));

        Assert.Equal("Storage write failed.", exception.Message);
        Assert.Empty(context.Documents);
        Assert.Empty(storage.StoredFiles);
    }

    [Fact]
    public async Task DeleteAsync_RemovesPhysicalFileAndMetadata()
    {
        await using var context = CreateContext();
        var document = await AddDocumentAsync(context);
        var storage = new FakeFileStorageService();
        storage.StoredFiles[document.StoredFileName] = [1, 2, 3];
        var service = CreateService(context, storage);

        var deleted = await service.DeleteAsync(document.Id);

        Assert.True(deleted);
        Assert.Empty(storage.StoredFiles);
        Assert.Empty(context.Documents);
    }

    [Fact]
    public async Task DeleteAsync_ReturnsFalseForMissingDocument()
    {
        await using var context = CreateContext();
        var storage = new FakeFileStorageService();
        var service = CreateService(context, storage);

        var deleted = await service.DeleteAsync(Guid.NewGuid());

        Assert.False(deleted);
        Assert.Empty(storage.StoredFiles);
    }

    [Fact]
    public async Task DeleteAsync_LogsAndRemovesMetadataWhenPhysicalFileIsAlreadyMissing()
    {
        await using var context = CreateContext();
        var document = await AddDocumentAsync(context);
        var logger = new CapturingLogger<DocumentService>();
        var service = new DocumentService(context, new FakeFileStorageService(), logger);

        var deleted = await service.DeleteAsync(document.Id);

        Assert.True(deleted);
        Assert.Empty(context.Documents);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task UploadAsync_CleansUpStoredFileWhenDatabaseSaveFails()
    {
        await using var context = CreateFailingContext();
        var storage = new FakeFileStorageService();
        var service = CreateService(context, storage);
        await using var input = new MemoryStream([1, 2, 3]);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UploadAsync(input, "report.pdf", PdfContentType));

        Assert.Equal("Database save failed.", exception.Message);
        Assert.Empty(storage.StoredFiles);
    }

    [Fact]
    public async Task UploadAsync_PreservesDatabaseExceptionAndLogsWhenCleanupFails()
    {
        await using var context = CreateFailingContext();
        var storage = new FakeFileStorageService
        {
            DeleteException = new IOException("Cleanup failed.")
        };
        var logger = new CapturingLogger<DocumentService>();
        var service = new DocumentService(context, storage, logger);
        await using var input = new MemoryStream([1]);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.UploadAsync(input, "report.pdf", PdfContentType));

        Assert.Equal("Database save failed.", exception.Message);
        Assert.Single(storage.StoredFiles);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error && entry.Exception is IOException);
    }

    [Fact]
    public async Task UploadAsync_CleansUpStoredFileIfRequestIsCancelledBeforeDatabaseSave()
    {
        await using var context = CreateContext();
        using var cancellation = new CancellationTokenSource();
        var storage = new FakeFileStorageService
        {
            AfterStore = cancellation.Cancel
        };
        var service = CreateService(context, storage);
        await using var input = new MemoryStream([1, 2, 3]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.UploadAsync(input, "report.pdf", PdfContentType, cancellation.Token));

        Assert.Empty(storage.StoredFiles);
        Assert.Empty(context.Documents);
    }

    [Fact]
    public async Task DeleteAsync_LeavesMetadataWhenPhysicalFileDeletionFails()
    {
        await using var context = CreateContext();
        var document = await AddDocumentAsync(context);
        var storage = new FakeFileStorageService
        {
            DeleteException = new IOException("Disk failure.")
        };
        storage.StoredFiles[document.StoredFileName] = [1];
        var service = CreateService(context, storage);

        await Assert.ThrowsAsync<IOException>(() => service.DeleteAsync(document.Id));

        Assert.Single(context.Documents);
        Assert.Single(storage.StoredFiles);
    }

    [Fact]
    public async Task DeleteAsync_FinishesMetadataCleanupIfRequestIsCancelledAfterFileDeletion()
    {
        await using var context = CreateContext();
        var document = await AddDocumentAsync(context);
        using var cancellation = new CancellationTokenSource();
        var storage = new FakeFileStorageService
        {
            AfterDelete = cancellation.Cancel
        };
        storage.StoredFiles[document.StoredFileName] = [1];
        var service = CreateService(context, storage);

        var deleted = await service.DeleteAsync(document.Id, cancellation.Token);

        Assert.True(deleted);
        Assert.Empty(storage.StoredFiles);
        Assert.Empty(context.Documents);
    }

    [Fact]
    public void Program_RegistersDocumentService()
    {
        using var factory = new WebApplicationFactory<Program>();
        using var scope = factory.Services.CreateScope();

        Assert.IsType<DocumentService>(scope.ServiceProvider.GetRequiredService<IDocumentService>());
    }

    private static ApplicationDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new ApplicationDbContext(options);
    }

    private static ApplicationDbContext CreateFailingContext()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        return new FailingSaveDbContext(options);
    }

    private static DocumentService CreateService(ApplicationDbContext context, FakeFileStorageService storage) =>
        new(context, storage, NullLogger<DocumentService>.Instance);

    private static async Task<Document> AddDocumentAsync(ApplicationDbContext context)
    {
        var document = new Document
        {
            OriginalFileName = "report.pdf",
            StoredFileName = $"{Guid.NewGuid():N}.pdf",
            ContentType = PdfContentType,
            FileSize = 3,
            UploadedAt = DateTime.UtcNow
        };

        context.Documents.Add(document);
        await context.SaveChangesAsync();
        return document;
    }

    private sealed class FailingSaveDbContext(DbContextOptions<ApplicationDbContext> options)
        : ApplicationDbContext(options)
    {
        public override Task<int> SaveChangesAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<int>(new InvalidOperationException("Database save failed."));
    }

    private sealed class FakeFileStorageService : IFileStorageService
    {
        public Dictionary<string, byte[]> StoredFiles { get; } = [];
        public Exception? StoreException { get; init; }
        public Exception? DeleteException { get; init; }
        public Action? AfterStore { get; init; }
        public Action? AfterDelete { get; init; }

        public async Task<string> StoreAsync(
            Stream fileContents,
            string originalFileName,
            CancellationToken cancellationToken = default)
        {
            if (StoreException is not null)
            {
                throw StoreException;
            }

            using var output = new MemoryStream();
            await fileContents.CopyToAsync(output, cancellationToken);
            var storedFileName = $"{Guid.NewGuid():N}{Path.GetExtension(originalFileName)}";
            StoredFiles.Add(storedFileName, output.ToArray());
            AfterStore?.Invoke();
            return storedFileName;
        }

        public Task<Stream> RetrieveAsync(string storedFileName, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!StoredFiles.TryGetValue(storedFileName, out var content))
            {
                throw new FileNotFoundException("Test file is missing.", storedFileName);
            }

            return Task.FromResult<Stream>(new MemoryStream(content, writable: false));
        }

        public Task<bool> ExistsAsync(string storedFileName, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(StoredFiles.ContainsKey(storedFileName));
        }

        public Task DeleteAsync(string storedFileName, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DeleteException is not null)
            {
                return Task.FromException(DeleteException);
            }

            if (!StoredFiles.Remove(storedFileName))
            {
                throw new FileNotFoundException("Test file is missing.", storedFileName);
            }

            AfterDelete?.Invoke();
            return Task.CompletedTask;
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, Exception? Exception)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, exception));
        }
    }

    private sealed class NonSeekableMemoryStream(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();
    }
}
