using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed class InvoiceInstalment
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid InvoiceId { get; set; }
    public int Position { get; set; }
    public DateOnly DueOn { get; set; }
    public long AmountMinor { get; set; }
    public string? Label { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
}

public sealed record InstalmentRequest(DateOnly DueOn, long AmountMinor, string? Label);

public sealed record SetInstalmentsRequest(IReadOnlyList<InstalmentRequest> Items);

/// <summary>One instalment with what has been paid towards it (payments settle instalments in date order).</summary>
public sealed record InstalmentDto(Guid Id, int Position, DateOnly DueOn, long AmountMinor, string? Label, long PaidMinor, string Status);

public sealed record InstalmentPlanDto(Guid InvoiceId, string Number, string Currency, long PayableMinor, long SettledMinor, IReadOnlyList<InstalmentDto> Instalments);

/// <summary>An instalment due soon or overdue, for the follow-up list.</summary>
public sealed record DueInstalment(Guid InvoiceId, string Number, Guid PatientId, string PatientName, string Mrn, DateOnly DueOn, long RemainingMinor, string Currency, string? Label, bool Overdue);

/// <summary>
/// Staged payments: a schedule of due dates and amounts for an issued invoice (an implant paid in three parts, braces paid
/// monthly). The schedule adds up to the amount payable (total less credit notes). Payments are recorded as usual on the
/// invoice; they settle instalments in date order, so each instalment's status always follows the money actually received.
/// </summary>
public sealed class InstalmentService(ClinicDbContext db, BillingService billing, IRequestContext ctx, TimeProvider clock)
{
    public async Task<ClinicResult<InstalmentPlanDto>> GetAsync(Guid invoiceId, CancellationToken ct)
    {
        if (await billing.GetAsync(invoiceId, ct).ConfigureAwait(false) is not { } inv)
        {
            return ClinicResult<InstalmentPlanDto>.NotFound("Invoice");
        }

        var rows = await db.Set<InvoiceInstalment>().AsNoTracking().Where(x => x.InvoiceId == invoiceId).OrderBy(x => x.Position).ToListAsync(ct).ConfigureAwait(false);
        return ClinicResult<InstalmentPlanDto>.Ok(Plan(inv, rows));
    }

    public async Task<ClinicResult<InstalmentPlanDto>> SetAsync(Guid invoiceId, SetInstalmentsRequest req, CancellationToken ct)
    {
        if (await billing.GetAsync(invoiceId, ct).ConfigureAwait(false) is not { } inv)
        {
            return ClinicResult<InstalmentPlanDto>.NotFound("Invoice");
        }

        if (inv.Status != "issued")
        {
            return ClinicResult<InstalmentPlanDto>.Fail(ClinicProblems.Conflict, "Issue the invoice before planning instalments.");
        }

        var items = req.Items ?? [];
        var payable = inv.TotalMinor - inv.CreditedMinor;
        if (items.Count is < 2 or > 36)
        {
            return ClinicResult<InstalmentPlanDto>.Invalid("Plan between 2 and 36 instalments.");
        }

        if (items.Any(i => i.AmountMinor <= 0) || items.Any(i => i.Label is { Length: > 60 }))
        {
            return ClinicResult<InstalmentPlanDto>.Invalid("Every instalment needs an amount above zero; labels are limited to 60 characters.");
        }

        if (items.Zip(items.Skip(1)).Any(p => p.Second.DueOn < p.First.DueOn))
        {
            return ClinicResult<InstalmentPlanDto>.Invalid("List the instalments in date order.");
        }

        if (items.Sum(i => i.AmountMinor) != payable)
        {
            return ClinicResult<InstalmentPlanDto>.Invalid($"The instalments must add up to the amount payable on the invoice ({HealthOS.Platform.Documents.Money.Format(payable, inv.Currency)}).");
        }

        var now = clock.GetUtcNow();
        db.Set<InvoiceInstalment>().RemoveRange(await db.Set<InvoiceInstalment>().Where(x => x.InvoiceId == invoiceId).ToListAsync(ct).ConfigureAwait(false));
        var rows = items.Select((i, n) => new InvoiceInstalment
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, InvoiceId = invoiceId, Position = n + 1, DueOn = i.DueOn, AmountMinor = i.AmountMinor,
            Label = string.IsNullOrWhiteSpace(i.Label) ? null : i.Label.Trim(), CreatedAt = now, CreatedBy = ctx.UserId!.Value,
        }).ToList();
        db.Set<InvoiceInstalment>().AddRange(rows);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.invoice.instalments.planned", "invoice", invoiceId.ToString(),
            Details: new Dictionary<string, object?> { ["instalments"] = rows.Count }), ct).ConfigureAwait(false);
        return ClinicResult<InstalmentPlanDto>.Ok(Plan(inv, rows));
    }

    public async Task<ClinicResult<bool>> ClearAsync(Guid invoiceId, CancellationToken ct)
    {
        var rows = await db.Set<InvoiceInstalment>().Where(x => x.InvoiceId == invoiceId).ToListAsync(ct).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return ClinicResult<bool>.NotFound("Instalment plan");
        }

        db.Set<InvoiceInstalment>().RemoveRange(rows);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.invoice.instalments.cleared", "invoice", invoiceId.ToString()), ct).ConfigureAwait(false);
        return ClinicResult<bool>.Ok(true);
    }

    /// <summary>Instalments not yet fully paid that are overdue or due within <paramref name="days"/> days.</summary>
    public async Task<IReadOnlyList<DueInstalment>> DueAsync(int days, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var until = today.AddDays(Math.Clamp(days, 0, 90));
        var invoiceIds = await db.Set<InvoiceInstalment>().AsNoTracking().Where(x => x.DueOn <= until).Select(x => x.InvoiceId).Distinct().Take(500).ToListAsync(ct).ConfigureAwait(false);
        var result = new List<DueInstalment>();
        foreach (var id in invoiceIds)
        {
            if (await billing.GetAsync(id, ct).ConfigureAwait(false) is not { Status: "issued" } inv)
            {
                continue;
            }

            var rows = await db.Set<InvoiceInstalment>().AsNoTracking().Where(x => x.InvoiceId == id).OrderBy(x => x.Position).ToListAsync(ct).ConfigureAwait(false);
            foreach (var i in Plan(inv, rows).Instalments.Where(i => i.Status != "paid" && i.DueOn <= until))
            {
                result.Add(new DueInstalment(id, inv.Number, inv.PatientId, inv.PatientName, inv.Mrn, i.DueOn, i.AmountMinor - i.PaidMinor, inv.Currency, i.Label, i.DueOn < today));
            }
        }

        return result.OrderBy(d => d.DueOn).ToList();
    }

    private InstalmentPlanDto Plan(InvoiceDto inv, IReadOnlyList<InvoiceInstalment> rows)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var payable = inv.TotalMinor - inv.CreditedMinor;
        var settled = Math.Max(0, payable - inv.BalanceMinor);
        var left = settled;
        var list = new List<InstalmentDto>(rows.Count);
        foreach (var r in rows)
        {
            var paid = Math.Min(left, r.AmountMinor);
            left -= paid;
            var status = paid >= r.AmountMinor ? "paid" : r.DueOn < today ? "overdue" : paid > 0 ? "part-paid" : "due";
            list.Add(new InstalmentDto(r.Id, r.Position, r.DueOn, r.AmountMinor, r.Label, paid, status));
        }

        return new InstalmentPlanDto(inv.Id, inv.Number, inv.Currency, payable, settled, list);
    }
}
