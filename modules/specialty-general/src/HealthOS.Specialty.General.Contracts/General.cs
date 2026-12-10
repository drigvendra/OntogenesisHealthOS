namespace HealthOS.Specialty.General.Contracts;

public static class GeneralProblems
{
    public const string NotFound = "NOT_FOUND";
    public const string Validation = "VALIDATION";
    public const string Conflict = "CONFLICT";
    public const string ConsentRequired = "CONSENT_REQUIRED";
    public const string ReauthenticationRequired = "REAUTH_REQUIRED";
    public const string SignatureMeaningRequired = "SIGNATURE_MEANING_REQUIRED";
}

public static class SugarTimings
{
    public const string Fasting = "fasting";
    public const string Random = "random";
    public const string PostMeal = "post-meal";
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { Fasting, Random, PostMeal };
}

public static class CertificateKinds
{
    /// <summary>Unfit for work or studies for a period.</summary>
    public const string SickLeave = "sick-leave";

    /// <summary>Fit to resume duties, or fit for a stated purpose, from a date.</summary>
    public const string Fitness = "fitness";

    /// <summary>A certificate in the doctor's own words.</summary>
    public const string General = "general";
    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal) { SickLeave, Fitness, General };
}

/// <summary>
/// One set of vital signs. <c>Flags</c> names the values outside the usual adult range (a display aid for adults only, never a
/// diagnosis): bp-high, bp-low, pulse, temperature, respiratory-rate, spo2, sugar-high, sugar-low.
/// </summary>
public sealed record VitalSignsDto(
    Guid Id, DateTimeOffset TakenAt, DateTimeOffset RecordedAt, string? RecordedByName, Guid? EncounterId,
    int? Systolic, int? Diastolic, int? Pulse, decimal? Temperature, string? TemperatureUnit, int? RespiratoryRate, int? Spo2,
    decimal? WeightKg, decimal? HeightCm, decimal? Bmi, int? BloodSugarMgDl, string? SugarTiming, string? Note,
    Guid? CorrectsId, string? CorrectionReason, bool Superseded, IReadOnlyList<string> Flags);

public sealed record CertificateDto(
    Guid Id, Guid PatientId, string Number, string Kind, DateOnly ExaminedOn, DateOnly? FromDate, DateOnly? ToDate, int? Days, string? Condition, string? Purpose,
    string? Body, string? Remarks, DateTimeOffset SignedAt, string? SignedByName, string SignatureMeaning, string Status, string? VoidReason, DateTimeOffset? VoidedAt,
    string? PatientName = null, string? Mrn = null);

public sealed record GeneralRecordDto(
    Guid PatientId, string PatientName, string Mrn, int AgeYears, string Sex, IReadOnlyList<VitalSignsDto> Vitals, IReadOnlyList<CertificateDto> Certificates,
    bool CanRecordVitals, bool CanSignCertificates, IReadOnlyList<ConditionDto>? Conditions = null, bool CanEditConditions = false);

public static class ConditionStatuses
{
    public const string Active = "active";
    public const string Resolved = "resolved";
    public const string EnteredInError = "entered-in-error";
}

/// <summary>A condition on the patient's diagnosis list, as the doctor recorded it.</summary>
public sealed record ConditionDto(
    Guid Id, string Name, string? Since, string? Note, string Status, DateTimeOffset RecordedAt, string? RecordedByName,
    DateTimeOffset? ChangedAt, string? ChangedByName, string? ChangeReason);

/// <summary>How many patients have a condition on their active list.</summary>
public sealed record ConditionCountDto(string Name, int Patients);

/// <summary>A patient with an active condition, with their latest readings (for follow-up of chronic conditions).</summary>
public sealed record ConditionPatientDto(
    Guid PatientId, string? PatientName, string? Mrn, string Condition, string? Since, DateTimeOffset RecordedAt,
    DateTimeOffset? LastVitalsAt, int? LastSystolic, int? LastDiastolic, int? LastSugarMgDl, string? LastSugarTiming, decimal? LastWeightKg);
