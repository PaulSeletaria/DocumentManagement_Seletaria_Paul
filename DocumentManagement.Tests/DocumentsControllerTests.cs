using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using DocumentManagement.Api.Controllers;
using DocumentManagement.Api.Models;
using DocumentManagement.Api.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace DocumentManagement.Tests;

public class DocumentsControllerTests
{
    [Fact]
    public async Task Upload_ReturnsCreatedLocationAndSafeMetadata()
    {
        var service = new FakeDocumentService();
        using var factory = CreateFactory(service);
        using var client = factory.CreateClient();
        using var content = CreateUploadForm([1, 2, 3], "report.pdf", "application/pdf");

        using var response = await client.PostAsync("/api/documents", content);
        var responseBody = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.NotNull(response.Headers.Location);
        Assert.EndsWith($"/api/documents/{service.UploadedDocument!.Id}", response.Headers.Location!.ToString());
        Assert.Contains("originalFileName", responseBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("storedFileName", responseBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private-storage", responseBody, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("report.pdf", service.UploadedDocument.OriginalFileName);
        Assert.Equal("application/pdf", service.UploadedDocument.ContentType);
    }

    [Fact]
    public async Task Upload_ReturnsBadRequestForMissingOrEmptyFile()
    {
        var service = new FakeDocumentService();
        using var factory = CreateFactory(service);
        using var client = factory.CreateClient();

        using var missingForm = new MultipartFormDataContent();
        using var missingResponse = await client.PostAsync("/api/documents", missingForm);

        using var emptyForm = CreateUploadForm([], "empty.pdf", "application/pdf");
        using var emptyResponse = await client.PostAsync("/api/documents", emptyForm);

        Assert.Equal(HttpStatusCode.BadRequest, missingResponse.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, emptyResponse.StatusCode);
        Assert.Null(service.UploadedDocument);
    }

    [Fact]
    public async Task Upload_MapsUnsupportedAndOversizedErrorsToClientResponses()
    {
        var service = new FakeDocumentService();
        using var factory = CreateFactory(service);
        using var client = factory.CreateClient();

        service.UploadException = new InvalidDataException("Unsupported file type.");
        using var invalidForm = CreateUploadForm([1], "file.exe", "application/octet-stream");
        using var invalidResponse = await client.PostAsync("/api/documents", invalidForm);

        service.UploadException = new DocumentTooLargeException();
        using var oversizedForm = CreateUploadForm([1], "large.pdf", "application/pdf");
        using var oversizedResponse = await client.PostAsync("/api/documents", oversizedForm);

        Assert.Equal(HttpStatusCode.BadRequest, invalidResponse.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversizedResponse.StatusCode);
    }

    [Fact]
    public async Task GetAll_ReturnsOkWithMetadataOnly()
    {
        var service = new FakeDocumentService();
        service.Documents.Add(CreateDocument());
        using var factory = CreateFactory(service);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/documents");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("originalFileName", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("storedFileName", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private-storage", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Users", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetById_ReturnsOkForExistingDocument()
    {
        var service = new FakeDocumentService();
        var document = CreateDocument();
        service.Documents.Add(document);
        using var factory = CreateFactory(service);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/documents/{document.Id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("storedFileName", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("private-storage", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Users", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetById_ReturnsNotFoundForMissingDocument()
    {
        var service = new FakeDocumentService();
        using var factory = CreateFactory(service);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/documents/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Download_ReturnsFileContentContentTypeAndOriginalFileName()
    {
        var service = new FakeDocumentService();
        var document = CreateDocument();
        service.Documents.Add(document);
        service.DownloadContent = [4, 5, 6];
        using var factory = CreateFactory(service);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/documents/{document.Id}/download");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/pdf", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("report.pdf", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal(new byte[] { 4, 5, 6 }, await response.Content.ReadAsByteArrayAsync());
        Assert.True(service.LastDownloadStream?.WasDisposed);
    }

    [Fact]
    public async Task Download_ReturnsNotFoundWhenDocumentOrPhysicalFileIsMissing()
    {
        var service = new FakeDocumentService();
        using var factory = CreateFactory(service);
        using var client = factory.CreateClient();
        using var noMetadata = await client.GetAsync($"/api/documents/{Guid.NewGuid()}/download");

        var document = CreateDocument();
        service.Documents.Add(document);
        service.DownloadException = new FileNotFoundException("Physical file is missing.");
        using var noFile = await client.GetAsync($"/api/documents/{document.Id}/download");

        Assert.Equal(HttpStatusCode.NotFound, noMetadata.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, noFile.StatusCode);
        Assert.DoesNotContain("private-storage", await noFile.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnexpectedErrors_ReturnGenericServerProblemWithoutInternalDetails(bool useProductionEnvironment)
    {
        var service = new FakeDocumentService
        {
            GetAllException = new InvalidOperationException("Database password and C:\\private\\path")
        };
        using var factory = CreateFactory(service, useProductionEnvironment);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/documents");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("Database password", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("C:\\private", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("InvalidOperationException", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Stack Trace", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Delete_ReturnsNoContentWhenDeleted()
    {
        var service = new FakeDocumentService();
        var document = CreateDocument();
        service.Documents.Add(document);
        using var factory = CreateFactory(service);
        using var client = factory.CreateClient();

        using var response = await client.DeleteAsync($"/api/documents/{document.Id}");

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    [Fact]
    public async Task Delete_ReturnsNotFoundWhenDocumentDoesNotExist()
    {
        var service = new FakeDocumentService();
        using var factory = CreateFactory(service);
        using var client = factory.CreateClient();

        using var response = await client.DeleteAsync($"/api/documents/{Guid.NewGuid()}");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Swagger_ListsAllDocumentRoutesAndMultipartUpload()
    {
        var service = new FakeDocumentService();
        using var factory = CreateFactory(service);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/swagger/v1/swagger.json");
        var swaggerJson = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, swaggerJson);
        using var json = JsonDocument.Parse(swaggerJson);
        var paths = json.RootElement.GetProperty("paths");

        Assert.True(paths.TryGetProperty("/api/documents", out var collectionPath));
        Assert.True(collectionPath.TryGetProperty("post", out var upload));
        Assert.True(collectionPath.TryGetProperty("get", out _));
        Assert.True(paths.TryGetProperty("/api/documents/{id}", out var itemPath));
        Assert.True(itemPath.TryGetProperty("get", out _));
        Assert.True(itemPath.TryGetProperty("delete", out _));
        Assert.True(paths.TryGetProperty("/api/documents/{id}/download", out var downloadPath));
        Assert.True(downloadPath.TryGetProperty("get", out var download));

        var multipart = upload.GetProperty("requestBody").GetProperty("content");
        Assert.True(multipart.TryGetProperty("multipart/form-data", out var form));
        Assert.True(form.GetProperty("schema").GetProperty("properties").TryGetProperty("file", out _));

        Assert.True(upload.GetProperty("responses").TryGetProperty("201", out _));
        Assert.True(upload.GetProperty("responses").TryGetProperty("400", out _));
        Assert.True(upload.GetProperty("responses").TryGetProperty("413", out _));
        Assert.True(collectionPath.GetProperty("get").GetProperty("responses").TryGetProperty("200", out _));
        Assert.True(itemPath.GetProperty("get").GetProperty("responses").TryGetProperty("200", out _));
        Assert.True(itemPath.GetProperty("get").GetProperty("responses").TryGetProperty("404", out _));
        Assert.True(download.GetProperty("responses").TryGetProperty("200", out _));
        Assert.True(download.GetProperty("responses").TryGetProperty("404", out _));
        Assert.True(itemPath.GetProperty("delete").GetProperty("responses").TryGetProperty("204", out _));
        Assert.True(itemPath.GetProperty("delete").GetProperty("responses").TryGetProperty("404", out _));
    }

    [Fact]
    public async Task Actions_PassTheirCancellationTokenToService()
    {
        var service = new FakeDocumentService();
        var controller = new DocumentsController(service)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;

        await controller.GetAll(token);

        Assert.Equal(token, service.LastCancellationToken);
    }

    private static WebApplicationFactory<Program> CreateFactory(
        FakeDocumentService service,
        bool useProductionEnvironment = false) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            if (useProductionEnvironment)
            {
                builder.UseEnvironment("Production");
            }

            builder.ConfigureLogging(logging => logging.ClearProviders());
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<IDocumentService>();
                services.AddSingleton<IDocumentService>(service);
            });
        });

    private static MultipartFormDataContent CreateUploadForm(byte[] bytes, string fileName, string contentType)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, "file", fileName);
        return form;
    }

    private static Document CreateDocument() => new()
    {
        Id = Guid.NewGuid(),
        OriginalFileName = "C:\\Users\\alice\\report.pdf",
        StoredFileName = "private-storage/secret.pdf",
        ContentType = "application/pdf",
        FileSize = 3,
        UploadedAt = DateTime.UtcNow
    };

    private sealed class FakeDocumentService : IDocumentService
    {
        public List<Document> Documents { get; } = [];
        public Document? UploadedDocument { get; private set; }
        public byte[] DownloadContent { get; set; } = [];
        public Exception? UploadException { get; set; }
        public Exception? GetAllException { get; set; }
        public Exception? DownloadException { get; set; }
        public CancellationToken LastCancellationToken { get; private set; }
        public TrackingMemoryStream? LastDownloadStream { get; private set; }

        public async Task<Document> UploadAsync(
            Stream fileContents,
            string originalFileName,
            string contentType,
            CancellationToken cancellationToken = default)
        {
            LastCancellationToken = cancellationToken;
            cancellationToken.ThrowIfCancellationRequested();
            if (UploadException is not null)
            {
                throw UploadException;
            }

            using var output = new MemoryStream();
            await fileContents.CopyToAsync(output, cancellationToken);
            UploadedDocument = new Document
            {
                Id = Guid.NewGuid(),
                OriginalFileName = originalFileName,
                StoredFileName = "private-storage/secret.pdf",
                ContentType = contentType,
                FileSize = output.Length,
                UploadedAt = DateTime.UtcNow
            };
            Documents.Add(UploadedDocument);
            return UploadedDocument;
        }

        public Task<IReadOnlyList<Document>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            LastCancellationToken = cancellationToken;
            if (GetAllException is not null)
            {
                throw GetAllException;
            }

            return Task.FromResult<IReadOnlyList<Document>>(Documents.ToArray());
        }

        public Task<Document?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
        {
            LastCancellationToken = cancellationToken;
            return Task.FromResult(Documents.SingleOrDefault(document => document.Id == id));
        }

        public Task<DocumentDownload?> GetForDownloadAsync(Guid id, CancellationToken cancellationToken = default)
        {
            LastCancellationToken = cancellationToken;
            if (DownloadException is not null)
            {
                throw DownloadException;
            }

            var document = Documents.SingleOrDefault(item => item.Id == id);
            if (document is null)
            {
                return Task.FromResult<DocumentDownload?>(null);
            }

            LastDownloadStream = new TrackingMemoryStream(DownloadContent);
            return Task.FromResult<DocumentDownload?>(new DocumentDownload(document, LastDownloadStream));
        }

        public Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
        {
            LastCancellationToken = cancellationToken;
            var document = Documents.SingleOrDefault(item => item.Id == id);
            if (document is null)
            {
                return Task.FromResult(false);
            }

            Documents.Remove(document);
            return Task.FromResult(true);
        }
    }

    private sealed class TrackingMemoryStream(byte[] content) : MemoryStream(content, writable: false)
    {
        public bool WasDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            WasDisposed = true;
            base.Dispose(disposing);
        }
    }
}
