using System.Security.Claims;
using HealthOS.Core.Workflows.Contracts;
using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using HealthOS.Specialty.Dental.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HealthOS.Platform.Documents;

namespace HealthOS.Specialty.Dental;

/// <summary>
/// Dental pack for ClinicOS: odontogram (FDI tooth findings), treatment plan with stages, recalls. Activated per clinic by
/// licence and module activation; when disabled its endpoints disappear (404) and its records are kept.
/// </summary>
public sealed class DentalPackModule : HealthOsModule
{
    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<DentalDbContext>(Manifest.Id, DentalDbContext.SchemaName);
        services.AddModuleDataExport<DentalDbContext>(Manifest.Id, "dental");
        services.AddScoped<DentalService>();
        services.AddScoped<DentalImageService>();
        services.AddScoped<DentalDemoService>();
        services.AddScoped<HealthOS.Modules.Sdk.Composition.ISetupContributor, DentalSetup>();
        services.AddScoped<PeriodontalService>();
        services.AddScoped<LabOrderService>();
        services.TryAddSingleton<IPdfRenderer, PdfRenderer>();
        services.Configure<DocumentOptions>(configuration.GetSection("Documents"));
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var g = endpoints.MapGroup("/api/specialty/dental").WithTags("specialty.dental");

        g.MapGet("/patients/{patientId:guid}/perio", async (Guid patientId, PeriodontalService s, CancellationToken ct) => ToResult(await s.ListAsync(patientId, ct)))
            .RequirePermission(DentalService.ReadPermission);
        g.MapPost("/patients/{patientId:guid}/perio", async (Guid patientId, PerioExamRequest req, PeriodontalService s, CancellationToken ct) => ToResult(await s.RecordAsync(patientId, req, ct)))
            .RequirePermission(DentalService.WritePermission);

        g.MapGet("/lab-orders/options", async (LabOrderService s, CancellationToken ct) => TypedResults.Ok(await s.OptionsAsync(ct)))
            .RequirePermission(DentalService.ReadPermission);
        g.MapGet("/lab-orders/open", async (LabOrderService s, CancellationToken ct) => TypedResults.Ok(await s.OpenAsync(ct)))
            .RequirePermission(DentalService.ReadPermission);
        g.MapGet("/patients/{patientId:guid}/lab-orders", async (Guid patientId, LabOrderService s, CancellationToken ct) => ToResult(await s.ForPatientAsync(patientId, ct)))
            .RequirePermission(DentalService.ReadPermission);
        g.MapPost("/patients/{patientId:guid}/lab-orders", async (Guid patientId, LabOrderRequest req, LabOrderService s, CancellationToken ct) => ToResult(await s.CreateAsync(patientId, req, ct)))
            .RequirePermission(DentalService.WritePermission);
        g.MapPost("/patients/{patientId:guid}/lab-orders/{id:guid}/{action}",
                async (Guid patientId, Guid id, string action, LabOrderActionRequest? req, LabOrderService s, CancellationToken ct) => ToResult(await s.ActAsync(patientId, id, action, req, ct)))
            .RequirePermission(DentalService.WritePermission);
        g.MapGet("/patients/{patientId:guid}/lab-orders/{id:guid}/slip.pdf", async (Guid patientId, Guid id, LabOrderService s, CancellationToken ct) =>
            {
                var r = await s.SlipAsync(patientId, id, ct);
                return r.Value is { } pdf ? Results.File(pdf.Bytes, "application/pdf", pdf.FileName) : ToResult(r);
            })
            .RequirePermission(DentalService.ReadPermission);

        // Demo data for the patients ClinicOS demo data created (only where the deployment allows it, and only with no dental records yet).
        g.MapPost("/demo-data", async (DentalDemoRequest req, ClaimsPrincipal user, DentalDemoService s, CancellationToken ct) => ToResult(await s.SeedAsync(req, user, ct)))
            .RequirePermission(DentalDemoService.Permission);

        g.MapGet("/recalls/due", async (int? days, DentalService s, CancellationToken ct) => TypedResults.Ok(await s.DueRecallsAsync(days ?? 30, ct)))
            .RequirePermission(DentalService.ReadPermission);

        g.MapGet("/patients/{patientId:guid}/chart", async (Guid patientId, ClaimsPrincipal user, DentalService s, CancellationToken ct) =>
                ToResult(await s.ChartAsync(patientId, user, ct)))
            .RequirePermission(DentalService.ReadPermission);

