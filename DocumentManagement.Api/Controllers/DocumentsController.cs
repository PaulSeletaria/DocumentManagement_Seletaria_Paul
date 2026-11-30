using DocumentManagement.Api.Contracts;
using DocumentManagement.Api.Models;
using DocumentManagement.Api.Services;
using Microsoft.AspNetCore.Mvc;

namespace DocumentManagement.Api.Controllers;

[ApiController]
[Route("api/documents")]
public class DocumentsController(IDocumentService documentService) : ControllerBase
{
    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(DocumentService.MaximumFileSizeBytes + 64 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = DocumentService.MaximumFileSizeBytes + 64 * 1024)]
    [ProducesResponseType(typeof(DocumentMetadataResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status413PayloadTooLarge)]
    public async Task<ActionResult<DocumentMetadataResponse>> Upload(
        IFormFile? file,
        CancellationToken cancellationToken)
    {
        if (file is null)
        {
            return Problem(
                title: "File is required.",
                detail: "Provide a file in the multipart form field named 'file'.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        if (file.Length == 0)
        {
            return Problem(
                title: "File is empty.",
                detail: "Upload a non-empty file.",
                statusCode: StatusCodes.Status400BadRequest);
        }

        await using var stream = file.OpenReadStream();
        try
        {
            var document = await documentService.UploadAsync(
                stream,
                file.FileName,
                file.ContentType,
                cancellationToken);

            var response = ToResponse(document);
            return CreatedAtAction(nameof(GetById), new { id = document.Id }, response);
        }
        catch (DocumentTooLargeException exception)
        {
            return Problem(
                title: "File is too large.",
                detail: exception.Message,
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }
        catch (InvalidDataException exception)
        {
            return Problem(
                title: "Invalid file.",
                detail: exception.Message,
                statusCode: StatusCodes.Status400BadRequest);
        }
        catch (ArgumentException)
        {
            return Problem(
                title: "Invalid upload request.",
                detail: "The uploaded file metadata is invalid.",
                statusCode: StatusCodes.Status400BadRequest);
        }
    }

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<DocumentMetadataResponse>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DocumentMetadataResponse>>> GetAll(
        CancellationToken cancellationToken)
    {
        var documents = await documentService.GetAllAsync(cancellationToken);
        return Ok(documents.Select(ToResponse).ToArray());
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(DocumentMetadataResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DocumentMetadataResponse>> GetById(
        Guid id,
        CancellationToken cancellationToken)
    {
        var document = await documentService.GetByIdAsync(id, cancellationToken);
        if (document is null)
        {
            return DocumentNotFound();
        }

        return Ok(ToResponse(document));
    }

    [HttpGet("{id:guid}/download")]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Download(Guid id, CancellationToken cancellationToken)
    {
        try
        {
            var download = await documentService.GetForDownloadAsync(id, cancellationToken);
            if (download is null)
            {
                return DocumentNotFound();
            }

            return File(
                download.Content,
                download.Metadata.ContentType,
                ToSafeFileName(download.Metadata.OriginalFileName));
        }
        catch (FileNotFoundException)
        {
            return DocumentNotFound();
        }
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var deleted = await documentService.DeleteAsync(id, cancellationToken);
        return deleted ? NoContent() : DocumentNotFound();
    }

    private ObjectResult DocumentNotFound() => Problem(
        title: "Document not found.",
        detail: "No document or downloadable file with the specified ID exists.",
        statusCode: StatusCodes.Status404NotFound);

    private static DocumentMetadataResponse ToResponse(Document document) => new(
        document.Id,
        ToSafeFileName(document.OriginalFileName),
        document.ContentType,
        document.FileSize,
        document.UploadedAt);

    private static string ToSafeFileName(string fileName) =>
        Path.GetFileName(fileName.Replace('\\', '/'));
}
