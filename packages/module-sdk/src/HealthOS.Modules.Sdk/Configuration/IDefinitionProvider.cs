using System.Text.Json;

namespace HealthOS.Modules.Sdk.Configuration;

/// <summary>Published form/workflow definitions of the active tenant (implemented by core.configuration).</summary>
public interface IDefinitionProvider
{
    /// <summary>The given version, or the latest when <paramref name="version"/> is null. Kind: "form" or "workflow".</summary>
    Task<(int Version, JsonElement Document)?> GetAsync(string kind, string code, int? version, CancellationToken cancellationToken);
}
