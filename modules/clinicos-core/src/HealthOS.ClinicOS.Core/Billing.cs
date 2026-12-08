using System.Security.Claims;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HealthOS.ClinicOS.Core;

/// <summary>
/// An invoice line. With <see cref="PriceItemId"/> the price list supplies whatever is left out (description, price, tax rate,
/// SAC code). Discounts need <c>clinicos.billing.discount</c> and a reason. Tax rates are basis points (1800 = 18%).
/// </summary>
public sealed record InvoiceLineRequest(
    string? Description, int Quantity, long? UnitPriceMinor, Guid? PriceItemId = null, long? DiscountMinor = null, string? DiscountReason = null,
    int? TaxRateBp = null, string? SacCode = null);

public sealed record CreateInvoiceRequest(Guid PatientId, Guid? EncounterId, IReadOnlyList<InvoiceLineRequest>? Lines, bool? InterState = null);

public sealed record VoidInvoiceRequest(string Reason);

public sealed record PaymentRequest(long AmountMinor, string Method, string? Reference);

public sealed record InvoiceOptionsRequest(bool InterState);

public sealed record CreditNoteLineRequest(Guid InvoiceLineId, long TaxableMinor);

public sealed record CreditNoteRequest(string Reason, IReadOnlyList<CreditNoteLineRequest> Lines, long? RefundMinor, string? RefundMethod);

/// <summary>
/// Billing: draft invoice → issue (total frozen) → payments with numbered receipts; credit notes (with optional refund)
/// instead of editing issued invoices. Amounts are integers in the currency's minor unit; tax is rounded half away from
/// zero per line. The clinic's tax mode (<c>clinicos.billing.taxMode</c>: none or gst) and its rates are configuration —
/// HealthOS does not decide what is taxable. The database enforces the same rules (lines only on drafts, totals frozen,
/// payments and refunds never above what is owed or paid, credits never above the total, payments append-only).
/// </summary>
public sealed class BillingService(ClinicDbContext db, ClinicNames names, ISettingsReader settings, IPermissionEvaluator permissions, IRequestContext ctx, TimeProvider clock)
{
    public const string Permission = "clinicos.billing.manage";
    public const string DiscountPermission = "clinicos.billing.discount";
    public const string CurrencySetting = "clinicos.billing.currency";
    public const string TaxModeSetting = "clinicos.billing.taxMode";
    public static readonly string[] Methods = ["cash", "card", "upi", "bank-transfer", "other"];

    public static long Tax(long taxable, int rateBp) => (long)Math.Round(taxable * rateBp / 10000m, MidpointRounding.AwayFromZero);

