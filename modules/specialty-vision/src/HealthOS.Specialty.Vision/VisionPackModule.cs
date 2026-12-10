using System.Security.Claims;
using HealthOS.Core.Workflows.Contracts;
using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using HealthOS.Specialty.Vision.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HealthOS.Platform.Documents;

namespace HealthOS.Specialty.Vision;

/// <summary>
/// Vision pack for ClinicOS: laterality-aware eye examinations and refraction, procedures and their follow-up visits.
/// Activated per clinic by licence and module activation; when disabled its endpoints disappear (404) and its records are kept.
/// </summary>
public sealed class VisionPackModule : HealthOsModule
{
    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<VisionDbContext>(Manifest.Id, VisionDbContext.SchemaName);
        services.AddModuleDataExport<VisionDbContext>(Manifest.Id, "vision");
        services.AddScoped<VisionService>();
        services.AddScoped<SpectacleService>();
        services.AddScoped<VisionDemoService>();
        services.TryAddSingleton<IPdfRenderer, PdfRenderer>();
        services.Configure<DocumentOptions>(configuration.GetSection("Documents"));
        services.AddScoped<HealthOS.Modules.Sdk.Composition.ISetupContributor, VisionSetup>();
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var g = endpoints.MapGroup("/api/specialty/vision").WithTags("specialty.vision");

        g.MapGet("/follow-ups/due", async (int? days, ClaimsPrincipal user, VisionService s, CancellationToken ct) => TypedResults.Ok(await s.DueFollowUpsAsync(days ?? 14, user, ct)))
            .RequirePermission(VisionService.ReadPermission);

        g.MapGet("/patients/{patientId:guid}/record", async (Guid patientId, ClaimsPrincipal user, VisionService s, CancellationToken ct) =>
                ToResult(await s.RecordAsync(patientId, user, ct)))
            .RequirePermission(VisionService.ReadPermission);

        g.MapPost("/patients/{patientId:guid}/exams", async (Guid patientId, ExamRequest req, ClaimsPrincipal user, VisionService s, CancellationToken ct) =>
                ToResult(await s.RecordExamAsync(patientId, req, user, ct)))
            .RequirePermission(VisionService.WritePermission);

        g.MapPost("/patients/{patientId:guid}/procedures", async (Guid patientId, ProcedureRequest req, ClaimsPrincipal user, VisionService s, CancellationToken ct) =>
                ToResult(await s.RecordProcedureAsync(patientId, req, user, ct)))
            .RequirePermission(VisionService.WritePermission);

        g.MapPost("/patients/{patientId:guid}/spectacles", async (Guid patientId, SpectacleRequest req, ClaimsPrincipal user, SpectacleService s, CancellationToken ct) =>
                ToResult(await s.SignAsync(patientId, req, user, ct)))
            .RequirePermission(SpectacleService.SignPermission);

        g.MapPost("/patients/{patientId:guid}/spectacles/{id:guid}/void", async (Guid patientId, Guid id, VoidSpectacleRequest req, SpectacleService s, CancellationToken ct) =>
                ToResult(await s.VoidAsync(patientId, id, req, ct)))
            .RequirePermission(SpectacleService.SignPermission);

        g.MapGet("/patients/{patientId:guid}/spectacles/{id:guid}/pdf", async (Guid patientId, Guid id, SpectacleService s, CancellationToken ct) =>
            {
                var r = await s.PdfAsync(patientId, id, ct);
                return r.Value is { } pdf ? Results.File(pdf.Bytes, "application/pdf", pdf.FileName) : ToResult(r);
            })
            .RequirePermission(VisionService.ReadPermission);

        g.MapPost("/demo-data", async (VisionDemoRequest req, ClaimsPrincipal user, VisionDemoService s, CancellationToken ct) => ToResult(await s.SeedAsync(req, user, ct)))
            .RequirePermission(VisionDemoService.Permission);

        // Each follow-up step carries its own permission in the workflow (closing needs clinicos.notes.sign); the engine checks it.
        g.MapPost("/patients/{patientId:guid}/follow-ups/{followUpId:guid}/actions/{transitionId}", async (Guid patientId, Guid followUpId, string transitionId, FollowUpStepRequest? req, ClaimsPrincipal user, VisionService s, CancellationToken ct) =>
                ToResult(await s.FollowUpStepAsync(patientId, followUpId, transitionId, req ?? new FollowUpStepRequest(null, null), user, ct)))
            .RequirePermission(VisionService.ReadPermission);
    }

    private static IResult ToResult<T>(VisionResult<T> r)
    {
        if (r.Value is { } v)
        {
            return Results.Ok(v);
        }

        if (r.Errors is { Count: > 0 } errors)
        {
            return Results.ValidationProblem(errors.ToDictionary(e => e.Key, e => new[] { e.Value }), title: r.Problem);
        }

        var status = r.Code switch
        {
            VisionProblems.NotFound or WorkflowProblems.NotFound => StatusCodes.Status404NotFound,
            WorkflowProblems.Forbidden => StatusCodes.Status403Forbidden,
            WorkflowProblems.ReauthenticationRequired => StatusCodes.Status401Unauthorized,
            VisionProblems.Validation or WorkflowProblems.SignatureMeaningRequired => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status409Conflict,
        };
        return Results.Problem(title: r.Problem, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = r.Code });
    }
}
