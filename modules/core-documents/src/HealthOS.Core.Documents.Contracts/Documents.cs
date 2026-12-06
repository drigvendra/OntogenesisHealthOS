namespace HealthOS.Core.Documents.Contracts;

public static class DocumentClassification
{
    public const string None = "none";
    public const string Pii = "pii";
    public const string Phi = "phi";
}

public sealed record DocumentVersionInfo(int Version, string FileName, string ContentType, long SizeBytes, string Sha256, string ScanStatus, DateTimeOffset CreatedAt, Guid CreatedBy);

public sealed record DocumentInfo(Guid Id, string Title, string Classification, int CurrentVersion, DateTimeOffset CreatedAt, Guid CreatedBy, IReadOnlyList<DocumentVersionInfo> Versions);

public sealed record UploadResult(DocumentInfo? Document, string? Problem);

/// <summary>Document storage for other modules (in the active tenant). Content is never deleted or rewritten.</summary>
public interface IDocumentStore
{
    Task<UploadResult> CreateAsync(string title, string classification, string fileName, Stream content, CancellationToken cancellationToken);

    Task<UploadResult> AddVersionAsync(Guid documentId, string fileName, Stream content, CancellationToken cancellationToken);

    Task<DocumentInfo?> GetAsync(Guid documentId, CancellationToken cancellationToken);

    /// <summary>Opens a version's content (latest when null) for reading; null if not found.</summary>
    Task<(Stream Content, DocumentVersionInfo Version)?> OpenAsync(Guid documentId, int? version, CancellationToken cancellationToken);
}
