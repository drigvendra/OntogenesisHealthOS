using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Context;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Core.Configuration;

/// <summary>Setup: the organization profile (country and industry) that onboarding records.</summary>
internal sealed class ConfigurationSetup(ConfigurationDbContext db, IRequestContext ctx) : ISetupContributor
{
    public string ModuleId => "core.configuration";

    public int Order => 10;

    public async Task<IReadOnlyList<SetupStep>> StepsAsync(CancellationToken cancellationToken)
    {
        var tenantId = ctx.TenantId;
        var profile = tenantId is null ? null : await db.Profiles.AsNoTracking()
            .SingleOrDefaultAsync(p => p.TenantId == tenantId, cancellationToken).ConfigureAwait(false);
        return
        [
            new("organization-profile", "Organization profile",
                "Country and type of organization, which set the defaults (currency, tax, forms). Set by the HealthOS operator during onboarding.",
                profile is not null, "/configuration", "core.configuration.settings.read",
                profile is null ? "Not set: ask your HealthOS operator to apply a template" : $"{profile.Country} · {profile.Industry}{(profile.Specialty is { } s ? " · " + s : "")}"),
        ];
    }
}
