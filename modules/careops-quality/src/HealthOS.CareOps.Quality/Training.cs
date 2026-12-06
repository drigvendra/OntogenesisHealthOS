using System.Globalization;
using System.Text;
using HealthOS.CareOps.Quality.Contracts;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Notifications.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.CareOps.Quality;

public sealed record AssignTrainingRequest(Guid DocumentId, IReadOnlyList<Guid> UserIds, DateTimeOffset? DueAt);

public sealed record AcknowledgeRequest(string Statement);

/// <summary>
/// Read-and-understood training on published revisions. Assignments are created on publication (or by a training
/// manager); each person acknowledges their own. An acknowledgement is final and fingerprinted (SHA-256 over who,
/// what content and when). Assignments on revisions that are no longer in force count as superseded, not overdue.
/// </summary>
public sealed class TrainingService(QualityDbContext db, IMemberDirectory members, MemberNames names, INotifier notifier, IRequestContext ctx, TimeProvider clock)
{
    public const string ReadPermission = "careops.training.read";
    public const string ManagePermission = "careops.training.manage";
    public const string Statement = "I have read and understood this document";

    public async Task<IReadOnlyList<TrainingAssignmentDto>> MineAsync(CancellationToken ct) =>
        await ListCoreAsync(db.Training.Where(t => t.UserId == ctx.UserId!.Value), ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<TrainingAssignmentDto>> ListAsync(Guid? documentId, Guid? userId, string? status, CancellationToken ct)
    {
        var q = db.Training.AsQueryable();
        if (documentId is { } d) { q = q.Where(t => t.DocumentId == d); }
        if (userId is { } u) { q = q.Where(t => t.UserId == u); }
        var all = await ListCoreAsync(q, ct).ConfigureAwait(false);
        return string.IsNullOrEmpty(status) ? all : all.Where(a => a.Status == status).ToList();
    }

    /// <summary>Assigns the document's current (or scheduled) revision to members who do not have it yet.</summary>
    public async Task<QualityResult<IReadOnlyList<TrainingAssignmentDto>>> AssignAsync(AssignTrainingRequest req, CancellationToken ct)
    {
        if (req.UserIds is not { Count: > 0 and <= 500 })
        {
            return QualityResult<IReadOnlyList<TrainingAssignmentDto>>.Fail(QualityProblems.Validation, "Choose between 1 and 500 people.");
        }

        var now = clock.GetUtcNow();
        if (await db.Documents.AsNoTracking().SingleOrDefaultAsync(d => d.Id == req.DocumentId, ct).ConfigureAwait(false) is not { } doc)
        {
            return QualityResult<IReadOnlyList<TrainingAssignmentDto>>.Fail(QualityProblems.NotFound, "Document not found.");
        }

        // The newest published revision: in force now, or scheduled to be.
        var revision = await db.Revisions.AsNoTracking().Where(r => r.DocumentId == doc.Id && r.Status == RevisionStatus.Published)
            .OrderByDescending(r => r.Revision).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (revision is null || doc.Status != "active")
        {
            return QualityResult<IReadOnlyList<TrainingAssignmentDto>>.Fail(QualityProblems.Conflict, "Only active, published documents can be assigned.");
        }

        var due = req.DueAt ?? now.AddDays(14);
        if (due < now || due > now.AddDays(366))
        {
            return QualityResult<IReadOnlyList<TrainingAssignmentDto>>.Fail(QualityProblems.Validation, "The due date must be within the next year.");
        }

        var already = await db.Training.Where(t => t.RevisionId == revision.Id).Select(t => t.UserId).ToListAsync(ct).ConfigureAwait(false);
        var eligible = (await PeopleAsync(ct).ConfigureAwait(false)).Select(p => p.UserId).ToHashSet();
        var added = new List<Guid>();
        foreach (var userId in req.UserIds.Distinct().Except(already))
        {
            if (!eligible.Contains(userId))
            {
                return QualityResult<IReadOnlyList<TrainingAssignmentDto>>.Fail(QualityProblems.Validation,
                    $"{userId} is not an active member who can acknowledge training (careops.training.read).");
            }

            db.Training.Add(new TrainingAssignment
            {
                Id = Guid.CreateVersion7(now), TenantId = doc.TenantId, DocumentId = doc.Id, RevisionId = revision.Id, UserId = userId,
                AssignedAt = now, AssignedBy = ctx.UserId!.Value, DueAt = due,
            });
            added.Add(userId);
        }

        if (added.Count > 0)
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("careops.training.assigned", "careops.document", doc.Id.ToString(),
                Details: new Dictionary<string, object?> { ["number"] = doc.Number, ["revision"] = revision.Revision, ["assigned"] = added.Count }), ct).ConfigureAwait(false);
            await notifier.NotifyAsync(new NotificationRequest(added, "careops.training.assigned",
                $"Training assigned: read and acknowledge {doc.Number} revision {revision.Revision}", "/quality/training"), ct).ConfigureAwait(false);
        }

