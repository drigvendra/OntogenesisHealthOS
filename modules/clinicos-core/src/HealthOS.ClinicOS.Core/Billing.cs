using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HealthOS.ClinicOS.Core;

public sealed record InvoiceLineRequest(string Description, int Quantity, long UnitPriceMinor);

public sealed record CreateInvoiceRequest(Guid PatientId, Guid? EncounterId, IReadOnlyList<InvoiceLineRequest>? Lines);

public sealed record VoidInvoiceRequest(string Reason);

public sealed record PaymentRequest(long AmountMinor, string Method, string? Reference);

/// <summary>
/// Basic billing: draft invoice → issue (total frozen) → payments with numbered receipts. Amounts are integers in the
/// currency's minor unit. The database guarantees the rules too: lines only on drafts, issued totals equal their lines and
/// never change, payments only on issued invoices and never above the balance, payments are append-only.
/// </summary>
public sealed class BillingService(ClinicDbContext db, ClinicNames names, ISettingsReader settings, IRequestContext ctx, TimeProvider clock)
{
    public const string Permission = "clinicos.billing.manage";
    public const string CurrencySetting = "clinicos.billing.currency";
    public static readonly string[] Methods = ["cash", "card", "upi", "bank-transfer", "other"];

    public async Task<ClinicResult<InvoiceDto>> CreateAsync(CreateInvoiceRequest req, CancellationToken ct)
    {
        if (!await db.Patients.AnyAsync(p => p.Id == req.PatientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<InvoiceDto>.NotFound("Patient");
        }

        if (req.EncounterId is { } eid && !await db.Encounters.AnyAsync(e => e.Id == eid && e.PatientId == req.PatientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<InvoiceDto>.Invalid("The encounter does not belong to this patient.");
        }

        var lines = req.Lines ?? [];
        if (lines.Count > 100 || lines.Any(l => ValidateLine(l) is not null))
        {
            return ClinicResult<InvoiceDto>.Invalid(lines.Select(ValidateLine).FirstOrDefault(p => p is not null) ?? "At most 100 lines.");
        }

        var now = clock.GetUtcNow();
        var currency = (await settings.GetAsync(CurrencySetting, null, ct).ConfigureAwait(false)).Value.GetString() ?? "INR";
        Invoice? invoice = null;
        await ClinicDb.RetryOnNumberClashAsync(db,
            async () =>
            {
                invoice = new Invoice
                {
                    Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, Number = await ClinicDb.NextNumberAsync(db.Invoices.Select(i => i.Number), "INV", ct).ConfigureAwait(false),
                    PatientId = req.PatientId, EncounterId = req.EncounterId, Currency = currency, Status = "draft", CreatedAt = now, CreatedBy = ctx.UserId!.Value,
                };
                db.Invoices.Add(invoice);
                var position = 0;
                foreach (var l in lines)
                {
                    db.InvoiceLines.Add(NewLine(invoice, l, ++position));
                }
            },
            () => db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.invoice.created", "patient", req.PatientId.ToString(),
                Details: new Dictionary<string, object?> { ["invoiceId"] = invoice!.Id, ["number"] = invoice.Number }), ct)).ConfigureAwait(false);
        return ClinicResult<InvoiceDto>.Ok((await GetAsync(invoice!.Id, ct).ConfigureAwait(false))!);
    }

    public async Task<ClinicResult<InvoiceDto>> AddLineAsync(Guid id, InvoiceLineRequest req, CancellationToken ct)
    {
        if (ValidateLine(req) is { } problem)
        {
            return ClinicResult<InvoiceDto>.Invalid(problem);
        }

        if (await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct).ConfigureAwait(false) is not { } invoice)
        {
            return ClinicResult<InvoiceDto>.NotFound("Invoice");
        }

        if (invoice.Status != "draft")
        {
            return ClinicResult<InvoiceDto>.Fail(ClinicProblems.Conflict, "Lines can only be added to a draft invoice.");
        }

