using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using HealthOS.Specialty.General.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HealthOS.Specialty.General;

public sealed record ConditionRequest(string? Name, string? Since, string? Note);

public sealed record ConditionStatusRequest(string? Status, string? Reason);

/// <summary>
/// The patient's diagnosis list: conditions a doctor records (e.g. hypertension, type 2 diabetes), active or resolved. A
/// condition is never deleted and keeps its name; a wrong entry is marked "entered in error" with a reason. The same condition
/// can be active only once per patient. HealthOS suggests names from a plain list only: it never infers a diagnosis.
/// </summary>
public sealed class ConditionService(GeneralDbContext db, IClinicRecords clinic, IMemberDirectory members, IRequestContext ctx, TimeProvider clock)
{
    public const string WritePermission = "specialty.general.conditions.write";

    public async Task<GeneralResult<IReadOnlyList<ConditionDto>>> AddAsync(Guid patientId, ConditionRequest req, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var name = Normalise(req.Name);
        if (name is null || name.Length > 200)
        {
            errors["name"] = "Name the condition (up to 200 characters).";
        }

        if (req.Since is { Length: > 40 })
        {
            errors["since"] = "At most 40 characters (e.g. 2019, or 5 years).";
        }

        if (req.Note is { Length: > 500 })
        {
            errors["note"] = "At most 500 characters.";
        }

        if (errors.Count > 0)
        {
            return GeneralResult<IReadOnlyList<ConditionDto>>.Fail(GeneralProblems.Validation, "Check the highlighted fields.", errors);
        }

        if (await clinic.OpenPatientAsync(patientId, "general-conditions", ct).ConfigureAwait(false) is not { } patient)
        {
            return GeneralResult<IReadOnlyList<ConditionDto>>.Fail(GeneralProblems.NotFound, "Patient not found.");
        }

        if (patient.MergedIntoId is not null)
        {
            return GeneralResult<IReadOnlyList<ConditionDto>>.Fail(ClinicProblems.PatientMerged, "This record was merged into another patient record. Open that record to add anything new.");
        }

        if (!await clinic.HasTreatmentConsentAsync(patientId, ct).ConfigureAwait(false))
        {
            return GeneralResult<IReadOnlyList<ConditionDto>>.Fail(GeneralProblems.ConsentRequired, "The patient's consent to treatment is not recorded.");
        }

        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        var lower = name!.ToLowerInvariant();
        if (await db.Conditions.AnyAsync(c => group.Contains(c.PatientId) && c.Status == ConditionStatuses.Active && c.Name.ToLower() == lower, ct).ConfigureAwait(false))
        {
            return GeneralResult<IReadOnlyList<ConditionDto>>.Fail(GeneralProblems.Conflict, "This condition is already on the patient's active list.");
        }

        var now = clock.GetUtcNow();
        var c = new PatientCondition
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PatientId = patientId, Name = name, Since = Normalise(req.Since), Note = Normalise(req.Note),
            RecordedAt = now, RecordedBy = ctx.UserId!.Value,
        };
        db.Conditions.Add(c);
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.general.condition.recorded", "patient", patientId.ToString(),
                Details: new Dictionary<string, object?> { ["conditionId"] = c.Id }), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return GeneralResult<IReadOnlyList<ConditionDto>>.Fail(GeneralProblems.Conflict, "This condition is already on the patient's active list.");
        }

        return GeneralResult<IReadOnlyList<ConditionDto>>.Ok(await ListAsync(group, ct).ConfigureAwait(false));
    }

    public async Task<GeneralResult<IReadOnlyList<ConditionDto>>> ChangeStatusAsync(Guid patientId, Guid id, ConditionStatusRequest req, CancellationToken ct)
    {
        if (req.Status is not (ConditionStatuses.Active or ConditionStatuses.Resolved or ConditionStatuses.EnteredInError))
        {
            return GeneralResult<IReadOnlyList<ConditionDto>>.Fail(GeneralProblems.Validation, "Choose active, resolved or entered in error.");
        }

        if (req.Status == ConditionStatuses.EnteredInError && (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Length > 500))
        {
            return GeneralResult<IReadOnlyList<ConditionDto>>.Fail(GeneralProblems.Validation, "Give the reason the entry is wrong (up to 500 characters).");
        }

        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (await db.Conditions.SingleOrDefaultAsync(c => c.Id == id && group.Contains(c.PatientId), ct).ConfigureAwait(false) is not { } c)
        {
            return GeneralResult<IReadOnlyList<ConditionDto>>.Fail(GeneralProblems.NotFound, "Condition not found.");
        }

        if (c.Status == ConditionStatuses.EnteredInError)
        {
            return GeneralResult<IReadOnlyList<ConditionDto>>.Fail(GeneralProblems.Conflict, "This entry was marked as entered in error.");
        }

        if (c.Status == req.Status)
        {
            return GeneralResult<IReadOnlyList<ConditionDto>>.Ok(await ListAsync(group, ct).ConfigureAwait(false));
        }

        var lower = c.Name.ToLowerInvariant();
        if (req.Status == ConditionStatuses.Active
            && await db.Conditions.AnyAsync(x => x.Id != c.Id && group.Contains(x.PatientId) && x.Status == ConditionStatuses.Active && x.Name.ToLower() == lower, ct).ConfigureAwait(false))
        {
            return GeneralResult<IReadOnlyList<ConditionDto>>.Fail(GeneralProblems.Conflict, "This condition is already on the patient's active list.");
        }

        var from = c.Status;
        c.Status = req.Status;
        c.ChangedAt = clock.GetUtcNow();
        c.ChangedBy = ctx.UserId!.Value;
        c.ChangeReason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim();
        await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.general.condition.status-changed", "patient", c.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["conditionId"] = c.Id, ["from"] = from, ["to"] = c.Status }), ct).ConfigureAwait(false);
        return GeneralResult<IReadOnlyList<ConditionDto>>.Ok(await ListAsync(group, ct).ConfigureAwait(false));
    }

    /// <summary>The patient's conditions: active first (by name), then resolved, then entries in error.</summary>
    public async Task<IReadOnlyList<ConditionDto>> ListAsync(IReadOnlyList<Guid> patientIds, CancellationToken ct)
    {
        var list = await db.Conditions.AsNoTracking().Where(c => patientIds.Contains(c.PatientId)).ToListAsync(ct).ConfigureAwait(false);
        var names = new Dictionary<Guid, string?>();
        async Task<string?> Name(Guid? id)
        {
            if (id is not { } u)
            {
                return null;
            }

            if (!names.TryGetValue(u, out var n))
            {
                names[u] = n = (await members.FindActiveMemberAsync(u, ct).ConfigureAwait(false))?.DisplayName;
            }

            return n;
        }

        var result = new List<ConditionDto>();
        foreach (var c in list.OrderBy(c => c.Status switch { ConditionStatuses.Active => 0, ConditionStatuses.Resolved => 1, _ => 2 }).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
        {
            result.Add(new ConditionDto(c.Id, c.Name, c.Since, c.Note, c.Status, c.RecordedAt, await Name(c.RecordedBy).ConfigureAwait(false), c.ChangedAt,
                await Name(c.ChangedBy).ConfigureAwait(false), c.ChangeReason));
        }

        return result;
    }

    /// <summary>The conditions most often on active lists in this clinic.</summary>
    public async Task<IReadOnlyList<ConditionCountDto>> SummaryAsync(CancellationToken ct) =>
        (await db.Conditions.AsNoTracking().Where(c => c.Status == ConditionStatuses.Active).Select(c => new { c.Name, c.PatientId }).ToListAsync(ct).ConfigureAwait(false))
        .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
        .Select(g => new ConditionCountDto(g.Select(c => c.Name).Order(StringComparer.Ordinal).First(), g.Select(c => c.PatientId).Distinct().Count()))
        .OrderByDescending(x => x.Patients).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).Take(100).ToList();

    /// <summary>Patients with the condition on their active list, with their latest blood pressure, sugar and weight; least recently measured first.</summary>
    public async Task<IReadOnlyList<ConditionPatientDto>> PatientsAsync(string name, CancellationToken ct)
    {
        var lower = (Normalise(name) ?? "").ToLowerInvariant();
        var rows = await db.Conditions.AsNoTracking().Where(c => c.Status == ConditionStatuses.Active && c.Name.ToLower() == lower)
            .OrderBy(c => c.RecordedAt).Take(1000).ToListAsync(ct).ConfigureAwait(false);
        var ids = rows.Select(r => r.PatientId).Distinct().ToList();
        var vitals = await db.Vitals.AsNoTracking().Where(v => ids.Contains(v.PatientId) && !db.Vitals.Any(x => x.CorrectsId == v.Id)).ToListAsync(ct).ConfigureAwait(false);
        var byPatient = vitals.ToLookup(v => v.PatientId);
        var patients = await clinic.DescribePatientsAsync(ids, ct).ConfigureAwait(false);
        return rows.Select(r =>
            {
                var sets = byPatient[r.PatientId].OrderByDescending(v => v.TakenAt).ToList();
                var bp = sets.FirstOrDefault(v => v.Systolic is not null);
                var sugar = sets.FirstOrDefault(v => v.BloodSugarMgDl is not null);
                var weight = sets.FirstOrDefault(v => v.WeightKg is not null);
                var p = patients.GetValueOrDefault(r.PatientId);
                return new ConditionPatientDto(r.PatientId, p?.DisplayName, p?.Mrn, r.Name, r.Since, r.RecordedAt, sets.FirstOrDefault()?.TakenAt,
                    bp?.Systolic, bp?.Diastolic, sugar?.BloodSugarMgDl, sugar?.SugarTiming, weight?.WeightKg);
            })
            .OrderBy(x => x.LastVitalsAt ?? DateTimeOffset.MinValue).ToList();
    }

    private static string? Normalise(string? s) => string.IsNullOrWhiteSpace(s) ? null : string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
