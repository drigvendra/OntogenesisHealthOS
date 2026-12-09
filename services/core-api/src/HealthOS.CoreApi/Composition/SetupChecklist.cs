using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;

namespace HealthOS.CoreApi.Composition;

public sealed record SetupGroup(string ModuleId, string ModuleName, IReadOnlyList<SetupStep> Steps);

/// <param name="Required">Steps that count towards completion (optional ones are excluded).</param>
public sealed record SetupChecklist(int Required, int Completed, IReadOnlyList<SetupGroup> Groups);

public static class SetupChecklistEndpoints
{
    /// <summary>
    /// The organization's setup checklist, built from the steps of the modules active in the tenant. Each module judges
    /// its own steps from its own records. Steps the user has no permission to act on are left out, so a front-desk user
    /// sees nothing they cannot do.
    /// </summary>
    public static void MapSetupChecklist(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/core/setup", async (HttpContext http, IRequestContext ctx, IModuleActivation activation, IPermissionEvaluator permissions,
                IEnumerable<ISetupContributor> contributors) =>
            {
                var ct = http.RequestAborted;
                if (ctx.TenantId is null)
                {
                    return TypedResults.Ok(new SetupChecklist(0, 0, []));
                }

                var active = (await activation.GetAllAsync(ct)).Where(a => a.State == ActivationState.Active).ToDictionary(a => a.Id, StringComparer.Ordinal);
                var granted = new Dictionary<string, bool>(StringComparer.Ordinal);
                var groups = new List<SetupGroup>();
                foreach (var c in contributors.Where(c => active.ContainsKey(c.ModuleId)).OrderBy(c => c.Order).ThenBy(c => c.ModuleId, StringComparer.Ordinal))
                {
                    var steps = new List<SetupStep>();
                    foreach (var s in await c.StepsAsync(ct))
                    {
                        if (s.Permission is { } p)
                        {
                            if (!granted.TryGetValue(p, out var ok))
                            {
                                granted[p] = ok = (await permissions.EvaluateAsync(http.User, p, ct)).Granted;
                            }

                            if (!ok)
                            {
                                continue;
                            }
                        }

                        steps.Add(s);
                    }

                    if (steps.Count > 0)
                    {
                        groups.Add(new SetupGroup(c.ModuleId, active[c.ModuleId].Manifest.DisplayName, steps));
                    }
                }

                var required = groups.SelectMany(g => g.Steps).Where(s => !s.Optional).ToList();
                return TypedResults.Ok(new SetupChecklist(required.Count, required.Count(s => s.Done), groups));
            })
            .RequireAuthenticatedUser("Personal: lists only the setup steps this user may act on in the active tenant.");
    }
}
