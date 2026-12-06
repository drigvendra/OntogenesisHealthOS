namespace HealthOS.CareOps.Quality.Contracts;

public static class DocumentTypes
{
    public const string Sop = "sop";
    public const string Policy = "policy";
    public const string WorkInstruction = "work-instruction";
    public const string Form = "form";

    public static readonly IReadOnlyDictionary<string, string> NumberPrefixes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Sop] = "SOP", [Policy] = "POL", [WorkInstruction] = "WI", [Form] = "FRM",
    };
}

/// <summary>Stored lifecycle of a revision. Whether a published revision is in force is computed: see <see cref="Effectiveness"/>.</summary>
public static class RevisionStatus
{
    public const string Draft = "draft";
    public const string InReview = "in-review";
    public const string Approved = "approved";
    public const string Published = "published";
    public const string Withdrawn = "withdrawn";
}

public static class Effectiveness
{
    public const string Effective = "effective";
    public const string Scheduled = "scheduled";
    public const string Superseded = "superseded";
    public const string Obsolete = "obsolete";
}

public static class TrainingStatus
{
    public const string Open = "open";
    public const string Overdue = "overdue";
    public const string Completed = "completed";
    public const string Superseded = "superseded";
}

public static class QualityProblems
{
    public const string NotFound = "NOT_FOUND";
    public const string Validation = "VALIDATION";
    public const string Conflict = "CONFLICT";
    public const string Forbidden = "FORBIDDEN";
    public const string WorkflowNotConfigured = "WORKFLOW_NOT_CONFIGURED";
    public const string DifferentActorRequired = "DIFFERENT_ACTOR_REQUIRED";
}

/// <summary>What the signed-in member may do in CareOps (so the UI offers only those actions; the API still checks each one).</summary>
public sealed record QualityCapabilities(
    bool ReadDocuments, bool Author, bool Approve, bool Publish, bool Training, bool ManageTraining, bool ReportDeviations, bool ManageDeviations, bool Reports);

/// <summary>A member who can be given work (training or a CAPA action); no contact details.</summary>
public sealed record PersonDto(Guid UserId, string? DisplayName);

public sealed record WorkflowStepView(int Seq, string Action, string From, string To, Guid ActorUserId, string? ActorName, DateTimeOffset OccurredAt,
    string? Comment, string? SignatureMeaning, string? SignatureSha256);

public sealed record WorkflowActionView(string Id, string Label, string To, bool RequiresESignature);

public sealed record WorkflowView(Guid InstanceId, string State, string StateLabel, DateTimeOffset? DueAt, bool Overdue,
    IReadOnlyList<WorkflowStepView> History, IReadOnlyList<WorkflowActionView> Available);

public sealed record ControlledDocumentDto(
    Guid Id, string Number, string Type, string Title, Guid OwnerUserId, string? OwnerName, string Status, int ReviewIntervalMonths,
    int? EffectiveRevision, DateTimeOffset? EffectiveFrom, DateTimeOffset? NextReviewDue, bool ReviewOverdue,
    int LatestRevision, string LatestStatus, Guid? CoreDocumentId, DateTimeOffset CreatedAt,
    DateTimeOffset? ObsoletedAt, string? ObsoleteReason);

public sealed record RevisionSummary(
    Guid Id, int Revision, string Title, string Status, string? Effectiveness, string? ChangeSummary,
    DateTimeOffset CreatedAt, Guid CreatedBy, string? CreatedByName, DateTimeOffset? ApprovedAt, Guid? ApprovedBy, string? ApprovedByName,
    DateTimeOffset? PublishedAt, DateTimeOffset? EffectiveFrom);

public sealed record RevisionDto(
    RevisionSummary Summary, string Content, string? ContentSha256, string? ApprovalSignatureSha256, int? CoreDocumentVersion,
    bool CanEdit, WorkflowView? Workflow);

public sealed record DocumentDetailDto(ControlledDocumentDto Document, IReadOnlyList<RevisionSummary> Revisions);

public sealed record TrainingAssignmentDto(
    Guid Id, Guid DocumentId, string DocumentNumber, string DocumentTitle, Guid RevisionId, int Revision, Guid UserId, string? UserName,
    DateTimeOffset AssignedAt, DateTimeOffset DueAt, DateTimeOffset? AcknowledgedAt, string? AcknowledgementSha256, string Status);

public sealed record CapaActionDto(
    Guid Id, string Kind, string Description, Guid OwnerUserId, string? OwnerName, DateTimeOffset DueAt,
    DateTimeOffset? CompletedAt, Guid? CompletedBy, string? CompletionNote, bool Overdue);

public sealed record DeviationSummary(
    Guid Id, string Number, string Title, string Category, string Impact, string State, string StateLabel, bool Closed,
    DateTimeOffset ReportedAt, int OpenActions, int OverdueActions);

public sealed record DeviationDto(
    Guid Id, string Number, string Title, string Category, string Impact, string Description, string? ImmediateAction,
    DateTimeOffset OccurredAt, DateTimeOffset ReportedAt, Guid ReportedBy, string? ReportedByName, Guid? RelatedDocumentId, string? RelatedDocumentNumber,
    string? RootCause, string State, string StateLabel, bool Closed, DateTimeOffset? ClosedAt,
    IReadOnlyList<CapaActionDto> Actions, WorkflowView? Workflow);

public sealed record DocumentCounts(int Effective, int Drafting, int InReview, int AwaitingPublication, int Obsolete, int ReviewOverdue);

public sealed record TrainingCounts(int Assigned, int Completed, int Open, int Overdue, double? CompletionRate);

public sealed record DeviationCounts(int Open, int Minor, int Major, int Critical, int OpenActions, int OverdueActions, int ClosedLast90Days);

public sealed record QualitySummaryDto(DateTimeOffset GeneratedAt, DocumentCounts Documents, TrainingCounts Training, DeviationCounts Deviations);
