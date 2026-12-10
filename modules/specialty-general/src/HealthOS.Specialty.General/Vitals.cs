using System.Security.Claims;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using HealthOS.Specialty.General.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Specialty.General;

/// <summary>
/// A set of vital signs as entered. Blood pressure needs both numbers; blood sugar needs its timing; temperature is kept in
/// the unit it was measured in (°C or °F). <c>TakenAt</c> may be up to 7 days back (readings written down earlier).
/// </summary>
public sealed record VitalsRequest(
    Guid? EncounterId, DateTimeOffset? TakenAt, int? Systolic, int? Diastolic, int? Pulse, decimal? Temperature, string? TemperatureUnit,
    int? RespiratoryRate, int? Spo2, decimal? WeightKg, decimal? HeightCm, int? BloodSugarMgDl, string? SugarTiming, string? Note,
    Guid? CorrectsId = null, string? CorrectionReason = null);

/// <summary>
/// Vital signs for general practice: recorded by permitted staff for a consenting patient, permanent once saved (a mistake is
/// corrected by a new set that names the one it corrects). Values outside the usual adult range are flagged for adults as a
/// display aid only; nothing is interpreted or diagnosed. BMI is weight / height², shown when both are in the same set.
/// </summary>
public sealed class VitalsService(
    GeneralDbContext db, IClinicRecords clinic, IMemberDirectory members, CertificateService certificates, ConditionService conditions, IPermissionEvaluator permissions,
    IRequestContext ctx, TimeProvider clock)
{
    public const string ReadPermission = "specialty.general.records.read";
    public const string WritePermission = "specialty.general.vitals.write";

    public async Task<GeneralResult<GeneralRecordDto>> RecordAsync(Guid patientId, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await clinic.OpenPatientAsync(patientId, "general-record", ct).ConfigureAwait(false) is not { } patient)
        {
            return GeneralResult<GeneralRecordDto>.Fail(GeneralProblems.NotFound, "Patient not found.");
        }

        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        var age = AgeOn(patient.DateOfBirth, Today());
        var sets = await db.Vitals.AsNoTracking().Where(v => group.Contains(v.PatientId)).OrderByDescending(v => v.TakenAt).ThenByDescending(v => v.RecordedAt)
            .Take(200).ToListAsync(ct).ConfigureAwait(false);
        var corrected = sets.Where(v => v.CorrectsId is not null).Select(v => v.CorrectsId!.Value).ToHashSet();
        var names = new Dictionary<Guid, string?>();
        var vitals = new List<VitalSignsDto>();
        foreach (var v in sets)
        {
            if (!names.TryGetValue(v.RecordedBy, out var name))
            {
                names[v.RecordedBy] = name = (await members.FindActiveMemberAsync(v.RecordedBy, ct).ConfigureAwait(false))?.DisplayName;
            }

            vitals.Add(Dto(v, name, corrected.Contains(v.Id), age));
        }

        var canRecord = (await permissions.EvaluateAsync(user, WritePermission, ct).ConfigureAwait(false)).Granted;
        var canSign = (await permissions.EvaluateAsync(user, CertificateService.SignPermission, ct).ConfigureAwait(false)).Granted;
        var canEditConditions = (await permissions.EvaluateAsync(user, ConditionService.WritePermission, ct).ConfigureAwait(false)).Granted;
        return GeneralResult<GeneralRecordDto>.Ok(new GeneralRecordDto(patient.Id, patient.DisplayName, patient.Mrn, age, patient.Sex, vitals,
            await certificates.ListAsync(group, ct).ConfigureAwait(false), canRecord, canSign, await conditions.ListAsync(group, ct).ConfigureAwait(false), canEditConditions));
    }

    public async Task<GeneralResult<GeneralRecordDto>> RecordVitalsAsync(Guid patientId, VitalsRequest req, ClaimsPrincipal user, CancellationToken ct) =>
        await SaveAsync(patientId, req, user, demo: false, ct).ConfigureAwait(false);

    /// <summary>Demo readings may be dated further back than 7 days so that a trend shows.</summary>
    internal async Task<GeneralResult<GeneralRecordDto>> RecordDemoVitalsAsync(Guid patientId, VitalsRequest req, ClaimsPrincipal user, CancellationToken ct) =>
        await SaveAsync(patientId, req, user, demo: true, ct).ConfigureAwait(false);

    private async Task<GeneralResult<GeneralRecordDto>> SaveAsync(Guid patientId, VitalsRequest req, ClaimsPrincipal user, bool demo, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var errors = Validate(req, now, demo);
        if (errors.Count > 0)
        {
            return GeneralResult<GeneralRecordDto>.Fail(GeneralProblems.Validation, "Check the highlighted readings.", errors);
        }

        if (await clinic.OpenPatientAsync(patientId, "general-vitals", ct).ConfigureAwait(false) is not { } patient)
        {
            return GeneralResult<GeneralRecordDto>.Fail(GeneralProblems.NotFound, "Patient not found.");
        }

        if (patient.MergedIntoId is not null)
        {
            return GeneralResult<GeneralRecordDto>.Fail(ClinicProblems.PatientMerged, "This record was merged into another patient record. Open that record to add anything new.");
        }

        if (req.EncounterId is { } eid && (await clinic.GetEncounterAsync(eid, ct).ConfigureAwait(false))?.PatientId != patientId)
        {
            return GeneralResult<GeneralRecordDto>.Fail(GeneralProblems.Validation, "The visit does not belong to this patient.");
        }

        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (req.CorrectsId is { } corrects)
        {
            if (!await db.Vitals.AnyAsync(v => v.Id == corrects && group.Contains(v.PatientId), ct).ConfigureAwait(false))
            {
                return GeneralResult<GeneralRecordDto>.Fail(GeneralProblems.Validation, "The readings being corrected do not belong to this patient.");
            }

            if (await db.Vitals.AnyAsync(v => v.CorrectsId == corrects, ct).ConfigureAwait(false))
            {
                return GeneralResult<GeneralRecordDto>.Fail(GeneralProblems.Conflict, "These readings were already corrected. Correct the newer set instead.");
            }
        }

        if (!await clinic.HasTreatmentConsentAsync(patientId, ct).ConfigureAwait(false))
        {
            return GeneralResult<GeneralRecordDto>.Fail(GeneralProblems.ConsentRequired, "The patient's consent to treatment is not recorded.");
        }

        var set = new VitalSigns
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PatientId = patientId, EncounterId = req.EncounterId, TakenAt = req.TakenAt ?? now, RecordedAt = now,
            RecordedBy = ctx.UserId!.Value, Systolic = (short?)req.Systolic, Diastolic = (short?)req.Diastolic, Pulse = (short?)req.Pulse,
            Temperature = req.Temperature is { } t ? Math.Round(t, 1) : null, TemperatureUnit = req.Temperature is null ? null : req.TemperatureUnit,
            RespiratoryRate = (short?)req.RespiratoryRate, Spo2 = (short?)req.Spo2, WeightKg = req.WeightKg is { } w ? Math.Round(w, 1) : null,
            HeightCm = req.HeightCm is { } h ? Math.Round(h, 1) : null, BloodSugarMgDl = (short?)req.BloodSugarMgDl, SugarTiming = req.BloodSugarMgDl is null ? null : req.SugarTiming,
            Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(), CorrectsId = req.CorrectsId, CorrectionReason = req.CorrectsId is null ? null : req.CorrectionReason!.Trim(),
        };
        db.Vitals.Add(set);
        await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.general.vitals.recorded", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["vitalsId"] = set.Id, ["corrects"] = req.CorrectsId, ["encounterId"] = req.EncounterId }), ct).ConfigureAwait(false);
        return await RecordAsync(patientId, user, ct).ConfigureAwait(false);
    }

    internal static Dictionary<string, string> Validate(VitalsRequest req, DateTimeOffset now, bool demo)
    {
        var e = new Dictionary<string, string>(StringComparer.Ordinal);
        if ((req.Systolic is null) != (req.Diastolic is null))
        {
            e[req.Systolic is null ? "systolic" : "diastolic"] = "Give both blood pressure numbers (e.g. 120 / 80).";
        }
        else if (req.Systolic is { } sys && req.Diastolic is { } dia)
        {
            if (sys is < 50 or > 300)
            {
                e["systolic"] = "Systolic (upper) pressure 50–300 mmHg.";
            }

            if (dia is < 20 or > 200)
            {
                e["diastolic"] = "Diastolic (lower) pressure 20–200 mmHg.";
            }
            else if (dia >= sys)
            {
                e["diastolic"] = "The lower number must be below the upper number.";
            }
        }

        if (req.Pulse is < 20 or > 250)
        {
            e["pulse"] = "Pulse 20–250 beats per minute.";
        }

        if (req.Temperature is { } temp)
        {
            if (req.TemperatureUnit is not ("C" or "F"))
            {
                e["temperatureUnit"] = "Choose °C or °F.";
            }
            else if (req.TemperatureUnit == "C" ? temp is < 30 or > 45 : temp is < 86 or > 113)
            {
                e["temperature"] = req.TemperatureUnit == "C" ? "Temperature 30–45 °C." : "Temperature 86–113 °F.";
            }
        }

        if (req.RespiratoryRate is < 4 or > 80)
        {
            e["respiratoryRate"] = "Breathing rate 4–80 per minute.";
        }

        if (req.Spo2 is < 50 or > 100)
        {
            e["spo2"] = "Oxygen saturation 50–100 %.";
        }

        if (req.WeightKg is < 0.5m or > 400m)
        {
            e["weightKg"] = "Weight 0.5–400 kg.";
        }

        if (req.HeightCm is < 30m or > 250m)
        {
            e["heightCm"] = "Height 30–250 cm.";
        }

        if (req.BloodSugarMgDl is { } sugar)
        {
            if (sugar is < 20 or > 800)
            {
                e["bloodSugarMgDl"] = "Blood sugar 20–800 mg/dL.";
            }

            if (req.SugarTiming is null || !SugarTimings.All.Contains(req.SugarTiming))
            {
                e["sugarTiming"] = "Say whether the sugar was fasting, random or after a meal.";
            }
        }

        if (req.Systolic is null && req.Pulse is null && req.Temperature is null && req.RespiratoryRate is null && req.Spo2 is null && req.WeightKg is null
            && req.HeightCm is null && req.BloodSugarMgDl is null)
        {
            e["systolic"] = "Enter at least one reading.";
        }

        if (req.Note is { Length: > 500 })
        {
            e["note"] = "At most 500 characters.";
        }

        if (req.TakenAt is { } at && (at > now.AddMinutes(5) || (!demo && at < now.AddDays(-7))))
        {
            e["takenAt"] = "The time the readings were taken: not in the future and at most 7 days ago.";
        }

        if (req.CorrectsId is not null && (string.IsNullOrWhiteSpace(req.CorrectionReason) || req.CorrectionReason.Length > 500))
        {
            e["correctionReason"] = "Give the reason for the correction (up to 500 characters).";
        }

        return e;
    }

    internal static VitalSignsDto Dto(VitalSigns v, string? recordedBy, bool superseded, int ageYears)
    {
        decimal? bmi = v.WeightKg is { } w && v.HeightCm is { } h && h >= 50 ? Math.Round(w / (h / 100m * (h / 100m)), 1) : null;
        return new VitalSignsDto(v.Id, v.TakenAt, v.RecordedAt, recordedBy, v.EncounterId, v.Systolic, v.Diastolic, v.Pulse, v.Temperature, v.TemperatureUnit?.Trim(),
            v.RespiratoryRate, v.Spo2, v.WeightKg, v.HeightCm, bmi, v.BloodSugarMgDl, v.SugarTiming, v.Note, v.CorrectsId, v.CorrectionReason, superseded, Flags(v, ageYears));
    }

    /// <summary>Readings outside the usual adult range (adults only; a sugar below 70 mg/dL at any age). A display aid, not a diagnosis.</summary>
    internal static IReadOnlyList<string> Flags(VitalSigns v, int ageYears)
    {
        var f = new List<string>();
        if (v.BloodSugarMgDl is < 70)
        {
            f.Add("sugar-low");
        }

        if (ageYears < 18)
        {
            return f;
        }

        if (v.Systolic >= 140 || v.Diastolic >= 90)
        {
            f.Add("bp-high");
        }
        else if (v.Systolic < 90 || v.Diastolic < 60)
        {
            f.Add("bp-low");
        }

        if (v.Pulse is < 50 or > 100)
        {
            f.Add("pulse");
        }

        if (v.Temperature is { } t && (v.TemperatureUnit?.Trim() == "F" ? t >= 100.4m || t < 95m : t >= 38m || t < 35m))
        {
            f.Add("temperature");
        }

        if (v.RespiratoryRate is < 12 or > 20)
        {
            f.Add("respiratory-rate");
        }

        if (v.Spo2 is < 95)
        {
            f.Add("spo2");
        }

        if (v.BloodSugarMgDl is { } s && (v.SugarTiming == SugarTimings.Fasting ? s >= 126 : s >= 200))
        {
            f.Add("sugar-high");
        }

        return f;
    }

    internal static int AgeOn(DateOnly dob, DateOnly day) => day.Year - dob.Year - (day < dob.AddYears(day.Year - dob.Year) ? 1 : 0);

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
}
