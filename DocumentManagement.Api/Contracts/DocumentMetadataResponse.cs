namespace DocumentManagement.Api.Contracts;

public sealed record DocumentMetadataResponse(
    Guid Id,
    string OriginalFileName,
    string ContentType,
    long FileSize,
    DateTime UploadedAt);
