using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Notifications.Contracts;
using HealthOS.Core.Workflows.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HealthOS.Core.Workflows;

public sealed class WorkflowInstance
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string DefinitionCode { get; set; }
    public int DefinitionVersion { get; set; }
    public required string SubjectType { get; set; }
    public required string SubjectId { get; set; }
    public required string State { get; set; }
    public bool Completed { get; set; }
    public string Data { get; set; } = "{}";
    public DateTimeOffset StateEnteredAt { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public DateTimeOffset? OverdueNotifiedAt { get; set; }
    public string? ManagedBy { get; set; }
    public string? SubjectLink { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
}

public sealed class WorkflowStep
{
    public Guid TenantId { get; set; }
    public Guid InstanceId { get; set; }
    public int Seq { get; set; }
    public required string TransitionId { get; set; }
    public required string FromState { get; set; }
    public required string ToState { get; set; }
    public Guid ActorUserId { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string? Comment { get; set; }
    public string? SignatureMeaning { get; set; }
    public string? SignatureSha256 { get; set; }
}

public sealed class WorkflowsDbContext(DbContextOptions<WorkflowsDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "core_workflows";

    protected override string Schema => SchemaName;

    public DbSet<WorkflowInstance> Instances => Set<WorkflowInstance>();
    public DbSet<WorkflowStep> Steps => Set<WorkflowStep>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<WorkflowInstance>(e =>
        {
            e.ToTable("workflow_instance");
            e.HasAlternateKey(x => new { x.TenantId, x.Id });
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.DefinitionCode).HasColumnName("definition_code");
            e.Property(x => x.DefinitionVersion).HasColumnName("definition_version");
            e.Property(x => x.SubjectType).HasColumnName("subject_type");
            e.Property(x => x.SubjectId).HasColumnName("subject_id");
            e.Property(x => x.State).HasColumnName("state");
            e.Property(x => x.Completed).HasColumnName("completed");
            e.Property(x => x.Data).HasColumnName("data").HasColumnType("jsonb");
            e.Property(x => x.StateEnteredAt).HasColumnName("state_entered_at");
            e.Property(x => x.DueAt).HasColumnName("due_at");
            e.Property(x => x.OverdueNotifiedAt).HasColumnName("overdue_notified_at");
            e.Property(x => x.ManagedBy).HasColumnName("managed_by");
            e.Property(x => x.SubjectLink).HasColumnName("subject_link");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
        });
        modelBuilder.Entity<WorkflowStep>(e =>
        {
            e.ToTable("workflow_step");
            e.HasKey(x => new { x.TenantId, x.InstanceId, x.Seq });
            e.HasOne<WorkflowInstance>().WithMany().HasForeignKey(x => new { x.TenantId, x.InstanceId }).HasPrincipalKey(i => new { i.TenantId, i.Id });
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.InstanceId).HasColumnName("instance_id");
            e.Property(x => x.Seq).HasColumnName("seq");
            e.Property(x => x.TransitionId).HasColumnName("transition_id");
            e.Property(x => x.FromState).HasColumnName("from_state");
            e.Property(x => x.ToState).HasColumnName("to_state");
            e.Property(x => x.ActorUserId).HasColumnName("actor_user_id");
            e.Property(x => x.OccurredAt).HasColumnName("occurred_at");
            e.Property(x => x.Comment).HasColumnName("comment");
            e.Property(x => x.SignatureMeaning).HasColumnName("signature_meaning");
            e.Property(x => x.SignatureSha256).HasColumnName("signature_sha256");
        });
    }
}

