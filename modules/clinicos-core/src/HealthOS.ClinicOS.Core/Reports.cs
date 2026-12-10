using System.Globalization;
using System.Text;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

/// <summary>Clinic activity and billing figures, counted from the records on request (aggregates only, no clinical details).</summary>
public sealed class ClinicReports(ClinicDbContext db, ISettingsReader settings, IBrandProfileProvider brand, TimeProvider clock)
{
    public const string Permission = "clinicos.reports.read";

    public async Task<ClinicResult<ClinicSummaryDto>> SummaryAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var end = to ?? DateOnly.FromDateTime(now.UtcDateTime);
        var start = from ?? end.AddDays(-29);
        if (start > end || end.DayNumber - start.DayNumber > 366)
        {
            return ClinicResult<ClinicSummaryDto>.Invalid("Choose a period of at most one year.");
        }

        var a = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var b = new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var appointments = await db.Appointments.AsNoTracking().Where(x => x.StartsAt >= a && x.StartsAt < b)
            .GroupBy(x => x.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var dayAgo = now.AddHours(-24);
        var currency = (await settings.GetAsync(BillingService.CurrencySetting, null, ct).ConfigureAwait(false)).Value.GetString() ?? "INR";
        var issued = db.Invoices.AsNoTracking().Where(i => i.Status == "issued" && i.Currency == currency);
        var owed = await issued.SumAsync(i => i.TotalMinor - i.CreditedMinor, ct).ConfigureAwait(false);
        var paidNet = await db.Payments.AsNoTracking().Where(p => issued.Any(i => i.Id == p.InvoiceId)).SumAsync(p => p.AmountMinor, ct).ConfigureAwait(false)
                      - await db.CreditNotes.AsNoTracking().Where(c => issued.Any(i => i.Id == c.InvoiceId)).SumAsync(c => c.RefundMinor, ct).ConfigureAwait(false);

        return ClinicResult<ClinicSummaryDto>.Ok(new ClinicSummaryDto(start, end,
            await db.Patients.CountAsync(p => p.CreatedAt >= a && p.CreatedAt < b, ct).ConfigureAwait(false),
            appointments.Values.Sum(),
            appointments.GetValueOrDefault("completed"), appointments.GetValueOrDefault("cancelled"), appointments.GetValueOrDefault("no-show"),
            await db.Encounters.CountAsync(e => e.StartedAt >= a && e.StartedAt < b, ct).ConfigureAwait(false),
            await db.Notes.CountAsync(n => n.Status == "draft" && n.CreatedAt < dayAgo, ct).ConfigureAwait(false),
            await db.FollowUps.CountAsync(f => f.Status == "open", ct).ConfigureAwait(false),
            await db.FollowUps.CountAsync(f => f.Status == "open" && f.DueOn < today, ct).ConfigureAwait(false),
            currency,
            await issued.Where(i => i.IssuedAt >= a && i.IssuedAt < b).SumAsync(i => i.TotalMinor, ct).ConfigureAwait(false),
            await db.Payments.AsNoTracking().Where(p => p.ReceivedAt >= a && p.ReceivedAt < b && db.Invoices.Any(i => i.Id == p.InvoiceId && i.Currency == currency))
                .SumAsync(p => p.AmountMinor, ct).ConfigureAwait(false),
            owed - paidNet));
    }

    /// <summary>Money received and refunded on one day (the clinic's local day), by payment method — the day-close sheet.</summary>
    public async Task<CashDaySummary> CashDayAsync(DateOnly? day, CancellationToken ct)
    {
        var (from, to, tz, d) = await DayBoundsAsync(day, ct).ConfigureAwait(false);
        var currency = (await settings.GetAsync(BillingService.CurrencySetting, null, ct).ConfigureAwait(false)).Value.GetString() ?? "INR";
        var payments = await db.Payments.AsNoTracking().Where(p => p.ReceivedAt >= from && p.ReceivedAt < to)
            .GroupBy(p => p.Method).Select(g => new { Method = g.Key, Sum = g.Sum(p => p.AmountMinor), Count = g.Count() }).ToListAsync(ct).ConfigureAwait(false);
        var refunds = await db.CreditNotes.AsNoTracking().Where(c => c.CreatedAt >= from && c.CreatedAt < to && c.RefundMinor > 0)
            .GroupBy(c => c.RefundMethod!).Select(g => new { Method = g.Key, Sum = g.Sum(c => c.RefundMinor) }).ToListAsync(ct).ConfigureAwait(false);
        var notes = await db.CreditNotes.AsNoTracking().CountAsync(c => c.CreatedAt >= from && c.CreatedAt < to, ct).ConfigureAwait(false);
        var methods = BillingService.Methods
            .Select(m => new CashMethodTotal(m, payments.FirstOrDefault(p => p.Method == m)?.Sum ?? 0, refunds.FirstOrDefault(r => r.Method == m)?.Sum ?? 0, payments.FirstOrDefault(p => p.Method == m)?.Count ?? 0))
            .Where(m => m.ReceivedMinor > 0 || m.RefundedMinor > 0).ToList();
        var received = methods.Sum(m => m.ReceivedMinor);
        var refunded = methods.Sum(m => m.RefundedMinor);
        return new CashDaySummary(d, tz, currency, methods, received, refunded, received - refunded, payments.Sum(p => p.Count), notes);
    }

