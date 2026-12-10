using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

/// <summary>One line of the patient register: who the patient is and where they stand (visits, follow-ups, money).</summary>
public sealed record PatientRegisterRow(
    Guid Id, string Mrn, string GivenName, string FamilyName, DateOnly DateOfBirth, string Sex, string? Phone, DateTimeOffset RegisteredAt,
    DateTimeOffset? LastVisitAt, DateTimeOffset? NextAppointmentAt, int OpenFollowUps, int OverdueFollowUps, long BalanceMinor,
    bool TreatmentConsent, int ActiveAllergies, bool HasPhoto);

public sealed record PatientRegisterPage(int Total, int Page, int PageSize, IReadOnlyDictionary<string, int> Counts, IReadOnlyList<PatientRegisterRow> Items);

/// <summary>
/// The patient register: every registered patient, page by page, with search, quick filters (dues, open follow-ups,
/// upcoming visit, not seen for six months, new this month) and sorting. Filtering, counting and paging happen in the
/// database; the per-patient figures are worked out only for the page shown. Merged duplicates count towards the record
/// they were merged into. Each page viewed is audited (counts only, never names or search text).
/// </summary>
public sealed class PatientRegisterService(ClinicDbContext db, TimeProvider clock)
{
    public static readonly IReadOnlyList<string> Filters = ["all", "due", "follow-ups", "upcoming", "lapsed", "new"];
    public static readonly IReadOnlyList<string> Sorts = ["name", "recent", "mrn", "last-visit"];

    public async Task<ClinicResult<PatientRegisterPage>> PageAsync(string? q, string? filter, string? sort, int? page, int? pageSize, CancellationToken ct)
    {
        filter = string.IsNullOrEmpty(filter) ? "all" : filter;
        sort = string.IsNullOrEmpty(sort) ? "name" : sort;
        if (!Filters.Contains(filter) || !Sorts.Contains(sort))
        {
            return ClinicResult<PatientRegisterPage>.Invalid($"Filter must be one of {string.Join(", ", Filters)}; sort one of {string.Join(", ", Sorts)}.");
        }

        var size = Math.Clamp(pageSize ?? 25, 10, 100);
        var number = Math.Max(1, page ?? 1);
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var lapsedBefore = now.AddMonths(-6);
        var newSince = now.AddDays(-30);

        // Who each row belongs to: a merged duplicate's records count for the record it was merged into.
        IQueryable<Guid> Owners<T>(IQueryable<T> rows, System.Linq.Expressions.Expression<Func<T, Guid>> patientId) =>
            rows.Select(patientId).Join(db.Patients, id => id, p => p.Id, (_, p) => p.MergedIntoId ?? p.Id);

        var due = Owners(db.Invoices.Where(i => i.Status == "issued"
            && i.TotalMinor - i.CreditedMinor - db.Payments.Where(x => x.InvoiceId == i.Id).Sum(x => x.AmountMinor)
               + db.CreditNotes.Where(c => c.InvoiceId == i.Id).Sum(c => c.RefundMinor) > 0), i => i.PatientId);
        var followUps = Owners(db.FollowUps.Where(f => f.Status == "open"), f => f.PatientId);
        var upcoming = Owners(db.Appointments.Where(a => a.Status == "booked" && a.StartsAt >= now), a => a.PatientId);
        var seen = Owners(db.Encounters, e => e.PatientId);
        var seenRecently = Owners(db.Encounters.Where(e => e.StartedAt >= lapsedBefore), e => e.PatientId);

        var all = db.Patients.AsNoTracking().Where(p => p.MergedIntoId == null);
        var text = q?.Trim() ?? "";
        if (text.Length >= 2)
        {
            all = PatientService.Matching(all, text);
        }

        // Balances need every issued invoice's payments and credit notes: work them out once per request, not once per query.
        var dueIds = await due.Distinct().ToListAsync(ct).ConfigureAwait(false);

        IQueryable<Patient> Filtered(string f) => f switch
        {
            "due" => all.Where(p => dueIds.Contains(p.Id)),
            "follow-ups" => all.Where(p => followUps.Contains(p.Id)),
            "upcoming" => all.Where(p => upcoming.Contains(p.Id)),
            "lapsed" => all.Where(p => seen.Contains(p.Id) && !seenRecently.Contains(p.Id)),
            "new" => all.Where(p => p.CreatedAt >= newSince),
            _ => all,
        };

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var f in Filters)
        {
            counts[f] = await Filtered(f).CountAsync(ct).ConfigureAwait(false);
        }

