using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed record PriceItemRequest(string Code, string Name, string? Category, long PriceMinor, bool? Active, int? TaxRateBp = null, string? SacCode = null);

public sealed record EstimateLineRequest(Guid? PriceItemId, string? Description, int? Tooth, int Quantity, long? UnitPriceMinor);

public sealed record CreateEstimateRequest(Guid PatientId, Guid? EncounterId, IReadOnlyList<EstimateLineRequest>? Lines, int? ValidDays, string? Notes);

public sealed record UpdateEstimateRequest(IReadOnlyList<EstimateLineRequest> Lines, int? ValidDays, string? Notes);

public sealed record EstimateDecisionRequest(bool Accepted, string Method, string? Note);

/// <summary>
/// Clinic price list and treatment estimates. Lines take the price list's current price (or a stated price), are fixed when
/// the estimate is issued, and an accepted estimate converts once into a draft invoice with the same lines. The patient's
/// decision is recorded by staff with how it was given (no patient e-signature in this version).
/// </summary>
public sealed class EstimateService(ClinicDbContext db, ClinicNames names, ISettingsReader settings, IRequestContext ctx, TimeProvider clock)
{
    public const string Permission = BillingService.Permission;
    public const string ValiditySetting = "clinicos.estimates.validDays";
    public static readonly string[] Methods = ["in-person", "phone", "written", "other"];

    // ---------- price list ----------

    public async Task<IReadOnlyList<PriceItemDto>> PriceListAsync(bool includeInactive, CancellationToken ct) =>
        await db.PriceItems.AsNoTracking().Where(p => includeInactive || p.Active).OrderBy(p => p.Category).ThenBy(p => p.Name)
            .Select(p => new PriceItemDto(p.Id, p.Code, p.Name, p.Category, p.PriceMinor, p.Active, p.TaxRateBp, p.SacCode)).ToListAsync(ct).ConfigureAwait(false);

    public async Task<ClinicResult<PriceItemDto>> SavePriceItemAsync(Guid? id, PriceItemRequest req, CancellationToken ct)
    {
        var code = (req.Code ?? "").Trim().ToUpperInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(code, "^[A-Z0-9][A-Z0-9._-]{0,29}$") || string.IsNullOrWhiteSpace(req.Name) || req.Name.Length > 200
            || req.Category?.Length > 60 || req.PriceMinor is < 0 or > 100_000_000_000 || req.TaxRateBp is < 0 or > 5000
            || (!string.IsNullOrWhiteSpace(req.SacCode) && !System.Text.RegularExpressions.Regex.IsMatch(req.SacCode.Trim(), "^[0-9]{4,8}$")))
        {
            return ClinicResult<PriceItemDto>.Invalid("Give a code (letters, digits, . _ -), a name (up to 200 characters), an optional category, a price of zero or more, a tax rate of 0-50% and a SAC code of 4-8 digits if any.");
        }

        PriceItem item;
        if (id is { } existing)
        {
            if (await db.PriceItems.SingleOrDefaultAsync(p => p.Id == existing, ct).ConfigureAwait(false) is not { } found)
            {
                return ClinicResult<PriceItemDto>.NotFound("Price item");
            }

            item = found;
        }
        else
        {
            item = new PriceItem { Id = Guid.CreateVersion7(clock.GetUtcNow()), TenantId = ctx.TenantId!.Value, Code = code, Name = req.Name, Active = true };
            db.PriceItems.Add(item);
        }

