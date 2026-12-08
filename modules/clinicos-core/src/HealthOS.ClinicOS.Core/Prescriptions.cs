using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed record AllergyRequest(string Substance, string? Reaction, string? Severity);

public sealed record AllergyErrorRequest(string Reason);

public sealed record SavePrescriptionRequest(IReadOnlyList<PrescriptionItemDto>? Items, string? Advice);

public sealed record SignPrescriptionRequest(string? SignatureMeaning, bool AllergiesReviewed);

public sealed record VoidPrescriptionRequest(string Reason);

public sealed record TemplateRequest(string Name, IReadOnlyList<PrescriptionItemDto>? Items, string? Advice);

/// <summary>
/// Allergies and prescriptions. A prescription is written by a clinician in an open encounter and signed only by the
/// encounter's practitioner (fresh MFA sign-in, stated meaning); when the patient has active allergies the signer must
/// confirm they were reviewed. HealthOS offers no drug database, interaction checks or suggestions. Signed prescriptions
/// are final (database trigger) and can only be voided with a reason. Templates are clinic-defined starting points.
/// </summary>
public sealed class PrescriptionService(ClinicDbContext db, ClinicNames names, ClinicalService clinical, IRequestContext ctx, TimeProvider clock)
{
    public const string WritePermission = "clinicos.prescriptions.write";
    public const int MaxItems = 20;
    private static readonly string[] Severities = ["mild", "moderate", "severe", "unknown"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ---------- allergies ----------

    public async Task<ClinicResult<IReadOnlyList<AllergyDto>>> AddAllergyAsync(Guid patientId, AllergyRequest req, CancellationToken ct)
    {
        var severity = string.IsNullOrWhiteSpace(req.Severity) ? "unknown" : req.Severity;
        if (string.IsNullOrWhiteSpace(req.Substance) || req.Substance.Length > 100 || req.Reaction?.Length > 200 || !Severities.Contains(severity))
        {
            return ClinicResult<IReadOnlyList<AllergyDto>>.Invalid("Give the substance (up to 100 characters), an optional reaction and a severity: mild, moderate, severe or unknown.");
        }

        if (!await db.Patients.AnyAsync(p => p.Id == patientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<IReadOnlyList<AllergyDto>>.NotFound("Patient");
        }

        if (await PatientGroups.IsMergedAsync(db, patientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<IReadOnlyList<AllergyDto>>.Fail(ClinicProblems.PatientMerged, PatientGroups.MergedMessage);
        }

        var a = new Allergy
        {
            Id = Guid.CreateVersion7(clock.GetUtcNow()), TenantId = ctx.TenantId!.Value, PatientId = patientId, Substance = req.Substance.Trim(),
            Reaction = string.IsNullOrWhiteSpace(req.Reaction) ? null : req.Reaction.Trim(), Severity = severity, Status = "active",
            RecordedAt = clock.GetUtcNow(), RecordedBy = ctx.UserId!.Value,
        };
        db.Allergies.Add(a);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.allergy.recorded", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["allergyId"] = a.Id, ["severity"] = severity }), ct).ConfigureAwait(false);
        return ClinicResult<IReadOnlyList<AllergyDto>>.Ok(await AllergiesAsync(db, names, patientId, ct).ConfigureAwait(false));
    }

    public async Task<ClinicResult<IReadOnlyList<AllergyDto>>> MarkAllergyInErrorAsync(Guid patientId, Guid allergyId, AllergyErrorRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Length > 300)
        {
            return ClinicResult<IReadOnlyList<AllergyDto>>.Invalid("Give the reason (up to 300 characters).");
        }

        var group = await PatientGroups.IdsAsync(db, patientId, ct).ConfigureAwait(false);
        if (await db.Allergies.SingleOrDefaultAsync(a => a.Id == allergyId && group.Contains(a.PatientId), ct).ConfigureAwait(false) is not { } a)
        {
            return ClinicResult<IReadOnlyList<AllergyDto>>.NotFound("Allergy");
        }

        if (a.Status != "active")
        {
            return ClinicResult<IReadOnlyList<AllergyDto>>.Fail(ClinicProblems.Conflict, "This allergy is already marked as entered in error.");
        }

        (a.Status, a.ErrorAt, a.ErrorBy, a.ErrorReason) = ("entered-in-error", clock.GetUtcNow(), ctx.UserId!.Value, req.Reason.Trim());
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.allergy.entered-in-error", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["allergyId"] = a.Id }), ct).ConfigureAwait(false);
        return ClinicResult<IReadOnlyList<AllergyDto>>.Ok(await AllergiesAsync(db, names, patientId, ct).ConfigureAwait(false));
    }

    internal static async Task<IReadOnlyList<AllergyDto>> AllergiesAsync(ClinicDbContext db, ClinicNames names, Guid patientId, CancellationToken ct)
    {
        var result = new List<AllergyDto>();
        var ids = await PatientGroups.IdsAsync(db, patientId, ct).ConfigureAwait(false);
        foreach (var a in await db.Allergies.AsNoTracking().Where(a => ids.Contains(a.PatientId)).OrderBy(a => a.Status).ThenByDescending(a => a.RecordedAt).ToListAsync(ct).ConfigureAwait(false))
        {
            result.Add(new AllergyDto(a.Id, a.Substance, a.Reaction, a.Severity, a.Status, a.RecordedAt, await names.NameAsync(a.RecordedBy, ct).ConfigureAwait(false), a.ErrorReason));
        }

        return result;
    }

    // ---------- prescriptions ----------

    /// <summary>Creates or replaces the encounter's draft prescription.</summary>
    public async Task<ClinicResult<EncounterDto>> SaveAsync(Guid encounterId, SavePrescriptionRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        var items = req.Items ?? [];
        if (Validate(items, req.Advice) is { } problem)
        {
            return ClinicResult<EncounterDto>.Invalid(problem);
        }

        if (await db.Encounters.AsNoTracking().SingleOrDefaultAsync(e => e.Id == encounterId, ct).ConfigureAwait(false) is not { } e)
        {
            return ClinicResult<EncounterDto>.NotFound("Encounter");
        }

        if (e.Status != "open")
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.Conflict, "Prescriptions are written during an open encounter.");
        }

        var now = clock.GetUtcNow();
        var rx = await db.Prescriptions.SingleOrDefaultAsync(p => p.EncounterId == encounterId && p.Status == "draft", ct).ConfigureAwait(false);
        try
        {
            if (rx is null)
            {
                await ClinicDb.RetryOnNumberClashAsync(db,
                    async () =>
                    {
                        rx = new Prescription
                        {
                            Id = Guid.CreateVersion7(now), TenantId = e.TenantId, Number = await ClinicDb.NextNumberAsync(db.Prescriptions.Select(p => p.Number), "RX", ct).ConfigureAwait(false),
                            EncounterId = e.Id, PatientId = e.PatientId, PractitionerId = e.PractitionerId, Status = "draft", CreatedAt = now, CreatedBy = ctx.UserId!.Value, UpdatedAt = now,
                        };
                        db.Prescriptions.Add(rx);
                    },
                    () => db.SaveChangesAsync(ct)).ConfigureAwait(false);
            }

            var existing = await db.PrescriptionItems.Where(i => i.PrescriptionId == rx!.Id).ToListAsync(ct).ConfigureAwait(false);
            db.PrescriptionItems.RemoveRange(existing);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            var position = 0;
            foreach (var i in items)
            {
                db.PrescriptionItems.Add(new PrescriptionItem
                {
                    Id = Guid.CreateVersion7(now), TenantId = rx!.TenantId, PrescriptionId = rx.Id, Position = ++position, Medicine = i.Medicine.Trim(), Dose = i.Dose.Trim(),
                    Frequency = i.Frequency.Trim(), Timing = Clean(i.Timing), Duration = i.Duration.Trim(), Quantity = Clean(i.Quantity), Instructions = Clean(i.Instructions),
                });
            }

            rx!.Advice = Clean(req.Advice);
            rx.UpdatedAt = now;
            await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.prescription.saved", "patient", e.PatientId.ToString(),
                Details: new Dictionary<string, object?> { ["prescriptionId"] = rx.Id, ["number"] = rx.Number, ["items"] = items.Count }), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.IsUnique(ex))
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.Conflict, "Someone else started a prescription for this encounter. Reload and try again.");
        }

        return ClinicResult<EncounterDto>.Ok((await clinical.GetAsync(encounterId, user, ct).ConfigureAwait(false))!);
    }

    public async Task<ClinicResult<EncounterDto>> SignAsync(Guid encounterId, SignPrescriptionRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await db.Encounters.AsNoTracking().SingleOrDefaultAsync(e => e.Id == encounterId, ct).ConfigureAwait(false) is not { } e)
        {
            return ClinicResult<EncounterDto>.NotFound("Encounter");
        }

        if (await db.Prescriptions.SingleOrDefaultAsync(p => p.EncounterId == encounterId && p.Status == "draft", ct).ConfigureAwait(false) is not { } rx)
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.Conflict, "There is no draft prescription to sign.");
        }

        var items = await db.PrescriptionItems.AsNoTracking().Where(i => i.PrescriptionId == rx.Id).OrderBy(i => i.Position).ToListAsync(ct).ConfigureAwait(false);
        if (items.Count == 0)
        {
            return ClinicResult<EncounterDto>.Invalid("Add at least one medicine before signing.");
        }

        var me = ctx.UserId!.Value;
        var practitioner = await db.Practitioners.AsNoTracking().SingleAsync(p => p.Id == rx.PractitionerId, ct).ConfigureAwait(false);
        if (practitioner.UserId != me || !practitioner.Active)
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.Forbidden, "Only the encounter's practitioner can sign its prescription.");
        }

        var patientIds = await PatientGroups.IdsAsync(db, e.PatientId, ct).ConfigureAwait(false);
        var hasAllergies = await db.Allergies.AnyAsync(a => patientIds.Contains(a.PatientId) && a.Status == "active", ct).ConfigureAwait(false);
        if (hasAllergies && !req.AllergiesReviewed)
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.AllergiesNotReviewed, "The patient has recorded allergies. Confirm you have reviewed them before signing.");
        }

        var now = clock.GetUtcNow();
        if (!HealthOsClaims.CanSignElectronically(user, now))
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.ReauthenticationRequired, "Signing requires you to sign in again with multi-factor authentication (within the last 5 minutes).");
        }

        if (string.IsNullOrWhiteSpace(req.SignatureMeaning) || req.SignatureMeaning.Length > 200)
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.SignatureMeaningRequired, "State what your signature means, e.g. \"Prescribed\".");
        }

        var content = ClinicDb.Sha256(JsonSerializer.Serialize(new { items = items.Select(Dto), rx.Advice }, Json));
        rx.Status = "signed";
        rx.SignedAt = now;
        rx.SignedBy = me;
        rx.SignatureMeaning = req.SignatureMeaning.Trim();
        rx.AllergiesReviewed = hasAllergies;
        rx.ContentSha256 = content;
        rx.SignatureSha256 = ClinicDb.Sha256(string.Join('|', rx.TenantId, rx.Id, rx.Number, me, now.ToString("O", CultureInfo.InvariantCulture), rx.SignatureMeaning, content));
        rx.UpdatedAt = now;
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.prescription.signed", "patient", e.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["prescriptionId"] = rx.Id, ["number"] = rx.Number, ["signatureSha256"] = rx.SignatureSha256, ["allergiesReviewed"] = hasAllergies }), ct).ConfigureAwait(false);
        return ClinicResult<EncounterDto>.Ok((await clinical.GetAsync(encounterId, user, ct).ConfigureAwait(false))!);
    }

    public async Task<ClinicResult<EncounterDto>> VoidAsync(Guid encounterId, Guid prescriptionId, VoidPrescriptionRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Length > 500)
        {
            return ClinicResult<EncounterDto>.Invalid("Give the reason for voiding (up to 500 characters).");
        }

        if (await db.Prescriptions.SingleOrDefaultAsync(p => p.Id == prescriptionId && p.EncounterId == encounterId, ct).ConfigureAwait(false) is not { } rx)
        {
            return ClinicResult<EncounterDto>.NotFound("Prescription");
        }

        if (rx.Status != "signed")
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.Conflict, "Only a signed prescription can be voided.");
        }

        var practitioner = await db.Practitioners.AsNoTracking().SingleAsync(p => p.Id == rx.PractitionerId, ct).ConfigureAwait(false);
        if (practitioner.UserId != ctx.UserId)
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.Forbidden, "Only the prescriber can void a prescription.");
        }

        (rx.Status, rx.VoidedAt, rx.VoidedBy, rx.VoidReason, rx.UpdatedAt) = ("voided", clock.GetUtcNow(), ctx.UserId!.Value, req.Reason.Trim(), clock.GetUtcNow());
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.prescription.voided", "patient", rx.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["prescriptionId"] = rx.Id, ["number"] = rx.Number }), ct).ConfigureAwait(false);
        return ClinicResult<EncounterDto>.Ok((await clinical.GetAsync(encounterId, user, ct).ConfigureAwait(false))!);
    }

    internal static async Task<IReadOnlyList<PrescriptionDto>> ForEncounterAsync(ClinicDbContext db, ClinicNames names, Guid encounterId, CancellationToken ct)
    {
        var rows = await db.Prescriptions.AsNoTracking().Where(p => p.EncounterId == encounterId).OrderByDescending(p => p.CreatedAt).ToListAsync(ct).ConfigureAwait(false);
        var ids = rows.Select(r => r.Id).ToList();
        var items = (await db.PrescriptionItems.AsNoTracking().Where(i => ids.Contains(i.PrescriptionId)).OrderBy(i => i.Position).ToListAsync(ct).ConfigureAwait(false))
            .ToLookup(i => i.PrescriptionId);
        var result = new List<PrescriptionDto>();
        foreach (var p in rows)
        {
            result.Add(new PrescriptionDto(p.Id, p.Number, p.EncounterId, p.PatientId, p.Status, items[p.Id].Select(Dto).ToList(), p.Advice, p.UpdatedAt, p.SignedAt,
                await names.NameAsync(p.SignedBy, ct).ConfigureAwait(false), p.SignatureMeaning, p.AllergiesReviewed, p.SignatureSha256, p.VoidedAt, p.VoidReason));
        }

        return result;
    }

    // ---------- templates ----------

    public async Task<IReadOnlyList<PrescriptionTemplateDto>> TemplatesAsync(CancellationToken ct) =>
        (await db.PrescriptionTemplates.AsNoTracking().Where(t => t.Active).OrderBy(t => t.Name).ToListAsync(ct).ConfigureAwait(false))
        .Select(t => new PrescriptionTemplateDto(t.Id, t.Name, JsonSerializer.Deserialize<List<PrescriptionItemDto>>(t.Items, Json) ?? [], t.Advice)).ToList();

    public async Task<ClinicResult<PrescriptionTemplateDto>> SaveTemplateAsync(TemplateRequest req, CancellationToken ct)
    {
        var items = req.Items ?? [];
        if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Length > 100 || Validate(items, req.Advice) is not null || items.Count == 0)
        {
            return ClinicResult<PrescriptionTemplateDto>.Invalid(Validate(items, req.Advice) ?? "Give the template a name (up to 100 characters) and at least one medicine.");
        }

        var now = clock.GetUtcNow();
        var t = new PrescriptionTemplate
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, Name = req.Name.Trim(), Items = JsonSerializer.Serialize(items, Json), Advice = Clean(req.Advice),
            Active = true, CreatedAt = now, CreatedBy = ctx.UserId!.Value, UpdatedAt = now,
        };
        db.PrescriptionTemplates.Add(t);
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.prescription-template.created", "prescription-template", t.Id.ToString()), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.IsUnique(ex))
        {
            return ClinicResult<PrescriptionTemplateDto>.Fail(ClinicProblems.Conflict, "A template with this name already exists.");
        }

        return ClinicResult<PrescriptionTemplateDto>.Ok(new PrescriptionTemplateDto(t.Id, t.Name, items, t.Advice));
    }

    public async Task<ClinicResult<bool>> RetireTemplateAsync(Guid id, CancellationToken ct)
    {
        if (await db.PrescriptionTemplates.SingleOrDefaultAsync(t => t.Id == id && t.Active, ct).ConfigureAwait(false) is not { } t)
        {
            return ClinicResult<bool>.NotFound("Template");
        }

        (t.Active, t.UpdatedAt) = (false, clock.GetUtcNow());
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.prescription-template.retired", "prescription-template", t.Id.ToString()), ct).ConfigureAwait(false);
        return ClinicResult<bool>.Ok(true);
    }

    internal static PrescriptionItemDto Dto(PrescriptionItem i) => new(i.Medicine, i.Dose, i.Frequency, i.Timing, i.Duration, i.Quantity, i.Instructions);

    private static string? Validate(IReadOnlyList<PrescriptionItemDto> items, string? advice)
    {
        if (items.Count > MaxItems)
        {
            return $"At most {MaxItems} medicines per prescription.";
        }

        if (advice?.Length > 2000)
        {
            return "Advice is limited to 2000 characters.";
        }

        for (var n = 0; n < items.Count; n++)
        {
            var i = items[n];
            if (string.IsNullOrWhiteSpace(i.Medicine) || i.Medicine.Length > 200 || string.IsNullOrWhiteSpace(i.Dose) || i.Dose.Length > 60
                || string.IsNullOrWhiteSpace(i.Frequency) || i.Frequency.Length > 40 || string.IsNullOrWhiteSpace(i.Duration) || i.Duration.Length > 40
                || i.Timing?.Length > 40 || i.Quantity?.Length > 40 || i.Instructions?.Length > 300)
            {
                return $"Medicine {n + 1}: give the medicine with strength, the dose, how often and for how long.";
            }
        }

        return null;
    }

    private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