/// <summary>
/// Executes published workflow definitions. A transition is allowed only from the current state, with the
/// declared permission, when its guard holds, by a different person than the previous step when required,
/// and — for electronic signatures — after re-authentication within the last 5 minutes with MFA and a
/// stated meaning. The signature is a SHA-256 over the signed facts. Steps are append-only and audited.
/// </summary>
public sealed class WorkflowEngine(
    WorkflowsDbContext db, IDefinitionProvider definitions, IPermissionEvaluator permissions, IRequestContext ctx, TimeProvider clock,
    INotifier notifier, IMemberDirectory members) : IWorkflowEngine
{
    public static readonly TimeSpan SignatureFreshness = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<WorkflowResult> StartAsync(string definitionCode, string subjectType, string subjectId, IReadOnlyDictionary<string, JsonElement>? data, ClaimsPrincipal user, CancellationToken cancellationToken) =>
        StartCoreAsync(definitionCode, subjectType, subjectId, data, null, user, cancellationToken);

    public Task<WorkflowResult> StartManagedAsync(string definitionCode, string subjectType, string subjectId, IReadOnlyDictionary<string, JsonElement>? data, WorkflowOwnership owner, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return StartCoreAsync(definitionCode, subjectType, subjectId, data, owner, user, cancellationToken);
    }

    private async Task<WorkflowResult> StartCoreAsync(string definitionCode, string subjectType, string subjectId, IReadOnlyDictionary<string, JsonElement>? data, WorkflowOwnership? owner, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (owner is not null && (string.IsNullOrWhiteSpace(owner.ModuleId) || owner.ModuleId.Length > 64 || !owner.SubjectLink.StartsWith('/') || owner.SubjectLink.Length > 300))
        {
            return new WorkflowResult(null, WorkflowProblems.InvalidTransition, "A managed item needs the owning module id and a relative link.");
        }

        if (await LoadAsync(definitionCode, null, cancellationToken).ConfigureAwait(false) is not { } def)
        {
            return new WorkflowResult(null, WorkflowProblems.UnknownDefinition, $"No published workflow '{definitionCode}'.");
        }

        if (string.IsNullOrWhiteSpace(subjectType) || subjectType.Length > 64 || string.IsNullOrWhiteSpace(subjectId) || subjectId.Length > 128)
        {
            return new WorkflowResult(null, WorkflowProblems.InvalidTransition, "Subject type and id are required.");
        }

        var now = clock.GetUtcNow();
        var instance = new WorkflowInstance
        {
            Id = Guid.CreateVersion7(now),
            TenantId = ctx.TenantId!.Value,
            DefinitionCode = definitionCode,
            DefinitionVersion = def.Version,
            SubjectType = subjectType,
            SubjectId = subjectId,
            State = def.Definition.InitialState,
            Data = JsonSerializer.Serialize(data ?? new Dictionary<string, JsonElement>(), Json),
            StateEnteredAt = now,
            DueAt = Due(def.Definition, def.Definition.InitialState, now),
            ManagedBy = owner?.ModuleId,
            SubjectLink = owner?.SubjectLink,
            CreatedAt = now,
            CreatedBy = ctx.UserId!.Value,
        };
        db.Instances.Add(instance);
        await db.SaveChangesWithAuditAsync(new AuditRecord("core.workflows.instance.started", "workflow", instance.Id.ToString(),
            Details: new Dictionary<string, object?> { ["definition"] = definitionCode, ["version"] = def.Version, ["subjectType"] = subjectType, ["subjectId"] = subjectId, ["managedBy"] = owner?.ModuleId }),
            cancellationToken).ConfigureAwait(false);

        // No notification on start: the new item is with the person who started it.
        return new WorkflowResult(await ToDtoAsync(instance, def.Definition, user, cancellationToken).ConfigureAwait(false), null, null);
    }

    public async Task<WorkflowInstanceDto?> GetAsync(Guid instanceId, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        var instance = await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == instanceId, cancellationToken).ConfigureAwait(false);
        if (instance is null || await LoadAsync(instance.DefinitionCode, instance.DefinitionVersion, cancellationToken).ConfigureAwait(false) is not { } def)
        {
            return null;
        }

        return await ToDtoAsync(instance, def.Definition, user, cancellationToken).ConfigureAwait(false);
    }

    public async Task<WorkflowResult> TakeAsync(Guid instanceId, string transitionId, ClaimsPrincipal user, string? comment, string? signatureMeaning, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var instance = await db.Instances.SingleOrDefaultAsync(i => i.Id == instanceId, cancellationToken).ConfigureAwait(false);
        if (instance is null || await LoadAsync(instance.DefinitionCode, instance.DefinitionVersion, cancellationToken).ConfigureAwait(false) is not { } def)
        {
            return new WorkflowResult(null, WorkflowProblems.NotFound, "Workflow item not found.");
        }

        var t = def.Definition.Transitions.FirstOrDefault(x => x.Id == transitionId);
        if (t is null || t.From != instance.State || instance.Completed)
        {
            return new WorkflowResult(null, WorkflowProblems.InvalidTransition, $"'{transitionId}' is not possible from '{instance.State}'.");
        }

        var actor = ctx.UserId!.Value;
        var steps = await db.Steps.AsNoTracking().Where(s => s.InstanceId == instanceId).OrderBy(s => s.Seq).ToListAsync(cancellationToken).ConfigureAwait(false);
        var (allowed, problemCode, problem) = await CheckAsync(t, instance, steps, user, actor, cancellationToken).ConfigureAwait(false);
        if (!allowed)
        {
            return new WorkflowResult(null, problemCode, problem);
        }

        string? signature = null;
        if (t.RequiresESignature)
        {
            if (HealthOsClaims.SecondFactorRequired && (!HealthOsClaims.HasMultiFactor(user) || !RecentlyAuthenticated(user)))
            {
                return new WorkflowResult(null, WorkflowProblems.ReauthenticationRequired,
                    "Signing requires you to sign in again with multi-factor authentication (within the last 5 minutes).");
            }

            if (string.IsNullOrWhiteSpace(signatureMeaning) || signatureMeaning.Length > 200)
            {
                return new WorkflowResult(null, WorkflowProblems.SignatureMeaningRequired, "State what your signature means, e.g. \"Approved\".");
            }
        }

        var now = clock.GetUtcNow();
        var seq = steps.Count + 1;
        if (t.RequiresESignature)
        {
            var facts = string.Join('|', instance.TenantId, instance.Id, seq, t.Id, actor, now.ToString("O", CultureInfo.InvariantCulture),
                instance.SubjectType, instance.SubjectId, signatureMeaning!.Trim(), instance.Data);
            signature = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(facts)));
        }

        db.Steps.Add(new WorkflowStep
        {
            TenantId = instance.TenantId, InstanceId = instance.Id, Seq = seq, TransitionId = t.Id, FromState = t.From, ToState = t.To, ActorUserId = actor,
            OccurredAt = now, Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim()[..Math.Min(comment.Trim().Length, 2000)],
            SignatureMeaning = t.RequiresESignature ? signatureMeaning!.Trim() : null, SignatureSha256 = signature,
        });
        instance.State = t.To;
        instance.StateEnteredAt = now;
        instance.DueAt = Due(def.Definition, t.To, now);
        instance.OverdueNotifiedAt = null;
        instance.Completed = def.Definition.States.FirstOrDefault(s => s.Id == t.To)?.Terminal == true;

        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord(t.RequiresESignature ? "core.workflows.transition.signed" : "core.workflows.transition.taken", "workflow", instance.Id.ToString(),
                Details: new Dictionary<string, object?> { ["transition"] = t.Id, ["from"] = t.From, ["to"] = t.To, ["seq"] = seq, ["signatureSha256"] = signature }),
                cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return new WorkflowResult(null, WorkflowProblems.Conflict, "Someone else moved this item at the same time. Reload and try again.");
        }

        await NotifyNextAsync(instance, def.Definition, actor, cancellationToken).ConfigureAwait(false);
        return new WorkflowResult(await ToDtoAsync(instance, def.Definition, user, cancellationToken).ConfigureAwait(false), null, null);
    }

    /// <summary>
    /// Tells the people who can take the next step (except whoever just acted), or the starter when the item completes.
    /// Messages name the workflow and state only — never the subject or its data — because they are also emailed.
    /// </summary>
    private async Task NotifyNextAsync(WorkflowInstance instance, WorkflowDefinition def, Guid actor, CancellationToken ct)
    {
        var link = LinkFor(instance);
        var stateLabel = def.States.FirstOrDefault(s => s.Id == instance.State)?.Label ?? instance.State;
        if (instance.Completed)
        {
            if (instance.CreatedBy != actor)
            {
                await notifier.NotifyAsync(new NotificationRequest([instance.CreatedBy], "workflow.completed", $"{def.Title}: an item you started is now {stateLabel}", link), ct)
                    .ConfigureAwait(false);
            }

            return;
        }

        var recipients = new HashSet<Guid>();
        foreach (var permission in def.Transitions.Where(t => t.From == instance.State && t.Permission is not null).Select(t => t.Permission!).Distinct(StringComparer.Ordinal))
        {
            recipients.UnionWith((await members.GetMembersWithPermissionAsync(permission, ct).ConfigureAwait(false)).Select(m => m.UserId));
        }

        recipients.Remove(actor);
        if (recipients.Count > 0)
        {
            await notifier.NotifyAsync(new NotificationRequest(recipients, "workflow.action", $"{def.Title}: an item is {stateLabel} and may need your action", link), ct)
                .ConfigureAwait(false);
        }
    }

    /// <summary>Notifies about items past their target time, once per state entry (called by the SLA monitor in the tenant's context).</summary>
    internal async Task<int> EscalateOverdueAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var overdue = await db.Instances.Where(i => !i.Completed && i.DueAt != null && i.DueAt < now && i.OverdueNotifiedAt == null)
            .OrderBy(i => i.DueAt).Take(200).ToListAsync(ct).ConfigureAwait(false);
        foreach (var instance in overdue)
        {
            if (await LoadAsync(instance.DefinitionCode, instance.DefinitionVersion, ct).ConfigureAwait(false) is not { } def)
            {
                continue;
            }

            instance.OverdueNotifiedAt = now;
            await db.SaveChangesWithAuditAsync(new AuditRecord("core.workflows.sla.breached", "workflow", instance.Id.ToString(),
                Details: new Dictionary<string, object?> { ["state"] = instance.State, ["dueAt"] = instance.DueAt }), ct).ConfigureAwait(false);

            var stateLabel = def.Definition.States.FirstOrDefault(s => s.Id == instance.State)?.Label ?? instance.State;
            var recipients = new HashSet<Guid> { instance.CreatedBy };
            foreach (var permission in def.Definition.Transitions.Where(t => t.From == instance.State && t.Permission is not null).Select(t => t.Permission!).Distinct(StringComparer.Ordinal))
            {
                recipients.UnionWith((await members.GetMembersWithPermissionAsync(permission, ct).ConfigureAwait(false)).Select(m => m.UserId));
            }

            await notifier.NotifyAsync(new NotificationRequest(recipients, "workflow.overdue", $"{def.Definition.Title}: an item has been {stateLabel} past its target time", LinkFor(instance)), ct)
                .ConfigureAwait(false);
        }

        return overdue.Count;
    }

    private async Task<(bool Allowed, string? Code, string? Problem)> CheckAsync(
        WorkflowTransition t, WorkflowInstance instance, IReadOnlyList<WorkflowStep> steps, ClaimsPrincipal user, Guid actor, CancellationToken ct)
    {
        if (t.Permission is not null && !(await permissions.EvaluateAsync(user, t.Permission, ct).ConfigureAwait(false)).Granted)
        {
            return (false, WorkflowProblems.Forbidden, "You do not have permission for this step.");
        }

        if (t.RequiresDifferentActor && (steps.Count > 0 ? steps[^1].ActorUserId : instance.CreatedBy) == actor)
        {
            return (false, WorkflowProblems.DifferentActorRequired, "Another person must take this step (four-eyes rule).");
        }

        if (t.Guard is not null)
        {
            var data = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(instance.Data, Json) ?? [];
            if (!FormEngine.Evaluate(t.Guard, data))
            {
                return (false, WorkflowProblems.GuardFailed, "The item does not meet the conditions for this step.");
            }
        }

        return (true, null, null);
    }

    private static string LinkFor(WorkflowInstance i) => i.SubjectLink ?? $"/workflows/{i.Id}";

    private bool RecentlyAuthenticated(ClaimsPrincipal user) =>
        long.TryParse(user.FindFirstValue("auth_time"), out var epoch) &&
        clock.GetUtcNow() - DateTimeOffset.FromUnixTimeSeconds(epoch) <= SignatureFreshness;

    private static DateTimeOffset? Due(WorkflowDefinition def, string state, DateTimeOffset entered) =>
        def.States.FirstOrDefault(s => s.Id == state)?.SlaHours is { } h ? entered.AddHours(h) : null;

    private async Task<(int Version, WorkflowDefinition Definition)?> LoadAsync(string code, int? version, CancellationToken ct) =>
        await definitions.GetAsync("workflow", code, version, ct).ConfigureAwait(false) is { } d
            ? (d.Version, d.Document.Deserialize<WorkflowDefinition>(Json)!)
            : null;

    private async Task<WorkflowInstanceDto> ToDtoAsync(WorkflowInstance i, WorkflowDefinition def, ClaimsPrincipal? user, CancellationToken ct)
    {
        var steps = await db.Steps.AsNoTracking().Where(s => s.InstanceId == i.Id).OrderBy(s => s.Seq).ToListAsync(ct).ConfigureAwait(false);
        var available = new List<AvailableTransition>();
        if (user is not null && !i.Completed && ctx.UserId is { } actor)
        {
            foreach (var t in def.Transitions.Where(t => t.From == i.State))
            {
                if ((await CheckAsync(t, i, steps, user, actor, ct).ConfigureAwait(false)).Allowed)
                {
                    available.Add(new AvailableTransition(t.Id, t.Label, t.To, t.RequiresESignature, t.RequiresDifferentActor));
                }
            }
        }

        var now = clock.GetUtcNow();
        return new WorkflowInstanceDto(i.Id, i.DefinitionCode, i.DefinitionVersion, i.SubjectType, i.SubjectId, i.State,
            def.States.FirstOrDefault(s => s.Id == i.State)?.Label ?? i.State, i.Completed, i.StateEnteredAt, i.DueAt,
            !i.Completed && i.DueAt is { } due && due < now, i.CreatedAt, i.CreatedBy,
            steps.Select(s => new WorkflowStepDto(s.Seq, s.TransitionId, s.FromState, s.ToState, s.ActorUserId, s.OccurredAt, s.Comment, s.SignatureMeaning, s.SignatureSha256)).ToList(),
            available, i.ManagedBy, i.SubjectLink);
    }
}