        var next = await db.InvoiceLines.Where(l => l.InvoiceId == id).Select(l => (int?)l.Position).MaxAsync(ct).ConfigureAwait(false) ?? 0;
        db.InvoiceLines.Add(NewLine(invoice, req, next + 1));
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.invoice.line-added", "patient", invoice.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["invoiceId"] = invoice.Id }), ct).ConfigureAwait(false);
        return ClinicResult<InvoiceDto>.Ok((await GetAsync(id, ct).ConfigureAwait(false))!);
    }

    public async Task<ClinicResult<InvoiceDto>> IssueAsync(Guid id, CancellationToken ct)
    {
        if (await db.Invoices.SingleOrDefaultAsync(i => i.Id == id, ct).ConfigureAwait(false) is not { } invoice)
        {
            return ClinicResult<InvoiceDto>.NotFound("Invoice");
        }

        if (invoice.Status != "draft")
        {
            return ClinicResult<InvoiceDto>.Fail(ClinicProblems.Conflict, "Only a draft invoice can be issued.");
        }

        var total = await db.InvoiceLines.Where(l => l.InvoiceId == id).SumAsync(l => l.AmountMinor, ct).ConfigureAwait(false);
        if (total <= 0)
        {
            return ClinicResult<InvoiceDto>.Fail(ClinicProblems.Conflict, "Add at least one charged line before issuing.");
        }

        invoice.Status = "issued";
        invoice.TotalMinor = total;
        invoice.IssuedAt = clock.GetUtcNow();
        invoice.IssuedBy = ctx.UserId!.Value;
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.invoice.issued", "patient", invoice.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["invoiceId"] = invoice.Id, ["number"] = invoice.Number, ["totalMinor"] = total, ["currency"] = invoice.Currency }), ct).ConfigureAwait(false);
        return ClinicResult<InvoiceDto>.Ok((await GetAsync(id, ct).ConfigureAwait(false))!);
    }

    public async Task<ClinicResult<InvoiceDto>> VoidAsync(Guid id, VoidInvoiceRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Length > 500)
        {
            return ClinicResult<InvoiceDto>.Invalid("Give the reason for voiding (up to 500 characters).");
        }

        if (await db.Invoices.SingleOrDefaultAsync(i => i.Id == id, ct).ConfigureAwait(false) is not { } invoice)
        {
            return ClinicResult<InvoiceDto>.NotFound("Invoice");
        }

        if (invoice.Status == "void" || await db.Payments.AnyAsync(p => p.InvoiceId == id, ct).ConfigureAwait(false))
        {
            return ClinicResult<InvoiceDto>.Fail(ClinicProblems.Conflict, "Void invoices and invoices with payments cannot be voided.");
        }

        // A voided draft keeps its number, so the sequence has no gaps.
        var now = clock.GetUtcNow();
        invoice.Status = "void";
        invoice.VoidedAt = now;
        invoice.VoidedBy = ctx.UserId!.Value;
        invoice.VoidReason = req.Reason.Trim();
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.invoice.voided", "patient", invoice.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["invoiceId"] = invoice.Id, ["number"] = invoice.Number }), ct).ConfigureAwait(false);
        return ClinicResult<InvoiceDto>.Ok((await GetAsync(id, ct).ConfigureAwait(false))!);
    }

    public async Task<ClinicResult<ReceiptDto>> PayAsync(Guid id, PaymentRequest req, CancellationToken ct)
    {
        if (req.AmountMinor <= 0 || !Methods.Contains(req.Method) || req.Reference?.Length > 100)
        {
            return ClinicResult<ReceiptDto>.Invalid($"Give a positive amount and a method ({string.Join(", ", Methods)}); the reference is limited to 100 characters.");
        }

        if (await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct).ConfigureAwait(false) is not { } invoice)
        {
            return ClinicResult<ReceiptDto>.NotFound("Invoice");
        }

        if (invoice.Status != "issued")
        {
            return ClinicResult<ReceiptDto>.Fail(ClinicProblems.Conflict, "Payments can only be recorded on an issued invoice.");
        }

        var paid = await db.Payments.Where(p => p.InvoiceId == id).SumAsync(p => p.AmountMinor, ct).ConfigureAwait(false);
        if (paid + req.AmountMinor > invoice.TotalMinor)
        {
            return ClinicResult<ReceiptDto>.Fail(ClinicProblems.Conflict, "The payment is more than the outstanding balance.");
        }

        var now = clock.GetUtcNow();
        Payment? payment = null;
        try
        {
            await ClinicDb.RetryOnNumberClashAsync(db,
                async () =>
                {
                    payment = new Payment
                    {
                        Id = Guid.CreateVersion7(now), TenantId = invoice.TenantId, InvoiceId = id,
                        ReceiptNumber = await ClinicDb.NextNumberAsync(db.Payments.Select(p => p.ReceiptNumber), "RCT", ct).ConfigureAwait(false),
                        AmountMinor = req.AmountMinor, Method = req.Method, Reference = string.IsNullOrWhiteSpace(req.Reference) ? null : req.Reference.Trim(),
                        ReceivedAt = now, ReceivedBy = ctx.UserId!.Value,
                    };
                    db.Payments.Add(payment);
                },
                () => db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.payment.received", "patient", invoice.PatientId.ToString(),
                    Details: new Dictionary<string, object?> { ["invoiceId"] = id, ["receipt"] = payment!.ReceiptNumber, ["amountMinor"] = req.AmountMinor }), ct)).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.Is(ex, PostgresErrorCodes.CheckViolation))
        {
            // Another payment was recorded at the same moment and the database refused to exceed the balance.
            return ClinicResult<ReceiptDto>.Fail(ClinicProblems.Conflict, "The payment is more than the outstanding balance.");
        }

        return ClinicResult<ReceiptDto>.Ok((await ReceiptAsync(id, payment!.Id, ct).ConfigureAwait(false))!);
    }

    public async Task<ReceiptDto?> ReceiptAsync(Guid invoiceId, Guid paymentId, CancellationToken ct)
    {
        if (await GetAsync(invoiceId, ct).ConfigureAwait(false) is not { } invoice || invoice.Payments.FirstOrDefault(p => p.Id == paymentId) is not { } payment)
        {
            return null;
        }

        var before = await db.Payments.AsNoTracking().Where(p => p.InvoiceId == invoiceId && p.ReceivedAt <= payment.ReceivedAt).SumAsync(p => p.AmountMinor, ct).ConfigureAwait(false);
        return new ReceiptDto(payment.Id, payment.ReceiptNumber, invoice.Number, invoice.PatientName, invoice.Mrn, invoice.Currency, payment.AmountMinor, payment.Method, payment.Reference,
            payment.ReceivedAt, payment.ReceivedByName, invoice.TotalMinor, invoice.TotalMinor - before, invoice.Lines);
    }

    public async Task<InvoiceDto?> GetAsync(Guid id, CancellationToken ct)
    {
        var row = await (from inv in db.Invoices.AsNoTracking()
                         join pat in db.Patients on inv.PatientId equals pat.Id
                         where inv.Id == id
                         select new { i = inv, Name = pat.GivenName + " " + pat.FamilyName, pat.Mrn }).SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var lines = await db.InvoiceLines.AsNoTracking().Where(l => l.InvoiceId == id).OrderBy(l => l.Position).ThenBy(l => l.Id)
            .Select(l => new InvoiceLineDto(l.Id, l.Description, l.Quantity, l.UnitPriceMinor, l.AmountMinor)).ToListAsync(ct).ConfigureAwait(false);
        var payments = new List<PaymentDto>();
        foreach (var p in await db.Payments.AsNoTracking().Where(p => p.InvoiceId == id).OrderBy(p => p.ReceivedAt).ToListAsync(ct).ConfigureAwait(false))
        {
            payments.Add(new PaymentDto(p.Id, p.ReceiptNumber, p.AmountMinor, p.Method, p.Reference, p.ReceivedAt, await names.NameAsync(p.ReceivedBy, ct).ConfigureAwait(false)));
        }

        var i = row.i;
        var total = i.Status == "draft" ? lines.Sum(l => l.AmountMinor) : i.TotalMinor;
        var paid = payments.Sum(p => p.AmountMinor);
        return new InvoiceDto(i.Id, i.Number, i.PatientId, row.Name, row.Mrn, i.EncounterId, i.Currency, i.Status, total, paid,
            i.Status == "issued" ? total - paid : 0, i.CreatedAt, i.IssuedAt, i.VoidedAt, i.VoidReason, lines, payments);
    }

    public async Task<IReadOnlyList<InvoiceSummary>> ListAsync(string? status, Guid? patientId, CancellationToken ct)
    {
        var q = db.Invoices.AsNoTracking();
        if (!string.IsNullOrEmpty(status)) { q = q.Where(i => i.Status == status); }
        if (patientId is { } pid) { q = q.Where(i => i.PatientId == pid); }
        return await (from i in q
                      join p in db.Patients on i.PatientId equals p.Id
                      orderby i.CreatedAt descending
                      let total = i.Status == "draft" ? db.InvoiceLines.Where(l => l.InvoiceId == i.Id).Sum(l => l.AmountMinor) : i.TotalMinor
                      let paid = db.Payments.Where(x => x.InvoiceId == i.Id).Sum(x => x.AmountMinor)
                      select new InvoiceSummary(i.Id, i.Number, i.PatientId, p.GivenName + " " + p.FamilyName, p.Mrn, i.Currency, i.Status, total, paid,
                          i.Status == "issued" ? total - paid : 0, i.CreatedAt))
            .Take(500).ToListAsync(ct).ConfigureAwait(false);
    }

    private static InvoiceLine NewLine(Invoice invoice, InvoiceLineRequest l, int position) => new()
    {
        Position = position,
        Id = Guid.CreateVersion7(), TenantId = invoice.TenantId, InvoiceId = invoice.Id, Description = l.Description.Trim(), Quantity = l.Quantity,
        UnitPriceMinor = l.UnitPriceMinor, AmountMinor = l.Quantity * l.UnitPriceMinor,
    };

    private static string? ValidateLine(InvoiceLineRequest l) =>
        string.IsNullOrWhiteSpace(l.Description) || l.Description.Length > 200 ? "Each line needs a description (up to 200 characters)."
        : l.Quantity is < 1 or > 10000 ? "Quantity must be between 1 and 10,000."
        : l.UnitPriceMinor is < 0 or > 100_000_000_000 ? "The unit price is out of range."
        : null;
}
