using HealthOS.Core.Subscriptions.Contracts;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HealthOS.Core.Subscriptions;

public sealed class CoreSubscriptionsModule : HealthOsModule
{
    public const string ReadPermission = "core.subscriptions.read";
    public const string ManagePermission = "core.subscriptions.manage";

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<SubscriptionsDbContext>(Manifest.Id, SubscriptionsDbContext.SchemaName);
        services.AddSingleton(_ => Catalog.LoadEmbedded());
        services.AddScoped<SubscriptionService>();
        services.AddHostedService<SubscriptionRenewalWorker>();
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var g = endpoints.MapGroup("/api/core/subscriptions").WithTags("core.subscriptions");

        g.MapGet("/", async (SubscriptionService s, IPermissionEvaluator permissions, HttpContext http, CancellationToken ct) =>
                TypedResults.Ok(await s.ViewAsync((await permissions.EvaluateAsync(http.User, ManagePermission, ct)).Granted, ct)))
            .RequirePermission(ReadPermission);

        g.MapPost("/quote", async (SubscriptionRequest req, SubscriptionService s, CancellationToken ct) => Result(await s.QuoteAsync(req, ct)))
            .RequirePermission(ReadPermission);

        g.MapPut("/", async (SubscriptionRequest req, SubscriptionService s, CancellationToken ct) => Result(await s.ApplyAsync(req, ct)))
            .RequirePermission(ManagePermission);

        g.MapPost("/cancel", async (SubscriptionService s, CancellationToken ct) => Result(await s.SetCancelAsync(true, ct)))
            .RequirePermission(ManagePermission);

        g.MapPost("/resume", async (SubscriptionService s, CancellationToken ct) => Result(await s.SetCancelAsync(false, ct)))
            .RequirePermission(ManagePermission);

        g.MapPost("/invoices/{invoiceId:guid}/pay", async (Guid invoiceId, SubscriptionService s, CancellationToken ct) => Result(await s.PaySimulatedAsync(invoiceId, ct)))
            .RequirePermission(ManagePermission);

        endpoints.MapGroup("/api/platform/subscriptions").WithTags("platform.subscriptions")
            .MapGet("/", async (SubscriptionService s, ITenantDirectory tenants, CancellationToken ct) => TypedResults.Ok(await s.OverviewAsync(tenants, ct)))
            .RequirePermission("core.subscriptions.overview.read");
    }

    private static IResult Result<T>(SubscriptionResult<T> r) =>
        r.Problems is { } p ? Results.ValidationProblem(p)
        : r.Conflict is { } c ? Results.Problem(c, statusCode: StatusCodes.Status409Conflict)
        : r.NotFound ? Results.NotFound()
        : Results.Ok(r.Value);
}

/// <summary>
/// Renews subscriptions whose period has ended, for every active organization in its own context.
/// Configuration <c>Subscriptions:RenewalWorker:Enabled</c> (default true) and <c>IntervalMinutes</c> (default 60).
/// The billing page also catches up when it is opened, so a stopped worker only delays invoices.
/// </summary>
public sealed class SubscriptionRenewalWorker(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock, ILogger<SubscriptionRenewalWorker> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Subscriptions:RenewalWorker:Enabled", true))
        {
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, configuration.GetValue("Subscriptions:RenewalWorker:IntervalMinutes", 60)));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Subscription renewal run failed; retrying at the next interval.");
            }

            await Task.Delay(interval, clock, stoppingToken).ConfigureAwait(false);
        }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        IReadOnlyList<Guid> tenants;
        await using (var scope = scopes.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            tenants = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().GetActiveIdsAsync(ct).ConfigureAwait(false);
        }

        foreach (var tenantId in tenants)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<RequestContext>().SetTenant(tenantId);
            await scope.ServiceProvider.GetRequiredService<SubscriptionService>().RenewDueAsync(clock.GetUtcNow(), ct).ConfigureAwait(false);
        }
    }
}
