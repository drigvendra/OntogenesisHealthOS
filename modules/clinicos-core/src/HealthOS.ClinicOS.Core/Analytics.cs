using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed record DayFigures(DateOnly Day, long InvoicedMinor, long CollectedMinor, int NewPatients, int Appointments, int Visits);

public sealed record MethodFigures(string Method, long CollectedMinor, int Payments);

public sealed record TreatmentFigures(string Treatment, int Quantity, long AmountMinor);

public sealed record PractitionerFigures(Guid PractitionerId, string Name, int Visits, int Appointments, long InvoicedMinor);

public sealed record AgeingBucket(string Bucket, int Invoices, long OutstandingMinor);

public sealed record ClinicAnalytics(
    DateOnly From, DateOnly To, string TimeZone, string Currency,
    long InvoicedMinor, long CollectedMinor, long DiscountMinor, long TaxMinor, int NewPatients, int Appointments, int Visits,
    int Completed, int Cancelled, int NoShows, decimal NoShowPercent, long OutstandingMinor,
    IReadOnlyList<DayFigures> Days, IReadOnlyList<MethodFigures> Methods, IReadOnlyList<TreatmentFigures> Treatments,
    IReadOnlyList<PractitionerFigures> Practitioners, IReadOnlyDictionary<string, int> AppointmentStatuses, IReadOnlyList<AgeingBucket> Ageing);

/// <summary>
/// Figures for the clinic's reports page over a period of local days (at most a year): money invoiced and collected per day and
/// by payment method, top treatments, work by practitioner, appointment outcomes and outstanding balances by age. Aggregates
/// only; patients appear only as counts.
/// </summary>
public sealed class ClinicAnalyticsService(ClinicDbContext db, ISettingsReader settings, IBrandProfileProvider brand, TimeProvider clock)
{
    public async Task<ClinicResult<ClinicAnalytics>> GetAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var tz = (await brand.GetAsync(ct).ConfigureAwait(false)).Profile.TimeZone;
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(tz, out var z) ? z : TimeZoneInfo.Utc;
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var end = to ?? today;
        var start = from ?? end.AddDays(-29);
        if (start > end || end.DayNumber - start.DayNumber > 366)
        {
            return ClinicResult<ClinicAnalytics>.Invalid("Choose a period of at most one year.");
        }

        DateTimeOffset Bound(DateOnly d)
        {
            var local = d.ToDateTime(TimeOnly.MinValue);
            return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
        }

