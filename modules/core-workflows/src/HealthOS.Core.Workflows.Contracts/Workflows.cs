using System.Security.Claims;
using System.Text.Json;

namespace HealthOS.Core.Workflows.Contracts;

public sealed record WorkflowStepDto(int Seq, string TransitionId, string FromState, string ToState, Guid ActorUserId, DateTimeOffset OccurredAt,
    string? Comment, string? SignatureMeaning, string? SignatureSha256);

public sealed record AvailableTransition(string Id, string Label, string To, bool RequiresESignature, bool RequiresDifferentActor);

public sealed record WorkflowInstanceDto(
    Guid Id, string DefinitionCode, int DefinitionVersion, string SubjectType, string SubjectId, string State, string StateLabel, bool Completed,
    DateTimeOffset StateEnteredAt, DateTimeOffset? DueAt, bool Overdue, DateTimeOffset CreatedAt, Guid CreatedBy,
    IReadOnlyList<WorkflowStepDto> History, IReadOnlyList<AvailableTransition> Available, string? ManagedBy = null, string? SubjectLink = null);

/// <summary>The module that owns a workflow item; only that module moves it (it enforces its own rules first).</summary>
public sealed record WorkflowOwnership(string ModuleId, string SubjectLink);

public static class WorkflowProblems
{
    public const string NotFound = "NOT_FOUND";
    public const string InvalidTransition = "INVALID_TRANSITION";
    public const string Forbidden = "FORBIDDEN";
    public const string DifferentActorRequired = "DIFFERENT_ACTOR_REQUIRED";
    public const string GuardFailed = "GUARD_FAILED";
    public const string ReauthenticationRequired = "REAUTH_REQUIRED";
    public const string SignatureMeaningRequired = "SIGNATURE_MEANING_REQUIRED";
    public const string Conflict = "CONFLICT";
    public const string UnknownDefinition = "UNKNOWN_DEFINITION";
    public const string ManagedByModule = "MANAGED_BY_MODULE";
}

public sealed record WorkflowResult(WorkflowInstanceDto? Instance, string? ProblemCode, string? Problem);

/// <summary>Workflow engine for other modules (active tenant). Transitions are checked and audited by the engine.</summary>
public interface IWorkflowEngine
{
    Task<WorkflowResult> StartAsync(string definitionCode, string subjectType, string subjectId, IReadOnlyDictionary<string, JsonElement>? data, ClaimsPrincipal user, CancellationToken cancellationToken);

    /// <summary>Starts an item owned by a module: the generic workflow API shows it but will not move it.</summary>
    Task<WorkflowResult> StartManagedAsync(string definitionCode, string subjectType, string subjectId, IReadOnlyDictionary<string, JsonElement>? data, WorkflowOwnership owner, ClaimsPrincipal user, CancellationToken cancellationToken);

    Task<WorkflowInstanceDto?> GetAsync(Guid instanceId, ClaimsPrincipal user, CancellationToken cancellationToken);

    Task<WorkflowResult> TakeAsync(Guid instanceId, string transitionId, ClaimsPrincipal user, string? comment, string? signatureMeaning, CancellationToken cancellationToken);
}
