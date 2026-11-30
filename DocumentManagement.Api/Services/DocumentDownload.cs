using DocumentManagement.Api.Models;

namespace DocumentManagement.Api.Services;

public sealed record DocumentDownload(Document Metadata, Stream Content);
