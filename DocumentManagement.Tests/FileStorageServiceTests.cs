using DocumentManagement.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;

namespace DocumentManagement.Tests;

public class FileStorageServiceTests
{
    [Fact]
    public async Task StoreAsync_CreatesDirectoryAndUsesGeneratedName_ThenSupportsRetrieveAndDelete()
    {
        using var testDirectory = new TemporaryDirectory();
        var service = CreateService(testDirectory.Path);
        var content = new byte[] { 1, 2, 3, 4 };

        await using var input = new MemoryStream(content);
        var storedFileName = await service.StoreAsync(input, "report.pdf");
        var physicalPath = Path.Combine(testDirectory.Path, "Storage", "Documents", storedFileName);

        Assert.True(Guid.TryParseExact(Path.GetFileNameWithoutExtension(storedFileName), "N", out _));
        Assert.Equal(".pdf", Path.GetExtension(storedFileName));
        Assert.True(File.Exists(physicalPath));
        Assert.True(await service.ExistsAsync(storedFileName));

        await using (var retrieved = await service.RetrieveAsync(storedFileName))
        using (var output = new MemoryStream())
        {
            await retrieved.CopyToAsync(output);
            Assert.Equal(content, output.ToArray());
        }

        await service.DeleteAsync(storedFileName);

        Assert.False(await service.ExistsAsync(storedFileName));
    }

    [Fact]
    public async Task StoreAsync_DoesNotUseOriginalPathSegments()
    {
        using var testDirectory = new TemporaryDirectory();
        var service = CreateService(testDirectory.Path);
        await using var input = new MemoryStream([5, 6, 7]);

        var storedFileName = await service.StoreAsync(input, "..\\outside\\private.txt");
        var storageDirectory = Path.GetFullPath(Path.Combine(testDirectory.Path, "Storage", "Documents"));
        var storedFiles = Directory.GetFiles(testDirectory.Path, "*", SearchOption.AllDirectories);

        Assert.True(Guid.TryParseExact(Path.GetFileNameWithoutExtension(storedFileName), "N", out _));
        Assert.Equal(storageDirectory, Path.GetDirectoryName(Path.GetFullPath(Path.Combine(storageDirectory, storedFileName))));
        Assert.Single(storedFiles);
        Assert.Equal(Path.GetFullPath(Path.Combine(storageDirectory, storedFileName)), Path.GetFullPath(storedFiles[0]));
    }

    [Fact]
    public async Task StoreAsync_RemovesPartialFileWhenReadingFails()
    {
        using var testDirectory = new TemporaryDirectory();
        var service = CreateService(testDirectory.Path);
        var storageDirectory = Path.Combine(testDirectory.Path, "Storage", "Documents");

        await Assert.ThrowsAsync<IOException>(() => service.StoreAsync(new FailingReadStream(), "report.pdf"));

        Assert.True(Directory.Exists(storageDirectory));
        Assert.Empty(Directory.GetFiles(storageDirectory));
    }

    [Fact]
    public async Task RetrieveAndDelete_ThrowWhenFileIsMissing()
    {
        using var testDirectory = new TemporaryDirectory();
        var service = CreateService(testDirectory.Path);
        var missingFileName = $"{Guid.NewGuid():N}.txt";

        Assert.False(await service.ExistsAsync(missingFileName));
        await Assert.ThrowsAsync<FileNotFoundException>(() => service.RetrieveAsync(missingFileName));
        await Assert.ThrowsAsync<FileNotFoundException>(() => service.DeleteAsync(missingFileName));
    }

    [Fact]
    public async Task Operations_RejectPathTraversalNames()
    {
        using var testDirectory = new TemporaryDirectory();
        var service = CreateService(testDirectory.Path);
        const string traversalName = "..\\outside.txt";

        await Assert.ThrowsAsync<ArgumentException>(() => service.RetrieveAsync(traversalName));
        await Assert.ThrowsAsync<ArgumentException>(() => service.ExistsAsync(traversalName));
        await Assert.ThrowsAsync<ArgumentException>(() => service.DeleteAsync(traversalName));
    }

    [Fact]
    public async Task StoreAsync_HonorsCancellationBeforeCreatingStorageDirectory()
    {
        using var testDirectory = new TemporaryDirectory();
        var service = CreateService(testDirectory.Path);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await using var input = new MemoryStream([1]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.StoreAsync(input, "cancelled.txt", cancellation.Token));

        Assert.False(Directory.Exists(Path.Combine(testDirectory.Path, "Storage", "Documents")));
    }

    [Fact]
    public void Constructor_RejectsStorageInsideWebRoot()
    {
        using var testDirectory = new TemporaryDirectory();

        Assert.Throws<InvalidOperationException>(() => CreateService(testDirectory.Path, "wwwroot/Documents"));
    }

    private static FileStorageService CreateService(string contentRoot, string storagePath = "Storage/Documents")
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FileStorage:StoragePath"] = storagePath
            })
            .Build();

        return new FileStorageService(configuration, new TestHostEnvironment(contentRoot));
    }

    private sealed class TestHostEnvironment(string contentRoot) : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "DocumentManagement.Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = contentRoot;
        public string EnvironmentName { get; set; } = "Test";
        public string WebRootPath { get; set; } = Path.Combine(contentRoot, "wwwroot");
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"DocumentStorageTests-{Guid.NewGuid():N}");

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }

    private sealed class FailingReadStream : Stream
    {
        private int _bytesReturned;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_bytesReturned >= 32)
            {
                throw new IOException("Simulated source read failure.");
            }

            var bytesToReturn = Math.Min(count, 32 - _bytesReturned);
            Array.Fill(buffer, (byte)0x5a, offset, bytesToReturn);
            _bytesReturned += bytesToReturn;
            return bytesToReturn;
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_bytesReturned >= 32)
            {
                return ValueTask.FromException<int>(new IOException("Simulated source read failure."));
            }

            var bytesToReturn = Math.Min(buffer.Length, 32 - _bytesReturned);
            buffer.Span[..bytesToReturn].Fill(0x5a);
            _bytesReturned += bytesToReturn;
            return ValueTask.FromResult(bytesToReturn);
        }

        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
