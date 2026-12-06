using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Context;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HealthOS.Core.Workflows;

/// <summary>
/// Periodically escalates overdue workflow items. Lists active tenants in platform scope, then works inside
/// each tenant's own context, so row-level security applies to every workflow query.
/// </summary>
public sealed class SlaMonitor(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock, ILogger<SlaMonitor> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Workflows:SlaMonitor:Enabled", true))
        {
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, configuration.GetValue("Workflows:SlaMonitor:IntervalMinutes", 5)));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "SLA check failed; retrying at the next interval.");
            }

            await Task.Delay(interval, clock, stoppingToken).ConfigureAwait(false);
        }
    }

    /// <returns>Number of items escalated.</returns>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        IReadOnlyList<Guid> tenants;
        await using (var scope = scopes.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            tenants = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().GetActiveIdsAsync(ct).ConfigureAwait(false);
        }

        var total = 0;
        foreach (var tenantId in tenants)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<RequestContext>().SetTenant(tenantId);
            total += await scope.ServiceProvider.GetRequiredService<WorkflowEngine>().EscalateOverdueAsync(ct).ConfigureAwait(false);
        }

        return total;
    }
}
