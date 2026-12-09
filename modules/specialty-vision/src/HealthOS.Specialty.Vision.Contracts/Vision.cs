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
    Guid PatientId, string PatientName, string Mrn, decimal IopUpperReference, string FormSource, IReadOnlyList<ExamDto> Exams, IReadOnlyList<ProcedureDto> Procedures,
    IReadOnlyList<SpectaclePrescriptionDto>? Spectacles = null, bool CanPrescribeSpectacles = false);

public static class LensTypes
{
    public const string SingleVision = "single-vision";
    public const string Bifocal = "bifocal";
    public const string Progressive = "progressive";
    public static readonly IReadOnlyList<string> All = [SingleVision, Bifocal, Progressive];
}

public static class PrescriptionKinds
{
    public const string Spectacles = "spectacles";
    public const string ContactLenses = "contact-lenses";
}

public static class ContactLensTypes
{
    public static readonly IReadOnlyList<string> All = ["soft", "soft-toric", "rigid"];
    public static readonly IReadOnlyList<string> Wear = ["daily-wear", "extended-wear"];
    public static readonly IReadOnlyList<string> Replacements = ["daily", "two-weekly", "monthly", "quarterly", "yearly"];
}

public static class LensUsages
{
    public const string Distance = "distance";
    public const string Near = "near";
    public const string Constant = "constant";
    public static readonly IReadOnlyList<string> All = [Distance, Near, Constant];
}

/// <summary>One eye's lens power, copied from the examination when the prescription is signed.</summary>
public sealed record LensDto(decimal? Sphere, decimal? Cylinder, int? Axis, decimal? Add, string? VisualAcuity, decimal? BaseCurve = null, decimal? Diameter = null);

/// <summary>A signed spectacle prescription. Final once signed; a mistake is voided with a reason and a new one is written.</summary>
public sealed record SpectaclePrescriptionDto(
    Guid Id, string Number, Guid ExamId, string LensType, string Usage, decimal? PupillaryDistanceMm, string? Notes, LensDto? Right, LensDto? Left,
    DateOnly ValidUntil, DateTimeOffset SignedAt, string? SignedByName, string SignatureMeaning, string Status, string? VoidReason, DateTimeOffset? VoidedAt,
    string Kind = PrescriptionKinds.Spectacles, string? LensBrand = null, string? Replacement = null);
