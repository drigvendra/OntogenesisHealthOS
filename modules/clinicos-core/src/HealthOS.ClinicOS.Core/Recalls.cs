using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

/// <summary>A patient who has not been seen for a while and has nothing booked, for the recall list.</summary>
public sealed record LapsedPatient(Guid PatientId, string Mrn, string Name, DateTimeOffset LastVisit, int Visits, bool HasMobile, bool MayContact);

/// <summary>
/// Patients to bring back: those whose latest visit is older than the chosen number of months and who have no upcoming
/// appointment. Merged duplicate records count with their surviving record. Viewing the list is audited (it lists patients).
/// </summary>
public sealed class RecallService(ClinicDbContext db, TimeProvider clock)
{
    public async Task<ClinicResult<IReadOnlyList<LapsedPatient>>> LapsedAsync(int months, CancellationToken ct)
    {
        if (months is < 1 or > 36)
        {
            return ClinicResult<IReadOnlyList<LapsedPatient>>.Invalid("Choose between 1 and 36 months.");
        }

        var now = clock.GetUtcNow();
        var cutoff = now.AddMonths(-months);
        // Visits of merged duplicates belong to the surviving record.
        var visits = await (from e in db.Encounters.AsNoTracking()
                            join p in db.Patients on e.PatientId equals p.Id
                            group e by p.MergedIntoId ?? p.Id into g
                            select new { PatientId = g.Key, Last = g.Max(e => e.StartedAt), Count = g.Count() })
            .Where(v => v.Last < cutoff).ToListAsync(ct).ConfigureAwait(false);
        var booked = await (from a in db.Appointments.AsNoTracking()
                            join p in db.Patients on a.PatientId equals p.Id
                            where a.Status == "booked" && a.StartsAt >= now
                            select p.MergedIntoId ?? p.Id).Distinct().ToListAsync(ct).ConfigureAwait(false);
        var candidates = visits.Where(v => !booked.Contains(v.PatientId)).OrderByDescending(v => v.Last).Take(300).ToList();
        var ids = candidates.Select(v => v.PatientId).ToList();
        var patients = await db.Patients.AsNoTracking().Where(p => ids.Contains(p.Id) && p.MergedIntoId == null)
            .Select(p => new { p.Id, p.Mrn, p.GivenName, p.FamilyName, p.Phone }).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        var consenting = await (from c in db.Consents.AsNoTracking()
                                join p in db.Patients on c.PatientId equals p.Id
                                where c.Kind == ConsentKinds.Communication && c.Status == "granted" && ids.Contains(p.MergedIntoId ?? p.Id)
                                select p.MergedIntoId ?? p.Id).Distinct().ToListAsync(ct).ConfigureAwait(false);
        var result = candidates.Where(v => patients.ContainsKey(v.PatientId)).Select(v =>
        {
            var p = patients[v.PatientId];
            return new LapsedPatient(p.Id, p.Mrn, p.GivenName + " " + p.FamilyName, v.Last, v.Count, ShareService.WhatsAppNumber(p.Phone) is not null, consenting.Contains(p.Id));
        }).ToList();
        await db.AppendAuditAsync(new AuditRecord("clinicos.recalls.lapsed.viewed", "clinic", null,
            Details: new Dictionary<string, object?> { ["months"] = months, ["patients"] = result.Count }), ct).ConfigureAwait(false);
        return ClinicResult<IReadOnlyList<LapsedPatient>>.Ok(result);
    }
}
