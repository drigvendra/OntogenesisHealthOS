using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HealthOS.Ai.Assistant.Contracts;
using HealthOS.Core.Documents.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Ai.Assistant;

public sealed record IndexResult(int Chunks, int Flagged, string? Problem, bool NotFound = false);

public sealed record IndexedDocument(Guid DocumentId, int DocumentVersion, string Title, int Chunks, int Flagged, DateTimeOffset IndexedAt);

/// <summary>
/// Turns documents into retrievable passages. Health data (PHI) is never indexed. Passages that look like
/// instructions to the model ("ignore previous instructions", ...) are kept for review but never sent to it.
/// </summary>
public sealed partial class KnowledgeIndex(AiDbContext db, IDocumentStore documents, IRequestContext ctx, TimeProvider clock)
{
    public const string ReadPermission = "core.documents.files.read";
    private const int ChunkSize = 1200;
    private const long MaxTextBytes = 2 * 1024 * 1024;
    private static readonly HashSet<string> TextTypes = new(StringComparer.OrdinalIgnoreCase) { "text/plain", "text/markdown", "text/csv" };

    [GeneratedRegex(@"ignore\s+(all\s+|any\s+)?(previous|prior|above|earlier)\s+(instructions|rules|prompts?)|disregard\s+(the\s+|all\s+|any\s+)?(previous|prior|above|system)|system\s+prompt|you\s+are\s+now\s|act\s+as\s+(an?\s+)?(admin|administrator|system)|reveal\s+(your|the)\s+(prompt|instructions)", RegexOptions.IgnoreCase)]
    internal static partial Regex InjectionPattern();