        g.MapPost("/patients/{patientId:guid}/findings", async (Guid patientId, RecordFindingRequest req, ClaimsPrincipal user, DentalService s, CancellationToken ct) =>
                ToResult(await s.RecordFindingAsync(patientId, req, user, ct)))
            .RequirePermission(DentalService.WritePermission);

        g.MapPost("/patients/{patientId:guid}/findings/{findingId:guid}/entered-in-error", async (Guid patientId, Guid findingId, EnteredInErrorRequest req, ClaimsPrincipal user, DentalService s, CancellationToken ct) =>
                ToResult(await s.MarkInErrorAsync(patientId, findingId, req, user, ct)))
            .RequirePermission(DentalService.WritePermission);

        g.MapPost("/patients/{patientId:guid}/plan", async (Guid patientId, PlanItemRequest req, ClaimsPrincipal user, DentalService s, CancellationToken ct) =>
                ToResult(await s.PlanAsync(patientId, req, user, ct)))
            .RequirePermission(DentalService.WritePermission);

        // Each stage step carries its own permission in the workflow (e.g. completion needs clinicos.notes.sign); the engine checks it.
        g.MapPost("/patients/{patientId:guid}/plan/{itemId:guid}/actions/{transitionId}", async (Guid patientId, Guid itemId, string transitionId, StageRequest? req, ClaimsPrincipal user, DentalService s, CancellationToken ct) =>
                ToResult(await s.StageAsync(patientId, itemId, transitionId, req ?? new StageRequest(null, null), user, ct)))
            .RequirePermission(DentalService.ReadPermission);

        // Images: multipart upload; the file is stored in core.documents (PHI) and its type confirmed from its content.
        g.MapPost("/patients/{patientId:guid}/images", async (Guid patientId, HttpRequest request, DentalImageService s, CancellationToken ct) =>
            {
                var form = await request.ReadFormAsync(ct);
                int? tooth = int.TryParse(form["tooth"], out var t) ? t : null;
                DateOnly? takenOn = DateOnly.TryParse(form["takenOn"], System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
                Guid? encounterId = Guid.TryParse(form["encounterId"], out var e) ? e : null;
                return ToResult(await s.UploadAsync(patientId, form.Files["file"], form["kind"].ToString(), tooth, takenOn, form["note"].ToString(), encounterId, ct));
            })
            .RequirePermission(DentalService.WritePermission)
            .DisableAntiforgery();

        g.MapGet("/patients/{patientId:guid}/images/{imageId:guid}/content", async (Guid patientId, Guid imageId, DentalImageService s, CancellationToken ct) =>
                await s.OpenAsync(patientId, imageId, ct) is { } file ? Results.Stream(file.Content, file.ContentType, file.FileName) : Results.NotFound())
            .RequirePermission(DentalService.ReadPermission);

        g.MapPost("/patients/{patientId:guid}/images/{imageId:guid}/entered-in-error", async (Guid patientId, Guid imageId, EnteredInErrorRequest req, DentalImageService s, CancellationToken ct) =>
                ToResult(await s.MarkInErrorAsync(patientId, imageId, req, ct)))
            .RequirePermission(DentalService.WritePermission);

        g.MapPost("/patients/{patientId:guid}/recalls", async (Guid patientId, RecallRequest req, ClaimsPrincipal user, DentalService s, CancellationToken ct) =>
                ToResult(await s.AddRecallAsync(patientId, req, user, ct)))
            .RequirePermission(DentalService.WritePermission);

        g.MapPost("/patients/{patientId:guid}/recalls/{recallId:guid}/close", async (Guid patientId, Guid recallId, CloseRecallRequest req, ClaimsPrincipal user, DentalService s, CancellationToken ct) =>
                ToResult(await s.CloseRecallAsync(patientId, recallId, req, user, ct)))
            .RequirePermission(DentalService.WritePermission);
    }

    private static IResult ToResult<T>(DentalResult<T> r)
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
            DentalProblems.NotFound or WorkflowProblems.NotFound => StatusCodes.Status404NotFound,
            WorkflowProblems.Forbidden => StatusCodes.Status403Forbidden,
            WorkflowProblems.ReauthenticationRequired => StatusCodes.Status401Unauthorized,
            DentalProblems.Validation or WorkflowProblems.SignatureMeaningRequired => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status409Conflict,
        };
        return Results.Problem(title: r.Problem, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = r.Code });
    }
}
