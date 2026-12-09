using HealthOS.Core.Identity.Data;
using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Context;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Core.Identity;

/// <summary>Setup: colleagues invited, and everyone holding a role.</summary>
internal sealed class IdentitySetup(IdentityDbContext db, IRequestContext ctx) : ISetupContributor
{
    public string ModuleId => "core.identity";

    public int Order => 30;

    public async Task<IReadOnlyList<SetupStep>> StepsAsync(CancellationToken cancellationToken)
    {
        var tenantId = ctx.TenantId;
        var active = await db.Memberships.AsNoTracking().Where(m => m.TenantId == tenantId && m.Status == MembershipStatus.Active)
            .Select(m => m.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var withRole = await db.RoleAssignments.AsNoTracking().Where(a => a.TenantId == tenantId && active.Contains(a.UserId))
            .Select(a => a.UserId).Distinct().CountAsync(cancellationToken).ConfigureAwait(false);
        var without = active.Count - withRole;
        return
        [
            new("colleagues", "Add your colleagues",
                "Each person signs in once, then an administrator adds them by email.",
                active.Count > 1, "/members", "core.identity.users.manage",
                active.Count == 1 ? "Only you so far" : $"{active.Count} active members"),
            new("roles", "Give everyone a role",
                "Roles decide what each person may see and do (for example dentist, front desk).",
                active.Count > 1 && without == 0, "/members", "core.identity.roles.manage",
                without > 0 ? $"{without} member{(without == 1 ? "" : "s")} without a role" : null),
        ];
    }
}
