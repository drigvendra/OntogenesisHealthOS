using System.Security.Claims;
using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using HealthOS.Platform.Documents;
using HealthOS.Specialty.General.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HealthOS.Specialty.General;

/// <summary>
/// General practice pack for ClinicOS: vital signs and medical certificates. Activated per clinic by licence and module
/// activation; when disabled its endpoints disappear (404) and its records are kept.
/// </summary>
public sealed class GeneralPracticeModule : HealthOsModule
{
    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<GeneralDbContext>(Manifest.Id, GeneralDbContext.SchemaName);
        services.AddModuleDataExport<GeneralDbContext>(Manifest.Id, "general-practice");
        services.AddScoped<VitalsService>();
        services.AddScoped<CertificateService>();
        services.AddScoped<ConditionService>();
        services.AddScoped<GeneralDemoService>();
        services.TryAddSingleton<IPdfRenderer, PdfRenderer>();
        services.Configure<DocumentOptions>(configuration.GetSection("Documents"));
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var g = endpoints.MapGroup("/api/specialty/general").WithTags("specialty.general");

        g.MapGet("/patients/{patientId:guid}/record", async (Guid patientId, ClaimsPrincipal user, VitalsService s, CancellationToken ct) =>
                ToResult(await s.RecordAsync(patientId, user, ct)))
            .RequirePermission(VitalsService.ReadPermission);

        g.MapPost("/patients/{patientId:guid}/vitals", async (Guid patientId, VitalsRequest req, ClaimsPrincipal user, VitalsService s, CancellationToken ct) =>
                ToResult(await s.RecordVitalsAsync(patientId, req, user, ct)))
            .RequirePermission(VitalsService.WritePermission);

        g.MapPost("/patients/{patientId:guid}/conditions", async (Guid patientId, ConditionRequest req, ConditionService s, CancellationToken ct) =>
                ToResult(await s.AddAsync(patientId, req, ct)))
            .RequirePermission(ConditionService.WritePermission);

        g.MapPost("/patients/{patientId:guid}/conditions/{id:guid}/status", async (Guid patientId, Guid id, ConditionStatusRequest req, ConditionService s, CancellationToken ct) =>
                ToResult(await s.ChangeStatusAsync(patientId, id, req, ct)))
            .RequirePermission(ConditionService.WritePermission);

        g.MapGet("/conditions", async (ConditionService s, CancellationToken ct) => TypedResults.Ok(await s.SummaryAsync(ct)))
            .RequirePermission(VitalsService.ReadPermission);

        g.MapGet("/conditions/patients", async (string name, ConditionService s, CancellationToken ct) => TypedResults.Ok(await s.PatientsAsync(name, ct)))
            .RequirePermission(VitalsService.ReadPermission);

        g.MapGet("/certificates", async (int? days, CertificateService s, CancellationToken ct) => TypedResults.Ok(await s.RecentAsync(days ?? 30, ct)))
            .RequirePermission(VitalsService.ReadPermission);

        g.MapPost("/patients/{patientId:guid}/certificates", async (Guid patientId, CertificateRequest req, ClaimsPrincipal user, CertificateService s, CancellationToken ct) =>
                ToResult(await s.SignAsync(patientId, req, user, ct)))
            .RequirePermission(CertificateService.SignPermission);

        g.MapPost("/patients/{patientId:guid}/certificates/{id:guid}/void", async (Guid patientId, Guid id, VoidCertificateRequest req, CertificateService s, CancellationToken ct) =>
                ToResult(await s.VoidAsync(patientId, id, req, ct)))
            .RequirePermission(CertificateService.SignPermission);

        g.MapGet("/patients/{patientId:guid}/certificates/{id:guid}/pdf", async (Guid patientId, Guid id, CertificateService s, CancellationToken ct) =>
            {
                var r = await s.PdfAsync(patientId, id, ct);
                return r.Value is { } pdf ? Results.File(pdf.Bytes, "application/pdf", pdf.FileName) : ToResult(r);
            })
            .RequirePermission(VitalsService.ReadPermission);

        g.MapPost("/demo-data", async (GeneralDemoRequest req, ClaimsPrincipal user, GeneralDemoService s, CancellationToken ct) => ToResult(await s.SeedAsync(req, user, ct)))
            .RequirePermission(GeneralDemoService.Permission);
    }

    private static IResult ToResult<T>(GeneralResult<T> r)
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
            GeneralProblems.NotFound => StatusCodes.Status404NotFound,
            GeneralProblems.ReauthenticationRequired => StatusCodes.Status401Unauthorized,
            GeneralProblems.Validation or GeneralProblems.SignatureMeaningRequired => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status409Conflict,
        };
        return Results.Problem(title: r.Problem, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = r.Code });
    }
}
