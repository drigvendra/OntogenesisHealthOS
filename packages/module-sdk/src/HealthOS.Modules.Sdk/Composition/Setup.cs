namespace HealthOS.Modules.Sdk.Composition;

/// <summary>
/// One step of setting up an organization, as judged by the module that owns the data.
/// <paramref name="Done"/> must come from the module's own records (never a manual tick), so the checklist always
/// reflects reality. <paramref name="Href"/> is the admin-web path where the step is done; <paramref name="Permission"/>
/// is the permission needed to do it (steps the user cannot act on are hidden from them). Optional steps are shown but
/// do not count towards completion (for example GST, which only registered clinics use).
/// </summary>
public sealed record SetupStep(
    string Key, string Title, string Description, bool Done, string Href, string? Permission = null, string? Detail = null, bool Optional = false);

/// <summary>
/// Contributes setup steps for a module. Registered by the module in DI; the host asks only contributors whose module
/// is active in the tenant, in <see cref="Order"/> (platform first), and runs them in the active tenant's context.
/// </summary>
public interface ISetupContributor
{
    string ModuleId { get; }

    int Order { get; }

    Task<IReadOnlyList<SetupStep>> StepsAsync(CancellationToken cancellationToken);
}
