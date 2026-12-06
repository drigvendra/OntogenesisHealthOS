using System.Text.Json;

namespace HealthOS.Specialty.Vision.Contracts;

public static class VisionProblems
{
    public const string NotFound = "NOT_FOUND";
    public const string Validation = "VALIDATION";
    public const string Conflict = "CONFLICT";
    public const string ConsentRequired = "CONSENT_REQUIRED";
    public const string WorkflowNotConfigured = "WORKFLOW_NOT_CONFIGURED";
}

public static class Eyes
{
    public const string Right = "right";
    public const string Left = "left";
    public const string Both = "both";
}

public sealed record EyeMeasurementDto(
    string Eye, string? VisualAcuity, decimal? IopMmHg, bool IopAboveReference, decimal? Sphere, decimal? Cylinder, int? Axis, decimal? Add,
    IReadOnlyDictionary<string, JsonElement> Details);

public sealed record ExamDto(
    Guid Id, DateTimeOffset ExaminedAt, string? ExaminedByName, Guid? EncounterId, Guid? CorrectsExamId, string? CorrectionReason, bool Superseded,
    EyeMeasurementDto? Right, EyeMeasurementDto? Left);

public sealed record FollowUpAction(string Id, string Label, bool RequiresESignature);

public sealed record ProcedureFollowUpDto(
    Guid Id, Guid ProcedureId, Guid PatientId, string? PatientName, string? Mrn, string? ProcedureName, string? Eye, DateOnly DueOn, string State, string StateLabel,
    bool Closed, bool Overdue, string? ReviewNote, IReadOnlyList<FollowUpAction> Available);

public sealed record ProcedureDto(
    Guid Id, string Eye, string Name, string? Note, DateTimeOffset PerformedAt, string? PerformedByName, Guid? EncounterId, IReadOnlyList<ProcedureFollowUpDto> FollowUps);

public sealed record VisionRecordDto(
    Guid PatientId, string PatientName, string Mrn, decimal IopUpperReference, string FormSource, IReadOnlyList<ExamDto> Exams, IReadOnlyList<ProcedureDto> Procedures);
