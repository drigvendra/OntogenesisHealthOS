using System.Security.Cryptography;
using HealthOS.Core.Documents.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Core.Documents;

public sealed class Document
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Title { get; set; }
    public string Classification { get; set; } = DocumentClassification.None;
    public int CurrentVersion { get; set; }
    public bool RetentionHold { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
}

public sealed class DocumentVersion
{
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public int Version { get; set; }
    public required string FileName { get; set; }
    public required string ContentType { get; set; }
    public long SizeBytes { get; set; }
    public required string Sha256 { get; set; }
    public required string ObjectKey { get; set; }
    public required string ScanStatus { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }

    public DocumentVersionInfo ToInfo() => new(Version, FileName, ContentType, SizeBytes, Sha256, ScanStatus, CreatedAt, CreatedBy);
}

public sealed class DocumentsDbContext(DbContextOptions<DocumentsDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "core_documents";

    protected override string Schema => SchemaName;

    public DbSet<Document> Documents => Set<Document>();
    public DbSet<DocumentVersion> Versions => Set<DocumentVersion>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Document>(e =>
        {
            e.ToTable("document");
            e.HasAlternateKey(x => new { x.TenantId, x.Id });
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Title).HasColumnName("title");
            e.Property(x => x.Classification).HasColumnName("classification");
            e.Property(x => x.CurrentVersion).HasColumnName("current_version");
            e.Property(x => x.RetentionHold).HasColumnName("retention_hold");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
        });
        modelBuilder.Entity<DocumentVersion>(e =>
        {
            e.ToTable("document_version");
            e.HasKey(x => new { x.TenantId, x.DocumentId, x.Version });
            e.HasOne<Document>().WithMany().HasForeignKey(x => new { x.TenantId, x.DocumentId }).HasPrincipalKey(d => new { d.TenantId, d.Id });
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.DocumentId).HasColumnName("document_id");
            e.Property(x => x.Version).HasColumnName("version");
            e.Property(x => x.FileName).HasColumnName("file_name");
            e.Property(x => x.ContentType).HasColumnName("content_type");
            e.Property(x => x.SizeBytes).HasColumnName("size_bytes");
            e.Property(x => x.Sha256).HasColumnName("sha256");
            e.Property(x => x.ObjectKey).HasColumnName("object_key");
            e.Property(x => x.ScanStatus).HasColumnName("scan_status");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
        });
    }
}

