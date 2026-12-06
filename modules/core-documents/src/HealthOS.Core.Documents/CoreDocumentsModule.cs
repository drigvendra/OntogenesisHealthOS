using HealthOS.Core.Documents.Contracts;
using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace HealthOS.Core.Documents;

public sealed record DocumentSummary(Guid Id, string Title, string Classification, int CurrentVersion, DateTimeOffset CreatedAt);

public sealed class CoreDocumentsModule : HealthOsModule
{
    private const long MaxRequestBytes = 210L * 1024 * 1024;

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<DocumentsDbContext>(Manifest.Id, DocumentsDbContext.SchemaName);
        var options = configuration.GetSection("Storage").Get<StorageOptions>() ?? new StorageOptions();
        if (!string.Equals(options.Provider, "filesystem", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Storage provider '{options.Provider}' is not available yet; use 'filesystem'.");
        }

        services.AddSingleton<IObjectStore>(sp =>
        {
            var root = Path.IsPathRooted(options.FileSystemRoot)
                ? options.FileSystemRoot
                : Path.Combine(sp.GetRequiredService<IHostEnvironment>().ContentRootPath, options.FileSystemRoot);
            return new FileSystemObjectStore(root);
        });
        services.AddSingleton<IMalwareScanner, NoMalwareScanner>();
        services.AddScoped<DocumentService>();
        services.AddScoped<IDocumentStore>(sp => sp.GetRequiredService<DocumentService>());
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var g = endpoints.MapGroup("/api/core/documents").WithTags("core.documents");

        g.MapGet("/", async (DocumentsDbContext db, CancellationToken ct) =>
                TypedResults.Ok(await db.Documents.AsNoTracking().OrderByDescending(d => d.CreatedAt).Take(500)
                    .Select(d => new DocumentSummary(d.Id, d.Title, d.Classification, d.CurrentVersion, d.CreatedAt)).ToListAsync(ct)))
            .RequirePermission("core.documents.files.read");

        g.MapGet("/{id:guid}", async (Guid id, IDocumentStore store, CancellationToken ct) =>
                await store.GetAsync(id, ct) is { } d ? Results.Ok(d) : Results.NotFound())
            .RequirePermission("core.documents.files.read");

        // Uploads use the platform's CSRF header protection (X-CSRF), so ASP.NET's form antiforgery is not used.
        g.MapPost("/", async ([FromForm] string title, [FromForm] string? classification, IFormFile file, IDocumentStore store, CancellationToken ct) =>
            {
                await using var content = file.OpenReadStream();
                var result = await store.CreateAsync(title, classification ?? DocumentClassification.None, file.FileName, content, ct);
                return result.Document is { } d
                    ? Results.Created($"/api/core/documents/{d.Id}", d)
                    : Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [result.Problem ?? "Upload failed."] });
            })
            .RequirePermission("core.documents.files.write")
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes));

        g.MapPost("/{id:guid}/versions", async (Guid id, IFormFile file, IDocumentStore store, CancellationToken ct) =>
            {
                await using var content = file.OpenReadStream();
                var result = await store.AddVersionAsync(id, file.FileName, content, ct);
                return result.Document is { } d ? Results.Ok(d)
                    : result.Problem is null ? Results.NotFound()
                    : Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [result.Problem] });
            })
            .RequirePermission("core.documents.files.write")
            .DisableAntiforgery()
            .WithMetadata(new RequestSizeLimitAttribute(MaxRequestBytes));

        g.MapGet("/{id:guid}/content", async (Guid id, int? version, IDocumentStore store, CancellationToken ct) =>
                await store.OpenAsync(id, version, ct) is { } opened
                    ? Results.File(opened.Content, opened.Version.ContentType, opened.Version.FileName, enableRangeProcessing: false)
                    : Results.NotFound())
            .RequirePermission("core.documents.files.read");

        g.MapGet("/{id:guid}/versions/{version:int}/verify", async (Guid id, int version, DocumentService service, CancellationToken ct) =>
                await service.VerifyAsync(id, version, ct) is { } r
                    ? Results.Ok(new { intact = r.Intact, expectedSha256 = r.Expected, actualSha256 = r.Actual })
                    : Results.NotFound())
            .RequirePermission("core.documents.files.read");
    }
}
