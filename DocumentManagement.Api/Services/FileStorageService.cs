using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.Hosting;

namespace DocumentManagement.Api.Services;

public class FileStorageService : IFileStorageService
{
    private readonly string _storageRoot;

    public FileStorageService(IConfiguration configuration, IWebHostEnvironment hostEnvironment)
    {
        var configuredPath = configuration["FileStorage:StoragePath"];
        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            throw new InvalidOperationException("Configuration value 'FileStorage:StoragePath' was not found.");
        }

        _storageRoot = Path.GetFullPath(
            Path.IsPathRooted(configuredPath)
                ? configuredPath
                : Path.Combine(hostEnvironment.ContentRootPath, configuredPath));

        var webRootPath = hostEnvironment.WebRootPath;
        if (!string.IsNullOrWhiteSpace(webRootPath))
        {
            var fullWebRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(webRootPath));
            var webRootPrefix = Path.EndsInDirectorySeparator(fullWebRoot)
                ? fullWebRoot
                : fullWebRoot + Path.DirectorySeparatorChar;
            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            if (_storageRoot.Equals(fullWebRoot, comparison) || _storageRoot.StartsWith(webRootPrefix, comparison))
            {
                throw new InvalidOperationException("File storage must be configured outside the web root.");
            }
        }
    }

    public async Task<string> StoreAsync(
        Stream fileContents,
        string originalFileName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fileContents);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalFileName);
        cancellationToken.ThrowIfCancellationRequested();

        var extension = GetSafeExtension(originalFileName);
        var storedFileName = $"{Guid.NewGuid():N}{extension}";
        var filePath = GetStorageFilePath(storedFileName);

        Directory.CreateDirectory(_storageRoot);

        var fileCreated = false;
        try
        {
            await using (var destination = new FileStream(
                filePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                fileCreated = true;
                await fileContents.CopyToAsync(destination, cancellationToken);
            }

            return storedFileName;
        }
        catch (Exception storageException)
        {
            if (fileCreated)
            {
                try
                {
                    File.Delete(filePath);
                }
                catch (Exception cleanupException)
                {
                    throw new AggregateException(
                        "Storing the file failed, and the incomplete file could not be removed.",
                        storageException,
                        cleanupException);
                }
            }

            throw;
        }
    }

    public Task<Stream> RetrieveAsync(
        string storedFileName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var filePath = GetStorageFilePath(storedFileName);

        try
        {
            Stream fileStream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            return Task.FromResult(fileStream);
        }
        catch (FileNotFoundException exception)
        {
            throw new FileNotFoundException("The stored file was not found.", filePath, exception);
        }
        catch (DirectoryNotFoundException exception)
        {
            throw new FileNotFoundException("The stored file was not found.", filePath, exception);
        }
    }

    public Task<bool> ExistsAsync(
        string storedFileName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var filePath = GetStorageFilePath(storedFileName);

        try
        {
            var attributes = File.GetAttributes(filePath);
            return Task.FromResult((attributes & FileAttributes.Directory) == 0);
        }
        catch (FileNotFoundException)
        {
            return Task.FromResult(false);
        }
        catch (DirectoryNotFoundException)
        {
            return Task.FromResult(false);
        }
    }

    public Task DeleteAsync(
        string storedFileName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var filePath = GetStorageFilePath(storedFileName);

        if (!FileExists(filePath))
        {
            throw new FileNotFoundException("The stored file was not found.", filePath);
        }

        File.Delete(filePath);
        return Task.CompletedTask;
    }

    private string GetStorageFilePath(string storedFileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storedFileName);

        if (storedFileName.Contains('/') || storedFileName.Contains('\\') ||
            !Guid.TryParseExact(Path.GetFileNameWithoutExtension(storedFileName), "N", out _) ||
            !IsSafeExtension(Path.GetExtension(storedFileName)))
        {
            throw new ArgumentException("Stored file name must be a generated GUID file name.", nameof(storedFileName));
        }

        var fullPath = Path.GetFullPath(Path.Combine(_storageRoot, storedFileName));
        var rootPrefix = Path.EndsInDirectorySeparator(_storageRoot)
            ? _storageRoot
            : _storageRoot + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!fullPath.StartsWith(rootPrefix, comparison))
        {
            throw new ArgumentException("Stored file path must remain within the configured storage directory.", nameof(storedFileName));
        }

        return fullPath;
    }

    private static string GetSafeExtension(string originalFileName)
    {
        var extension = Path.GetExtension(Path.GetFileName(originalFileName));
        return IsSafeExtension(extension) ? extension : string.Empty;
    }

    private static bool IsSafeExtension(string extension)
    {
        if (extension.Length == 0)
        {
            return true;
        }

        if (extension.Length is < 2 or > 16 || extension[0] != '.')
        {
            return false;
        }

        for (var index = 1; index < extension.Length; index++)
        {
            if (!char.IsAsciiLetterOrDigit(extension[index]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool FileExists(string filePath)
    {
        try
        {
            return (File.GetAttributes(filePath) & FileAttributes.Directory) == 0;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }
}
