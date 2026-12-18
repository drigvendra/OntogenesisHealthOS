using HealthOS.Core.Identity.Contracts;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Core.Identity.Data;

/// <summary>Creates or updates tenant roles from templates (platform scope during onboarding).</summary>
internal sealed class RoleAdministration(IdentityDbContext db, PermissionCatalog catalog, TimeProvider clock) : HealthOS.Modules.Sdk.Composition.IRoleAdministration
{
    public async Task<IReadOnlyList<string>> EnsureRoleAsync(Guid tenantId, HealthOS.Modules.Sdk.Composition.RoleTemplate role, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(role);
        var problems = role.Permissions
            .Where(p => catalog.Find(p) is not { Scope: HealthOS.Modules.Sdk.Manifest.PermissionScope.Tenant })
            .Select(p => $"role '{role.Code}': unknown or non-tenant permission '{p}'")
            .ToList();
        if (role.Code == TenantAdminRoleCodes.TenantAdmin)
        {
            problems.Add("'tenant-admin' is managed by the platform");
        }

        if (problems.Count > 0)
        {
            return problems;
        }

        var now = clock.GetUtcNow();
        var existing = await db.Roles.SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Code == role.Code, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            existing = new Role { Id = Guid.CreateVersion7(now), TenantId = tenantId, Code = role.Code, Name = role.Name, CreatedAt = now };
            db.Roles.Add(existing);
        }

        existing.Name = role.Name;
        var current = await db.RolePermissions.Where(p => p.RoleId == existing.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        db.RolePermissions.RemoveRange(current.Where(p => !role.Permissions.Contains(p.Permission)));
        foreach (var p in role.Permissions.Distinct().Except(current.Select(c => c.Permission)))
        {
            db.RolePermissions.Add(new RolePermission { TenantId = tenantId, RoleId = existing.Id, Permission = p });
        }

        await db.SaveChangesWithAuditAsync(new AuditRecord("core.identity.role.ensured", "role", existing.Id.ToString(),
            Details: new Dictionary<string, object?> { ["tenantId"] = tenantId, ["code"] = role.Code, ["permissions"] = role.Permissions.ToArray() }), cancellationToken).ConfigureAwait(false);
        return [];
    }
}

internal static class TenantAdminRoleCodes
{
    public const string TenantAdmin = "tenant-admin";
}

/// <summary>Role codes of a user in the active tenant (row-level security limits to that tenant).</summary>
internal sealed class UserRoles(IdentityDbContext db) : HealthOS.Modules.Sdk.Configuration.IUserRoles
{
    public async Task<IReadOnlyList<string>> GetRoleCodesAsync(Guid userId, CancellationToken cancellationToken) =>
        await (from a in db.RoleAssignments.AsNoTracking()
               join r in db.Roles.AsNoTracking() on a.RoleId equals r.Id
               where a.UserId == userId && a.SiteId == null
               orderby r.IsSystem descending, r.Code
               select r.Code).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false);
}

/// <summary>Used by the host's operator CLI (database access required; never exposed over HTTP).</summary>
public interface IOperatorAdministration
{
    /// <returns>False if no user with that email has signed in yet.</returns>
    Task<bool> GrantOperatorByEmailAsync(string email, CancellationToken ct);
}

internal sealed class AccessControl(IdentityDbContext db, PermissionCatalog catalog, TimeProvider clock) : IAccessControl, IOperatorAdministration
{
    public async Task<bool> GrantOperatorByEmailAsync(string email, CancellationToken ct)
    {
        if (await FindUserByEmailAsync(email, ct).ConfigureAwait(false) is not { } user)
        {
            return false;
        }

        await GrantPlatformOperatorAsync(user.Id, grantedBy: null, ct).ConfigureAwait(false);
        return true;
    }

    public const string TenantAdminRoleCode = "tenant-admin";