        var oldPrice = id is null ? (long?)null : item.PriceMinor;
        (item.Code, item.Name, item.Category, item.PriceMinor, item.Active) = (code, req.Name.Trim(), string.IsNullOrWhiteSpace(req.Category) ? null : req.Category.Trim(), req.PriceMinor, req.Active ?? item.Active);
        (item.TaxRateBp, item.SacCode) = (req.TaxRateBp ?? item.TaxRateBp, string.IsNullOrWhiteSpace(req.SacCode) ? null : req.SacCode.Trim());
        (item.UpdatedAt, item.UpdatedBy) = (clock.GetUtcNow(), ctx.UserId!.Value);
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord(id is null ? "clinicos.price-item.created" : "clinicos.price-item.updated", "price-item", item.Id.ToString(),
                Details: new Dictionary<string, object?> { ["code"] = code, ["priceMinor"] = item.PriceMinor, ["previousPriceMinor"] = oldPrice, ["active"] = item.Active }), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.IsUnique(ex))
        {
            return ClinicResult<PriceItemDto>.Fail(ClinicProblems.Conflict, $"The code {code} is already used.");
        }

        return ClinicResult<PriceItemDto>.Ok(new PriceItemDto(item.Id, item.Code, item.Name, item.Category, item.PriceMinor, item.Active, item.TaxRateBp, item.SacCode));
    }

    // ---------- estimates ----------

    public async Task<ClinicResult<EstimateDto>> CreateAsync(CreateEstimateRequest req, CancellationToken ct)
    {
        if (!await db.Patients.AnyAsync(p => p.Id == req.PatientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<EstimateDto>.NotFound("Patient");
        }

        if (await PatientGroups.IsMergedAsync(db, req.PatientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<EstimateDto>.Fail(ClinicProblems.PatientMerged, PatientGroups.MergedMessage);
        }

        if (req.EncounterId is { } eid && !await db.Encounters.AnyAsync(e => e.Id == eid && e.PatientId == req.PatientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<EstimateDto>.Invalid("The encounter does not belong to this patient.");
        }

        var (lines, problem) = await ResolveLinesAsync(req.Lines ?? [], ct).ConfigureAwait(false);
        var valid = await ValidDaysAsync(req.ValidDays, ct).ConfigureAwait(false);
        if (problem is not null || valid is null || req.Notes?.Length > 1000)
        {
            return ClinicResult<EstimateDto>.Invalid(problem ?? (valid is null ? "An estimate is valid for 1 to 365 days." : "Notes are limited to 1000 characters."));
        }

        var now = clock.GetUtcNow();
        var currency = (await settings.GetAsync(BillingService.CurrencySetting, null, ct).ConfigureAwait(false)).Value.GetString() ?? "INR";
        Estimate? est = null;
        await ClinicDb.RetryOnNumberClashAsync(db,
            async () =>
            {
                est = new Estimate
                {
                    Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, Number = await ClinicDb.NextNumberAsync(db.Estimates.Select(e => e.Number), "EST", ct).ConfigureAwait(false),
                    PatientId = req.PatientId, EncounterId = req.EncounterId, Currency = currency, Status = "draft", ValidUntil = Today().AddDays(valid.Value),
                    Notes = Clean(req.Notes), CreatedAt = now, CreatedBy = ctx.UserId!.Value,
                };
                db.Estimates.Add(est);
                AddLines(est, lines);
            },
            () => db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.estimate.created", "patient", req.PatientId.ToString(),
                Details: new Dictionary<string, object?> { ["estimateId"] = est!.Id, ["number"] = est.Number }), ct)).ConfigureAwait(false);
        return ClinicResult<EstimateDto>.Ok((await GetAsync(est!.Id, ct).ConfigureAwait(false))!);
    }

    public async Task<ClinicResult<EstimateDto>> UpdateAsync(Guid id, UpdateEstimateRequest req, CancellationToken ct)
    {
        if (await db.Estimates.SingleOrDefaultAsync(e => e.Id == id, ct).ConfigureAwait(false) is not { } est)
        {
            return ClinicResult<EstimateDto>.NotFound("Estimate");
        }

        if (est.Status != "draft")
        {
            return ClinicResult<EstimateDto>.Fail(ClinicProblems.Conflict, "Only a draft estimate can be changed.");
        }

        var (lines, problem) = await ResolveLinesAsync(req.Lines ?? [], ct).ConfigureAwait(false);
        var valid = await ValidDaysAsync(req.ValidDays, ct).ConfigureAwait(false);
        if (problem is not null || valid is null || req.Notes?.Length > 1000)
        {
            return ClinicResult<EstimateDto>.Invalid(problem ?? (valid is null ? "An estimate is valid for 1 to 365 days." : "Notes are limited to 1000 characters."));
        }

        db.EstimateLines.RemoveRange(await db.EstimateLines.Where(l => l.EstimateId == id).ToListAsync(ct).ConfigureAwait(false));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        AddLines(est, lines);
        (est.ValidUntil, est.Notes) = (Today().AddDays(valid.Value), Clean(req.Notes));
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.estimate.updated", "patient", est.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["estimateId"] = est.Id, ["lines"] = lines.Count }), ct).ConfigureAwait(false);
        return ClinicResult<EstimateDto>.Ok((await GetAsync(id, ct).ConfigureAwait(false))!);
    }

    public async Task<ClinicResult<EstimateDto>> IssueAsync(Guid id, CancellationToken ct)
    {
        if (await db.Estimates.SingleOrDefaultAsync(e => e.Id == id, ct).ConfigureAwait(false) is not { } est)
        {
            return ClinicResult<EstimateDto>.NotFound("Estimate");
        }

        if (est.Status != "draft")
        {
            return ClinicResult<EstimateDto>.Fail(ClinicProblems.Conflict, "The estimate is already issued.");
        }

        var total = await db.EstimateLines.Where(l => l.EstimateId == id).SumAsync(l => l.AmountMinor, ct).ConfigureAwait(false);
        if (total <= 0)
        {
            return ClinicResult<EstimateDto>.Fail(ClinicProblems.Conflict, "Add at least one priced line before issuing.");
        }

        (est.Status, est.TotalMinor, est.IssuedAt, est.IssuedBy) = ("issued", total, clock.GetUtcNow(), ctx.UserId!.Value);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.estimate.issued", "patient", est.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["estimateId"] = est.Id, ["number"] = est.Number, ["totalMinor"] = total }), ct).ConfigureAwait(false);
        return ClinicResult<EstimateDto>.Ok((await GetAsync(id, ct).ConfigureAwait(false))!);
    }

    public async Task<ClinicResult<EstimateDto>> DecideAsync(Guid id, EstimateDecisionRequest req, CancellationToken ct)
    {
        if (!Methods.Contains(req.Method) || req.Note?.Length > 500)
        {
            return ClinicResult<EstimateDto>.Invalid($"Say how the patient decided ({string.Join(", ", Methods)}); the note is limited to 500 characters.");
        }

        if (await db.Estimates.SingleOrDefaultAsync(e => e.Id == id, ct).ConfigureAwait(false) is not { } est)
        {
            return ClinicResult<EstimateDto>.NotFound("Estimate");
        }

        if (est.Status != "issued")
        {
            return ClinicResult<EstimateDto>.Fail(ClinicProblems.Conflict, est.Status == "draft" ? "Issue the estimate first." : "The patient's decision is already recorded.");
        }

        if (req.Accepted && est.ValidUntil < Today())
        {
            return ClinicResult<EstimateDto>.Fail(ClinicProblems.Conflict, "The estimate has expired; prepare a new one.");
        }

        (est.Status, est.DecidedAt, est.DecidedBy, est.DecisionMethod, est.DecisionNote) =
            (req.Accepted ? "accepted" : "declined", clock.GetUtcNow(), ctx.UserId!.Value, req.Method, Clean(req.Note));
        await db.SaveChangesWithAuditAsync(new AuditRecord($"clinicos.estimate.{est.Status}", "patient", est.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["estimateId"] = est.Id, ["method"] = req.Method }), ct).ConfigureAwait(false);
        return ClinicResult<EstimateDto>.Ok((await GetAsync(id, ct).ConfigureAwait(false))!);
    }

    /// <summary>Creates a draft invoice with the accepted estimate's lines (once); prices are those the patient accepted.</summary>
    public async Task<ClinicResult<EstimateDto>> ConvertAsync(Guid id, CancellationToken ct)
    {
        if (await db.Estimates.SingleOrDefaultAsync(e => e.Id == id, ct).ConfigureAwait(false) is not { } est)
        {
            return ClinicResult<EstimateDto>.NotFound("Estimate");
        }

        if (est.Status != "accepted" || est.InvoiceId is not null)
        {
            return ClinicResult<EstimateDto>.Fail(ClinicProblems.Conflict, est.InvoiceId is null ? "Only an accepted estimate can be invoiced." : "This estimate has already been invoiced.");
        }

        var lines = await db.EstimateLines.AsNoTracking().Where(l => l.EstimateId == id).OrderBy(l => l.Position).ToListAsync(ct).ConfigureAwait(false);
        var itemIds = lines.Where(l => l.PriceItemId is not null).Select(l => l.PriceItemId!.Value).ToList();
        var items = await db.PriceItems.AsNoTracking().Where(p => itemIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        var taxMode = (await settings.GetAsync(BillingService.TaxModeSetting, null, ct).ConfigureAwait(false)).Value.GetString() == "gst" ? "gst" : "none";
        var now = clock.GetUtcNow();
        Invoice? invoice = null;
        await ClinicDb.RetryOnNumberClashAsync(db,
            async () =>
            {
                // An estimate made on a record that has since been merged is invoiced to the surviving record.
                var billTo = await PatientGroups.SurvivorAsync(db, est.PatientId, ct).ConfigureAwait(false);
                invoice = new Invoice
                {
                    Id = Guid.CreateVersion7(now), TenantId = est.TenantId, Number = await ClinicDb.NextNumberAsync(db.Invoices.Select(i => i.Number), "INV", ct).ConfigureAwait(false),
                    PatientId = billTo, EncounterId = billTo == est.PatientId ? est.EncounterId : null, Currency = est.Currency, Status = "draft", TaxMode = taxMode, CreatedAt = now, CreatedBy = ctx.UserId!.Value,
                };
                db.Invoices.Add(invoice);
                foreach (var l in lines)
                {
                    db.InvoiceLines.Add(new InvoiceLine
                    {
                        Id = Guid.CreateVersion7(now), TenantId = est.TenantId, InvoiceId = invoice.Id, Description = l.Tooth is { } t ? $"{l.Description} (tooth {t})" : l.Description,
                        Quantity = l.Quantity, UnitPriceMinor = l.UnitPriceMinor, AmountMinor = l.AmountMinor, Position = l.Position, PriceItemId = l.PriceItemId,
                        // The accepted price is kept; tax follows the clinic's current tax configuration for that treatment.
                        TaxRateBp = taxMode == "gst" && l.PriceItemId is { } p && items.TryGetValue(p, out var pi) ? pi.TaxRateBp : 0,
                        TaxMinor = taxMode == "gst" && l.PriceItemId is { } p2 && items.TryGetValue(p2, out var pi2) ? BillingService.Tax(l.AmountMinor, pi2.TaxRateBp) : 0,
                        SacCode = l.PriceItemId is { } p3 && items.TryGetValue(p3, out var pi3) ? pi3.SacCode : null,
                    });
                }

                // A retry clears tracked changes: re-attach the estimate so the link to the invoice is saved.
                if (db.Entry(est).State == EntityState.Detached)
                {
                    est.InvoiceId = null;
                    db.Estimates.Attach(est);
                }

                est.InvoiceId = invoice.Id;
            },
            () => db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.estimate.invoiced", "patient", est.PatientId.ToString(),
                Details: new Dictionary<string, object?> { ["estimateId"] = est.Id, ["invoiceId"] = invoice!.Id, ["invoiceNumber"] = invoice.Number }), ct)).ConfigureAwait(false);
        return ClinicResult<EstimateDto>.Ok((await GetAsync(id, ct).ConfigureAwait(false))!);
    }

    public async Task<EstimateDto?> GetAsync(Guid id, CancellationToken ct)
    {
        var row = await (from est in db.Estimates.AsNoTracking()
                         join pat in db.Patients on est.PatientId equals pat.Id
                         where est.Id == id
                         select new { e = est, Name = pat.GivenName + " " + pat.FamilyName, pat.Mrn, InvoiceNumber = db.Invoices.Where(i => i.Id == est.InvoiceId).Select(i => i.Number).FirstOrDefault() })
            .SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        var lines = await db.EstimateLines.AsNoTracking().Where(l => l.EstimateId == id).OrderBy(l => l.Position)
            .Select(l => new EstimateLineDto(l.Id, l.PriceItemId, l.Description, l.Tooth, l.Quantity, l.UnitPriceMinor, l.AmountMinor)).ToListAsync(ct).ConfigureAwait(false);
        var e = row.e;
        return new EstimateDto(e.Id, e.Number, e.PatientId, row.Name, row.Mrn, e.EncounterId, e.Currency, e.Status, e.Status == "issued" && e.ValidUntil < Today(),
            e.ValidUntil, e.Notes, e.Status == "draft" ? lines.Sum(l => l.AmountMinor) : e.TotalMinor, e.CreatedAt, e.IssuedAt, e.DecidedAt,
            await names.NameAsync(e.DecidedBy, ct).ConfigureAwait(false), e.DecisionMethod, e.DecisionNote, e.InvoiceId, row.InvoiceNumber, lines);
    }

    public async Task<IReadOnlyList<EstimateSummary>> ListAsync(string? status, Guid? patientId, CancellationToken ct)
    {
        var q = db.Estimates.AsNoTracking();
        if (!string.IsNullOrEmpty(status)) { q = q.Where(e => e.Status == status); }
        if (patientId is { } pid) { var ids = await PatientGroups.IdsAsync(db, pid, ct).ConfigureAwait(false); q = q.Where(e => ids.Contains(e.PatientId)); }
        var today = Today();
        return await (from e in q
                      join p in db.Patients on e.PatientId equals p.Id
                      orderby e.CreatedAt descending
                      select new EstimateSummary(e.Id, e.Number, e.PatientId, p.GivenName + " " + p.FamilyName, p.Mrn, e.Currency, e.Status, e.Status == "issued" && e.ValidUntil < today,
                          e.ValidUntil, e.Status == "draft" ? db.EstimateLines.Where(l => l.EstimateId == e.Id).Sum(l => l.AmountMinor) : e.TotalMinor, e.CreatedAt, e.InvoiceId))
            .Take(500).ToListAsync(ct).ConfigureAwait(false);
    }

    private sealed record ResolvedLine(Guid? PriceItemId, string Description, short? Tooth, int Quantity, long UnitPrice);

    private async Task<(List<ResolvedLine> Lines, string? Problem)> ResolveLinesAsync(IReadOnlyList<EstimateLineRequest> requests, CancellationToken ct)
    {
        if (requests.Count > 100)
        {
            return ([], "At most 100 lines.");
        }

        var ids = requests.Where(r => r.PriceItemId is not null).Select(r => r.PriceItemId!.Value).Distinct().ToList();
        var items = await db.PriceItems.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        var result = new List<ResolvedLine>();
        for (var n = 0; n < requests.Count; n++)
        {
            var r = requests[n];
            PriceItem? item = null;
            if (r.PriceItemId is { } pid && !items.TryGetValue(pid, out item))
            {
                return ([], $"Line {n + 1}: the price list item does not exist.");
            }

            var description = string.IsNullOrWhiteSpace(r.Description) ? item?.Name : r.Description.Trim();
            var price = r.UnitPriceMinor ?? item?.PriceMinor;
            if (string.IsNullOrWhiteSpace(description) || description.Length > 200 || price is null or < 0 or > 100_000_000_000 || r.Quantity is < 1 or > 10000
                || (r.Tooth is { } t && !IsTooth(t)))
            {
                return ([], $"Line {n + 1}: give a description, a quantity of 1 or more, a price, and a valid FDI tooth number if any.");
            }

            result.Add(new ResolvedLine(item?.Id, description, r.Tooth is { } tooth ? (short)tooth : null, r.Quantity, price.Value));
        }

        return (result, null);
    }

    private void AddLines(Estimate est, List<ResolvedLine> lines)
    {
        var position = 0;
        foreach (var l in lines)
        {
            db.EstimateLines.Add(new EstimateLine
            {
                Id = Guid.CreateVersion7(clock.GetUtcNow()), TenantId = est.TenantId, EstimateId = est.Id, Position = ++position, PriceItemId = l.PriceItemId,
                Description = l.Description, Tooth = l.Tooth, Quantity = l.Quantity, UnitPriceMinor = l.UnitPrice, AmountMinor = l.Quantity * l.UnitPrice,
            });
        }
    }

    private async Task<int?> ValidDaysAsync(int? requested, CancellationToken ct)
    {
        var days = requested ?? (int)(await settings.GetAsync(ValiditySetting, null, ct).ConfigureAwait(false)).Value.GetInt64();
        return days is >= 1 and <= 365 ? days : null;
    }

    /// <summary>FDI tooth numbers (permanent 11-48, primary 51-85) — kept here so ClinicOS does not depend on the Dental pack.</summary>
    private static bool IsTooth(int t) => (t / 10 is >= 1 and <= 4 && t % 10 is >= 1 and <= 8) || (t / 10 is >= 5 and <= 8 && t % 10 is >= 1 and <= 5);

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
