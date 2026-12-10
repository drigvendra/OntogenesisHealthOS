using System.Security.Claims;
using System.Text;
using HealthOS.CareOps.Quality.Contracts;
using HealthOS.Core.Workflows.Contracts;
using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HealthOS.CareOps.Quality;

/// <summary>
/// CareOps Quality: controlled documents (author → review → e-signed approval → publish → revise → obsolete),
/// read-and-understood training, deviations with CAPA, and quality reports. Runs on Core alone: no ClinicOS
/// or patient records are involved. Approval and CAPA routing use the core workflow engine; published
/// documents are stored immutably in core.documents (where the optional AI assistant can use them as sources).
/// </summary>
public sealed class CareOpsQualityModule : HealthOsModule
{
    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<QualityDbContext>(Manifest.Id, QualityDbContext.SchemaName);
        services.AddModuleDataExport<QualityDbContext>(Manifest.Id, "quality");
        services.AddScoped<MemberNames>();
        services.AddScoped<ControlledDocumentService>();
        services.AddScoped<TrainingService>();
        services.AddScoped<DeviationService>();
        services.AddScoped<QualityReports>();
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var g = endpoints.MapGroup("/api/careops").WithTags("careops.quality");

        g.MapGet("/me", async (ClaimsPrincipal user, IPermissionEvaluator permissions, CancellationToken ct) =>
            {
                async Task<bool> Has(string permission) => (await permissions.EvaluateAsync(user, permission, ct)).Granted;
                return TypedResults.Ok(new QualityCapabilities(
                    await Has(ControlledDocumentService.ReadPermission), await Has(ControlledDocumentService.AuthorPermission),
                    await Has(ControlledDocumentService.ApprovePermission), await Has(ControlledDocumentService.PublishPermission),
                    await Has(TrainingService.ReadPermission), await Has(TrainingService.ManagePermission),
                    await Has(DeviationService.ReportPermission), await Has(DeviationService.ManagePermission), await Has(QualityReports.Permission)));
            })
            .RequireAuthenticatedUser("Tells the signed-in member which CareOps actions they may take; every action is still checked on its own endpoint.");

        // Controlled documents
        g.MapGet("/documents", async (string? status, string? type, string? q, ClaimsPrincipal user, ControlledDocumentService docs, CancellationToken ct) =>
                TypedResults.Ok(await docs.ListAsync(status, type, q, user, ct)))
            .RequirePermission(ControlledDocumentService.ReadPermission);

        g.MapPost("/documents", async (CreateDocumentRequest req, ClaimsPrincipal user, ControlledDocumentService docs, CancellationToken ct) =>
                ToResult(await docs.CreateAsync(req, user, ct), d => $"/api/careops/documents/{d.Document.Id}"))
            .RequirePermission(ControlledDocumentService.AuthorPermission);

        g.MapGet("/documents/{id:guid}", async (Guid id, ClaimsPrincipal user, ControlledDocumentService docs, CancellationToken ct) =>
                await docs.GetAsync(id, user, ct) is { } d ? Results.Ok(d) : Results.NotFound())
            .RequirePermission(ControlledDocumentService.ReadPermission);

        g.MapGet("/documents/{id:guid}/revisions/{revision:int}", async (Guid id, int revision, ClaimsPrincipal user, ControlledDocumentService docs, CancellationToken ct) =>
                await docs.GetRevisionAsync(id, revision, user, ct) is { } r ? Results.Ok(r) : Results.NotFound())
            .RequirePermission(ControlledDocumentService.ReadPermission);

        g.MapPut("/documents/{id:guid}/draft", async (Guid id, UpdateDraftRequest req, ClaimsPrincipal user, ControlledDocumentService docs, CancellationToken ct) =>
                ToResult(await docs.UpdateDraftAsync(id, req, user, ct)))
            .RequirePermission(ControlledDocumentService.AuthorPermission);

        // Each workflow step carries its own permission (author submits, approver approves with an e-signature); the engine checks it.
        g.MapPost("/documents/{id:guid}/actions/{transitionId}", async (Guid id, string transitionId, ActRequest? req, ClaimsPrincipal user, ControlledDocumentService docs, CancellationToken ct) =>
                ToResult(await docs.ActAsync(id, transitionId, req ?? new ActRequest(null, null), user, ct)))
            .RequirePermission(ControlledDocumentService.ReadPermission);

        g.MapPost("/documents/{id:guid}/publish", async (Guid id, PublishRequest? req, ClaimsPrincipal user, ControlledDocumentService docs, CancellationToken ct) =>
                ToResult(await docs.PublishAsync(id, req ?? new PublishRequest(null, null, null), user, ct)))
            .RequirePermission(ControlledDocumentService.PublishPermission);

        g.MapPost("/documents/{id:guid}/revise", async (Guid id, ReviseRequest req, ClaimsPrincipal user, ControlledDocumentService docs, CancellationToken ct) =>
                ToResult(await docs.ReviseAsync(id, req, user, ct)))
            .RequirePermission(ControlledDocumentService.AuthorPermission);

        g.MapPost("/documents/{id:guid}/obsolete", async (Guid id, ObsoleteRequest req, ClaimsPrincipal user, ControlledDocumentService docs, CancellationToken ct) =>
                ToResult(await docs.ObsoleteAsync(id, req, user, ct)))
            .RequirePermission(ControlledDocumentService.PublishPermission);

