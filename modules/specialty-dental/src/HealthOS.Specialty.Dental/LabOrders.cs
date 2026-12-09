using System.Globalization;
using System.Text.RegularExpressions;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using HealthOS.Platform.Documents;
using HealthOS.Specialty.Dental.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace HealthOS.Specialty.Dental;

public sealed class LabOrder
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public required string Number { get; set; }
    public Guid? TreatmentItemId { get; set; }
    public required string LabName { get; set; }
    public required string WorkType { get; set; }
    public string Teeth { get; set; } = "";
    public string? Shade { get; set; }
    public string? Material { get; set; }
    public string? Instructions { get; set; }
    public DateOnly? DueOn { get; set; }
    public required string Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset? ReceivedAt { get; set; }
    public DateTimeOffset? FittedAt { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    public string? CancelReason { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedBy { get; set; }
}

public static class LabOrderStatus
{
    public const string Ordered = "ordered";
    public const string Sent = "sent";
    public const string Received = "received";
    public const string Fitted = "fitted";
    public const string Cancelled = "cancelled";
}

public sealed record LabOrderRequest(
    string? LabName, string? WorkType, IReadOnlyList<int>? Teeth, string? Shade, string? Material, string? Instructions, DateOnly? DueOn, Guid? TreatmentItemId);

public sealed record LabOrderActionRequest(string? Reason);

public sealed record LabOrderDto(
    Guid Id, string Number, Guid PatientId, string? PatientName, string? Mrn, Guid? TreatmentItemId, string LabName, string WorkType, IReadOnlyList<int> Teeth,
    string? Shade, string? Material, string? Instructions, DateOnly? DueOn, bool Overdue, string Status, DateTimeOffset CreatedAt, string? CreatedByName,
    DateTimeOffset? SentAt, DateTimeOffset? ReceivedAt, DateTimeOffset? FittedAt, DateTimeOffset? CancelledAt, string? CancelReason, IReadOnlyList<string> Actions);

/// <summary>Suggestions for the order form: the clinic's laboratories (setting) and common kinds of work.</summary>
public sealed record LabOrderOptions(IReadOnlyList<string> Labs, IReadOnlyList<string> WorkTypes);

public sealed record LabSlipPdf(byte[] Bytes, string FileName);

/// <summary>
/// Dental laboratory work for a patient: ordered → sent to the lab → received back → fitted, or cancelled with a reason. Each
/// step is recorded with its time and audited; orders are never deleted. The lab slip printed for the laboratory identifies the
/// patient by record number, age and sex only — the laboratory does not need the patient's name.
/// </summary>
public sealed partial class LabOrderService(
    DentalDbContext db, DentalService dental, IClinicRecords clinic, IMemberDirectory members, IBrandProfileProvider brand, IPdfRenderer renderer,
    ISettingsReader settings, IOptions<DocumentOptions> options, IRequestContext ctx, TimeProvider clock)
{
    public const string LabsSetting = "specialty.dental.labs";

    public static readonly IReadOnlyList<string> WorkTypes =
    [
        "Crown", "Bridge", "Inlay / onlay", "Veneer", "Implant crown", "Complete denture", "Partial denture", "Night guard", "Orthodontic appliance",
        "Clear aligners", "Study models", "Other",
    ];

    private static readonly Dictionary<string, (string From, string To)> Steps = new(StringComparer.Ordinal)
    {
        ["send"] = (LabOrderStatus.Ordered, LabOrderStatus.Sent),
        ["receive"] = (LabOrderStatus.Sent, LabOrderStatus.Received),
        ["fit"] = (LabOrderStatus.Received, LabOrderStatus.Fitted),
    };

    [GeneratedRegex(@"^[\p{L}\p{N} .,&()'/-]{1,30}$")]
    private static partial Regex ShadePattern();

    public async Task<LabOrderOptions> OptionsAsync(CancellationToken ct)
    {
        var value = (await settings.GetAsync(LabsSetting, null, ct).ConfigureAwait(false)).Value;
        var labs = value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString()!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : [];
        return new LabOrderOptions(labs, WorkTypes);
    }

    public async Task<DentalResult<IReadOnlyList<LabOrderDto>>> ForPatientAsync(Guid patientId, CancellationToken ct)
    {
        if (await clinic.OpenPatientAsync(patientId, "dental-lab-orders", ct).ConfigureAwait(false) is null)
        {
            return DentalResult<IReadOnlyList<LabOrderDto>>.Fail(DentalProblems.NotFound, "Patient not found.");
        }

        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        var orders = await db.LabOrders.AsNoTracking().Where(o => group.Contains(o.PatientId)).OrderByDescending(o => o.CreatedAt).ToListAsync(ct).ConfigureAwait(false);
        return DentalResult<IReadOnlyList<LabOrderDto>>.Ok(await DtosAsync(orders, withPatients: false, ct).ConfigureAwait(false));
    }

    /// <summary>Work still with the lab or waiting to be fitted, soonest due first (overdue flagged).</summary>
    public async Task<IReadOnlyList<LabOrderDto>> OpenAsync(CancellationToken ct)
    {
        var orders = await db.LabOrders.AsNoTracking().Where(o => o.Status != LabOrderStatus.Fitted && o.Status != LabOrderStatus.Cancelled)
            .OrderBy(o => o.DueOn == null).ThenBy(o => o.DueOn).ThenBy(o => o.CreatedAt).Take(500).ToListAsync(ct).ConfigureAwait(false);
        return await DtosAsync(orders, withPatients: true, ct).ConfigureAwait(false);
    }

    public async Task<DentalResult<LabOrderDto>> CreateAsync(Guid patientId, LabOrderRequest req, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var lab = req.LabName?.Trim();
        var work = req.WorkType?.Trim();
        if (string.IsNullOrEmpty(lab) || lab.Length > 200)
        {
            errors["labName"] = "Name the laboratory (up to 200 characters).";
        }

        if (string.IsNullOrEmpty(work) || work.Length > 100)
        {
            errors["workType"] = "Say what the lab is making (up to 100 characters).";
        }

        var teeth = (req.Teeth ?? []).Distinct().Order().ToList();
        if (teeth.Count > 16 || teeth.Any(t => !(t / 10 is >= 1 and <= 4 && t % 10 is >= 1 and <= 8)))
        {
            errors["teeth"] = "Up to 16 permanent teeth in FDI notation (11–48).";
        }

        if (req.Shade is { Length: > 0 } shade && !ShadePattern().IsMatch(shade.Trim()))
        {
            errors["shade"] = "A shade such as A2 or B1 (up to 30 characters).";
        }

        if (req.Material is { Length: > 100 })
        {
            errors["material"] = "At most 100 characters.";
        }

        if (req.Instructions is { Length: > 1000 })
        {
            errors["instructions"] = "At most 1000 characters.";
        }

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (req.DueOn is { } due && (due < today || due > today.AddYears(1)))
        {
            errors["dueOn"] = "A date from today to a year ahead.";
        }

        if (errors.Count > 0)
        {
            return DentalResult<LabOrderDto>.Fail(DentalProblems.Validation, "Check the highlighted fields.", errors);
        }

        if (await dental.RequirePatientAsync(patientId, null, ct).ConfigureAwait(false) is { } problem)
        {
            return DentalResult<LabOrderDto>.Fail(problem.Code, problem.Message);
        }

        if (req.TreatmentItemId is { } itemId)
        {
            var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
            if (!await db.Items.AnyAsync(i => i.Id == itemId && group.Contains(i.PatientId), ct).ConfigureAwait(false))
            {
                return DentalResult<LabOrderDto>.Fail(DentalProblems.Validation, "The planned treatment does not belong to this patient.");
            }
        }

        var now = clock.GetUtcNow();
        var me = ctx.UserId!.Value;
        var order = new LabOrder
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PatientId = patientId, Number = "", TreatmentItemId = req.TreatmentItemId, LabName = lab!,
            WorkType = work!, Teeth = string.Join(',', teeth), Shade = string.IsNullOrWhiteSpace(req.Shade) ? null : req.Shade.Trim().ToUpperInvariant(),
            Material = string.IsNullOrWhiteSpace(req.Material) ? null : req.Material.Trim(), Instructions = string.IsNullOrWhiteSpace(req.Instructions) ? null : req.Instructions.Trim(),
            DueOn = req.DueOn, Status = LabOrderStatus.Ordered, CreatedAt = now, CreatedBy = me, UpdatedAt = now, UpdatedBy = me,
        };
        for (var attempt = 0; ; attempt++)
        {
            var count = await db.LabOrders.CountAsync(ct).ConfigureAwait(false);
            order.Number = "LAB-" + (count + 1 + attempt).ToString("000000", CultureInfo.InvariantCulture);
            db.LabOrders.Add(order);
            try
            {
                await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.dental.lab-order.created", "patient", patientId.ToString(),
                    Details: new Dictionary<string, object?> { ["labOrderId"] = order.Id, ["number"] = order.Number, ["workType"] = order.WorkType }), ct).ConfigureAwait(false);
                break;
            }
            catch (DbUpdateException ex) when (attempt < 3 && ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.ChangeTracker.Clear();
            }
        }

        return DentalResult<LabOrderDto>.Ok((await DtosAsync([order], withPatients: false, ct).ConfigureAwait(false))[0]);
    }

    public async Task<DentalResult<LabOrderDto>> ActAsync(Guid patientId, Guid id, string action, LabOrderActionRequest? req, CancellationToken ct)
    {
        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (await db.LabOrders.SingleOrDefaultAsync(o => o.Id == id && group.Contains(o.PatientId), ct).ConfigureAwait(false) is not { } order)
        {
            return DentalResult<LabOrderDto>.Fail(DentalProblems.NotFound, "Lab order not found.");
        }

        var now = clock.GetUtcNow();
        if (action == "cancel")
        {
            if (order.Status is LabOrderStatus.Fitted or LabOrderStatus.Cancelled)
            {
                return DentalResult<LabOrderDto>.Fail(DentalProblems.Conflict, $"The order is already {order.Status}.");
            }

            if (string.IsNullOrWhiteSpace(req?.Reason) || req.Reason.Length > 500)
            {
                return DentalResult<LabOrderDto>.Fail(DentalProblems.Validation, "Give the reason for cancelling (up to 500 characters).");
            }

            order.Status = LabOrderStatus.Cancelled;
            order.CancelledAt = now;
            order.CancelReason = req.Reason.Trim();
        }
        else if (Steps.TryGetValue(action, out var step))
        {
            if (order.Status != step.From)
            {
                return DentalResult<LabOrderDto>.Fail(DentalProblems.Conflict, $"The order is {order.Status}; it cannot be marked {step.To} now.");
            }

            order.Status = step.To;
            switch (step.To)
            {
                case LabOrderStatus.Sent: order.SentAt = now; break;
                case LabOrderStatus.Received: order.ReceivedAt = now; break;
                default: order.FittedAt = now; break;
            }
        }
        else
        {
            return DentalResult<LabOrderDto>.Fail(DentalProblems.NotFound, "Unknown action.");
        }

        order.UpdatedAt = now;
        order.UpdatedBy = ctx.UserId!.Value;
        await db.SaveChangesWithAuditAsync(new AuditRecord($"specialty.dental.lab-order.{order.Status}", "patient", order.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["labOrderId"] = order.Id, ["number"] = order.Number }), ct).ConfigureAwait(false);
        return DentalResult<LabOrderDto>.Ok((await DtosAsync([order], withPatients: false, ct).ConfigureAwait(false))[0]);
    }

    public async Task<DentalResult<LabSlipPdf>> SlipAsync(Guid patientId, Guid id, CancellationToken ct)
    {
        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (await db.LabOrders.AsNoTracking().SingleOrDefaultAsync(o => o.Id == id && group.Contains(o.PatientId), ct).ConfigureAwait(false) is not { } order
            || await clinic.OpenPatientAsync(order.PatientId, "dental-lab-slip", ct).ConfigureAwait(false) is not { } patient)
        {
            return DentalResult<LabSlipPdf>.Fail(DentalProblems.NotFound, "Lab order not found.");
        }

        var (p, logo) = await brand.GetAsync(ct).ConfigureAwait(false);
        var cityLine = string.Join(" ", new[] { string.Join(", ", new[] { p.City, p.State }.Where(s => !string.IsNullOrWhiteSpace(s))), p.PostalCode }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        var address = new[] { p.AddressLine1, p.AddressLine2, cityLine }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList();
        var printBrand = new PrintBrand(p.DisplayName, address, p.Phone, p.Email, p.Website, p.TaxIdLabel, p.TaxId, p.RegistrationNumber, logo, p.BrandColor, p.DocumentFooter);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var age = today.Year - patient.DateOfBirth.Year - (today < patient.DateOfBirth.AddYears(today.Year - patient.DateOfBirth.Year) ? 1 : 0);
        var orderedBy = (await members.FindActiveMemberAsync(order.CreatedBy, ct).ConfigureAwait(false))?.DisplayName ?? "—";

        var blocks = new List<PrintBlock>();
        if (order.Status == LabOrderStatus.Cancelled)
        {
            blocks.Add(new ParagraphBlock($"CANCELLED — {order.CancelReason}"));
        }

        blocks.Add(new FactsBlock([("To laboratory", order.LabName), ("Order no.", order.Number), ("Ordered", PdfRenderer.Local(order.CreatedAt, p.TimeZone)),
            ("Needed by", order.DueOn?.ToString("d MMM yyyy", CultureInfo.InvariantCulture) ?? "—"), ("Patient ref.", patient.Mrn), ("Age / sex", $"{age} y / {patient.Sex}")]));
        blocks.Add(new HeadingBlock("Work"));
        blocks.Add(new TableBlock([new TableColumn("Work", 3), new TableColumn("Teeth (FDI)", 2), new TableColumn("Shade", 1, Align.Center), new TableColumn("Material", 2)],
            [[order.WorkType, order.Teeth.Length == 0 ? "—" : order.Teeth.Replace(",", ", ", StringComparison.Ordinal), order.Shade ?? "—", order.Material ?? "—"]]));
        if (order.Instructions is { } instructions)
        {
            blocks.Add(new HeadingBlock("Instructions"));
            blocks.Add(new ParagraphBlock(instructions));
        }

        blocks.Add(new ParagraphBlock($"Ordered by {orderedBy}. Please return the work with this slip and quote the order number.", Muted: true));
        var paper = (await settings.GetAsync("clinicos.documents.paperSize", null, ct).ConfigureAwait(false)).Value.GetString() == "A5" ? PaperSize.A5 : PaperSize.A4;
        var rendered = renderer.Render(new PrintDocument("Dental laboratory order", order.Number, printBrand, blocks, paper,
            string.IsNullOrWhiteSpace(options.Value.Banner) ? null : options.Value.Banner, p.TimeZone));
        if (rendered.Pdf is not { } pdf)
        {
            return DentalResult<LabSlipPdf>.Fail(DentalProblems.Validation, rendered.Problem ?? "The document could not be produced.");
        }

        await db.AppendAuditAsync(new AuditRecord("specialty.dental.lab-slip.printed", "patient", order.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["labOrderId"] = order.Id, ["number"] = order.Number }), ct).ConfigureAwait(false);
        return DentalResult<LabSlipPdf>.Ok(new LabSlipPdf(pdf, $"{order.Number}.pdf"));
    }

    private async Task<List<LabOrderDto>> DtosAsync(IReadOnlyList<LabOrder> orders, bool withPatients, CancellationToken ct)
    {
        var patients = withPatients && orders.Count > 0
            ? await clinic.DescribePatientsAsync(orders.Select(o => o.PatientId).Distinct().ToList(), ct).ConfigureAwait(false)
            : new Dictionary<Guid, PatientRef>();
        var names = new Dictionary<Guid, string?>();
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var result = new List<LabOrderDto>();
        foreach (var o in orders)
        {
            if (!names.TryGetValue(o.CreatedBy, out var name))
            {
                names[o.CreatedBy] = name = (await members.FindActiveMemberAsync(o.CreatedBy, ct).ConfigureAwait(false))?.DisplayName;
            }

            var open = o.Status is not (LabOrderStatus.Fitted or LabOrderStatus.Cancelled);
            IReadOnlyList<string> actions = o.Status switch
            {
                LabOrderStatus.Ordered => ["send", "cancel"],
                LabOrderStatus.Sent => ["receive", "cancel"],
                LabOrderStatus.Received => ["fit", "cancel"],
                _ => [],
            };
            patients.TryGetValue(o.PatientId, out var pr);
            result.Add(new LabOrderDto(o.Id, o.Number, o.PatientId, pr?.DisplayName, pr?.Mrn, o.TreatmentItemId, o.LabName, o.WorkType,
                o.Teeth.Length == 0 ? [] : o.Teeth.Split(',').Select(t => int.Parse(t, CultureInfo.InvariantCulture)).ToList(),
                o.Shade, o.Material, o.Instructions, o.DueOn, open && o.DueOn < today, o.Status, o.CreatedAt, name, o.SentAt, o.ReceivedAt, o.FittedAt, o.CancelledAt,
                o.CancelReason, actions));
        }

        return result;
    }
}
