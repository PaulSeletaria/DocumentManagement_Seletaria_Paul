namespace DocumentManagement.Api.Services;

public sealed class DocumentTooLargeException : Exception
{
    public DocumentTooLargeException()
        : base("The uploaded file exceeds the 10 MB limit.")
    {
    }
}
