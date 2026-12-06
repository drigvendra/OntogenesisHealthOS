using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using HealthOS.CareOps.Quality.Contracts;
using HealthOS.Core.Documents.Contracts;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Notifications.Contracts;
using HealthOS.Core.Workflows.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.CareOps.Quality;

public sealed record CreateDocumentRequest(string Type, string Title, string? Content, int? ReviewIntervalMonths);

public sealed record UpdateDraftRequest(string Title, string Content, string? ChangeSummary);

public sealed record ActRequest(string? Comment, string? SignatureMeaning);

public sealed record PublishRequest(DateTimeOffset? EffectiveFrom, string? TrainingPermission, int? TrainingDueDays);

public sealed record ReviseRequest(string ChangeSummary);

public sealed record ObsoleteRequest(string Reason);

/// <summary>
/// Controlled documents: author → submit → review/approve (core workflow "sop-approval", e-signed, four-eyes)
/// → publish with an effective date (immutable copy in core.documents, training assigned) → revise → obsolete.
/// Revision state follows the workflow: the "draft" state is editable, the terminal "approved" state is approved,
/// any other terminal state is withdrawn, and everything else is in review.
/// </summary>
public sealed class ControlledDocumentService(
    QualityDbContext db, IWorkflowEngine workflows, IDocumentStore store, IMemberDirectory members, MemberNames names, INotifier notifier,
    ISettingsReader settings, IPermissionEvaluator permissions, IRequestContext ctx, TimeProvider clock)
{
    public const string ReadPermission = "careops.documents.read";
    public const string AuthorPermission = "careops.documents.author";
    public const string ApprovePermission = "careops.documents.approve";
    public const string PublishPermission = "careops.documents.publish";
    public const string ReviewIntervalSetting = "careops.quality.review.defaultIntervalMonths";
    public const string TrainingDueSetting = "careops.quality.training.defaultDueDays";
    public const int MaxContentLength = 200_000;

    private static readonly string[] OpenStatuses = [RevisionStatus.Draft, RevisionStatus.InReview, RevisionStatus.Approved];

    public async Task<QualityResult<DocumentDetailDto>> CreateAsync(CreateDocumentRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!DocumentTypes.NumberPrefixes.TryGetValue(req.Type ?? "", out var prefix))
        {
            return Invalid<DocumentDetailDto>($"Type must be one of: {string.Join(", ", DocumentTypes.NumberPrefixes.Keys)}.");
        }

        if (ValidateTitle(req.Title) is { } titleProblem)
        {
            return Invalid<DocumentDetailDto>(titleProblem);
        }

        if ((req.Content?.Length ?? 0) > MaxContentLength)
        {
            return Invalid<DocumentDetailDto>($"Content is limited to {MaxContentLength:N0} characters.");
        }

        var interval = req.ReviewIntervalMonths ?? (int)(await settings.GetAsync(ReviewIntervalSetting, null, ct).ConfigureAwait(false)).Value.GetInt64();
        if (interval is < 1 or > 120)
        {
            return Invalid<DocumentDetailDto>("The review interval must be between 1 and 120 months.");
        }

        var now = clock.GetUtcNow();
        var actor = ctx.UserId!.Value;
        for (var attempt = 0; ; attempt++)
        {
            var doc = new ControlledDocument
            {
                Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, DocType = req.Type!, Title = req.Title.Trim(), OwnerUserId = actor,
                Number = await QualityIds.NextNumberAsync(db.Documents.Select(d => d.Number), prefix, ct).ConfigureAwait(false),
                ReviewIntervalMonths = interval, Status = "active", CreatedAt = now, CreatedBy = actor,
            };
            var revision = new DocumentRevision
            {
                Id = Guid.CreateVersion7(now), TenantId = doc.TenantId, DocumentId = doc.Id, Revision = 1, Title = doc.Title, Content = req.Content ?? "",
                ChangeSummary = "First issue", Status = RevisionStatus.Draft, CreatedAt = now, CreatedBy = actor, UpdatedAt = now,
            };
            db.Documents.Add(doc);
            db.Revisions.Add(revision);
            try
            {
                await db.SaveChangesWithAuditAsync(new AuditRecord("careops.document.created", "careops.document", doc.Id.ToString(),
                    Details: new Dictionary<string, object?> { ["number"] = doc.Number, ["type"] = doc.DocType }), ct).ConfigureAwait(false);
                return QualityResult<DocumentDetailDto>.Ok((await GetAsync(doc.Id, user, ct).ConfigureAwait(false))!);
            }
            catch (DbUpdateException ex) when (QualityIds.IsUniqueViolation(ex) && attempt < 3)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    public async Task<IReadOnlyList<ControlledDocumentDto>> ListAsync(string? status, string? type, string? search, ClaimsPrincipal user, CancellationToken ct)
    {
        var canSeeDrafts = await CanSeeDraftsAsync(user, ct).ConfigureAwait(false);
        var q = db.Documents.AsNoTracking();
        if (!string.IsNullOrEmpty(type)) { q = q.Where(d => d.DocType == type); }
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            q = q.Where(d => EF.Functions.ILike(d.Title, "%" + s + "%") || EF.Functions.ILike(d.Number, "%" + s + "%"));
        }

        var docs = await q.OrderBy(d => d.Number).Take(1000).ToListAsync(ct).ConfigureAwait(false);
        var ids = docs.Select(d => d.Id).ToList();
        var revisions = (await db.Revisions.AsNoTracking().Where(r => ids.Contains(r.DocumentId))
                .Select(r => new RevisionHead(r.DocumentId, r.Revision, r.Status, r.EffectiveFrom)).ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(r => r.DocumentId);

        var result = new List<ControlledDocumentDto>();
        foreach (var d in docs)
        {
            if (!canSeeDrafts && !revisions[d.Id].Any(r => r.Status == RevisionStatus.Published))
            {
                continue;
            }

            var dto = await ToDtoAsync(d, revisions[d.Id].ToList(), ct).ConfigureAwait(false);

            var include = status switch
            {
                null or "" => true,
                "effective" => dto.EffectiveRevision is not null && d.Status == "active",
                "obsolete" => d.Status == "obsolete",
                "review-overdue" => dto.ReviewOverdue,
                _ => dto.LatestStatus == status,
            };
            if (include)
            {
                result.Add(dto);
            }
        }

        return result;
    }

    public async Task<DocumentDetailDto?> GetAsync(Guid id, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await db.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false) is not { } doc)
        {
            return null;
        }

        var canSeeDrafts = await CanSeeDraftsAsync(user, ct).ConfigureAwait(false);
        var revisions = await db.Revisions.AsNoTracking().Where(r => r.DocumentId == id).OrderByDescending(r => r.Revision).ToListAsync(ct).ConfigureAwait(false);
        var dto = await ToDtoAsync(doc, revisions.Select(r => new RevisionHead(r.DocumentId, r.Revision, r.Status, r.EffectiveFrom)).ToList(), ct).ConfigureAwait(false);
        if (!canSeeDrafts && !revisions.Any(r => r.Status == RevisionStatus.Published))
        {
            return null;
        }

        var summaries = new List<RevisionSummary>();
        foreach (var r in revisions.Where(r => canSeeDrafts || r.Status == RevisionStatus.Published))
        {
            summaries.Add(await SummaryAsync(r, doc, dto.EffectiveRevision, ct).ConfigureAwait(false));
        }

        return new DocumentDetailDto(dto, summaries);
    }

    public async Task<RevisionDto?> GetRevisionAsync(Guid id, int revision, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await db.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false) is not { } doc ||
            await db.Revisions.AsNoTracking().SingleOrDefaultAsync(r => r.DocumentId == id && r.Revision == revision, ct).ConfigureAwait(false) is not { } rev)
        {
            return null;
        }

        var canSeeDrafts = await CanSeeDraftsAsync(user, ct).ConfigureAwait(false);
        if (!canSeeDrafts && rev.Status != RevisionStatus.Published)
        {
            return null;
        }

        var heads = await db.Revisions.AsNoTracking().Where(r => r.DocumentId == id)
            .Select(r => new RevisionHead(r.DocumentId, r.Revision, r.Status, r.EffectiveFrom)).ToListAsync(ct).ConfigureAwait(false);
        var effective = Effective(heads, clock.GetUtcNow())?.Revision;
        WorkflowView? view = null;
        if (rev.WorkflowInstanceId is { } wfId && canSeeDrafts && await workflows.GetAsync(wfId, user, ct).ConfigureAwait(false) is { } wf)
        {
            view = await names.ViewAsync(wf, ct).ConfigureAwait(false);
        }

        var canEdit = rev.Status == RevisionStatus.Draft && doc.Status == "active" &&
                      (await permissions.EvaluateAsync(user, AuthorPermission, ct).ConfigureAwait(false)).Granted;
        return new RevisionDto(await SummaryAsync(rev, doc, effective, ct).ConfigureAwait(false), rev.Content, rev.ContentSha256, rev.ApprovalSignatureSha256,
            rev.CoreDocumentVersion, canEdit, view);
    }

    public async Task<QualityResult<RevisionDto>> UpdateDraftAsync(Guid id, UpdateDraftRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (ValidateTitle(req.Title) is { } titleProblem)
        {
            return Invalid<RevisionDto>(titleProblem);
        }

        if (req.Content is null || req.Content.Length > MaxContentLength)
        {
            return Invalid<RevisionDto>($"Content is required and limited to {MaxContentLength:N0} characters.");
        }

        if (req.ChangeSummary?.Length > 1000)
        {
            return Invalid<RevisionDto>("The change summary is limited to 1000 characters.");
        }

        var (doc, rev) = await OpenRevisionAsync(id, ct).ConfigureAwait(false);
        if (doc is null)
        {
            return NotFound<RevisionDto>();
        }

        if (rev is null || rev.Status != RevisionStatus.Draft || doc.Status != "active")
        {
            return QualityResult<RevisionDto>.Fail(QualityProblems.Conflict, "Only a draft revision can be edited. Start a new revision to change a published document.");
        }

        rev.Title = req.Title.Trim();
        rev.Content = req.Content;
        rev.ChangeSummary = string.IsNullOrWhiteSpace(req.ChangeSummary) ? rev.ChangeSummary : req.ChangeSummary.Trim();
        rev.UpdatedAt = clock.GetUtcNow();
        await db.SaveChangesWithAuditAsync(new AuditRecord("careops.revision.edited", "careops.document", doc.Id.ToString(),
            Details: new Dictionary<string, object?> { ["number"] = doc.Number, ["revision"] = rev.Revision, ["contentSha256"] = QualityIds.Sha256(rev.Content) }), ct).ConfigureAwait(false);
        return QualityResult<RevisionDto>.Ok((await GetRevisionAsync(id, rev.Revision, user, ct).ConfigureAwait(false))!);
    }

    /// <summary>
    /// Takes a step of the approval workflow on the document's open revision ("submit", "approve", "send-back", "withdraw", ...).
    /// The workflow is started on the first step. The engine checks the step's permission, four-eyes rule and signature.
    /// </summary>
    public async Task<QualityResult<RevisionDto>> ActAsync(Guid id, string transitionId, ActRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        var (doc, rev) = await OpenRevisionAsync(id, ct).ConfigureAwait(false);
        if (doc is null)
        {
            return NotFound<RevisionDto>();
        }

        if (rev is null || rev.Status == RevisionStatus.Approved || doc.Status != "active")
        {
            return QualityResult<RevisionDto>.Fail(QualityProblems.Conflict, "There is no revision waiting for this step.");
        }

        var actor = ctx.UserId!.Value;
        if (rev.Status == RevisionStatus.Draft && transitionId == "submit")
        {
            if (string.IsNullOrWhiteSpace(rev.Content))
            {
                return Invalid<RevisionDto>("Write the document content before submitting it for review.");
            }

            if (rev.Revision > 1 && string.IsNullOrWhiteSpace(rev.ChangeSummary))
            {
                return Invalid<RevisionDto>("Describe what changed in this revision before submitting it.");
            }
        }

        WorkflowInstanceDto? current = null;
        if (rev.WorkflowInstanceId is { } existing)
        {
            current = await workflows.GetAsync(existing, user, ct).ConfigureAwait(false);
        }
        else
        {
            var started = await workflows.StartManagedAsync(QualityIds.SopWorkflow, QualityIds.RevisionSubject, rev.Id.ToString(),
                new Dictionary<string, JsonElement>
                {
                    ["documentNumber"] = JsonSerializer.SerializeToElement(doc.Number),
                    ["revision"] = JsonSerializer.SerializeToElement(rev.Revision),
                },
                new WorkflowOwnership(QualityIds.ModuleId, $"/quality/documents/{doc.Id}"), user, ct).ConfigureAwait(false);
            if (started.Instance is null)
            {
                return started.ProblemCode == WorkflowProblems.UnknownDefinition
                    ? QualityResult<RevisionDto>.Fail(QualityProblems.WorkflowNotConfigured,
                        $"The '{QualityIds.SopWorkflow}' workflow is not published for this organization. Publish it in Configuration Studio (the pharma-qa template includes it).")
                    : QualityResult<RevisionDto>.From(started);
            }

            rev.WorkflowInstanceId = started.Instance.Id;
            current = started.Instance;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        if (current?.Available.FirstOrDefault(a => a.Id == transitionId) is { } step && IsApproval(step.To))
        {
            // Four-eyes against the author, not only against whoever took the previous step.
            if (rev.CreatedBy == actor)
            {
                return QualityResult<RevisionDto>.Fail(QualityProblems.DifferentActorRequired, "The author of a revision cannot approve it.");
            }

            if (!step.RequiresESignature)
            {
                return QualityResult<RevisionDto>.Fail(QualityProblems.Conflict,
                    $"Approving a controlled document needs an electronic signature, but the '{QualityIds.SopWorkflow}' workflow's approval step does not require one. Update the workflow in Configuration Studio.");
            }
        }

        var taken = await workflows.TakeAsync(rev.WorkflowInstanceId!.Value, transitionId, user, req.Comment, req.SignatureMeaning, ct).ConfigureAwait(false);
        if (taken.Instance is not { } wf)
        {
            return QualityResult<RevisionDto>.From(taken);
        }

        var now = clock.GetUtcNow();
        var before = rev.Status;
        if (wf.Completed && IsApproval(wf.State))
        {
            var signature = wf.History[^1];
            rev.Status = RevisionStatus.Approved;
            rev.ApprovedAt = signature.OccurredAt;
            rev.ApprovedBy = signature.ActorUserId;
            rev.ApprovalSignatureSha256 = signature.SignatureSha256 ?? throw new InvalidOperationException("Approval step was not signed.");
        }
        else if (wf.Completed)
        {
            rev.Status = RevisionStatus.Withdrawn;
        }
        else if (wf.State == "draft")
        {
            rev.Status = RevisionStatus.Draft;
        }
        else
        {
            rev.Status = RevisionStatus.InReview;
            rev.ContentSha256 = QualityIds.Sha256(rev.Content);
        }

        rev.UpdatedAt = now;
        await db.SaveChangesWithAuditAsync(new AuditRecord($"careops.revision.{transitionId}", "careops.document", doc.Id.ToString(),
            Details: new Dictionary<string, object?>
            {
                ["number"] = doc.Number, ["revision"] = rev.Revision, ["from"] = before, ["to"] = rev.Status,
                ["contentSha256"] = rev.ContentSha256, ["signatureSha256"] = rev.ApprovalSignatureSha256,
            }), ct).ConfigureAwait(false);

        if (rev.Status == RevisionStatus.Approved)
        {
            var publishers = (await members.GetMembersWithPermissionAsync(PublishPermission, ct).ConfigureAwait(false)).Select(m => m.UserId).ToHashSet();
            publishers.Remove(actor);
            if (publishers.Count > 0)
            {
                await notifier.NotifyAsync(new NotificationRequest(publishers, "careops.document.approved",
                    $"{doc.Number} revision {rev.Revision} is approved and ready to publish", $"/quality/documents/{doc.Id}"), ct).ConfigureAwait(false);
            }
        }

        return QualityResult<RevisionDto>.Ok((await GetRevisionAsync(id, rev.Revision, user, ct).ConfigureAwait(false))!);
    }

    /// <summary>Publishes the approved revision: stores an immutable copy in core.documents, sets the effective date and assigns training.</summary>
    public async Task<QualityResult<RevisionDto>> PublishAsync(Guid id, PublishRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        var (doc, rev) = await OpenRevisionAsync(id, ct).ConfigureAwait(false);
        if (doc is null)
        {
            return NotFound<RevisionDto>();
        }

        if (rev is null || rev.Status != RevisionStatus.Approved || doc.Status != "active")
        {
            return QualityResult<RevisionDto>.Fail(QualityProblems.Conflict, "Only an approved revision can be published.");
        }

        var now = clock.GetUtcNow();
        var effectiveFrom = req.EffectiveFrom ?? now;
        if (effectiveFrom < now.AddMinutes(-5) || effectiveFrom > now.AddDays(366))
        {
            return Invalid<RevisionDto>("The effective date must be between now and one year ahead.");
        }

        var dueDays = req.TrainingDueDays ?? (int)(await settings.GetAsync(TrainingDueSetting, null, ct).ConfigureAwait(false)).Value.GetInt64();
        if (dueDays is < 1 or > 365)
        {
            return Invalid<RevisionDto>("Training must be due within 1 to 365 days.");
        }

        var audience = string.IsNullOrWhiteSpace(req.TrainingPermission) ? ReadPermission : req.TrainingPermission.Trim();
        if (!audience.StartsWith("careops.", StringComparison.Ordinal) || audience.Length > 128)
        {
            return Invalid<RevisionDto>("Training can be assigned to holders of a CareOps permission (for example careops.documents.read).");
        }

        // Integrity: the content being published is exactly what was approved.
        if (QualityIds.Sha256(rev.Content) != rev.ContentSha256)
        {
            return QualityResult<RevisionDto>.Fail(QualityProblems.Conflict, "The content no longer matches what was approved; it cannot be published.");
        }

        var actor = ctx.UserId!.Value;
        var approver = await names.NameAsync(rev.ApprovedBy, ct).ConfigureAwait(false) ?? rev.ApprovedBy.ToString();
        var header = string.Create(CultureInfo.InvariantCulture,
            $"# {doc.Number} {rev.Title}\n\nRevision {rev.Revision} · effective from {effectiveFrom:yyyy-MM-dd HH:mm} UTC · approved by {approver} on {rev.ApprovedAt:yyyy-MM-dd} (signature {rev.ApprovalSignatureSha256![..12]}…) · content SHA-256 {rev.ContentSha256}\n\n---\n\n");
        var fileName = $"{doc.Number}-rev{rev.Revision}.md";
        UploadResult stored;
        await using (var content = new MemoryStream(Encoding.UTF8.GetBytes(header + rev.Content)))
        {
            stored = doc.CoreDocumentId is { } coreId
                ? await store.AddVersionAsync(coreId, fileName, content, ct).ConfigureAwait(false)
                : await store.CreateAsync($"{doc.Number} {rev.Title}", DocumentClassification.None, fileName, content, ct).ConfigureAwait(false);
        }

        if (stored.Document is not { } coreDoc)
        {
            return QualityResult<RevisionDto>.Fail(QualityProblems.Conflict, stored.Problem ?? "The document could not be stored.");
        }

        doc.CoreDocumentId = coreDoc.Id;
        doc.Title = rev.Title;
        rev.Status = RevisionStatus.Published;
        rev.PublishedAt = now;
        rev.PublishedBy = actor;
        rev.EffectiveFrom = effectiveFrom;
        rev.CoreDocumentVersion = coreDoc.CurrentVersion;
        rev.UpdatedAt = now;

        var trainees = (await members.GetMembersWithPermissionAsync(audience, ct).ConfigureAwait(false)).Select(m => m.UserId).Distinct().ToList();
        foreach (var userId in trainees)
        {
            db.Training.Add(new TrainingAssignment
            {
                Id = Guid.CreateVersion7(now), TenantId = doc.TenantId, DocumentId = doc.Id, RevisionId = rev.Id, UserId = userId,
                AssignedAt = now, AssignedBy = actor, DueAt = effectiveFrom.AddDays(dueDays),
            });
        }

        await db.SaveChangesWithAuditAsync(new AuditRecord("careops.revision.published", "careops.document", doc.Id.ToString(),
            Details: new Dictionary<string, object?>
            {
                ["number"] = doc.Number, ["revision"] = rev.Revision, ["effectiveFrom"] = effectiveFrom, ["coreDocumentId"] = coreDoc.Id,
                ["coreDocumentVersion"] = coreDoc.CurrentVersion, ["trainingAudience"] = audience, ["trainingAssigned"] = trainees.Count,
            }), ct).ConfigureAwait(false);

        if (trainees.Count > 0)
        {
            await notifier.NotifyAsync(new NotificationRequest(trainees, "careops.training.assigned",
                $"Training assigned: read and acknowledge {doc.Number} revision {rev.Revision}", "/quality/training"), ct).ConfigureAwait(false);
        }

        return QualityResult<RevisionDto>.Ok((await GetRevisionAsync(id, rev.Revision, user, ct).ConfigureAwait(false))!);
    }

    /// <summary>Starts the next revision from the latest published one.</summary>
    public async Task<QualityResult<RevisionDto>> ReviseAsync(Guid id, ReviseRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.ChangeSummary) || req.ChangeSummary.Length > 1000)
        {
            return Invalid<RevisionDto>("Say why the document is being revised (up to 1000 characters).");
        }

        if (await db.Documents.SingleOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false) is not { } doc)
        {
            return NotFound<RevisionDto>();
        }

        var revisions = await db.Revisions.Where(r => r.DocumentId == id).OrderByDescending(r => r.Revision).ToListAsync(ct).ConfigureAwait(false);
        if (doc.Status != "active" || revisions.Any(r => OpenStatuses.Contains(r.Status)))
        {
            return QualityResult<RevisionDto>.Fail(QualityProblems.Conflict, "This document already has a revision in progress (or is obsolete).");
        }

        if (revisions.FirstOrDefault(r => r.Status == RevisionStatus.Published) is not { } basis)
        {
            return QualityResult<RevisionDto>.Fail(QualityProblems.Conflict, "Nothing has been published yet; edit the current draft instead.");
        }

        var now = clock.GetUtcNow();
        var next = new DocumentRevision
        {
            Id = Guid.CreateVersion7(now), TenantId = doc.TenantId, DocumentId = doc.Id, Revision = revisions[0].Revision + 1, Title = basis.Title,
            Content = basis.Content, ChangeSummary = req.ChangeSummary.Trim(), Status = RevisionStatus.Draft, CreatedAt = now, CreatedBy = ctx.UserId!.Value, UpdatedAt = now,
        };
        db.Revisions.Add(next);
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("careops.revision.started", "careops.document", doc.Id.ToString(),
                Details: new Dictionary<string, object?> { ["number"] = doc.Number, ["revision"] = next.Revision, ["basedOn"] = basis.Revision }), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (QualityIds.IsUniqueViolation(ex))
        {
            return QualityResult<RevisionDto>.Fail(QualityProblems.Conflict, "Someone else started a revision at the same time.");
        }

        return QualityResult<RevisionDto>.Ok((await GetRevisionAsync(id, next.Revision, user, ct).ConfigureAwait(false))!);
    }

    public async Task<QualityResult<DocumentDetailDto>> ObsoleteAsync(Guid id, ObsoleteRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Length > 1000)
        {
            return Invalid<DocumentDetailDto>("Give the reason the document is withdrawn from use (up to 1000 characters).");
        }

        if (await db.Documents.SingleOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false) is not { } doc)
        {
            return NotFound<DocumentDetailDto>();
        }

        if (doc.Status != "active")
        {
            return QualityResult<DocumentDetailDto>.Fail(QualityProblems.Conflict, "The document is already obsolete.");
        }

        if (await db.Revisions.AnyAsync(r => r.DocumentId == id && OpenStatuses.Contains(r.Status), ct).ConfigureAwait(false))
        {
            return QualityResult<DocumentDetailDto>.Fail(QualityProblems.Conflict, "Finish or withdraw the revision in progress first.");
        }

        doc.Status = "obsolete";
        doc.ObsoletedAt = clock.GetUtcNow();
        doc.ObsoletedBy = ctx.UserId!.Value;
        doc.ObsoleteReason = req.Reason.Trim();
        await db.SaveChangesWithAuditAsync(new AuditRecord("careops.document.obsoleted", "careops.document", doc.Id.ToString(),
            Details: new Dictionary<string, object?> { ["number"] = doc.Number }), ct).ConfigureAwait(false);
        return QualityResult<DocumentDetailDto>.Ok((await GetAsync(id, user, ct).ConfigureAwait(false))!);
    }

    internal sealed record RevisionHead(Guid DocumentId, int Revision, string Status, DateTimeOffset? EffectiveFrom);

    /// <summary>The revision in force: the highest published revision whose effective date has passed.</summary>
    internal static RevisionHead? Effective(IEnumerable<RevisionHead> revisions, DateTimeOffset now) =>
        revisions.Where(r => r.Status == RevisionStatus.Published && r.EffectiveFrom <= now).MaxBy(r => r.Revision);

    internal static string? EffectivenessOf(int revision, string status, DateTimeOffset? effectiveFrom, int? effectiveRevision, bool obsolete, DateTimeOffset now) =>
        status != RevisionStatus.Published ? null
        : obsolete ? Effectiveness.Obsolete
        : effectiveFrom > now ? Effectiveness.Scheduled
        : revision == effectiveRevision ? Effectiveness.Effective
        : Effectiveness.Superseded;

    private static bool IsApproval(string state) => state == "approved";

    private async Task<bool> CanSeeDraftsAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        foreach (var p in new[] { AuthorPermission, ApprovePermission, PublishPermission })
        {
            if ((await permissions.EvaluateAsync(user, p, ct).ConfigureAwait(false)).Granted)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<(ControlledDocument? Doc, DocumentRevision? Rev)> OpenRevisionAsync(Guid id, CancellationToken ct)
    {
        var doc = await db.Documents.SingleOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false);
        if (doc is null)
        {
            return (null, null);
        }

        var rev = await db.Revisions.Where(r => r.DocumentId == id && OpenStatuses.Contains(r.Status)).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        return (doc, rev);
    }

    private async Task<ControlledDocumentDto> ToDtoAsync(ControlledDocument d, IReadOnlyList<RevisionHead> revisions, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var effective = Effective(revisions, now);
        var latest = revisions.MaxBy(r => r.Revision)!;
        DateTimeOffset? nextReview = effective?.EffectiveFrom?.AddMonths(d.ReviewIntervalMonths);
        // A newer revision already in progress or scheduled means the review is being acted on.
        var reviewInProgress = latest.Revision != effective?.Revision;
        return new ControlledDocumentDto(d.Id, d.Number, d.DocType, d.Title, d.OwnerUserId, await names.NameAsync(d.OwnerUserId, ct).ConfigureAwait(false),
            d.Status, d.ReviewIntervalMonths, effective?.Revision, effective?.EffectiveFrom, nextReview,
            d.Status == "active" && nextReview < now && !reviewInProgress,
            latest.Revision, latest.Status, d.CoreDocumentId, d.CreatedAt, d.ObsoletedAt, d.ObsoleteReason);
    }

    private async Task<RevisionSummary> SummaryAsync(DocumentRevision r, ControlledDocument doc, int? effectiveRevision, CancellationToken ct) =>
        new(r.Id, r.Revision, r.Title, r.Status,
            EffectivenessOf(r.Revision, r.Status, r.EffectiveFrom, effectiveRevision, doc.Status == "obsolete", clock.GetUtcNow()), r.ChangeSummary,
            r.CreatedAt, r.CreatedBy, await names.NameAsync(r.CreatedBy, ct).ConfigureAwait(false),
            r.ApprovedAt, r.ApprovedBy, await names.NameAsync(r.ApprovedBy, ct).ConfigureAwait(false), r.PublishedAt, r.EffectiveFrom);

    private static string? ValidateTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) || title.Trim().Length is < 3 or > 200 ? "The title must be 3 to 200 characters." : null;

    private static QualityResult<T> Invalid<T>(string problem) => QualityResult<T>.Fail(QualityProblems.Validation, problem);

    private static QualityResult<T> NotFound<T>() => QualityResult<T>.Fail(QualityProblems.NotFound, "Document not found.");
}
