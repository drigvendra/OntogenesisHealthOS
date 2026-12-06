using System.Security.Claims;
using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HealthOS.Ai.Assistant;

public sealed record AskRequest(string Question);

public sealed record ReviewRequest(string? Note);

public sealed class AiAssistantModule : HealthOsModule
{
    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<AiDbContext>(Manifest.Id, AiDbContext.SchemaName);
        services.Configure<AiServiceOptions>(configuration.GetSection("Ai"));
        services.AddHttpClient<IAiServiceClient, AiServiceClient>();
        services.AddScoped<KnowledgeIndex>();
        services.AddScoped<AssistantService>();
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var g = endpoints.MapGroup("/api/ai/assistant").WithTags("ai.assistant");

        g.MapPost("/ask", async (AskRequest req, ClaimsPrincipal user, AssistantService assistant, CancellationToken ct) =>
                string.IsNullOrWhiteSpace(req.Question) || req.Question.Trim().Length is < 3 or > 2000
                    ? Results.ValidationProblem(new Dictionary<string, string[]> { ["question"] = ["Ask a question of 3 to 2000 characters."] })
                    : Results.Ok(await assistant.AskAsync(req.Question, user, ct)))
            .RequirePermission("ai.assistant.ask");

        g.MapGet("/drafts/mine", async (ClaimsPrincipal user, AssistantService assistant, CancellationToken ct) =>
                TypedResults.Ok(await assistant.ListAsync(null, mineOnly: true, user, ct)))
            .RequirePermission("ai.assistant.ask");

        g.MapGet("/drafts", async (string? status, ClaimsPrincipal user, AssistantService assistant, CancellationToken ct) =>
                TypedResults.Ok(await assistant.ListAsync(status, mineOnly: false, user, ct)))
            .RequirePermission(AssistantService.ReviewPermission);

        g.MapGet("/drafts/{id:guid}", async (Guid id, ClaimsPrincipal user, AssistantService assistant, CancellationToken ct) =>
                await assistant.GetAsync(id, user, ct) is { } d ? Results.Ok(d) : Results.NotFound())
            .RequirePermission("ai.assistant.ask");

        foreach (var (path, approve) in new[] { ("approve", true), ("reject", false) })
        {
            g.MapPost($"/drafts/{{id:guid}}/{path}", async (Guid id, ReviewRequest? req, ClaimsPrincipal user, AssistantService assistant, CancellationToken ct) =>
                    await assistant.ReviewAsync(id, approve, req?.Note, user, ct) switch
                    {
                        null => Results.NotFound(),
                        ({ } d, _) => Results.Ok(d),
                        (_, var problem) => Results.Conflict(new { title = problem }),
                    })
                .RequirePermission(AssistantService.ReviewPermission);
        }

        g.MapGet("/knowledge", async (KnowledgeIndex index, CancellationToken ct) => TypedResults.Ok(await index.ListAsync(ct)))
            .RequirePermission("ai.assistant.knowledge.manage");

        g.MapPost("/knowledge/documents/{documentId:guid}", async (Guid documentId, KnowledgeIndex index, CancellationToken ct) =>
                await index.IndexAsync(documentId, ct) switch
                {
                    { NotFound: true } => Results.NotFound(),
                    { Problem: { } p } => Results.ValidationProblem(new Dictionary<string, string[]> { ["document"] = [p] }),
                    var r => Results.Ok(new { chunks = r.Chunks, flagged = r.Flagged }),
                })
            .RequirePermission("ai.assistant.knowledge.manage");

        g.MapGet("/usage", async (AssistantService assistant, CancellationToken ct) => Results.Ok(await assistant.UsageAsync(ct)))
            .RequirePermission("ai.assistant.usage.read");
    }
}
