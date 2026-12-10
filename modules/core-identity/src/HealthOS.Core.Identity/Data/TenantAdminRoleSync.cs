using HealthOS.Modules.Sdk.Context;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HealthOS.Core.Identity.Data;

/// <summary>
/// Once at start-up: gives existing tenant administrators the permissions that installed modules added since they were
/// appointed (see <see cref="AccessControl.SyncTenantAdminRolesAsync"/>). Configuration
/// <c>Identity:SyncAdminRolesAtStartup</c> (default true). A failure is logged and never stops the host.
/// </summary>
public sealed class TenantAdminRoleSync(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<TenantAdminRoleSync> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Identity:SyncAdminRolesAtStartup", true))
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            var added = await scope.ServiceProvider.GetRequiredService<AccessControl>().SyncTenantAdminRolesAsync(stoppingToken).ConfigureAwait(false);
            if (added > 0)
            {
                log.LogInformation("Gave tenant administrators {Count} new permission(s) from installed modules.", added);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Could not bring tenant administrator roles up to date; they keep their current permissions.");
        }
    }
}
