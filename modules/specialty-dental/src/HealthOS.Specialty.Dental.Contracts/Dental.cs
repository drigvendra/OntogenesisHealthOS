using System.Text.Json;

namespace HealthOS.Specialty.Dental.Contracts;

public static class DentalProblems
{
    public const string NotFound = "NOT_FOUND";
    public const string Validation = "VALIDATION";
    public const string Conflict = "CONFLICT";
    public const string ConsentRequired = "CONSENT_REQUIRED";
    public const string WorkflowNotConfigured = "WORKFLOW_NOT_CONFIGURED";
}

/// <summary>Current state of one tooth: its latest finding that was not entered in error.</summary>
public sealed record ToothState(int Tooth, string Condition, string Surfaces, DateTimeOffset RecordedAt);

public sealed record FindingDto(
    Guid Id, int Tooth, string Surfaces, string Condition, string? Note, IReadOnlyDictionary<string, JsonElement> Details, Guid? EncounterId,
    DateTimeOffset RecordedAt, string? RecordedByName, bool EnteredInError, string? ErrorReason);

public sealed record StageAction(string Id, string Label, bool RequiresESignature);

public sealed record TreatmentItemDto(
    Guid Id, int? Tooth, string Surfaces, string Procedure, string? Note, string Stage, string StageLabel, bool Finished,
    IReadOnlyList<StageAction> Available, DateTimeOffset CreatedAt);

public sealed record RecallDto(Guid Id, Guid PatientId, string? PatientName, string? Mrn, DateOnly DueOn, string Reason, string Status, bool Overdue);

/// <summary>The finding form in force (the organization's published "dental-finding" form, or the built-in default).</summary>
public sealed record FindingFormInfo(string Source, int? Version, IReadOnlyList<string> Conditions, IReadOnlyList<string> Surfaces, bool HasRecall);

public sealed record DentalImageDto(
    Guid Id, string Kind, int? Tooth, DateOnly TakenOn, string? Note, string FileName, string ContentType, long SizeBytes, bool Viewable,
    DateTimeOffset UploadedAt, string? UploadedByName, bool EnteredInError, string? ErrorReason);

public sealed record DentalChartDto(
    Guid PatientId, string PatientName, string Mrn, IReadOnlyList<ToothState> Teeth, IReadOnlyList<FindingDto> Findings,
    IReadOnlyList<TreatmentItemDto> Plan, IReadOnlyList<RecallDto> Recalls, FindingFormInfo Form, IReadOnlyList<DentalImageDto>? Images = null, bool CanWrite = true);
