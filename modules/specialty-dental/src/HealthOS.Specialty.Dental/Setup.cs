using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Configuration;

namespace HealthOS.Specialty.Dental;

/// <summary>Setup: the clinic's tooth-finding form and treatment-plan stages (the dental-clinic template publishes both).</summary>
internal sealed class DentalSetup(IDefinitionProvider definitions) : ISetupContributor
{
    public string ModuleId => "specialty.dental";

    public int Order => 200;

    public async Task<IReadOnlyList<SetupStep>> StepsAsync(CancellationToken cancellationToken)
    {
        var form = await definitions.GetAsync("form", DentalService.FindingForm, null, cancellationToken).ConfigureAwait(false);
        var plan = await definitions.GetAsync("workflow", DentalService.PlanWorkflow, null, cancellationToken).ConfigureAwait(false);
        return
        [
            new("dental-plan-workflow", "Treatment-plan stages",
                "The stages each planned treatment moves through (for example planned, accepted, in progress, completed).",
                plan is not null, "/configuration", "core.configuration.snapshots.publish",
                plan is { } p ? $"Version {p.Version} published" : "Not published: apply the dental-clinic template or publish a treatment-plan workflow"),
            new("dental-finding-form", "Tooth-finding form",
                "The findings and fields offered on the dental chart. The built-in form is used until the clinic publishes its own.",
                form is not null, "/configuration", "core.configuration.snapshots.publish",
                form is { } f ? $"Version {f.Version} published" : "Using the built-in form", Optional: true),
        ];
    }
}
