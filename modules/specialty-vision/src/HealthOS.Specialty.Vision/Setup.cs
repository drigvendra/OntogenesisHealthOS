using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Configuration;

namespace HealthOS.Specialty.Vision;

/// <summary>Setup: the follow-up steps after eye procedures and the clinic's eye-examination form (the eye-clinic template publishes both).</summary>
internal sealed class VisionSetup(IDefinitionProvider definitions) : ISetupContributor
{
    public string ModuleId => "specialty.vision";

    public int Order => 210;

    public async Task<IReadOnlyList<SetupStep>> StepsAsync(CancellationToken cancellationToken)
    {
        var form = await definitions.GetAsync("form", VisionService.ExamForm, null, cancellationToken).ConfigureAwait(false);
        var followUp = await definitions.GetAsync("workflow", VisionService.FollowUpWorkflow, null, cancellationToken).ConfigureAwait(false);
        return
        [
            new("vision-follow-up-workflow", "Procedure follow-up steps",
                "The steps each follow-up visit after an eye procedure moves through.",
                followUp is not null, "/configuration", "core.configuration.snapshots.publish",
                followUp is { } w ? $"Version {w.Version} published" : "Not published: apply the eye-clinic template or publish a procedure-follow-up workflow"),
            new("vision-exam-form", "Eye-examination form",
                "Extra fields on the eye examination. The built-in form is used until the clinic publishes its own.",
                form is not null, "/configuration", "core.configuration.snapshots.publish",
                form is { } f ? $"Version {f.Version} published" : "Using the built-in form", Optional: true),
        ];
    }
}
