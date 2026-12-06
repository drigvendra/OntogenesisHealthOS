using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Ai.Assistant;

public sealed class KnowledgeChunk
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid DocumentId { get; set; }
    public int DocumentVersion { get; set; }
    public required string Title { get; set; }
    public int ChunkIndex { get; set; }
    public required string Content { get; set; }
    public required string Classification { get; set; }
    public required string RequiredPermission { get; set; }
    public bool InjectionSuspected { get; set; }
    public DateTimeOffset IndexedAt { get; set; }
    public Guid IndexedBy { get; set; }
}

public sealed class AiDraft
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Capability { get; set; }
    public required string PromptId { get; set; }
    public required string PromptVersion { get; set; }
    public required string Provider { get; set; }
    public required string ModelId { get; set; }
    public required string Question { get; set; }
    public required string Output { get; set; }
    public bool Refused { get; set; }
    public string Citations { get; set; } = "[]";
    public int ExcludedSources { get; set; }
    public required string Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public Guid? ReviewedBy { get; set; }
    public string? ReviewNote { get; set; }
}

public sealed class AiUsage
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public required string Capability { get; set; }
    public string? Provider { get; set; }
    public string? ModelId { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public required string Outcome { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}

public static class UsageOutcome
{
    public const string Answered = "answered";
    public const string Refused = "refused";
    public const string Unavailable = "unavailable";
    public const string OverBudget = "over-budget";
    public const string InvalidOutput = "invalid-output";
}

public sealed class AiDbContext(DbContextOptions<AiDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "ai_assistant";

    protected override string Schema => SchemaName;

    public DbSet<KnowledgeChunk> Chunks => Set<KnowledgeChunk>();
    public DbSet<AiDraft> Drafts => Set<AiDraft>();
    public DbSet<AiUsage> Usage => Set<AiUsage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<KnowledgeChunk>(e =>
        {
            e.ToTable("knowledge_chunk");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.DocumentId).HasColumnName("document_id");
            e.Property(x => x.DocumentVersion).HasColumnName("document_version");
            e.Property(x => x.Title).HasColumnName("title");
            e.Property(x => x.ChunkIndex).HasColumnName("chunk_index");
            e.Property(x => x.Content).HasColumnName("content");
            e.Property(x => x.Classification).HasColumnName("classification");
            e.Property(x => x.RequiredPermission).HasColumnName("required_permission");
            e.Property(x => x.InjectionSuspected).HasColumnName("injection_suspected");
            e.Property(x => x.IndexedAt).HasColumnName("indexed_at");
            e.Property(x => x.IndexedBy).HasColumnName("indexed_by");
        });
        modelBuilder.Entity<AiDraft>(e =>
        {
            e.ToTable("ai_draft");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Capability).HasColumnName("capability");
            e.Property(x => x.PromptId).HasColumnName("prompt_id");
            e.Property(x => x.PromptVersion).HasColumnName("prompt_version");
            e.Property(x => x.Provider).HasColumnName("provider");
            e.Property(x => x.ModelId).HasColumnName("model_id");
            e.Property(x => x.Question).HasColumnName("question");
            e.Property(x => x.Output).HasColumnName("output");
            e.Property(x => x.Refused).HasColumnName("refused");
            e.Property(x => x.Citations).HasColumnName("citations").HasColumnType("jsonb");
            e.Property(x => x.ExcludedSources).HasColumnName("excluded_sources");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.ReviewedAt).HasColumnName("reviewed_at");
            e.Property(x => x.ReviewedBy).HasColumnName("reviewed_by");
            e.Property(x => x.ReviewNote).HasColumnName("review_note");
        });
        modelBuilder.Entity<AiUsage>(e =>
        {
            e.ToTable("ai_usage");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.Capability).HasColumnName("capability");
            e.Property(x => x.Provider).HasColumnName("provider");
            e.Property(x => x.ModelId).HasColumnName("model_id");
            e.Property(x => x.InputTokens).HasColumnName("input_tokens");
            e.Property(x => x.OutputTokens).HasColumnName("output_tokens");
            e.Property(x => x.Outcome).HasColumnName("outcome");
            e.Property(x => x.OccurredAt).HasColumnName("occurred_at");
        });
    }
}