    public async Task<ClinicResult<InvoiceDto>> CreateAsync(CreateInvoiceRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!await db.Patients.AnyAsync(p => p.Id == req.PatientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<InvoiceDto>.NotFound("Patient");
        }

        if (await PatientGroups.IsMergedAsync(db, req.PatientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<InvoiceDto>.Fail(ClinicProblems.PatientMerged, PatientGroups.MergedMessage);
        }

        if (req.EncounterId is { } eid && !await db.Encounters.AnyAsync(e => e.Id == eid && e.PatientId == req.PatientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<InvoiceDto>.Invalid("The encounter does not belong to this patient.");
        }

        var taxMode = await TaxModeAsync(ct).ConfigureAwait(false);
        var resolved = new List<InvoiceLine>();
        foreach (var l in req.Lines ?? [])
        {
            var (line, problem) = await ResolveAsync(l, taxMode, user, ct).ConfigureAwait(false);
            if (problem is not null)
            {
                return ClinicResult<InvoiceDto>.Invalid(problem);
            }

            resolved.Add(line!);
        }

        if (resolved.Count > 100)
        {
            return ClinicResult<InvoiceDto>.Invalid("At most 100 lines.");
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
                    PatientId = req.PatientId, EncounterId = req.EncounterId, Currency = currency, Status = "draft", TaxMode = taxMode, InterState = req.InterState == true,
                    CreatedAt = now, CreatedBy = ctx.UserId!.Value,
                };
                db.Invoices.Add(invoice);
                var position = 0;
                foreach (var line in resolved)
                {
                    db.InvoiceLines.Add(Attach(line, invoice, ++position));
                }
            },
            () => db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.invoice.created", "patient", req.PatientId.ToString(),
                Details: new Dictionary<string, object?> { ["invoiceId"] = invoice!.Id, ["number"] = invoice.Number, ["taxMode"] = taxMode }), ct)).ConfigureAwait(false);
        return ClinicResult<InvoiceDto>.Ok((await GetAsync(invoice!.Id, ct).ConfigureAwait(false))!);
    }

    public async Task<ClinicResult<InvoiceDto>> AddLineAsync(Guid id, InvoiceLineRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct).ConfigureAwait(false) is not { } invoice)
        {
            return ClinicResult<InvoiceDto>.NotFound("Invoice");
        }

        if (invoice.Status != "draft")
        {
            return ClinicResult<InvoiceDto>.Fail(ClinicProblems.Conflict, "Lines can only be added to a draft invoice.");
        }

        var (line, problem) = await ResolveAsync(req, invoice.TaxMode, user, ct).ConfigureAwait(false);
        if (problem is not null)
        {
            return ClinicResult<InvoiceDto>.Invalid(problem);
        }

        var next = await db.InvoiceLines.Where(l => l.InvoiceId == id).Select(l => (int?)l.Position).MaxAsync(ct).ConfigureAwait(false) ?? 0;
        db.InvoiceLines.Add(Attach(line!, invoice, next + 1));
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.invoice.line-added", "patient", invoice.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["invoiceId"] = invoice.Id, ["discountMinor"] = line!.DiscountMinor }), ct).ConfigureAwait(false);
        return ClinicResult<InvoiceDto>.Ok((await GetAsync(id, ct).ConfigureAwait(false))!);
    }

    public async Task<ClinicResult<InvoiceDto>> RemoveLineAsync(Guid id, Guid lineId, CancellationToken ct)
    {
        if (await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct).ConfigureAwait(false) is not { Status: "draft" } invoice)
        {
            return ClinicResult<InvoiceDto>.Fail(ClinicProblems.Conflict, "Lines can only be removed from a draft invoice.");
        }

        if (await db.InvoiceLines.SingleOrDefaultAsync(l => l.Id == lineId && l.InvoiceId == id, ct).ConfigureAwait(false) is not { } line)
        {
            return ClinicResult<InvoiceDto>.NotFound("Invoice line");
        }

        db.InvoiceLines.Remove(line);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.invoice.line-removed", "patient", invoice.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["invoiceId"] = id }), ct).ConfigureAwait(false);
        return ClinicResult<InvoiceDto>.Ok((await GetAsync(id, ct).ConfigureAwait(false))!);
    }

    public async Task<ClinicResult<InvoiceDto>> SetOptionsAsync(Guid id, InvoiceOptionsRequest req, CancellationToken ct)
    {
        if (await db.Invoices.SingleOrDefaultAsync(i => i.Id == id, ct).ConfigureAwait(false) is not { } invoice)
        {
            return ClinicResult<InvoiceDto>.NotFound("Invoice");
        }

        if (invoice.Status != "draft")
        {
            return ClinicResult<InvoiceDto>.Fail(ClinicProblems.Conflict, "Only a draft invoice can be changed.");
        }

        invoice.InterState = req.InterState;
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.invoice.options-changed", "patient", invoice.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["invoiceId"] = id, ["interState"] = req.InterState }), ct).ConfigureAwait(false);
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

        var total = await db.InvoiceLines.Where(l => l.InvoiceId == id).SumAsync(l => l.AmountMinor - l.DiscountMinor + l.TaxMinor, ct).ConfigureAwait(false);
        if (total <= 0)
        {
            return ClinicResult<InvoiceDto>.Fail(ClinicProblems.Conflict, "Add at least one charged line before issuing.");
        }

        (invoice.Status, invoice.TotalMinor, invoice.IssuedAt, invoice.IssuedBy) = ("issued", total, clock.GetUtcNow(), ctx.UserId!.Value);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.invoice.issued", "patient", invoice.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["invoiceId"] = invoice.Id, ["number"] = invoice.Number, ["totalMinor"] = total, ["currency"] = invoice.Currency, ["taxMode"] = invoice.TaxMode }), ct).ConfigureAwait(false);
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

        if (invoice.Status == "void" || invoice.CreditedMinor > 0 || await db.Payments.AnyAsync(p => p.InvoiceId == id, ct).ConfigureAwait(false))
        {
            return ClinicResult<InvoiceDto>.Fail(ClinicProblems.Conflict, "Void invoices and invoices with payments or credit notes cannot be voided; issue a credit note instead.");
        }

        // A voided draft keeps its number, so the sequence has no gaps.
        var now = clock.GetUtcNow();
        (invoice.Status, invoice.VoidedAt, invoice.VoidedBy, invoice.VoidReason) = ("void", now, ctx.UserId!.Value, req.Reason.Trim());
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

        if (await GetAsync(id, ct).ConfigureAwait(false) is not { } invoice)
        {
            return ClinicResult<ReceiptDto>.NotFound("Invoice");
        }

        if (invoice.Status != "issued")
        {
            return ClinicResult<ReceiptDto>.Fail(ClinicProblems.Conflict, "Payments can only be recorded on an issued invoice.");
        }

        if (req.AmountMinor > invoice.BalanceMinor)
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
                        Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, InvoiceId = id,
                        ReceiptNumber = await ClinicDb.NextNumberAsync(db.Payments.Select(p => p.ReceiptNumber), "RCT", ct).ConfigureAwait(false),
                        AmountMinor = req.AmountMinor, Method = req.Method, Reference = string.IsNullOrWhiteSpace(req.Reference) ? null : req.Reference.Trim(),
                        ReceivedAt = now, ReceivedBy = ctx.UserId!.Value,
                    };
                    db.Payments.Add(payment);
                },
                () => db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.payment.received", "patient", invoice.PatientId.ToString(),
                    Details: new Dictionary<string, object?> { ["invoiceId"] = id, ["receipt"] = payment!.ReceiptNumber, ["amountMinor"] = req.AmountMinor, ["method"] = req.Method }), ct)).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.Is(ex, PostgresErrorCodes.CheckViolation))
        {
            // Another payment was recorded at the same moment and the database refused to exceed the balance.
            return ClinicResult<ReceiptDto>.Fail(ClinicProblems.Conflict, "The payment is more than the outstanding balance.");
        }

        return ClinicResult<ReceiptDto>.Ok((await ReceiptAsync(id, payment!.Id, ct).ConfigureAwait(false))!);
    }

    /// <summary>Issues a credit note against an issued invoice (per line, taxable amount after discount), optionally recording a refund.</summary>
    public async Task<ClinicResult<InvoiceDto>> CreditAsync(Guid id, CreditNoteRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Length > 500 || req.Lines is not { Count: > 0 }
            || (req.RefundMinor is > 0 && !Methods.Contains(req.RefundMethod ?? "")) || req.RefundMinor < 0)
        {
            return ClinicResult<InvoiceDto>.Invalid("Give the reason (up to 500 characters), at least one line, and a refund method if money is returned.");
        }

        if (await GetAsync(id, ct).ConfigureAwait(false) is not { } invoice)
        {
            return ClinicResult<InvoiceDto>.NotFound("Invoice");
        }

        if (invoice.Status != "issued")
        {
            return ClinicResult<InvoiceDto>.Fail(ClinicProblems.Conflict, "Credit notes are issued against issued invoices only.");
        }

        var lines = new List<(InvoiceLineDto Line, long Taxable, long Tax)>();
        foreach (var r in req.Lines)
        {
            if (invoice.Lines.FirstOrDefault(l => l.Id == r.InvoiceLineId) is not { } line)
            {
                return ClinicResult<InvoiceDto>.Invalid("A credited line does not belong to this invoice.");
            }

            var remaining = line.TaxableMinor - line.CreditedTaxableMinor - lines.Where(x => x.Line.Id == line.Id).Sum(x => x.Taxable);
            if (r.TaxableMinor <= 0 || r.TaxableMinor > remaining)
            {
                return ClinicResult<InvoiceDto>.Invalid($"“{line.Description}”: credit between 0.01 and the {remaining / 100m:0.00} still creditable.");
            }

            lines.Add((line, r.TaxableMinor, invoice.TaxMode == "gst" ? Tax(r.TaxableMinor, line.TaxRateBp) : 0));
        }

        var taxable = lines.Sum(l => l.Taxable);
        var tax = lines.Sum(l => l.Tax);
        var refund = req.RefundMinor ?? 0;
        if (refund > taxable + tax || refund > invoice.PaidMinor - invoice.RefundedMinor)
        {
            return ClinicResult<InvoiceDto>.Invalid("A refund cannot exceed the credit or what the patient has paid (less earlier refunds).");
        }

        var now = clock.GetUtcNow();
        var strategy = db.Database.CreateExecutionStrategy();
        try
        {
            await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                var note = new CreditNote
                {
                    Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, Number = await ClinicDb.NextNumberAsync(db.CreditNotes.Select(c => c.Number), "CN", ct).ConfigureAwait(false),
                    InvoiceId = id, Reason = req.Reason.Trim(), TaxableMinor = taxable, TaxMinor = tax, TotalMinor = taxable + tax, RefundMinor = refund,
                    RefundMethod = refund > 0 ? req.RefundMethod : null, CreatedAt = now, CreatedBy = ctx.UserId!.Value,
                };
                db.CreditNotes.Add(note);
                foreach (var (line, lineTaxable, lineTax) in lines)
                {
                    db.CreditNoteLines.Add(new CreditNoteLine
                    {
                        Id = Guid.CreateVersion7(now), TenantId = note.TenantId, CreditNoteId = note.Id, InvoiceLineId = line.Id, TaxableMinor = lineTaxable, TaxMinor = lineTax,
                    });
                }

                // The credit note goes in first: its database check reads the invoice's credited total before this credit.
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                var inv = await db.Invoices.SingleAsync(i => i.Id == id, ct).ConfigureAwait(false);
                inv.CreditedMinor += note.TotalMinor;
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                await db.AppendAuditAsync(new AuditRecord("clinicos.credit-note.issued", "patient", invoice.PatientId.ToString(),
                    Details: new Dictionary<string, object?> { ["invoiceId"] = id, ["creditNote"] = note.Number, ["totalMinor"] = note.TotalMinor, ["refundMinor"] = refund }), ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.Is(ex, PostgresErrorCodes.CheckViolation) || ClinicDb.IsUnique(ex))
        {
            db.ChangeTracker.Clear();
            return ClinicResult<InvoiceDto>.Fail(ClinicProblems.Conflict, "The invoice changed at the same time (another credit note or payment). Reload and try again.");
        }

        return ClinicResult<InvoiceDto>.Ok((await GetAsync(id, ct).ConfigureAwait(false))!);
    }

    public async Task<ReceiptDto?> ReceiptAsync(Guid invoiceId, Guid paymentId, CancellationToken ct)
    {
        if (await GetAsync(invoiceId, ct).ConfigureAwait(false) is not { } invoice || invoice.Payments.FirstOrDefault(p => p.Id == paymentId) is not { } payment)
        {
            return null;
        }

        var before = await db.Payments.AsNoTracking().Where(p => p.InvoiceId == invoiceId && p.ReceivedAt <= payment.ReceivedAt).SumAsync(p => p.AmountMinor, ct).ConfigureAwait(false);
        return new ReceiptDto(payment.Id, payment.ReceiptNumber, invoice.Number, invoice.PatientName, invoice.Mrn, invoice.Currency, payment.AmountMinor, payment.Method, payment.Reference,
            payment.ReceivedAt, payment.ReceivedByName, invoice.TotalMinor, invoice.TotalMinor - invoice.CreditedMinor - before, invoice.Lines);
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

        var credited = (await (from cl in db.CreditNoteLines.AsNoTracking()
                               join cn in db.CreditNotes on cl.CreditNoteId equals cn.Id
                               where cn.InvoiceId == id
                               select new { cl.InvoiceLineId, cl.TaxableMinor }).ToListAsync(ct).ConfigureAwait(false))
            .GroupBy(x => x.InvoiceLineId).ToDictionary(g => g.Key, g => g.Sum(x => x.TaxableMinor));
        var lines = (await db.InvoiceLines.AsNoTracking().Where(l => l.InvoiceId == id).OrderBy(l => l.Position).ThenBy(l => l.Id).ToListAsync(ct).ConfigureAwait(false))
            .Select(l => new InvoiceLineDto(l.Id, l.Description, l.Quantity, l.UnitPriceMinor, l.AmountMinor, l.DiscountMinor, l.DiscountReason, l.TaxRateBp, l.TaxMinor, l.SacCode,
                l.AmountMinor - l.DiscountMinor, l.AmountMinor - l.DiscountMinor + l.TaxMinor, credited.GetValueOrDefault(l.Id))).ToList();
        var payments = new List<PaymentDto>();
        foreach (var p in await db.Payments.AsNoTracking().Where(p => p.InvoiceId == id).OrderBy(p => p.ReceivedAt).ToListAsync(ct).ConfigureAwait(false))
        {
            payments.Add(new PaymentDto(p.Id, p.ReceiptNumber, p.AmountMinor, p.Method, p.Reference, p.ReceivedAt, await names.NameAsync(p.ReceivedBy, ct).ConfigureAwait(false)));
        }

        var notes = new List<CreditNoteDto>();
        foreach (var n in await db.CreditNotes.AsNoTracking().Where(c => c.InvoiceId == id).OrderBy(c => c.CreatedAt).ToListAsync(ct).ConfigureAwait(false))
        {
            notes.Add(new CreditNoteDto(n.Id, n.Number, n.Reason, n.TaxableMinor, n.TaxMinor, n.TotalMinor, n.RefundMinor, n.RefundMethod, n.CreatedAt,
                await names.NameAsync(n.CreatedBy, ct).ConfigureAwait(false)));
        }

        var i = row.i;
        var total = i.Status == "draft" ? lines.Sum(l => l.TotalMinor) : i.TotalMinor;
        var paid = payments.Sum(p => p.AmountMinor);
        var refunded = notes.Sum(n => n.RefundMinor);
        return new InvoiceDto(i.Id, i.Number, i.PatientId, row.Name, row.Mrn, i.EncounterId, i.Currency, i.Status, total, paid,
            i.Status == "issued" ? total - i.CreditedMinor - paid + refunded : 0, i.CreatedAt, i.IssuedAt, i.VoidedAt, i.VoidReason, lines, payments,
            i.TaxMode, i.InterState, lines.Sum(l => l.AmountMinor), lines.Sum(l => l.DiscountMinor), lines.Sum(l => l.TaxableMinor), lines.Sum(l => l.TaxMinor),
            i.CreditedMinor, refunded, notes);
    }

    public async Task<IReadOnlyList<InvoiceSummary>> ListAsync(string? status, Guid? patientId, CancellationToken ct)
    {
        var q = db.Invoices.AsNoTracking();
        if (!string.IsNullOrEmpty(status)) { q = q.Where(i => i.Status == status); }
        if (patientId is { } pid) { var ids = await PatientGroups.IdsAsync(db, pid, ct).ConfigureAwait(false); q = q.Where(i => ids.Contains(i.PatientId)); }
        return await (from i in q
                      join p in db.Patients on i.PatientId equals p.Id
                      orderby i.CreatedAt descending
                      let total = i.Status == "draft" ? db.InvoiceLines.Where(l => l.InvoiceId == i.Id).Sum(l => l.AmountMinor - l.DiscountMinor + l.TaxMinor) : i.TotalMinor
                      let paid = db.Payments.Where(x => x.InvoiceId == i.Id).Sum(x => x.AmountMinor)
                      let refunded = db.CreditNotes.Where(c => c.InvoiceId == i.Id).Sum(c => c.RefundMinor)
                      select new InvoiceSummary(i.Id, i.Number, i.PatientId, p.GivenName + " " + p.FamilyName, p.Mrn, i.Currency, i.Status, total, paid,
                          i.Status == "issued" ? total - i.CreditedMinor - paid + refunded : 0, i.CreatedAt))
            .Take(500).ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<string> TaxModeAsync(CancellationToken ct) =>
        (await settings.GetAsync(TaxModeSetting, null, ct).ConfigureAwait(false)).Value.GetString() == "gst" ? "gst" : "none";

    /// <summary>Fills a line from the price list where values are left out, applies the discount rules and computes tax.</summary>
    private async Task<(InvoiceLine? Line, string? Problem)> ResolveAsync(InvoiceLineRequest l, string taxMode, ClaimsPrincipal user, CancellationToken ct)
    {
        PriceItem? item = null;
        if (l.PriceItemId is { } pid && (item = await db.PriceItems.AsNoTracking().SingleOrDefaultAsync(p => p.Id == pid, ct).ConfigureAwait(false)) is null)
        {
            return (null, "The price list item does not exist.");
        }

        var description = string.IsNullOrWhiteSpace(l.Description) ? item?.Name : l.Description.Trim();
        var price = l.UnitPriceMinor ?? item?.PriceMinor;
        var rate = taxMode == "gst" ? l.TaxRateBp ?? item?.TaxRateBp ?? 0 : 0;
        var sac = string.IsNullOrWhiteSpace(l.SacCode) ? item?.SacCode : l.SacCode.Trim();
        var discount = l.DiscountMinor ?? 0;
        if (string.IsNullOrWhiteSpace(description) || description.Length > 200)
        {
            return (null, "Each line needs a description (up to 200 characters).");
        }

        if (l.Quantity is < 1 or > 10000 || price is null or < 0 or > 100_000_000_000)
        {
            return (null, "Give a quantity between 1 and 10,000 and a price.");
        }

        if (rate is < 0 or > 5000 || (sac is not null && !System.Text.RegularExpressions.Regex.IsMatch(sac, "^[0-9]{4,8}$")))
        {
            return (null, "Tax rate must be between 0 and 50% and a SAC code 4 to 8 digits.");
        }

        var amount = l.Quantity * price.Value;
        if (discount < 0 || discount > amount)
        {
            return (null, "A discount cannot be negative or more than the line amount.");
        }

        if (discount > 0)
        {
            if (string.IsNullOrWhiteSpace(l.DiscountReason) || l.DiscountReason.Length > 300)
            {
                return (null, "Give the reason for the discount (up to 300 characters).");
            }

            if (!(await permissions.EvaluateAsync(user, DiscountPermission, ct).ConfigureAwait(false)).Granted)
            {
                return (null, "You do not have permission to give discounts.");
            }
        }

        return (new InvoiceLine
        {
            Description = description, Quantity = l.Quantity, UnitPriceMinor = price.Value, AmountMinor = amount, DiscountMinor = discount,
            DiscountReason = discount > 0 ? l.DiscountReason!.Trim() : null, TaxRateBp = rate, TaxMinor = Tax(amount - discount, rate), SacCode = sac, PriceItemId = item?.Id,
        }, null);
    }

    private static InvoiceLine Attach(InvoiceLine line, Invoice invoice, int position)
    {
        line.Id = Guid.CreateVersion7();
        line.TenantId = invoice.TenantId;
        line.InvoiceId = invoice.Id;
        line.Position = position;
        return line;
    }
}