        DateOnly Local(DateTimeOffset t) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(t, zone).DateTime);
        var a = Bound(start);
        var b = Bound(end.AddDays(1));
        var currency = (await settings.GetAsync(BillingService.CurrencySetting, null, ct).ConfigureAwait(false)).Value.GetString() ?? "INR";

        var invoices = await db.Invoices.AsNoTracking().Where(i => i.Status != "draft" && i.Status != "void" && i.Currency == currency && i.IssuedAt >= a && i.IssuedAt < b)
            .Select(i => new { i.Id, i.IssuedAt, i.TotalMinor, i.EncounterId }).ToListAsync(ct).ConfigureAwait(false);
        var invoiceIds = invoices.Select(i => i.Id).ToList();
        var lines = await db.InvoiceLines.AsNoTracking().Where(l => invoiceIds.Contains(l.InvoiceId))
            .Select(l => new { l.Description, l.Quantity, l.AmountMinor, l.DiscountMinor, l.TaxMinor }).ToListAsync(ct).ConfigureAwait(false);
        var payments = await (from p in db.Payments.AsNoTracking()
                              join i in db.Invoices on p.InvoiceId equals i.Id
                              where p.ReceivedAt >= a && p.ReceivedAt < b && i.Currency == currency
                              select new { p.ReceivedAt, p.AmountMinor, p.Method }).ToListAsync(ct).ConfigureAwait(false);
        var refunds = await (from c in db.CreditNotes.AsNoTracking()
                             join i in db.Invoices on c.InvoiceId equals i.Id
                             where c.CreatedAt >= a && c.CreatedAt < b && c.RefundMinor > 0 && i.Currency == currency
                             select new { c.CreatedAt, c.RefundMinor, c.RefundMethod }).ToListAsync(ct).ConfigureAwait(false);
        var patients = await db.Patients.AsNoTracking().Where(p => p.CreatedAt >= a && p.CreatedAt < b && p.MergedIntoId == null)
            .Select(p => p.CreatedAt).ToListAsync(ct).ConfigureAwait(false);
        var appointments = await db.Appointments.AsNoTracking().Where(x => x.StartsAt >= a && x.StartsAt < b)
            .Select(x => new { x.StartsAt, x.Status, x.PractitionerId }).ToListAsync(ct).ConfigureAwait(false);
        var encounters = await db.Encounters.AsNoTracking().Where(e => e.StartedAt >= a && e.StartedAt < b)
            .Select(e => new { e.Id, e.StartedAt, e.PractitionerId }).ToListAsync(ct).ConfigureAwait(false);
        var practitioners = await db.Practitioners.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct).ConfigureAwait(false);

        var days = new List<DayFigures>();
        var invByDay = invoices.GroupBy(i => Local(i.IssuedAt!.Value)).ToDictionary(g => g.Key, g => g.Sum(i => i.TotalMinor));
        var payByDay = payments.GroupBy(p => Local(p.ReceivedAt)).ToDictionary(g => g.Key, g => g.Sum(p => p.AmountMinor));
        var refByDay = refunds.GroupBy(r => Local(r.CreatedAt)).ToDictionary(g => g.Key, g => g.Sum(r => r.RefundMinor));
        var patByDay = patients.GroupBy(Local).ToDictionary(g => g.Key, g => g.Count());
        var apptByDay = appointments.GroupBy(x => Local(x.StartsAt)).ToDictionary(g => g.Key, g => g.Count());
        var visByDay = encounters.GroupBy(e => Local(e.StartedAt)).ToDictionary(g => g.Key, g => g.Count());
        for (var d = start; d <= end; d = d.AddDays(1))
        {
            days.Add(new DayFigures(d, invByDay.GetValueOrDefault(d), payByDay.GetValueOrDefault(d) - refByDay.GetValueOrDefault(d), patByDay.GetValueOrDefault(d),
                apptByDay.GetValueOrDefault(d), visByDay.GetValueOrDefault(d)));
        }

        var methods = BillingService.Methods
            .Select(m => new MethodFigures(m,
                payments.Where(p => p.Method == m).Sum(p => p.AmountMinor) - refunds.Where(r => r.RefundMethod == m).Sum(r => r.RefundMinor),
                payments.Count(p => p.Method == m)))
            .Where(m => m.CollectedMinor != 0 || m.Payments > 0).OrderByDescending(m => m.CollectedMinor).ToList();
        var treatments = lines.GroupBy(l => l.Description.Trim())
            .Select(g => new TreatmentFigures(g.Key, g.Sum(l => l.Quantity), g.Sum(l => l.AmountMinor - l.DiscountMinor)))
            .OrderByDescending(t => t.AmountMinor).ThenByDescending(t => t.Quantity).Take(15).ToList();

        var encounterPractitioner = encounters.ToDictionary(e => e.Id, e => e.PractitionerId);
        var byPractitioner = practitioners.Keys
            .Select(id => new PractitionerFigures(id, practitioners[id], encounters.Count(e => e.PractitionerId == id), appointments.Count(x => x.PractitionerId == id),
                invoices.Where(i => i.EncounterId is { } eid && encounterPractitioner.GetValueOrDefault(eid) == id).Sum(i => i.TotalMinor)))
            .Where(p => p.Visits > 0 || p.Appointments > 0 || p.InvoicedMinor > 0).OrderByDescending(p => p.Visits).ToList();

        var statuses = appointments.GroupBy(x => x.Status).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var completed = statuses.GetValueOrDefault("completed");
        var noShows = statuses.GetValueOrDefault("no-show");
        var settled = completed + noShows + statuses.GetValueOrDefault("checked-in");

        // Outstanding balances by age (all issued invoices, not only this period): total − credited − paid + refunded.
        var open = await db.Invoices.AsNoTracking().Where(i => i.Status == "issued" && i.Currency == currency)
            .Select(i => new
            {
                i.IssuedAt,
                Balance = i.TotalMinor - i.CreditedMinor
                          - (db.Payments.Where(p => p.InvoiceId == i.Id).Sum(p => (long?)p.AmountMinor) ?? 0)
                          + (db.CreditNotes.Where(c => c.InvoiceId == i.Id).Sum(c => (long?)c.RefundMinor) ?? 0),
            })
            .ToListAsync(ct).ConfigureAwait(false);
        string Bucket(DateTimeOffset issued) => (today.DayNumber - Local(issued).DayNumber) switch
        {
            <= 30 => "0-30",
            <= 60 => "31-60",
            <= 90 => "61-90",
            _ => "90+",
        };
        var owing = open.Where(i => i.Balance > 0).ToList();
        var ageing = new[] { "0-30", "31-60", "61-90", "90+" }
            .Select(k => new AgeingBucket(k, owing.Count(i => Bucket(i.IssuedAt!.Value) == k), owing.Where(i => Bucket(i.IssuedAt!.Value) == k).Sum(i => i.Balance))).ToList();

        return ClinicResult<ClinicAnalytics>.Ok(new ClinicAnalytics(start, end, zone.Id, currency,
            invoices.Sum(i => i.TotalMinor), days.Sum(d => d.CollectedMinor), lines.Sum(l => l.DiscountMinor), lines.Sum(l => l.TaxMinor),
            patients.Count, appointments.Count, encounters.Count, completed, statuses.GetValueOrDefault("cancelled"), noShows,
            settled == 0 ? 0 : Math.Round(100m * noShows / settled, 1), owing.Sum(i => i.Balance),
            days, methods, treatments, byPractitioner, statuses, ageing));
    }
}
