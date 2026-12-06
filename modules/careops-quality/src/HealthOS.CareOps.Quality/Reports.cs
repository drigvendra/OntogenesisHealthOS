using HealthOS.CareOps.Quality.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.CareOps.Quality;

/// <summary>Quality dashboard figures, computed from the records at request time (nothing is estimated or cached).</summary>
public sealed class QualityReports(QualityDbContext db, TrainingService training, TimeProvider clock)
{
    public const string Permission = "careops.reports.read";

    public async Task<QualitySummaryDto> SummaryAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var docs = await db.Documents.AsNoTracking().Select(d => new { d.Id, d.Status, d.ReviewIntervalMonths }).ToListAsync(ct).ConfigureAwait(false);
        var revisions = (await db.Revisions.AsNoTracking()
                .Select(r => new ControlledDocumentService.RevisionHead(r.DocumentId, r.Revision, r.Status, r.EffectiveFrom)).ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(r => r.DocumentId);

        int effective = 0, drafting = 0, inReview = 0, awaiting = 0, obsolete = 0, reviewOverdue = 0;
        foreach (var d in docs)
        {
            if (d.Status == "obsolete")
            {
                obsolete++;
                continue;
            }

            var revs = revisions[d.Id].ToList();
            var inForce = ControlledDocumentService.Effective(revs, now);
            var latest = revs.MaxBy(r => r.Revision)!;
            if (inForce is not null)
            {
                effective++;
                if (latest.Revision == inForce.Revision && inForce.EffectiveFrom!.Value.AddMonths(d.ReviewIntervalMonths) < now)
                {
                    reviewOverdue++;
                }
            }

            switch (latest.Status)
            {
                case RevisionStatus.Draft: drafting++; break;
                case RevisionStatus.InReview: inReview++; break;
                case RevisionStatus.Approved: awaiting++; break;
            }
        }

        var assignments = await training.ListAsync(null, null, null, ct).ConfigureAwait(false);
        var counted = assignments.Where(a => a.Status != TrainingStatus.Superseded).ToList();
        var completed = counted.Count(a => a.Status == TrainingStatus.Completed);

        var deviations = await db.Deviations.AsNoTracking().Select(d => new { d.Impact, d.Closed, d.ClosedAt }).ToListAsync(ct).ConfigureAwait(false);
        var open = deviations.Where(d => !d.Closed).ToList();
        var openActions = await db.CapaActions.AsNoTracking().Where(a => a.CompletedAt == null).Select(a => a.DueAt).ToListAsync(ct).ConfigureAwait(false);

        return new QualitySummaryDto(now,
            new DocumentCounts(effective, drafting, inReview, awaiting, obsolete, reviewOverdue),
            new TrainingCounts(counted.Count, completed, counted.Count(a => a.Status == TrainingStatus.Open), counted.Count(a => a.Status == TrainingStatus.Overdue),
                counted.Count == 0 ? null : Math.Round(100.0 * completed / counted.Count, 1)),
            new DeviationCounts(open.Count, open.Count(d => d.Impact == "minor"), open.Count(d => d.Impact == "major"), open.Count(d => d.Impact == "critical"),
                openActions.Count, openActions.Count(due => due < now), deviations.Count(d => d.Closed && d.ClosedAt > now.AddDays(-90))));
    }
}