    public async Task<IReadOnlyList<Guid>> GetActiveTenantIdsAsync(Guid userId, CancellationToken cancellationToken) =>
        await db.Memberships.AsNoTracking()
            .Where(m => m.UserId == userId && m.Status == MembershipStatus.Active)
            .Select(m => m.TenantId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

    public Task<bool> IsActiveMemberAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
        db.Memberships.AsNoTracking().AnyAsync(
            m => m.UserId == userId && m.TenantId == tenantId && m.Status == MembershipStatus.Active, cancellationToken);

    public async Task<bool> HasTenantAccessAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken) =>
        await IsActiveMemberAsync(userId, tenantId, cancellationToken).ConfigureAwait(false) ||
        await HasActiveBreakGlassAsync(userId, tenantId, cancellationToken).ConfigureAwait(false);

    public Task<bool> HasActiveBreakGlassAsync(Guid userId, Guid tenantId, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        return db.BreakGlassGrants.AsNoTracking().AnyAsync(
            g => g.UserId == userId && g.TenantId == tenantId && g.ApprovedBy != null && g.ExpiresAt > now, cancellationToken);
    }

    public Task<bool> IsPlatformOperatorAsync(Guid userId, CancellationToken cancellationToken) =>
        db.PlatformOperators.AsNoTracking().AnyAsync(o => o.UserId == userId, cancellationToken);