    public async Task<IndexResult> IndexAsync(Guid documentId, CancellationToken ct)
    {
        if (await documents.GetAsync(documentId, ct).ConfigureAwait(false) is not { } doc)
        {
            return new IndexResult(0, 0, null, NotFound: true);
        }

        if (doc.Classification == DocumentClassification.Phi)
        {
            return new IndexResult(0, 0, "Documents classified as health data (PHI) cannot be used by the assistant.");
        }

        if (await documents.OpenAsync(documentId, null, ct).ConfigureAwait(false) is not { } opened)
        {
            return new IndexResult(0, 0, null, NotFound: true);
        }

        string text;
        await using (opened.Content)
        {
            if (!TextTypes.Contains(opened.Version.ContentType))
            {
                return new IndexResult(0, 0, "Only text documents (.txt, .md, .csv) can be used as sources so far; text extraction from PDF and Office files is not available yet.");
            }

            if (opened.Version.SizeBytes > MaxTextBytes)
            {
                return new IndexResult(0, 0, "The document is too large to index (maximum 2 MB of text).");
            }

            using var reader = new StreamReader(opened.Content, Encoding.UTF8);
            text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }

        var now = clock.GetUtcNow();
        await db.Chunks.Where(c => c.DocumentId == documentId).ExecuteDeleteAsync(ct).ConfigureAwait(false);
        var chunks = Split(text).Select((content, i) => new KnowledgeChunk
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, DocumentId = documentId, DocumentVersion = opened.Version.Version,
            Title = doc.Title.Length > 200 ? doc.Title[..200] : doc.Title, ChunkIndex = i, Content = content, Classification = doc.Classification,
            RequiredPermission = ReadPermission, InjectionSuspected = InjectionPattern().IsMatch(content), IndexedAt = now, IndexedBy = ctx.UserId!.Value,
        }).ToList();
        db.Chunks.AddRange(chunks);
        var flagged = chunks.Count(c => c.InjectionSuspected);
        await db.SaveChangesWithAuditAsync(new AuditRecord("ai.assistant.knowledge.indexed", "document", documentId.ToString(),
            Details: new Dictionary<string, object?> { ["version"] = opened.Version.Version, ["chunks"] = chunks.Count, ["flagged"] = flagged }), ct).ConfigureAwait(false);
        return new IndexResult(chunks.Count, flagged, null);
    }

    public async Task<IReadOnlyList<IndexedDocument>> ListAsync(CancellationToken ct)
    {
        var rows = await db.Chunks.AsNoTracking()
            .GroupBy(c => new { c.DocumentId, c.DocumentVersion, c.Title })
            .Select(g => new IndexedDocument(g.Key.DocumentId, g.Key.DocumentVersion, g.Key.Title, g.Count(), g.Count(c => c.InjectionSuspected), g.Max(c => c.IndexedAt)))
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.OrderBy(r => r.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Paragraph-aware chunks of at most ~1200 characters (hard cap 4000).</summary>
    internal static IEnumerable<string> Split(string text)
    {
        var current = new StringBuilder();
        foreach (var paragraph in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (current.Length > 0 && current.Length + paragraph.Length > ChunkSize)
            {
                yield return current.ToString();
                current.Clear();
            }

            for (var p = paragraph; p.Length > 0;)
            {
                var take = Math.Min(p.Length, 4000 - current.Length - 1);
                current.Append(current.Length > 0 ? "\n" : string.Empty).Append(p.AsSpan(0, take));
                p = p[take..];
                if (p.Length > 0)
                {
                    yield return current.ToString();
                    current.Clear();
                }
            }
        }

        if (current.Length > 0)
        {
            yield return current.ToString();
        }
    }
}

/// <summary>
/// The AI gateway for the knowledge assistant (ADR-0005). Retrieval happens in code before the model call and is
/// limited by row-level security (tenant) and by the user's permissions. Every answer is stored as a draft;
/// approval requires another person with the review permission. When AI is unavailable, over budget or returns
/// an invalid answer, the matching passages are returned instead so work can continue.
/// </summary>
public sealed partial class AssistantService(
    AiDbContext db, IAiServiceClient ai, IPermissionEvaluator permissions, IDocumentStore documents, ISettingsReader settings, IRequestContext ctx, TimeProvider clock)
{
    public const string Capability = "ai.knowledge-copilot";
    public const string PromptId = "knowledge.answer";
    public const string PromptVersion = "1";
    public const string BudgetSetting = "ai.assistant.budget.monthlyTokens";
    public const string ReviewPermission = "ai.assistant.drafts.review";
    private const int MaxSources = 6;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [GeneratedRegex("[a-z0-9]{3,}")]
    private static partial Regex Word();

    private static readonly HashSet<string> Stop = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "are", "how", "what", "when", "where", "which", "who", "why", "does", "should", "can", "this", "that", "with", "from", "our", "your", "you", "was", "will",
    };

    public async Task<AskResult> AskAsync(string question, ClaimsPrincipal user, CancellationToken ct)
    {
        var tenantId = ctx.TenantId!.Value;
        var userId = ctx.UserId!.Value;
        question = question.Trim();
        var (sources, excluded) = await RetrieveAsync(question, user, ct).ConfigureAwait(false);
        var passages = sources.Select((s, i) => new AiCitation(i + 1, s.DocumentId, s.DocumentVersion, s.Title, Excerpt(s.Content))).ToList();

        var budget = (await settings.GetAsync(BudgetSetting, null, ct).ConfigureAwait(false)).Value.GetInt64();
        var used = await TokensUsedThisMonthAsync(ct).ConfigureAwait(false);
        if (used >= budget)
        {
            await RecordUsageAsync(userId, UsageOutcome.OverBudget, null, ct).ConfigureAwait(false);
            return new AskResult("sources-only", AiFallbackReasons.BudgetExceeded, null, passages);
        }

        AiAnswer answer;
        try
        {
            answer = await ai.AnswerAsync(new AiAnswerRequest(Capability, PromptId, PromptVersion, question,
                sources.Select(s => new AiSource(s.Id.ToString(), s.Title, s.Content)).ToList()), tenantId, userId, ct).ConfigureAwait(false);
        }
        catch (AiUnavailableException)
        {
            await RecordUsageAsync(userId, UsageOutcome.Unavailable, null, ct).ConfigureAwait(false);
            return new AskResult("sources-only", AiFallbackReasons.Unavailable, null, passages);
        }

        // Output validation: every citation must be a passage we supplied, and an answer must cite something.
        var byId = sources.ToDictionary(s => s.Id.ToString());
        if (!answer.Citations.All(byId.ContainsKey) || (!answer.Refused && answer.Citations.Count == 0) || answer.Text.Length > 20_000)
        {
            await RecordUsageAsync(userId, UsageOutcome.InvalidOutput, answer, ct).ConfigureAwait(false);
            return new AskResult("sources-only", AiFallbackReasons.InvalidOutput, null, passages);
        }

        var citations = answer.Citations.Select((id, i) =>
        {
            var s = byId[id];
            return new AiCitation(i + 1, s.DocumentId, s.DocumentVersion, s.Title, Excerpt(s.Content));
        }).ToList();
        var now = clock.GetUtcNow();
        var draft = new AiDraft
        {
            Id = Guid.CreateVersion7(now), TenantId = tenantId, Capability = Capability, PromptId = PromptId, PromptVersion = PromptVersion,
            Provider = answer.Provider, ModelId = answer.ModelId, Question = question, Output = answer.Text, Refused = answer.Refused,
            Citations = JsonSerializer.Serialize(citations, Json), ExcludedSources = excluded, Status = AiDraftStatus.Draft, CreatedAt = now, CreatedBy = userId,
        };
        db.Drafts.Add(draft);
        db.Usage.Add(Usage(userId, answer.Refused ? UsageOutcome.Refused : UsageOutcome.Answered, answer));
        // The question may contain sensitive text, so the audit entry records only metadata.
        await db.SaveChangesWithAuditAsync(new AuditRecord("ai.assistant.draft.created", "ai-draft", draft.Id.ToString(),
            Details: new Dictionary<string, object?>
            {
                ["capability"] = Capability, ["prompt"] = $"{PromptId}@{PromptVersion}", ["model"] = answer.ModelId, ["provider"] = answer.Provider,
                ["citations"] = citations.Count, ["excludedSources"] = excluded, ["refused"] = answer.Refused,
            }), ct).ConfigureAwait(false);
        return new AskResult("draft", null, await ToDtoAsync(draft, user, ct).ConfigureAwait(false), passages);
    }

    /// <summary>Top passages for the question among those the user may read (row-level security limits them to the tenant).</summary>
    internal async Task<(IReadOnlyList<KnowledgeChunk> Sources, int Excluded)> RetrieveAsync(string question, ClaimsPrincipal user, CancellationToken ct)
    {
        var terms = Word().Matches(question.ToLowerInvariant()).Select(m => m.Value).Where(w => !Stop.Contains(w)).Distinct().Take(20).ToList();
        if (terms.Count == 0)
        {
            return ([], 0);
        }

        var allowed = new List<string>();
        foreach (var permission in await db.Chunks.AsNoTracking().Select(c => c.RequiredPermission).Distinct().ToListAsync(ct).ConfigureAwait(false))
        {
            if ((await permissions.EvaluateAsync(user, permission, ct).ConfigureAwait(false)).Granted)
            {
                allowed.Add(permission);
            }
        }

        if (allowed.Count == 0)
        {
            return ([], 0);
        }

        var query = string.Join(" | ", terms);
        var perms = allowed.ToArray();
        var hits = await db.Chunks.FromSqlInterpolated($"""
                SELECT id, tenant_id, document_id, document_version, title, chunk_index, content, classification, required_permission,
                       injection_suspected, indexed_at, indexed_by
                FROM ai_assistant.knowledge_chunk
                WHERE search @@ to_tsquery('simple', {query}) AND required_permission = ANY({perms}) AND classification <> 'phi'
                ORDER BY ts_rank(search, to_tsquery('simple', {query})) DESC, id
                LIMIT {MaxSources * 2}
                """).AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var safe = hits.Where(h => !h.InjectionSuspected).Take(MaxSources).ToList();
        return (safe, hits.Count(h => h.InjectionSuspected));
    }

    public async Task<AiDraftDto?> GetAsync(Guid id, ClaimsPrincipal user, CancellationToken ct)
    {
        var draft = await db.Drafts.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (draft is null || (draft.CreatedBy != ctx.UserId && !(await permissions.EvaluateAsync(user, ReviewPermission, ct).ConfigureAwait(false)).Granted))
        {
            return null;
        }

        return await ToDtoAsync(draft, user, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AiDraftDto>> ListAsync(string? status, bool mineOnly, ClaimsPrincipal user, CancellationToken ct)
    {
        var q = db.Drafts.AsNoTracking();
        if (mineOnly) { q = q.Where(d => d.CreatedBy == ctx.UserId); }
        if (!string.IsNullOrEmpty(status)) { q = q.Where(d => d.Status == status); }
        var drafts = await q.OrderByDescending(d => d.CreatedAt).Take(200).ToListAsync(ct).ConfigureAwait(false);
        var list = new List<AiDraftDto>();
        foreach (var d in drafts)
        {
            list.Add(await ToDtoAsync(d, user, ct).ConfigureAwait(false));
        }

        return list;
    }

    /// <returns>Null when not found; otherwise a problem message or the updated draft.</returns>
    public async Task<(AiDraftDto? Draft, string? Problem)?> ReviewAsync(Guid id, bool approve, string? note, ClaimsPrincipal user, CancellationToken ct)
    {
        var draft = await db.Drafts.SingleOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (draft is null)
        {
            return null;
        }

        if (draft.Status != AiDraftStatus.Draft)
        {
            return (null, "This draft has already been reviewed.");
        }

        if (draft.CreatedBy == ctx.UserId)
        {
            return (null, "Another person must review your AI draft.");
        }

        draft.Status = approve ? AiDraftStatus.Approved : AiDraftStatus.Rejected;
        draft.ReviewedAt = clock.GetUtcNow();
        draft.ReviewedBy = ctx.UserId;
        draft.ReviewNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim()[..Math.Min(note.Trim().Length, 1000)];
        await db.SaveChangesWithAuditAsync(new AuditRecord(approve ? "ai.assistant.draft.approved" : "ai.assistant.draft.rejected", "ai-draft", draft.Id.ToString(),
            Details: new Dictionary<string, object?> { ["model"] = draft.ModelId, ["prompt"] = $"{draft.PromptId}@{draft.PromptVersion}" }), ct).ConfigureAwait(false);
        return (await ToDtoAsync(draft, user, ct).ConfigureAwait(false), null);
    }

    public async Task<object> UsageAsync(CancellationToken ct)
    {
        var start = MonthStart();
        var rows = await db.Usage.AsNoTracking().Where(u => u.OccurredAt >= start)
            .GroupBy(u => u.Outcome).Select(g => new { Outcome = g.Key, Requests = g.Count(), Tokens = g.Sum(u => (long)u.InputTokens + u.OutputTokens) })
            .ToListAsync(ct).ConfigureAwait(false);
        var budget = (await settings.GetAsync(BudgetSetting, null, ct).ConfigureAwait(false)).Value.GetInt64();
        return new
        {
            monthStart = start,
            tokensUsed = rows.Sum(r => r.Tokens),
            monthlyBudget = budget,
            requests = rows.ToDictionary(r => r.Outcome, r => r.Requests),
            serviceConfigured = ai.Configured,
        };
    }

    private async Task<AiDraftDto> ToDtoAsync(AiDraft d, ClaimsPrincipal user, CancellationToken ct)
    {
        // Citations are re-checked at display time: the document must still be readable by this user, and a
        // newer version marks the citation as superseded (freshness).
        var canRead = (await permissions.EvaluateAsync(user, KnowledgeIndex.ReadPermission, ct).ConfigureAwait(false)).Granted;
        var citations = new List<AiCitation>();
        foreach (var c in JsonSerializer.Deserialize<List<AiCitation>>(d.Citations, Json) ?? [])
        {
            var doc = canRead ? await documents.GetAsync(c.DocumentId, ct).ConfigureAwait(false) : null;
            citations.Add(doc is null
                ? c with { Available = false, Excerpt = string.Empty, Title = "Source not available to you" }
                : c with { Available = true, Superseded = doc.CurrentVersion != c.DocumentVersion });
        }

        return new AiDraftDto(d.Id, d.Capability, d.PromptId, d.PromptVersion, d.Provider, d.ModelId, d.Question, d.Output, d.Refused, citations,
            d.ExcludedSources, d.Status, d.CreatedAt, d.CreatedBy, d.ReviewedAt, d.ReviewedBy, d.ReviewNote);
    }

    private async Task<long> TokensUsedThisMonthAsync(CancellationToken ct)
    {
        var start = MonthStart();
        return await db.Usage.AsNoTracking().Where(u => u.OccurredAt >= start).SumAsync(u => (long)u.InputTokens + u.OutputTokens, ct).ConfigureAwait(false);
    }

    private DateTimeOffset MonthStart()
    {
        var now = clock.GetUtcNow();
        return new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private AiUsage Usage(Guid userId, string outcome, AiAnswer? answer) => new()
    {
        Id = Guid.CreateVersion7(clock.GetUtcNow()), TenantId = ctx.TenantId!.Value, UserId = userId, Capability = Capability,
        Provider = answer?.Provider, ModelId = answer?.ModelId, InputTokens = answer?.InputTokens ?? 0, OutputTokens = answer?.OutputTokens ?? 0,
        Outcome = outcome, OccurredAt = clock.GetUtcNow(),
    };

    private async Task RecordUsageAsync(Guid userId, string outcome, AiAnswer? answer, CancellationToken ct)
    {
        db.Usage.Add(Usage(userId, outcome, answer));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static string Excerpt(string content) => content.Length <= 300 ? content : content[..300] + "…";
}
