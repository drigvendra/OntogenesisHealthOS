using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.CareOps.Quality;

public sealed class ControlledDocument
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Number { get; set; }
    public required string DocType { get; set; }
    public required string Title { get; set; }
    public Guid OwnerUserId { get; set; }
    public int ReviewIntervalMonths { get; set; }
    public required string Status { get; set; }
    public Guid? CoreDocumentId { get; set; }
    public DateTimeOffset? ObsoletedAt { get; set; }
    public Guid? ObsoletedBy { get; set; }
    public string? ObsoleteReason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
}

public sealed class DocumentRevision
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public int Revision { get; set; }
    public required string Title { get; set; }
    public required string Content { get; set; }
    public string? ChangeSummary { get; set; }
    public required string Status { get; set; }
    public Guid? WorkflowInstanceId { get; set; }
    public string? ContentSha256 { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public Guid? ApprovedBy { get; set; }
    public string? ApprovalSignatureSha256 { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
    public Guid? PublishedBy { get; set; }
    public DateTimeOffset? EffectiveFrom { get; set; }
    public int? CoreDocumentVersion { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class TrainingAssignment
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public Guid RevisionId { get; set; }
    public Guid UserId { get; set; }
    public DateTimeOffset AssignedAt { get; set; }
    public Guid AssignedBy { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public string? AcknowledgementSha256 { get; set; }
}

public sealed class Deviation
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Number { get; set; }
    public required string Title { get; set; }
    public required string Category { get; set; }
    public required string Impact { get; set; }
    public required string Description { get; set; }
    public string? ImmediateAction { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public DateTimeOffset ReportedAt { get; set; }
    public Guid ReportedBy { get; set; }
    public Guid? RelatedDocumentId { get; set; }
    public string? RootCause { get; set; }
    public Guid WorkflowInstanceId { get; set; }
    public required string State { get; set; }
    public required string StateLabel { get; set; }
    public bool Closed { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
}

public sealed class CapaAction
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DeviationId { get; set; }
    public required string Kind { get; set; }
    public required string Description { get; set; }
    public Guid OwnerUserId { get; set; }
    public DateTimeOffset DueAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public Guid? CompletedBy { get; set; }
    public string? CompletionNote { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
}

public sealed class QualityDbContext(DbContextOptions<QualityDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "careops_quality";

    protected override string Schema => SchemaName;

    public DbSet<ControlledDocument> Documents => Set<ControlledDocument>();
    public DbSet<DocumentRevision> Revisions => Set<DocumentRevision>();
    public DbSet<TrainingAssignment> Training => Set<TrainingAssignment>();
    public DbSet<Deviation> Deviations => Set<Deviation>();
    public DbSet<CapaAction> CapaActions => Set<CapaAction>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<ControlledDocument>(e =>
        {
            e.ToTable("controlled_document");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Number).HasColumnName("number");
            e.Property(x => x.DocType).HasColumnName("doc_type");
            e.Property(x => x.Title).HasColumnName("title");
            e.Property(x => x.OwnerUserId).HasColumnName("owner_user_id");
            e.Property(x => x.ReviewIntervalMonths).HasColumnName("review_interval_months");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.CoreDocumentId).HasColumnName("core_document_id");
            e.Property(x => x.ObsoletedAt).HasColumnName("obsoleted_at");
            e.Property(x => x.ObsoletedBy).HasColumnName("obsoleted_by");
            e.Property(x => x.ObsoleteReason).HasColumnName("obsolete_reason");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
        });
        modelBuilder.Entity<DocumentRevision>(e =>
        {
            e.ToTable("document_revision");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.DocumentId).HasColumnName("document_id");
            e.Property(x => x.Revision).HasColumnName("revision");
            e.Property(x => x.Title).HasColumnName("title");
            e.Property(x => x.Content).HasColumnName("content");
            e.Property(x => x.ChangeSummary).HasColumnName("change_summary");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.WorkflowInstanceId).HasColumnName("workflow_instance_id");
            e.Property(x => x.ContentSha256).HasColumnName("content_sha256");
            e.Property(x => x.ApprovedAt).HasColumnName("approved_at");
            e.Property(x => x.ApprovedBy).HasColumnName("approved_by");
            e.Property(x => x.ApprovalSignatureSha256).HasColumnName("approval_signature_sha256");
            e.Property(x => x.PublishedAt).HasColumnName("published_at");
            e.Property(x => x.PublishedBy).HasColumnName("published_by");
            e.Property(x => x.EffectiveFrom).HasColumnName("effective_from");
            e.Property(x => x.CoreDocumentVersion).HasColumnName("core_document_version");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        });
        modelBuilder.Entity<TrainingAssignment>(e =>
        {
            e.ToTable("training_assignment");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.DocumentId).HasColumnName("document_id");
            e.Property(x => x.RevisionId).HasColumnName("revision_id");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.AssignedAt).HasColumnName("assigned_at");
            e.Property(x => x.AssignedBy).HasColumnName("assigned_by");
            e.Property(x => x.DueAt).HasColumnName("due_at");
            e.Property(x => x.AcknowledgedAt).HasColumnName("acknowledged_at");
            e.Property(x => x.AcknowledgementSha256).HasColumnName("acknowledgement_sha256");
        });
        modelBuilder.Entity<Deviation>(e =>
        {
            e.ToTable("deviation");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Number).HasColumnName("number");
            e.Property(x => x.Title).HasColumnName("title");
            e.Property(x => x.Category).HasColumnName("category");
            e.Property(x => x.Impact).HasColumnName("impact");
            e.Property(x => x.Description).HasColumnName("description");
            e.Property(x => x.ImmediateAction).HasColumnName("immediate_action");
            e.Property(x => x.OccurredAt).HasColumnName("occurred_at");
            e.Property(x => x.ReportedAt).HasColumnName("reported_at");
            e.Property(x => x.ReportedBy).HasColumnName("reported_by");
            e.Property(x => x.RelatedDocumentId).HasColumnName("related_document_id");
            e.Property(x => x.RootCause).HasColumnName("root_cause");
            e.Property(x => x.WorkflowInstanceId).HasColumnName("workflow_instance_id");
            e.Property(x => x.State).HasColumnName("state");
            e.Property(x => x.StateLabel).HasColumnName("state_label");
            e.Property(x => x.Closed).HasColumnName("closed");
            e.Property(x => x.ClosedAt).HasColumnName("closed_at");
        });
        modelBuilder.Entity<CapaAction>(e =>
        {
            e.ToTable("capa_action");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.DeviationId).HasColumnName("deviation_id");
            e.Property(x => x.Kind).HasColumnName("kind");
            e.Property(x => x.Description).HasColumnName("description");
            e.Property(x => x.OwnerUserId).HasColumnName("owner_user_id");
            e.Property(x => x.DueAt).HasColumnName("due_at");
            e.Property(x => x.CompletedAt).HasColumnName("completed_at");
            e.Property(x => x.CompletedBy).HasColumnName("completed_by");
            e.Property(x => x.CompletionNote).HasColumnName("completion_note");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
        });
    }
}