    /// <summary>
    /// Makes a user administrator of a tenant: membership, the system "tenant-admin" role with every
    /// tenant-scoped permission in this package (kept in sync on every call), and the assignment.
    /// Runs in platform scope. Idempotent.
    /// </summary>
    public async Task GrantTenantAdminAsync(Guid tenantId, Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();

        if (!await db.Memberships.AnyAsync(m => m.TenantId == tenantId && m.UserId == userId, ct).ConfigureAwait(false))
        {
            db.Memberships.Add(new TenantMembership { TenantId = tenantId, UserId = userId, CreatedAt = now });
        }

        var role = await db.Roles.SingleOrDefaultAsync(r => r.TenantId == tenantId && r.Code == TenantAdminRoleCode, ct).ConfigureAwait(false);
        if (role is null)
        {
            role = new Role { Id = Guid.CreateVersion7(now), TenantId = tenantId, Code = TenantAdminRoleCode, Name = "Tenant administrator", IsSystem = true, CreatedAt = now };
            db.Roles.Add(role);
        }

        var existing = await db.RolePermissions.Where(p => p.RoleId == role.Id).Select(p => p.Permission).ToListAsync(ct).ConfigureAwait(false);
        foreach (var p in catalog.TenantScoped.Select(p => p.Code).Except(existing, StringComparer.Ordinal))
        {
            db.RolePermissions.Add(new RolePermission { TenantId = tenantId, RoleId = role.Id, Permission = p });
        }

        if (!await db.RoleAssignments.AnyAsync(a => a.TenantId == tenantId && a.UserId == userId && a.RoleId == role.Id && a.SiteId == null, ct).ConfigureAwait(false))
        {
            db.RoleAssignments.Add(new RoleAssignment { Id = Guid.CreateVersion7(now), TenantId = tenantId, UserId = userId, RoleId = role.Id, CreatedAt = now });
        }

        await db.SaveChangesWithAuditAsync(new AuditRecord("core.identity.tenant-admin.appointed", "tenant", tenantId.ToString(),
            Details: new Dictionary<string, object?> { ["userId"] = userId }), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Brings every tenant's system "tenant-admin" role up to date with the tenant-scoped permissions of the installed
    /// modules: a new version can add permissions (for example a new page), and existing administrators should not have to
    /// be appointed again to get them. Only adds, never removes. Runs in platform scope. Idempotent.
    /// </summary>
    public async Task<int> SyncTenantAdminRolesAsync(CancellationToken ct)
    {
        var codes = catalog.TenantScoped.Select(p => p.Code).ToList();
        var roles = await db.Roles.AsNoTracking().Where(r => r.Code == TenantAdminRoleCode && r.IsSystem)
            .Select(r => new { r.Id, r.TenantId }).ToListAsync(ct).ConfigureAwait(false);
        var added = 0;
        foreach (var role in roles)
        {
            var existing = await db.RolePermissions.AsNoTracking().Where(p => p.RoleId == role.Id).Select(p => p.Permission).ToListAsync(ct).ConfigureAwait(false);
            var missing = codes.Except(existing, StringComparer.Ordinal).ToList();
            if (missing.Count == 0)
            {
                continue;
            }

            foreach (var code in missing)
            {
                db.RolePermissions.Add(new RolePermission { TenantId = role.TenantId, RoleId = role.Id, Permission = code });
            }

            await db.SaveChangesWithAuditAsync(new AuditRecord("core.identity.tenant-admin.permissions-added", "tenant", role.TenantId.ToString(),
                Details: new Dictionary<string, object?> { ["permissions"] = string.Join(",", missing) }), ct).ConfigureAwait(false);
            added += missing.Count;
        }

        return added;
    }

    public async Task GrantPlatformOperatorAsync(Guid userId, Guid? grantedBy, CancellationToken ct)
    {
        if (!await db.PlatformOperators.AnyAsync(o => o.UserId == userId, ct).ConfigureAwait(false))
        {
            db.PlatformOperators.Add(new PlatformOperator { UserId = userId, GrantedAt = clock.GetUtcNow(), GrantedBy = grantedBy });
            await db.SaveChangesWithAuditAsync(new AuditRecord("core.identity.platform-operator.granted", "user", userId.ToString()), ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The account with this email that signed in most recently. Users are keyed by identity-provider subject, so one email
    /// can have several accounts (e.g. after the identity provider was reset); the one in current use is the latest sign-in.
    /// </summary>
    public Task<UserAccount?> FindUserByEmailAsync(string email, CancellationToken ct) =>
        db.Users.AsNoTracking().Where(u => u.Email != null && u.Email.ToLower() == email.Trim().ToLower())
            .OrderByDescending(u => u.LastSignInAt).ThenByDescending(u => u.CreatedAt).FirstOrDefaultAsync(ct);
}

/// <summary>Member lookups in the active tenant (row-level security limits every query to it).</summary>
internal sealed class MemberDirectory(IdentityDbContext db, HealthOS.Modules.Sdk.Context.IRequestContext ctx) : IMemberDirectory
{
    public async Task<IReadOnlyList<MemberContact>> GetMembersWithPermissionAsync(string permission, CancellationToken cancellationToken)
    {
        if (ctx.TenantId is not { } tenantId)
        {
            return [];
        }

        var holders = from rp in db.RolePermissions.AsNoTracking()
                      join a in db.RoleAssignments.AsNoTracking() on rp.RoleId equals a.RoleId
                      where rp.Permission == permission && a.SiteId == null && a.TenantId == tenantId
                      select a.UserId;
        return await (from m in db.Memberships.AsNoTracking()
                      join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                      where m.TenantId == tenantId && m.Status == MembershipStatus.Active && holders.Contains(m.UserId)
                      orderby u.DisplayName
                      select new MemberContact(u.Id, u.DisplayName, u.Email)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> CountActiveMembersAsync(CancellationToken cancellationToken) =>
        ctx.TenantId is not { } tenantId
            ? 0
            : await db.Memberships.AsNoTracking().CountAsync(m => m.TenantId == tenantId && m.Status == MembershipStatus.Active, cancellationToken).ConfigureAwait(false);

    public async Task<MemberContact?> FindActiveMemberAsync(Guid userId, CancellationToken cancellationToken) =>
        ctx.TenantId is not { } tenantId
            ? null
            : await (from m in db.Memberships.AsNoTracking()
                     join u in db.Users.AsNoTracking() on m.UserId equals u.Id
                     where m.TenantId == tenantId && m.UserId == userId && m.Status == MembershipStatus.Active
                     select new MemberContact(u.Id, u.DisplayName, u.Email)).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
}

/// <summary>A site with roles limited to it cannot be deleted (the roles would silently lose their scope).</summary>
internal sealed class SiteRoleUsage(IdentityDbContext db) : HealthOS.Modules.Sdk.Composition.ISiteUsage
{
    public async Task<string?> DescribeUseAsync(Guid siteId, CancellationToken cancellationToken)
    {
        var n = await db.RoleAssignments.AsNoTracking().CountAsync(a => a.SiteId == siteId, cancellationToken);
        return n == 0 ? null : n == 1 ? "1 role is limited to this site; change it under Members & roles first." : $"{n} roles are limited to this site; change them under Members & roles first.";
    }
}