        // Training
        g.MapGet("/training/mine", async (TrainingService training, CancellationToken ct) => TypedResults.Ok(await training.MineAsync(ct)))
            .RequirePermission(TrainingService.ReadPermission);

        g.MapPost("/training/{id:guid}/acknowledge", async (Guid id, AcknowledgeRequest req, TrainingService training, CancellationToken ct) =>
                ToResult(await training.AcknowledgeAsync(id, req, ct)))
            .RequirePermission(TrainingService.ReadPermission);

        g.MapGet("/training", async (Guid? documentId, Guid? userId, string? status, TrainingService training, CancellationToken ct) =>
                TypedResults.Ok(await training.ListAsync(documentId, userId, status, ct)))
            .RequirePermission(TrainingService.ManagePermission);

        g.MapGet("/training/people", async (TrainingService training, CancellationToken ct) => TypedResults.Ok(await training.PeopleAsync(ct)))
            .RequirePermission(TrainingService.ManagePermission);

        g.MapPost("/training/assign", async (AssignTrainingRequest req, TrainingService training, CancellationToken ct) =>
                ToResult(await training.AssignAsync(req, ct)))
            .RequirePermission(TrainingService.ManagePermission);

        // Deviations and CAPA
        g.MapGet("/deviations", async (bool? open, string? impact, DeviationService deviations, CancellationToken ct) =>
                TypedResults.Ok(await deviations.ListAsync(open, impact, ct)))
            .RequirePermission(DeviationService.ReportPermission);

        g.MapGet("/deviations/owners", async (DeviationService deviations, CancellationToken ct) => TypedResults.Ok(await deviations.OwnersAsync(ct)))
            .RequirePermission(DeviationService.ManagePermission);

        g.MapPost("/deviations", async (ReportDeviationRequest req, ClaimsPrincipal user, DeviationService deviations, CancellationToken ct) =>
                ToResult(await deviations.ReportAsync(req, user, ct), d => $"/api/careops/deviations/{d.Id}"))
            .RequirePermission(DeviationService.ReportPermission);

        g.MapGet("/deviations/{id:guid}", async (Guid id, ClaimsPrincipal user, DeviationService deviations, CancellationToken ct) =>
                await deviations.GetAsync(id, user, ct) is { } d ? Results.Ok(d) : Results.NotFound())
            .RequirePermission(DeviationService.ReportPermission);

        g.MapPut("/deviations/{id:guid}/root-cause", async (Guid id, RootCauseRequest req, ClaimsPrincipal user, DeviationService deviations, CancellationToken ct) =>
                ToResult(await deviations.RecordRootCauseAsync(id, req, user, ct)))
            .RequirePermission(DeviationService.ManagePermission);

        g.MapPost("/deviations/{id:guid}/capa", async (Guid id, AddCapaRequest req, ClaimsPrincipal user, DeviationService deviations, CancellationToken ct) =>
                ToResult(await deviations.AddActionAsync(id, req, user, ct)))
            .RequirePermission(DeviationService.ManagePermission);

        // The action's owner may complete it without the manage permission; the service checks owner-or-manager.
        g.MapPost("/deviations/{id:guid}/capa/{actionId:guid}/complete", async (Guid id, Guid actionId, CompleteCapaRequest req, ClaimsPrincipal user, DeviationService deviations, CancellationToken ct) =>
                ToResult(await deviations.CompleteActionAsync(id, actionId, req, user, ct)))
            .RequirePermission(DeviationService.ReportPermission);

        g.MapPost("/deviations/{id:guid}/actions/{transitionId}", async (Guid id, string transitionId, ActRequest? req, ClaimsPrincipal user, DeviationService deviations, CancellationToken ct) =>
                ToResult(await deviations.ActAsync(id, transitionId, req ?? new ActRequest(null, null), user, ct)))
            .RequirePermission(DeviationService.ReportPermission);

        // Reports
        g.MapGet("/reports/summary", async (QualityReports reports, CancellationToken ct) => TypedResults.Ok(await reports.SummaryAsync(ct)))
            .RequirePermission(QualityReports.Permission);

        g.MapGet("/reports/training-matrix.csv", async (TrainingService training, CancellationToken ct) =>
                Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(await training.MatrixCsvAsync(ct))).ToArray(),
                    "text/csv; charset=utf-8", "training-matrix.csv"))
            .RequirePermission(QualityReports.Permission);
    }

    private static IResult ToResult<T>(QualityResult<T> r, Func<T, string>? createdAt = null)
    {
        if (r.Value is { } value)
        {
            return createdAt is null ? Results.Ok(value) : Results.Created(createdAt(value), value);
        }

        var status = r.Code switch
        {
            QualityProblems.NotFound or WorkflowProblems.NotFound => StatusCodes.Status404NotFound,
            QualityProblems.Forbidden or WorkflowProblems.Forbidden => StatusCodes.Status403Forbidden,
            WorkflowProblems.ReauthenticationRequired => StatusCodes.Status401Unauthorized,
            QualityProblems.Validation or WorkflowProblems.SignatureMeaningRequired => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status409Conflict,
        };
        return Results.Problem(title: r.Problem, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = r.Code });
    }
}