    /// <summary>
    /// Invoices and credit notes in a period as CSV for the accountant: taxable value and tax split as CGST/SGST (same state)
    /// or IGST (other state). Spreadsheet formula characters are neutralised.
    /// </summary>
    public async Task<string?> AccountsCsvAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var (a, _, tz, start) = await DayBoundsAsync(from ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(-30), ct).ConfigureAwait(false);
        var (_, b, _, end) = await DayBoundsAsync(to ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime), ct).ConfigureAwait(false);
        if (start > end || end.DayNumber - start.DayNumber > 366)
        {
            return null;
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(tz);
        var invoices = await (from i in db.Invoices.AsNoTracking()
                              join p in db.Patients on i.PatientId equals p.Id
                              where i.Status != "draft" && i.IssuedAt >= a && i.IssuedAt < b
                              orderby i.IssuedAt
                              select new { i, p.Mrn, Taxable = db.InvoiceLines.Where(l => l.InvoiceId == i.Id).Sum(l => l.AmountMinor - l.DiscountMinor),
                                  Tax = db.InvoiceLines.Where(l => l.InvoiceId == i.Id).Sum(l => l.TaxMinor) }).ToListAsync(ct).ConfigureAwait(false);
        var notes = await (from c in db.CreditNotes.AsNoTracking()
                           join i in db.Invoices on c.InvoiceId equals i.Id
                           join p in db.Patients on i.PatientId equals p.Id
                           where c.CreatedAt >= a && c.CreatedAt < b
                           orderby c.CreatedAt
                           select new { c, i.Number, i.InterState, i.Currency, p.Mrn }).ToListAsync(ct).ConfigureAwait(false);

        var sb = new StringBuilder("Type,Number,Date,Patient ID,Reference,Status,Currency,Taxable,CGST,SGST,IGST,Total,Refund\r\n");
        void Row(params string[] cells) => sb.AppendJoin(',', cells.Select(Cell)).Append("\r\n");
        string Day(DateTimeOffset t) => TimeZoneInfo.ConvertTime(t, zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        static string M(long minor) => (minor / 100m).ToString("0.00", CultureInfo.InvariantCulture);
        (string Cgst, string Sgst, string Igst) Split(long tax, bool inter) => inter ? ("0.00", "0.00", M(tax)) : (M(tax / 2), M(tax - (tax / 2)), "0.00");

        foreach (var r in invoices)
        {
            var (cg, sg, ig) = Split(r.Tax, r.i.InterState);
            Row("invoice", r.i.Number, Day(r.i.IssuedAt!.Value), r.Mrn, "", r.i.Status, r.i.Currency, M(r.Taxable), cg, sg, ig, M(r.i.TotalMinor), "0.00");
        }

        foreach (var r in notes)
        {
            var (cg, sg, ig) = Split(r.c.TaxMinor, r.InterState);
            Row("credit-note", r.c.Number, Day(r.c.CreatedAt), r.Mrn, r.Number, "issued", r.Currency, M(-r.c.TaxableMinor), cg == "0.00" ? cg : "-" + cg,
                sg == "0.00" ? sg : "-" + sg, ig == "0.00" ? ig : "-" + ig, M(-r.c.TotalMinor), M(r.c.RefundMinor));
        }

        return sb.ToString();
    }

    internal static string Cell(string value)
    {
        var v = value.Length > 0 && "=+@\t\r".Contains(value[0], StringComparison.Ordinal) ? "'" + value : value;
        return v.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + v.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : v;
    }

    /// <summary>A local day in the clinic's time zone (from its brand profile) as a UTC range.</summary>
    internal async Task<(DateTimeOffset From, DateTimeOffset To, string TimeZone, DateOnly Day)> DayBoundsAsync(DateOnly? day, CancellationToken ct)
    {
        var tz = (await brand.GetAsync(ct).ConfigureAwait(false)).Profile.TimeZone;
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(tz, out var z) ? z : TimeZoneInfo.Utc;
        var d = day ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
        var startLocal = d.ToDateTime(TimeOnly.MinValue);
        var from = new DateTimeOffset(startLocal, zone.GetUtcOffset(startLocal));
        var endLocal = d.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var to = new DateTimeOffset(endLocal, zone.GetUtcOffset(endLocal));
        return (from.ToUniversalTime(), to.ToUniversalTime(), zone.Id, d);
    }
}
