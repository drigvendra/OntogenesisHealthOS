using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

/// <summary>Clinic activity and billing figures for a period, counted from the records on request (aggregates only, no patient details).</summary>
public sealed class ClinicReports(ClinicDbContext db, ISettingsReader settings, TimeProvider clock)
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
            await issued.SumAsync(i => i.TotalMinor, ct).ConfigureAwait(false)
                - await db.Payments.AsNoTracking().Where(p => issued.Any(i => i.Id == p.InvoiceId)).SumAsync(p => p.AmountMinor, ct).ConfigureAwait(false)));
    }
}