        var selected = Filtered(filter);
        selected = sort switch
        {
            "recent" => selected.OrderByDescending(p => p.CreatedAt).ThenBy(p => p.Mrn),
            "mrn" => selected.OrderBy(p => p.Mrn),
            "last-visit" => selected.OrderByDescending(p => db.Encounters.Where(e => e.PatientId == p.Id).Max(e => (DateTimeOffset?)e.StartedAt)).ThenBy(p => p.Mrn),
            _ => selected.OrderBy(p => p.FamilyName).ThenBy(p => p.GivenName).ThenBy(p => p.Mrn),
        };
        var rows = await selected.Skip((number - 1) * size).Take(size)
            .Select(p => new { p.Id, p.Mrn, p.GivenName, p.FamilyName, p.DateOfBirth, p.Sex, p.Phone, p.CreatedAt }).ToListAsync(ct).ConfigureAwait(false);

        // Members of each shown record: itself plus duplicates merged into it (also through earlier merges).
        var ids = rows.Select(r => r.Id).ToList();
        var root = ids.ToDictionary(id => id, id => id);
        var frontier = ids;
        for (var depth = 0; depth < 20 && frontier.Count > 0; depth++)
        {
            var current = frontier;
            var children = await db.Patients.AsNoTracking().Where(p => p.MergedIntoId != null && current.Contains(p.MergedIntoId.Value))
                .Select(p => new { p.Id, Parent = p.MergedIntoId!.Value }).ToListAsync(ct).ConfigureAwait(false);
            foreach (var c in children)
            {
                root[c.Id] = root[c.Parent];
            }

            frontier = children.Select(c => c.Id).ToList();
        }

        var members = root.Keys.ToList();
        var lastVisit = (await db.Encounters.AsNoTracking().Where(e => members.Contains(e.PatientId))
                .GroupBy(e => e.PatientId).Select(g => new { g.Key, At = g.Max(e => e.StartedAt) }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => root[x.Key]).ToDictionary(g => g.Key, g => g.Max(x => x.At));
        var nextVisit = (await db.Appointments.AsNoTracking().Where(a => members.Contains(a.PatientId) && a.Status == "booked" && a.StartsAt >= now)
                .GroupBy(a => a.PatientId).Select(g => new { g.Key, At = g.Min(a => a.StartsAt) }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => root[x.Key]).ToDictionary(g => g.Key, g => g.Min(x => x.At));
        var open = (await db.FollowUps.AsNoTracking().Where(f => members.Contains(f.PatientId) && f.Status == "open")
                .Select(f => new { f.PatientId, f.DueOn }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => root[x.PatientId]).ToDictionary(g => g.Key, g => (Open: g.Count(), Overdue: g.Count(x => x.DueOn < today)));
        var balances = (await db.Invoices.AsNoTracking().Where(i => members.Contains(i.PatientId) && i.Status == "issued")
                .Select(i => new
                {
                    i.PatientId,
                    Balance = i.TotalMinor - i.CreditedMinor - db.Payments.Where(x => x.InvoiceId == i.Id).Sum(x => x.AmountMinor)
                              + db.CreditNotes.Where(c => c.InvoiceId == i.Id).Sum(c => c.RefundMinor),
                }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => root[x.PatientId]).ToDictionary(g => g.Key, g => g.Sum(x => Math.Max(0, x.Balance)));
        var consent = (await db.Consents.AsNoTracking().Where(c => members.Contains(c.PatientId) && c.Kind == ConsentKinds.Treatment && c.Status == "granted")
                .Select(c => c.PatientId).ToListAsync(ct).ConfigureAwait(false)).Select(id => root[id]).ToHashSet();
        var allergies = (await db.Allergies.AsNoTracking().Where(a => members.Contains(a.PatientId) && a.Status == "active")
                .Select(a => a.PatientId).ToListAsync(ct).ConfigureAwait(false)).GroupBy(id => root[id]).ToDictionary(g => g.Key, g => g.Count());
        var photos = (await db.Set<PatientPhoto>().AsNoTracking().Where(p => ids.Contains(p.PatientId)).Select(p => p.PatientId).ToListAsync(ct).ConfigureAwait(false)).ToHashSet();

        var items = rows.Select(r => new PatientRegisterRow(r.Id, r.Mrn, r.GivenName, r.FamilyName, r.DateOfBirth, r.Sex, r.Phone, r.CreatedAt,
            lastVisit.TryGetValue(r.Id, out var lv) ? lv : null, nextVisit.TryGetValue(r.Id, out var nv) ? nv : null,
            open.TryGetValue(r.Id, out var f) ? f.Open : 0, open.TryGetValue(r.Id, out var f2) ? f2.Overdue : 0,
            balances.GetValueOrDefault(r.Id), consent.Contains(r.Id), allergies.GetValueOrDefault(r.Id), photos.Contains(r.Id))).ToList();

        await db.AppendAuditAsync(new AuditRecord("clinicos.patients.listed", "patient", null,
            Details: new Dictionary<string, object?> { ["filter"] = filter, ["page"] = number, ["results"] = items.Count, ["searched"] = text.Length >= 2 }), ct).ConfigureAwait(false);
        return ClinicResult<PatientRegisterPage>.Ok(new PatientRegisterPage(counts[filter], number, size, counts, items));
    }
}
