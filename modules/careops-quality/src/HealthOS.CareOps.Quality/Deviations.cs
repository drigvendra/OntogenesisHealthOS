using System.Security.Claims;
using System.Text.Json;
using HealthOS.CareOps.Quality.Contracts;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Notifications.Contracts;
using HealthOS.Core.Workflows.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.CareOps.Quality;

public sealed record ReportDeviationRequest(
    string Title, string Category, string Impact, string Description, string? ImmediateAction, DateTimeOffset? OccurredAt, Guid? RelatedDocumentId);

public sealed record RootCauseRequest(string RootCause);

public sealed record AddCapaRequest(string Kind, string Description, Guid OwnerUserId, DateTimeOffset DueAt);

public sealed record CompleteCapaRequest(string Note);

/// <summary>
/// Deviations and CAPA on the core workflow "deviation-capa" (owned by this module). CareOps rules are checked
/// before each step: a root cause is needed before CAPA is defined, and every CAPA action must be complete (with
/// evidence) before the effectiveness check and before closure. Records are never deleted.
/// </summary>
public sealed class DeviationService(
    QualityDbContext db, IWorkflowEngine workflows, IMemberDirectory members, MemberNames names, INotifier notifier,
    IPermissionEvaluator permissions, IRequestContext ctx, TimeProvider clock)
{
    public const string ReportPermission = "careops.deviations.report";
    public const string ManagePermission = "careops.deviations.manage";
    public static readonly string[] Categories = ["process", "equipment", "material", "documentation", "other"];
    public static readonly string[] Impacts = ["minor", "major", "critical"];

    /// <summary>Target states whose entry requires a root cause / all CAPA actions completed.</summary>
    private static readonly HashSet<string> NeedsRootCause = ["capa"];
    private static readonly HashSet<string> NeedsCompletedActions = ["effectiveness-check", "closed"];

    public async Task<QualityResult<DeviationDto>> ReportAsync(ReportDeviationRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(req.Title) || req.Title.Trim().Length is < 3 or > 200) { problems.Add("The title must be 3 to 200 characters."); }
        if (!Categories.Contains(req.Category)) { problems.Add($"Category must be one of: {string.Join(", ", Categories)}."); }
        if (!Impacts.Contains(req.Impact)) { problems.Add($"Impact must be one of: {string.Join(", ", Impacts)}."); }
        if (string.IsNullOrWhiteSpace(req.Description) || req.Description.Length > 4000) { problems.Add("Describe what happened (up to 4000 characters)."); }
        if (req.ImmediateAction?.Length > 4000) { problems.Add("The immediate action is limited to 4000 characters."); }
        if (req.Impact is "major" or "critical" && string.IsNullOrWhiteSpace(req.ImmediateAction)) { problems.Add("Record the immediate action taken for a major or critical deviation."); }
        var now = clock.GetUtcNow();
        var occurred = req.OccurredAt ?? now;
        if (occurred > now.AddMinutes(5) || occurred < now.AddYears(-5)) { problems.Add("When it happened must be in the past (at most five years ago)."); }
        if (req.RelatedDocumentId is { } rel && !await db.Documents.AnyAsync(d => d.Id == rel, ct).ConfigureAwait(false)) { problems.Add("The related document does not exist."); }
        if (problems.Count > 0)
        {
            return QualityResult<DeviationDto>.Fail(QualityProblems.Validation, string.Join(" ", problems));
        }

        var id = Guid.CreateVersion7(now);
        var started = await workflows.StartManagedAsync(QualityIds.DeviationWorkflow, QualityIds.DeviationSubject, id.ToString(),
            new Dictionary<string, JsonElement> { ["impact"] = JsonSerializer.SerializeToElement(req.Impact) },
            new WorkflowOwnership(QualityIds.ModuleId, $"/quality/deviations/{id}"), user, ct).ConfigureAwait(false);
        if (started.Instance is not { } wf)
        {
            return started.ProblemCode == WorkflowProblems.UnknownDefinition
                ? QualityResult<DeviationDto>.Fail(QualityProblems.WorkflowNotConfigured,
                    $"The '{QualityIds.DeviationWorkflow}' workflow is not published for this organization. Publish it in Configuration Studio (the pharma-qa template includes it).")
                : QualityResult<DeviationDto>.From(started);
        }

        for (var attempt = 0; ; attempt++)
        {
            var deviation = new Deviation
            {
                Id = id, TenantId = ctx.TenantId!.Value, Number = await QualityIds.NextNumberAsync(db.Deviations.Select(d => d.Number), "DEV", ct).ConfigureAwait(false),
                Title = req.Title.Trim(), Category = req.Category, Impact = req.Impact, Description = req.Description.Trim(),
                ImmediateAction = string.IsNullOrWhiteSpace(req.ImmediateAction) ? null : req.ImmediateAction.Trim(), OccurredAt = occurred, ReportedAt = now,
                ReportedBy = ctx.UserId!.Value, RelatedDocumentId = req.RelatedDocumentId, WorkflowInstanceId = wf.Id, State = wf.State, StateLabel = wf.StateLabel,
            };
            db.Deviations.Add(deviation);
            try
            {
                await db.SaveChangesWithAuditAsync(new AuditRecord("careops.deviation.reported", "careops.deviation", id.ToString(),
                    Details: new Dictionary<string, object?> { ["number"] = deviation.Number, ["impact"] = deviation.Impact, ["category"] = deviation.Category }), ct).ConfigureAwait(false);
                await NotifyManagersAsync($"Deviation {deviation.Number} ({deviation.Impact}) was reported and needs triage", deviation, ct).ConfigureAwait(false);
                return QualityResult<DeviationDto>.Ok((await GetAsync(id, user, ct).ConfigureAwait(false))!);
            }
            catch (DbUpdateException ex) when (QualityIds.IsUniqueViolation(ex) && attempt < 3)
            {
                db.ChangeTracker.Clear();
            }
        }
    }

    public async Task<IReadOnlyList<DeviationSummary>> ListAsync(bool? open, string? impact, CancellationToken ct)
    {
        var q = db.Deviations.AsNoTracking();
        if (open is { } o) { q = q.Where(d => d.Closed != o); }
        if (!string.IsNullOrEmpty(impact)) { q = q.Where(d => d.Impact == impact); }
        var rows = await q.OrderByDescending(d => d.ReportedAt).Take(1000).ToListAsync(ct).ConfigureAwait(false);
        var ids = rows.Select(r => r.Id).ToList();
        var now = clock.GetUtcNow();
        var actions = (await db.CapaActions.AsNoTracking().Where(a => ids.Contains(a.DeviationId)).ToListAsync(ct).ConfigureAwait(false)).ToLookup(a => a.DeviationId);
        return rows.Select(d => new DeviationSummary(d.Id, d.Number, d.Title, d.Category, d.Impact, d.State, d.StateLabel, d.Closed, d.ReportedAt,
            actions[d.Id].Count(a => a.CompletedAt is null), actions[d.Id].Count(a => a.CompletedAt is null && a.DueAt < now))).ToList();
    }

    public async Task<DeviationDto?> GetAsync(Guid id, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await db.Deviations.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false) is not { } d)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var actions = new List<CapaActionDto>();
        foreach (var a in await db.CapaActions.AsNoTracking().Where(a => a.DeviationId == id).OrderBy(a => a.CreatedAt).ToListAsync(ct).ConfigureAwait(false))
        {
            actions.Add(new CapaActionDto(a.Id, a.Kind, a.Description, a.OwnerUserId, await names.NameAsync(a.OwnerUserId, ct).ConfigureAwait(false), a.DueAt,
                a.CompletedAt, a.CompletedBy, a.CompletionNote, a.CompletedAt is null && a.DueAt < now));
        }

        var related = d.RelatedDocumentId is { } rel
            ? await db.Documents.AsNoTracking().Where(x => x.Id == rel).Select(x => x.Number).SingleOrDefaultAsync(ct).ConfigureAwait(false)
            : null;
        var wf = await workflows.GetAsync(d.WorkflowInstanceId, user, ct).ConfigureAwait(false);
        return new DeviationDto(d.Id, d.Number, d.Title, d.Category, d.Impact, d.Description, d.ImmediateAction, d.OccurredAt, d.ReportedAt, d.ReportedBy,
            await names.NameAsync(d.ReportedBy, ct).ConfigureAwait(false), d.RelatedDocumentId, related, d.RootCause, d.State, d.StateLabel, d.Closed, d.ClosedAt,
            actions, wf is null ? null : await names.ViewAsync(wf, ct).ConfigureAwait(false));
    }

    public async Task<QualityResult<DeviationDto>> RecordRootCauseAsync(Guid id, RootCauseRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.RootCause) || req.RootCause.Length > 4000)
        {
            return QualityResult<DeviationDto>.Fail(QualityProblems.Validation, "Describe the root cause (up to 4000 characters).");
        }

        if (await db.Deviations.SingleOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false) is not { } d)
        {
            return NotFound();
        }

        if (d.Closed)
        {
            return QualityResult<DeviationDto>.Fail(QualityProblems.Conflict, "The deviation is closed.");
        }

        d.RootCause = req.RootCause.Trim();
        await db.SaveChangesWithAuditAsync(new AuditRecord("careops.deviation.root-cause.recorded", "careops.deviation", id.ToString(),
            Details: new Dictionary<string, object?> { ["number"] = d.Number }), ct).ConfigureAwait(false);
        return QualityResult<DeviationDto>.Ok((await GetAsync(id, user, ct).ConfigureAwait(false))!);
    }

    public async Task<QualityResult<DeviationDto>> AddActionAsync(Guid id, AddCapaRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (req.Kind is not ("corrective" or "preventive") || string.IsNullOrWhiteSpace(req.Description) || req.Description.Length > 2000)
        {
            return QualityResult<DeviationDto>.Fail(QualityProblems.Validation, "Give the kind (corrective or preventive) and a description (up to 2000 characters).");
        }

        if (req.DueAt < now || req.DueAt > now.AddYears(2))
        {
            return QualityResult<DeviationDto>.Fail(QualityProblems.Validation, "The due date must be within the next two years.");
        }

        if (await db.Deviations.SingleOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false) is not { } d)
        {
            return NotFound();
        }

        if (d.Closed)
        {
            return QualityResult<DeviationDto>.Fail(QualityProblems.Conflict, "The deviation is closed.");
        }

        if (!(await OwnersAsync(ct).ConfigureAwait(false)).Any(p => p.UserId == req.OwnerUserId))
        {
            return QualityResult<DeviationDto>.Fail(QualityProblems.Validation, "The owner must be an active member who can see deviations (careops.deviations.report).");
        }

        var action = new CapaAction
        {
            Id = Guid.CreateVersion7(now), TenantId = d.TenantId, DeviationId = d.Id, Kind = req.Kind, Description = req.Description.Trim(),
            OwnerUserId = req.OwnerUserId, DueAt = req.DueAt, CreatedAt = now, CreatedBy = ctx.UserId!.Value,
        };
        db.CapaActions.Add(action);
        await db.SaveChangesWithAuditAsync(new AuditRecord("careops.capa.added", "careops.deviation", id.ToString(),
            Details: new Dictionary<string, object?> { ["number"] = d.Number, ["actionId"] = action.Id, ["kind"] = action.Kind, ["owner"] = action.OwnerUserId }), ct).ConfigureAwait(false);
        if (action.OwnerUserId != ctx.UserId)
        {
            await notifier.NotifyAsync(new NotificationRequest([action.OwnerUserId], "careops.capa.assigned",
                $"A {action.Kind} action for deviation {d.Number} is assigned to you", $"/quality/deviations/{d.Id}"), ct).ConfigureAwait(false);
        }

        return QualityResult<DeviationDto>.Ok((await GetAsync(id, user, ct).ConfigureAwait(false))!);
    }

    /// <summary>Completes a CAPA action with evidence; allowed for its owner or a deviation manager.</summary>
    public async Task<QualityResult<DeviationDto>> CompleteActionAsync(Guid id, Guid actionId, CompleteCapaRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Note) || req.Note.Length > 2000)
        {
            return QualityResult<DeviationDto>.Fail(QualityProblems.Validation, "Describe what was done and the evidence (up to 2000 characters).");
        }

        if (await db.Deviations.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false) is not { } d ||
            await db.CapaActions.SingleOrDefaultAsync(a => a.Id == actionId && a.DeviationId == id, ct).ConfigureAwait(false) is not { } action)
        {
            return NotFound();
        }

        var me = ctx.UserId!.Value;
        if (action.OwnerUserId != me && !(await permissions.EvaluateAsync(user, ManagePermission, ct).ConfigureAwait(false)).Granted)
        {
            return QualityResult<DeviationDto>.Fail(QualityProblems.Forbidden, "Only the action's owner or a deviation manager can complete it.");
        }

        if (action.CompletedAt is not null || d.Closed)
        {
            return QualityResult<DeviationDto>.Fail(QualityProblems.Conflict, "The action is already complete.");
        }

        action.CompletedAt = clock.GetUtcNow();
        action.CompletedBy = me;
        action.CompletionNote = req.Note.Trim();
        await db.SaveChangesWithAuditAsync(new AuditRecord("careops.capa.completed", "careops.deviation", id.ToString(),
            Details: new Dictionary<string, object?> { ["number"] = d.Number, ["actionId"] = action.Id }), ct).ConfigureAwait(false);
        return QualityResult<DeviationDto>.Ok((await GetAsync(id, user, ct).ConfigureAwait(false))!);
    }

    public async Task<QualityResult<DeviationDto>> ActAsync(Guid id, string transitionId, ActRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await db.Deviations.SingleOrDefaultAsync(d => d.Id == id, ct).ConfigureAwait(false) is not { } d)
        {
            return NotFound();
        }

        if (await workflows.GetAsync(d.WorkflowInstanceId, user, ct).ConfigureAwait(false) is { } current &&
            current.Available.FirstOrDefault(a => a.Id == transitionId) is { } step)
        {
            if (NeedsRootCause.Contains(step.To) && string.IsNullOrWhiteSpace(d.RootCause))
            {
                return QualityResult<DeviationDto>.Fail(QualityProblems.Conflict, "Record the root cause before defining CAPA.");
            }

            if (NeedsCompletedActions.Contains(step.To))
            {
                var actions = await db.CapaActions.AsNoTracking().Where(a => a.DeviationId == id).ToListAsync(ct).ConfigureAwait(false);
                if (actions.Count == 0 || actions.Any(a => a.CompletedAt is null))
                {
                    return QualityResult<DeviationDto>.Fail(QualityProblems.Conflict, "Every CAPA action must be completed, with evidence, first (and there must be at least one).");
                }
            }
        }

        var taken = await workflows.TakeAsync(d.WorkflowInstanceId, transitionId, user, req.Comment, req.SignatureMeaning, ct).ConfigureAwait(false);
        if (taken.Instance is not { } wf)
        {
            return QualityResult<DeviationDto>.From(taken);
        }

        var from = d.State;
        d.State = wf.State;
        d.StateLabel = wf.StateLabel.Length > 100 ? wf.StateLabel[..100] : wf.StateLabel;
        d.Closed = wf.Completed;
        d.ClosedAt = wf.Completed ? clock.GetUtcNow() : null;
        await db.SaveChangesWithAuditAsync(new AuditRecord($"careops.deviation.{transitionId}", "careops.deviation", id.ToString(),
            Details: new Dictionary<string, object?> { ["number"] = d.Number, ["from"] = from, ["to"] = d.State, ["signatureSha256"] = wf.History[^1].SignatureSha256 }),
            ct).ConfigureAwait(false);
        return QualityResult<DeviationDto>.Ok((await GetAsync(id, user, ct).ConfigureAwait(false))!);
    }

    /// <summary>People who can own a CAPA action: they must be able to open the deviation to complete it.</summary>
    public async Task<IReadOnlyList<PersonDto>> OwnersAsync(CancellationToken ct) =>
        (await members.GetMembersWithPermissionAsync(ReportPermission, ct).ConfigureAwait(false)).Select(m => new PersonDto(m.UserId, m.DisplayName)).ToList();

    private async Task NotifyManagersAsync(string title, Deviation d, CancellationToken ct)
    {
        var managers = (await members.GetMembersWithPermissionAsync(ManagePermission, ct).ConfigureAwait(false)).Select(m => m.UserId).ToHashSet();
        managers.Remove(ctx.UserId!.Value);
        if (managers.Count > 0)
        {
            await notifier.NotifyAsync(new NotificationRequest(managers, "careops.deviation.reported", title, $"/quality/deviations/{d.Id}"), ct).ConfigureAwait(false);
        }
    }

    private static QualityResult<DeviationDto> NotFound() => QualityResult<DeviationDto>.Fail(QualityProblems.NotFound, "Deviation not found.");
}