/// <summary>
/// Stores uploads: streams to a temporary file while computing SHA-256 and enforcing the size limit,
/// checks the real file type, scans, writes the immutable object, then records metadata + audit in one
/// transaction. All reads and writes are confined to the active tenant (row-level security).
/// </summary>
public sealed class DocumentService(
    DocumentsDbContext db, IObjectStore store, IMalwareScanner scanner, IRequestContext ctx, ISettingsReader settings, TimeProvider clock) : IDocumentStore
{
    private static readonly string[] Classifications = [DocumentClassification.None, DocumentClassification.Pii, DocumentClassification.Phi];

    public async Task<UploadResult> CreateAsync(string title, string classification, string fileName, Stream content, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > 300)
        {
            return new UploadResult(null, "Title is required (max 300 characters).");
        }

        if (!Classifications.Contains(classification))
        {
            return new UploadResult(null, "Classification must be none, pii or phi.");
        }

        var tenantId = ctx.TenantId!.Value;
        var documentId = Guid.CreateVersion7();
        var (version, problem) = await StoreAsync(tenantId, documentId, 1, fileName, content, cancellationToken).ConfigureAwait(false);
        if (version is null)
        {
            return new UploadResult(null, problem);
        }

        db.Documents.Add(new Document
        {
            Id = documentId, TenantId = tenantId, Title = title.Trim(), Classification = classification, CurrentVersion = 1,
            CreatedAt = version.CreatedAt, CreatedBy = version.CreatedBy,
        });
        db.Versions.Add(version);
        await db.SaveChangesWithAuditAsync(new AuditRecord("core.documents.document.created", "document", documentId.ToString(),
            Details: new Dictionary<string, object?> { ["version"] = 1, ["sha256"] = version.Sha256, ["classification"] = classification }), cancellationToken).ConfigureAwait(false);
        return new UploadResult(await GetAsync(documentId, cancellationToken).ConfigureAwait(false), null);
    }

    public async Task<UploadResult> AddVersionAsync(Guid documentId, string fileName, Stream content, CancellationToken cancellationToken)
    {
        var doc = await db.Documents.SingleOrDefaultAsync(d => d.Id == documentId, cancellationToken).ConfigureAwait(false);
        if (doc is null)
        {
            return new UploadResult(null, null);
        }

        var next = doc.CurrentVersion + 1;
        var (version, problem) = await StoreAsync(doc.TenantId, documentId, next, fileName, content, cancellationToken).ConfigureAwait(false);
        if (version is null)
        {
            return new UploadResult(null, problem);
        }

        doc.CurrentVersion = next;
        db.Versions.Add(version);
        await db.SaveChangesWithAuditAsync(new AuditRecord("core.documents.version.added", "document", documentId.ToString(),
            Details: new Dictionary<string, object?> { ["version"] = next, ["sha256"] = version.Sha256 }), cancellationToken).ConfigureAwait(false);
        return new UploadResult(await GetAsync(documentId, cancellationToken).ConfigureAwait(false), null);
    }

    public async Task<DocumentInfo?> GetAsync(Guid documentId, CancellationToken cancellationToken)
    {
        var doc = await db.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.Id == documentId, cancellationToken).ConfigureAwait(false);
        if (doc is null)
        {
            return null;
        }

        var versions = await db.Versions.AsNoTracking().Where(v => v.DocumentId == documentId).OrderByDescending(v => v.Version)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new DocumentInfo(doc.Id, doc.Title, doc.Classification, doc.CurrentVersion, doc.CreatedAt, doc.CreatedBy, versions.Select(v => v.ToInfo()).ToList());
    }

    public async Task<(Stream Content, DocumentVersionInfo Version)?> OpenAsync(Guid documentId, int? version, CancellationToken cancellationToken)
    {
        var v = await db.Versions.AsNoTracking()
            .Where(x => x.DocumentId == documentId && (version == null || x.Version == version))
            .OrderByDescending(x => x.Version).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (v is null || await store.OpenReadAsync(v.ObjectKey, cancellationToken).ConfigureAwait(false) is not { } stream)
        {
            return null;
        }

        await db.AppendAuditAsync(new AuditRecord("core.documents.version.read", "document", documentId.ToString(),
            Details: new Dictionary<string, object?> { ["version"] = v.Version }), cancellationToken).ConfigureAwait(false);
        return (stream, v.ToInfo());
    }

    /// <summary>Recomputes the stored content's SHA-256 and compares it with the recorded fingerprint.</summary>
    public async Task<(bool Intact, string Expected, string Actual)?> VerifyAsync(Guid documentId, int version, CancellationToken ct)
    {
        var v = await db.Versions.AsNoTracking().SingleOrDefaultAsync(x => x.DocumentId == documentId && x.Version == version, ct).ConfigureAwait(false);
        if (v is null || await store.OpenReadAsync(v.ObjectKey, ct).ConfigureAwait(false) is not { } stream)
        {
            return null;
        }

        await using (stream)
        {
            var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
            return (actual == v.Sha256, v.Sha256, actual);
        }
    }

    private async Task<(DocumentVersion? Version, string? Problem)> StoreAsync(Guid tenantId, Guid documentId, int version, string fileName, Stream content, CancellationToken ct)
    {
        fileName = Path.GetFileName(fileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 255)
        {
            return (null, "A file name is required.");
        }

        var maxBytes = (long)(await settings.GetAsync("core.documents.upload.maxMegabytes", null, ct).ConfigureAwait(false)).Value.GetInt32() * 1024 * 1024;
        var temp = Path.Combine(Path.GetTempPath(), "hos-upload-" + Guid.NewGuid().ToString("N"));
        try
        {
            long size = 0;
            var head = new byte[4096];
            var headCount = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await content.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    size += read;
                    if (size > maxBytes)
                    {
                        return (null, $"The file is larger than the {maxBytes / 1024 / 1024} MB limit.");
                    }

                    if (headCount < head.Length)
                    {
                        var take = Math.Min(read, head.Length - headCount);
                        Array.Copy(buffer, 0, head, headCount, take);
                        headCount += take;
                    }

                    hash.AppendData(buffer, 0, read);
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
            }

            if (size == 0)
            {
                return (null, "The file is empty.");
            }

            var (contentType, typeProblem) = FileTypePolicy.Check(fileName, head, headCount);
            if (contentType is null)
            {
                return (null, typeProblem);
            }

            var scan = await scanner.ScanAsync(temp, ct).ConfigureAwait(false);
            if (scan == "infected")
            {
                return (null, "The file was rejected by the malware scanner.");
            }

            var key = $"tenant/{tenantId:N}/documents/{documentId:N}/v{version}";
            await using (var read = File.OpenRead(temp))
            {
                await store.PutAsync(key, read, ct).ConfigureAwait(false);
            }

            return (new DocumentVersion
            {
                TenantId = tenantId, DocumentId = documentId, Version = version, FileName = fileName, ContentType = contentType, SizeBytes = size,
                Sha256 = Convert.ToHexStringLower(hash.GetHashAndReset()), ObjectKey = key, ScanStatus = scan,
                CreatedAt = clock.GetUtcNow(), CreatedBy = ctx.UserId!.Value,
            }, null);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
