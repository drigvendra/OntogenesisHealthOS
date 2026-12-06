using System.Security.Claims;
using System.Text.Json;
using HealthOS.Core.Workflows.Contracts;
using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HealthOS.Core.Workflows;

public sealed record StartWorkflowRequest(string DefinitionCode, string SubjectType, string SubjectId, Dictionary<string, JsonElement>? Data);

public sealed record TakeTransitionRequest(string? Comment, string? SignatureMeaning);

public sealed record WorkflowSummary(Guid Id, string DefinitionCode, int DefinitionVersion, string SubjectType, string SubjectId, string State,
    bool Completed, DateTimeOffset StateEnteredAt, DateTimeOffset? DueAt, bool Overdue, DateTimeOffset CreatedAt, string? ManagedBy, string? SubjectLink);

public sealed class CoreWorkflowsModule : HealthOsModule
{
    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<WorkflowsDbContext>(Manifest.Id, WorkflowsDbContext.SchemaName);
        services.AddScoped<WorkflowEngine>();
        services.AddScoped<IWorkflowEngine>(sp => sp.GetRequiredService<WorkflowEngine>());
        services.AddSingleton<SlaMonitor>();
        services.AddHostedService(sp => sp.GetRequiredService<SlaMonitor>());
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var g = endpoints.MapGroup("/api/core/workflows").WithTags("core.workflows");

        g.MapGet("/instances", async (string? subjectType, string? subjectId, bool? open, WorkflowsDbContext db, TimeProvider clock, CancellationToken ct) =>
            {
                var q = db.Instances.AsNoTracking();
                if (!string.IsNullOrEmpty(subjectType)) { q = q.Where(i => i.SubjectType == subjectType); }
                if (!string.IsNullOrEmpty(subjectId)) { q = q.Where(i => i.SubjectId == subjectId); }
                if (open == true) { q = q.Where(i => !i.Completed); }
                var rows = await q.OrderByDescending(i => i.CreatedAt).Take(500).ToListAsync(ct);
                return TypedResults.Ok(rows.Select(i => Summary(i, clock.GetUtcNow())).ToList());
            })
            .RequirePermission("core.workflows.instances.read");

        g.MapGet("/overdue", async (WorkflowsDbContext db, TimeProvider clock, CancellationToken ct) =>
            {
                var now = clock.GetUtcNow();
                var rows = await db.Instances.AsNoTracking().Where(i => !i.Completed && i.DueAt != null && i.DueAt < now)
                    .OrderBy(i => i.DueAt).Take(500).ToListAsync(ct);
                return TypedResults.Ok(rows.Select(i => Summary(i, now)).ToList());
            })
            .RequirePermission("core.workflows.instances.read");

        g.MapGet("/instances/{id:guid}", async (Guid id, ClaimsPrincipal user, IWorkflowEngine engine, CancellationToken ct) =>
                await engine.GetAsync(id, user, ct) is { } dto ? Results.Ok(dto) : Results.NotFound())
            .RequirePermission("core.workflows.instances.read");

        g.MapPost("/instances", async (StartWorkflowRequest req, ClaimsPrincipal user, IWorkflowEngine engine, CancellationToken ct) =>
                ToResult(await engine.StartAsync(req.DefinitionCode, req.SubjectType, req.SubjectId, req.Data, user, ct), created: true))
            .RequirePermission("core.workflows.instances.start");

        // Each transition carries its own permission in the definition; the engine checks it.
        // Items owned by a module are moved only through that module (it enforces its own rules first).
        g.MapPost("/instances/{id:guid}/transitions/{transitionId}", async (Guid id, string transitionId, TakeTransitionRequest? req, ClaimsPrincipal user, IWorkflowEngine engine, CancellationToken ct) =>
                await engine.GetAsync(id, user, ct) is { ManagedBy: not null } managed
                    ? ToResult(new WorkflowResult(null, WorkflowProblems.ManagedByModule, $"This item is managed by {managed.ManagedBy}; open it there ({managed.SubjectLink})."), created: false)
                    : ToResult(await engine.TakeAsync(id, transitionId, user, req?.Comment, req?.SignatureMeaning, ct), created: false))
            .RequirePermission("core.workflows.instances.read");
    }

    private static WorkflowSummary Summary(WorkflowInstance i, DateTimeOffset now) =>
        new(i.Id, i.DefinitionCode, i.DefinitionVersion, i.SubjectType, i.SubjectId, i.State, i.Completed, i.StateEnteredAt, i.DueAt,
            !i.Completed && i.DueAt is { } due && due < now, i.CreatedAt, i.ManagedBy, i.SubjectLink);

    private static IResult ToResult(WorkflowResult r, bool created)
    {
        if (r.Instance is { } dto)
        {
            return created ? Results.Created($"/api/core/workflows/instances/{dto.Id}", dto) : Results.Ok(dto);
        }

        var status = r.ProblemCode switch
        {
            WorkflowProblems.NotFound => StatusCodes.Status404NotFound,
            WorkflowProblems.Forbidden => StatusCodes.Status403Forbidden,
            WorkflowProblems.ReauthenticationRequired => StatusCodes.Status401Unauthorized,
            WorkflowProblems.Conflict => StatusCodes.Status409Conflict,
            WorkflowProblems.DifferentActorRequired or WorkflowProblems.GuardFailed or WorkflowProblems.InvalidTransition or WorkflowProblems.ManagedByModule => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest,
        };
        return Results.Problem(title: r.Problem, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = r.ProblemCode });
    }
}
