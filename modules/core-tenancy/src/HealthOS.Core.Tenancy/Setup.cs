using HealthOS.Modules.Sdk.Composition;

namespace HealthOS.Core.Tenancy;

/// <summary>Setup: the letterhead used on every printed document.</summary>
internal sealed class TenancySetup(BrandProfileService branding) : ISetupContributor
{
    public string ModuleId => "core.tenancy";

    public int Order => 20;

    public async Task<IReadOnlyList<SetupStep>> StepsAsync(CancellationToken cancellationToken)
    {
        var (p, _) = await branding.GetAsync(cancellationToken).ConfigureAwait(false);
        var done = p.Saved && !string.IsNullOrWhiteSpace(p.AddressLine1) && !string.IsNullOrWhiteSpace(p.City) && !string.IsNullOrWhiteSpace(p.Phone);
        var missing = new List<string>();
        if (!p.Saved || string.IsNullOrWhiteSpace(p.AddressLine1) || string.IsNullOrWhiteSpace(p.City))
        {
            missing.Add("address");
        }

        if (string.IsNullOrWhiteSpace(p.Phone))
        {
            missing.Add("phone");
        }

        if (!p.HasLogo)
        {
            missing.Add("logo (optional)");
        }

        return
        [
            new("letterhead", "Letterhead and time zone",
                "Name, address, phone, registration number and logo on invoices, receipts and prescriptions; the time zone used for appointments.",
                done, "/organization/branding", "core.tenancy.structure.manage",
                missing.Count == 0 ? $"Time zone {p.TimeZone}" : "Missing: " + string.Join(", ", missing)),
        ];
    }
}