        return QualityResult<IReadOnlyList<TrainingAssignmentDto>>.Ok(await ListAsync(doc.Id, null, null, ct).ConfigureAwait(false));
    }

    public async Task<QualityResult<TrainingAssignmentDto>> AcknowledgeAsync(Guid assignmentId, AcknowledgeRequest req, CancellationToken ct)
    {
        var me = ctx.UserId!.Value;
        if (await db.Training.SingleOrDefaultAsync(t => t.Id == assignmentId && t.UserId == me, ct).ConfigureAwait(false) is not { } a)
        {
            return QualityResult<TrainingAssignmentDto>.Fail(QualityProblems.NotFound, "Training assignment not found.");
        }

        if (!string.Equals(req.Statement?.Trim(), Statement, StringComparison.Ordinal))
        {
            return QualityResult<TrainingAssignmentDto>.Fail(QualityProblems.Validation, $"Confirm with the statement \"{Statement}\".");
        }

        if (a.AcknowledgedAt is not null)
        {
            return QualityResult<TrainingAssignmentDto>.Fail(QualityProblems.Conflict, "You have already acknowledged this document.");
        }

        var (doc, revision, status) = await StateAsync(a, ct).ConfigureAwait(false);
        if (status == TrainingStatus.Superseded)
        {
            return QualityResult<TrainingAssignmentDto>.Fail(QualityProblems.Conflict, "This revision is no longer in force; acknowledge the current one instead.");
        }

        var now = clock.GetUtcNow();
        a.AcknowledgedAt = now;
        a.AcknowledgementSha256 = QualityIds.Sha256(string.Join('|', a.TenantId, a.Id, me, doc.Number, revision.Revision, revision.ContentSha256,
            Statement, now.ToString("O", CultureInfo.InvariantCulture)));
        await db.SaveChangesWithAuditAsync(new AuditRecord("careops.training.acknowledged", "careops.document", doc.Id.ToString(),
            Details: new Dictionary<string, object?> { ["number"] = doc.Number, ["revision"] = revision.Revision, ["acknowledgementSha256"] = a.AcknowledgementSha256 }),
            ct).ConfigureAwait(false);
        return QualityResult<TrainingAssignmentDto>.Ok((await ListCoreAsync(db.Training.Where(t => t.Id == a.Id), ct).ConfigureAwait(false))[0]);
    }

    /// <summary>People who can be assigned training: active members who can see and acknowledge it.</summary>
    public async Task<IReadOnlyList<PersonDto>> PeopleAsync(CancellationToken ct) =>
        (await members.GetMembersWithPermissionAsync(ReadPermission, ct).ConfigureAwait(false)).Select(m => new PersonDto(m.UserId, m.DisplayName)).ToList();

    /// <summary>Training matrix as CSV (spreadsheet formula characters are neutralised).</summary>
    public async Task<string> MatrixCsvAsync(CancellationToken ct)
    {
        var rows = await ListCoreAsync(db.Training, ct).ConfigureAwait(false);
        var sb = new StringBuilder("Document,Title,Revision,Person,Assigned,Due,Acknowledged,Status\r\n");
        foreach (var r in rows)
        {
            sb.AppendJoin(',', new[]
            {
                r.DocumentNumber, r.DocumentTitle, r.Revision.ToString(CultureInfo.InvariantCulture), r.UserName ?? r.UserId.ToString(),
                Date(r.AssignedAt), Date(r.DueAt), r.AcknowledgedAt is { } ack ? Date(ack) : "", r.Status,
            }.Select(Cell)).Append("\r\n");
        }

        return sb.ToString();

        static string Date(DateTimeOffset d) => d.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    internal static string Cell(string value)
    {
        var v = value.Length > 0 && "=+-@\t\r".Contains(value[0], StringComparison.Ordinal) ? "'" + value : value;
        return v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : v;
    }

    internal static string StatusOf(TrainingAssignment a, bool inForceOrScheduled, bool obsolete, DateTimeOffset now) =>
        a.AcknowledgedAt is not null ? TrainingStatus.Completed
        : obsolete || !inForceOrScheduled ? TrainingStatus.Superseded
        : a.DueAt < now ? TrainingStatus.Overdue
        : TrainingStatus.Open;

    private async Task<(ControlledDocument Doc, DocumentRevision Revision, string Status)> StateAsync(TrainingAssignment a, CancellationToken ct)
    {
        var doc = await db.Documents.AsNoTracking().SingleAsync(d => d.Id == a.DocumentId, ct).ConfigureAwait(false);
        var revisions = await db.Revisions.AsNoTracking().Where(r => r.DocumentId == a.DocumentId).ToListAsync(ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var revision = revisions.Single(r => r.Id == a.RevisionId);
        return (doc, revision, StatusOf(a, IsCurrent(revision, revisions, now), doc.Status == "obsolete", now));
    }

    /// <summary>A revision is current if it is in force, or scheduled and newer than what is in force.</summary>
    private static bool IsCurrent(DocumentRevision revision, IReadOnlyList<DocumentRevision> all, DateTimeOffset now)
    {
        var effective = ControlledDocumentService.Effective(
            all.Select(r => new ControlledDocumentService.RevisionHead(r.DocumentId, r.Revision, r.Status, r.EffectiveFrom)), now);
        var newestPublished = all.Where(r => r.Status == RevisionStatus.Published).Max(r => r.Revision);
        return revision.Revision == effective?.Revision || (revision.EffectiveFrom > now && revision.Revision == newestPublished);
    }

    private async Task<List<TrainingAssignmentDto>> ListCoreAsync(IQueryable<TrainingAssignment> query, CancellationToken ct)
    {
        var assignments = await query.AsNoTracking().OrderByDescending(t => t.AssignedAt).Take(5000).ToListAsync(ct).ConfigureAwait(false);
        var docIds = assignments.Select(a => a.DocumentId).Distinct().ToList();
        var docs = await db.Documents.AsNoTracking().Where(d => docIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, ct).ConfigureAwait(false);
        var revisions = (await db.Revisions.AsNoTracking().Where(r => docIds.Contains(r.DocumentId))
            .Select(r => new DocumentRevision
            {
                Id = r.Id, DocumentId = r.DocumentId, Revision = r.Revision, Status = r.Status, EffectiveFrom = r.EffectiveFrom, Title = r.Title, Content = "",
            })
            .ToListAsync(ct).ConfigureAwait(false)).ToLookup(r => r.DocumentId);
        var now = clock.GetUtcNow();
        var result = new List<TrainingAssignmentDto>(assignments.Count);
        foreach (var a in assignments)
        {
            var doc = docs[a.DocumentId];
            var all = revisions[a.DocumentId].ToList();
            var revision = all.Single(r => r.Id == a.RevisionId);
            result.Add(new TrainingAssignmentDto(a.Id, doc.Id, doc.Number, doc.Title, revision.Id, revision.Revision, a.UserId,
                await names.NameAsync(a.UserId, ct).ConfigureAwait(false), a.AssignedAt, a.DueAt, a.AcknowledgedAt, a.AcknowledgementSha256,
                StatusOf(a, IsCurrent(revision, all, now), doc.Status == "obsolete", now)));
        }

        return result;
    }
}
