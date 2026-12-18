using System.Net;
using System.Net.Http.Json;
using HealthOS.Core.Identity;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Context;
using Microsoft.Extensions.DependencyInjection;

namespace HealthOS.IntegrationTests;

/// <summary>
/// M2 gate evidence through the HTTP API: platform/tenant permission rules, MFA requirements,
/// tenant isolation, membership re-validation and suspension.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class AccessApiTests(PostgresFixture db) : IAsyncLifetime
{
    private ApiHost _api = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _api = new ApiHost(db);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    private async Task<(Guid Id, string Email)> NewUserAsync(string label)
    {
        await using var sp = db.BuildServices();
        await using var scope = sp.CreateAsyncScope();
        var email = $"{label}-{Guid.NewGuid():N}@example.invalid";
        var id = await scope.ServiceProvider.GetRequiredService<IUserDirectory>()
            .EnsureUserAsync(new ExternalIdentity("https://idp.test", label + "-" + Guid.NewGuid(), "Synthetic " + label, email), Ct);
        return (id, email);
    }

    private async Task<Guid> NewOperatorAsync()
    {
        var (id, email) = await NewUserAsync("operator");
        await using var sp = db.BuildServices();
        await using var scope = sp.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
        Assert.True(await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(email, Ct));
        return id;
    }

    private async Task<TenantSummary> CreateTenantAsync(Guid operatorId, string prefix)
    {
        var code = prefix + Guid.NewGuid().ToString("N")[..10];
        var r = await _api.As(operatorId).PostAsJsonAsync("/api/platform/tenants", new CreateTenantRequest(code, "Synthetic " + prefix), Ct);
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return await r.Read<TenantSummary>();
    }

    private async Task<Guid> NewTenantAdminAsync(Guid operatorId, Guid tenantId)
    {
        var (id, email) = await NewUserAsync("admin");
        var r = await _api.As(operatorId).PostAsJsonAsync($"/api/platform/tenants/{tenantId}/admins", new { email }, Ct);
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        return id;
    }

    [Fact]
    public async Task Members_read_their_own_permissions_and_their_organizations_name_for_the_app_frame()
    {
        PostgresFixture.SkipIfUnavailable();
        var op = await NewOperatorAsync();
        var t = await CreateTenantAsync(op, "f");
        var admin = await NewTenantAdminAsync(op, t.Id);
        var (member, email) = await NewUserAsync("member");
        Assert.Equal(HttpStatusCode.Created, (await _api.As(admin, t.Id).PostAsJsonAsync("/api/core/identity/members", new { email }, Ct)).StatusCode);

        var adminPermissions = await (await _api.As(admin, t.Id).GetAsync("/api/core/identity/me/permissions", Ct)).Read<List<string>>();
        Assert.Contains("core.identity.users.manage", adminPermissions);
        Assert.DoesNotContain(adminPermissions, p => p.StartsWith("core.tenancy.tenants", StringComparison.Ordinal)); // platform permissions are never listed
        Assert.Empty(await (await _api.As(member, t.Id).GetAsync("/api/core/identity/me/permissions", Ct)).Read<List<string>>());

        // A member without any role still sees their organization's name (not its full letterhead).
        var brand = await (await _api.As(member, t.Id).GetAsync("/api/core/tenancy/brand", Ct)).Read<AppBrand>();
        Assert.Equal("Synthetic f", brand.DisplayName);
        Assert.False(brand.HasLogo);
        Assert.Equal(HttpStatusCode.Forbidden, (await _api.As(member, t.Id).GetAsync("/api/core/tenancy/profile", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(member, t.Id).GetAsync("/api/core/tenancy/brand/logo", Ct)).StatusCode);
    }

    [Fact]
    public async Task Granting_operator_by_email_picks_the_account_that_signed_in_last_when_an_email_has_two_accounts()
    {
        PostgresFixture.SkipIfUnavailable();
        // The identity provider was reset: the same person signs in again with a new subject, so their email has two accounts.
        var email = $"reset-{Guid.NewGuid():N}@example.invalid";
        Guid old, current;
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
            old = await users.EnsureUserAsync(new ExternalIdentity("https://idp.test", "old-" + Guid.NewGuid(), "Synthetic reset", email), Ct);
            await Task.Delay(20, Ct);
            current = await users.EnsureUserAsync(new ExternalIdentity("https://idp.test", "new-" + Guid.NewGuid(), "Synthetic reset", email), Ct);
        }

        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            Assert.True(await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(email.ToUpperInvariant(), Ct));
            var access = scope.ServiceProvider.GetRequiredService<IAccessControl>();
            Assert.True(await access.IsPlatformOperatorAsync(current, Ct));
            Assert.False(await access.IsPlatformOperatorAsync(old, Ct));
        }
    }

    [Fact]
    public async Task Platform_actions_require_operator_and_mfa()
    {
        PostgresFixture.SkipIfUnavailable();
        var op = await NewOperatorAsync();
        var (nobody, _) = await NewUserAsync("nobody");
        var body = new CreateTenantRequest("x" + Guid.NewGuid().ToString("N")[..10], "Synthetic");

        Assert.Equal(HttpStatusCode.Forbidden, (await _api.As(op, mfa: false).PostAsJsonAsync("/api/platform/tenants", body, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _api.As(nobody, mfa: true).PostAsJsonAsync("/api/platform/tenants", body, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await _api.As(op, mfa: true).PostAsJsonAsync("/api/platform/tenants", body, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _api.As(op, mfa: true).PostAsJsonAsync("/api/platform/tenants", body, Ct)).StatusCode);
    }

    [Fact]
    public async Task Tenant_admin_works_in_own_tenant_and_sees_nothing_of_another()
    {
        PostgresFixture.SkipIfUnavailable();
        var op = await NewOperatorAsync();
        var a = await CreateTenantAsync(op, "a");
        var b = await CreateTenantAsync(op, "b");
        var adminA = await NewTenantAdminAsync(op, a.Id);
        var adminB = await NewTenantAdminAsync(op, b.Id);

        var orgA = await (await _api.As(adminA, a.Id).PostAsJsonAsync("/api/core/tenancy/organizations", new CreateOrganizationRequest("Org A"), Ct)).Read<OrganizationDto>();
        var orgB = await (await _api.As(adminB, b.Id).PostAsJsonAsync("/api/core/tenancy/organizations", new CreateOrganizationRequest("Org B"), Ct)).Read<OrganizationDto>();

        var seenByA = await (await _api.As(adminA, a.Id).GetAsync("/api/core/tenancy/organizations", Ct)).Read<List<OrganizationDto>>();
        Assert.Contains(seenByA, o => o.Id == orgA.Id);
        Assert.DoesNotContain(seenByA, o => o.Id == orgB.Id);

        // Admin A presenting tenant B in the session (not a member): no tenant context, so denied.
        Assert.Equal(HttpStatusCode.Forbidden, (await _api.As(adminA, b.Id).GetAsync("/api/core/tenancy/organizations", Ct)).StatusCode);

        // Admin A cannot create a site under tenant B's organization (invisible through RLS).
        var site = await _api.As(adminA, a.Id).PostAsJsonAsync("/api/core/tenancy/sites", new CreateSiteRequest(orgB.Id, "S1", "Site", "Asia/Kolkata"), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, site.StatusCode);
    }

    [Fact]
    public async Task Mfa_is_required_for_sensitive_tenant_actions_only()
    {
        PostgresFixture.SkipIfUnavailable();
        var op = await NewOperatorAsync();
        var t = await CreateTenantAsync(op, "m");
        var admin = await NewTenantAdminAsync(op, t.Id);

        Assert.Equal(HttpStatusCode.OK, (await _api.As(admin, t.Id, mfa: false).GetAsync("/api/core/tenancy/organizations", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _api.As(admin, t.Id, mfa: false).PostAsJsonAsync("/api/core/tenancy/organizations", new CreateOrganizationRequest("X"), Ct)).StatusCode);
    }

    [Fact]
    public async Task Suspending_a_tenant_takes_effect_immediately()
    {
        PostgresFixture.SkipIfUnavailable();
        var op = await NewOperatorAsync();
        var t = await CreateTenantAsync(op, "s");
        var admin = await NewTenantAdminAsync(op, t.Id);

        Assert.Equal(HttpStatusCode.OK, (await _api.As(admin, t.Id).GetAsync("/api/core/tenancy/organizations", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _api.As(op).PostAsync($"/api/platform/tenants/{t.Id}/suspend", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _api.As(admin, t.Id).GetAsync("/api/core/tenancy/organizations", Ct)).StatusCode);
    }

    [Fact]
    public async Task Tenant_roles_cannot_contain_platform_permissions()
    {
        PostgresFixture.SkipIfUnavailable();
        var op = await NewOperatorAsync();
        var t = await CreateTenantAsync(op, "r");
        var admin = await NewTenantAdminAsync(op, t.Id);

        var escalate = await _api.As(admin, t.Id).PostAsJsonAsync("/api/core/identity/roles",
            new { code = "sneaky", name = "Sneaky", permissions = new[] { "core.tenancy.tenants.manage" } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, escalate.StatusCode);

        var ok = await _api.As(admin, t.Id).PostAsJsonAsync("/api/core/identity/roles",
            new { code = "viewer", name = "Viewer", permissions = new[] { "core.tenancy.structure.read" } }, Ct);
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
    }

    [Fact]
    public async Task Members_without_roles_have_no_permissions_and_operators_have_no_tenant_access()
    {
        PostgresFixture.SkipIfUnavailable();
        var op = await NewOperatorAsync();
        var t = await CreateTenantAsync(op, "p");
        var admin = await NewTenantAdminAsync(op, t.Id);
        var (member, email) = await NewUserAsync("member");

        Assert.Equal(HttpStatusCode.Created, (await _api.As(admin, t.Id).PostAsJsonAsync("/api/core/identity/members", new { email }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _api.As(member, t.Id).GetAsync("/api/core/tenancy/organizations", Ct)).StatusCode);

        // A platform operator is not implicitly a member of any tenant.
        Assert.Equal(HttpStatusCode.Forbidden, (await _api.As(op, t.Id).GetAsync("/api/core/tenancy/organizations", Ct)).StatusCode);
    }

    [Fact]
    public async Task Me_reports_active_tenant_and_operator_flag()
    {
        PostgresFixture.SkipIfUnavailable();
        var op = await NewOperatorAsync();
        var t = await CreateTenantAsync(op, "w");
        var admin = await NewTenantAdminAsync(op, t.Id);

        var me = await (await _api.As(admin, t.Id).GetAsync("/api/core/identity/me", Ct)).Read<CurrentUser>();
        Assert.Equal(admin, me.UserId);
        Assert.Equal(t.Id, me.ActiveTenantId);
        Assert.False(me.IsPlatformOperator);

        var tenants = await (await _api.As(admin).GetAsync("/api/core/identity/me/tenants", Ct)).Read<List<TenantSummary>>();
        Assert.Equal([t.Id], tenants.Select(x => x.Id));

        Assert.True((await (await _api.As(op).GetAsync("/api/core/identity/me", Ct)).Read<CurrentUser>()).IsPlatformOperator);
    }

    [Fact]
    public async Task Members_can_be_suspended_and_roles_taken_away_but_an_active_administrator_always_remains()
    {
        PostgresFixture.SkipIfUnavailable();
        var op = await NewOperatorAsync();
        var t = await CreateTenantAsync(op, "r");
        var other = await CreateTenantAsync(op, "o");
        var adminA = await NewTenantAdminAsync(op, t.Id);
        var adminB = await NewTenantAdminAsync(op, t.Id);
        var outsider = await NewTenantAdminAsync(op, other.Id);
        var admin = _api.As(adminA, t.Id);

        async Task<Guid> MemberWithRoleAsync(string code, params string[] permissions)
        {
            var (id, email) = await NewUserAsync(code);
            Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/core/identity/members", new { email }, Ct)).StatusCode);
            var role = await (await admin.PostAsJsonAsync("/api/core/identity/roles", new CreateRoleRequest(code + "-" + Guid.NewGuid().ToString("N")[..6], code, permissions), Ct)).Read<RoleDto>();
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/core/identity/members/{id}/roles", new AssignRoleRequest(role.Id, null), Ct)).StatusCode);
            return id;
        }

        var staff = await MemberWithRoleAsync("reader", "core.identity.users.read");
        var manager = await MemberWithRoleAsync("manager", "core.identity.users.manage", "core.identity.roles.manage");
        var readerRole = (await (await admin.GetAsync("/api/core/identity/roles", Ct)).Read<List<RoleDto>>()).Single(r => r.Name == "reader");
        var adminRole = (await (await admin.GetAsync("/api/core/identity/roles", Ct)).Read<List<RoleDto>>()).Single(r => r.Code == AccessControl.TenantAdminRoleCode);
        async Task<HttpStatusCode> StaffReadsAsync() => (await _api.As(staff, t.Id).GetAsync("/api/core/identity/members", Ct)).StatusCode;

        // Suspension ends access at the next request; reactivation restores it.
        Assert.Equal(HttpStatusCode.OK, await StaffReadsAsync());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/core/identity/members/{staff}/status", new MemberStatusRequest("suspended"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await StaffReadsAsync());
        var members = await (await admin.GetAsync("/api/core/identity/members", Ct)).Read<List<MemberDto>>();
        Assert.Equal("suspended", members.Single(m => m.UserId == staff).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/core/identity/members/{staff}/status", new MemberStatusRequest("active"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, await StaffReadsAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/core/identity/members/{staff}/status", new MemberStatusRequest("deleted"), Ct)).StatusCode);

        // Taking a role away removes its permissions.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/core/identity/members/{staff}/roles/{readerRole.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, await StaffReadsAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/core/identity/members/{staff}/roles/{readerRole.Id}", Ct)).StatusCode);

        // Nobody changes their own membership or removes their own administrator role.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"/api/core/identity/members/{adminA}/status", new MemberStatusRequest("suspended"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/core/identity/members/{adminA}/roles/{adminRole.Id}", Ct)).StatusCode);

        // With administrator B suspended, A is the last active administrator: nobody can suspend A or take the role away.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/core/identity/members/{adminB}/status", new MemberStatusRequest("suspended"), Ct)).StatusCode);
        var mgr = _api.As(manager, t.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await mgr.PutAsJsonAsync($"/api/core/identity/members/{adminA}/status", new MemberStatusRequest("suspended"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await mgr.DeleteAsync($"/api/core/identity/members/{adminA}/roles/{adminRole.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await mgr.DeleteAsync($"/api/core/identity/members/{adminB}/roles/{adminRole.Id}", Ct)).StatusCode);

        // Another organization's administrator cannot touch these members.
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(outsider, other.Id).PutAsJsonAsync($"/api/core/identity/members/{staff}/status", new MemberStatusRequest("suspended"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(outsider, other.Id).DeleteAsync($"/api/core/identity/members/{manager}/roles/{readerRole.Id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_structure_can_be_renamed_moved_and_pruned_without_leaving_anything_dangling()
    {
        PostgresFixture.SkipIfUnavailable();
        var op = await NewOperatorAsync();
        var t = await CreateTenantAsync(op, "st");
        var other = await CreateTenantAsync(op, "so");
        var adminId = await NewTenantAdminAsync(op, t.Id);
        var outsider = _api.As(await NewTenantAdminAsync(op, other.Id), other.Id);
        var admin = _api.As(adminId, t.Id);
        const string Base = "/api/core/tenancy";

        var north = await (await admin.PostAsJsonAsync($"{Base}/organizations", new CreateOrganizationRequest("North group"), Ct)).Read<OrganizationDto>();
        var south = await (await admin.PostAsJsonAsync($"{Base}/organizations", new CreateOrganizationRequest("South group"), Ct)).Read<OrganizationDto>();
        var main = await (await admin.PostAsJsonAsync($"{Base}/sites", new CreateSiteRequest(north.Id, "MAIN", "Main clinic", "Asia/Kolkata"), Ct)).Read<SiteDto>();
        var annex = await (await admin.PostAsJsonAsync($"{Base}/sites", new CreateSiteRequest(north.Id, "ANNEX", "Annex", "Asia/Kolkata"), Ct)).Read<SiteDto>();
        var opd = await (await admin.PostAsJsonAsync($"{Base}/sites/{main.Id}/departments", new CreateDepartmentRequest("OPD"), Ct)).Read<DepartmentDto>();
        var lab = await (await admin.PostAsJsonAsync($"{Base}/sites/{main.Id}/departments", new CreateDepartmentRequest("Lab"), Ct)).Read<DepartmentDto>();
        await admin.PostAsJsonAsync($"{Base}/sites/{annex.Id}/departments", new CreateDepartmentRequest("Lab"), Ct);

        // Rename, change time zone, move a site to the other organization.
        Assert.Equal("North clinics", (await (await admin.PutAsJsonAsync($"{Base}/organizations/{north.Id}", new UpdateOrganizationRequest(" North clinics "), Ct)).Read<OrganizationDto>()).Name);
        var moved = await (await admin.PutAsJsonAsync($"{Base}/sites/{annex.Id}", new UpdateSiteRequest(south.Id, "Annex east", "Europe/Berlin"), Ct)).Read<SiteDto>();
        Assert.Equal((south.Id, "Annex east", "Europe/Berlin", "ANNEX"), (moved.OrganizationId, moved.Name, moved.TimeZone, moved.Code));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"{Base}/sites/{annex.Id}", new UpdateSiteRequest(south.Id, "X", "Mars/Base"), Ct)).StatusCode);

        // Move a department; a name clash at the target site is refused.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"{Base}/departments/{lab.Id}", new UpdateDepartmentRequest(annex.Id, "Lab"), Ct)).StatusCode);
        Assert.Equal(annex.Id, (await (await admin.PutAsJsonAsync($"{Base}/departments/{opd.Id}", new UpdateDepartmentRequest(annex.Id, "OPD"), Ct)).Read<DepartmentDto>()).SiteId);

        var structure = await (await admin.GetAsync($"{Base}/structure", Ct)).Read<StructureDto>();
        Assert.Equal(2, structure.Organizations.Count);
        Assert.Equal(2, structure.Departments.Count(d => d.SiteId == annex.Id));

        // Deletes refuse anything still in use.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Base}/organizations/{north.Id}", Ct)).StatusCode); // has a site
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Base}/sites/{main.Id}", Ct)).StatusCode); // has a department
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Base}/departments/{lab.Id}", Ct)).StatusCode);

        // A role limited to the site keeps it from being deleted.
        var scoped = await (await admin.PostAsJsonAsync("/api/core/identity/roles", new CreateRoleRequest("site-" + Guid.NewGuid().ToString("N")[..6], "Site reader", ["core.tenancy.structure.read"]), Ct)).Read<RoleDto>();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/core/identity/members/{adminId}/roles", new AssignRoleRequest(scoped.Id, main.Id), Ct)).StatusCode);
        var inUse = await admin.DeleteAsync($"{Base}/sites/{main.Id}", Ct);
        Assert.Equal(HttpStatusCode.Conflict, inUse.StatusCode);
        Assert.Contains("limited to this site", await inUse.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/core/identity/members/{adminId}/roles/{scoped.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Base}/sites/{main.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Base}/organizations/{north.Id}", Ct)).StatusCode);

        // The last site and the last organization stay.
        foreach (var d in (await (await admin.GetAsync($"{Base}/structure", Ct)).Read<StructureDto>()).Departments)
        {
            await admin.DeleteAsync($"{Base}/departments/{d.Id}", Ct);
        }

        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Base}/sites/{annex.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Base}/organizations/{south.Id}", Ct)).StatusCode);

        // Another tenant's administrator can neither see nor change any of it.
        Assert.Empty((await (await outsider.GetAsync($"{Base}/structure", Ct)).Read<StructureDto>()).Sites);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PutAsJsonAsync($"{Base}/organizations/{south.Id}", new UpdateOrganizationRequest("Taken"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.DeleteAsync($"{Base}/sites/{annex.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await outsider.PutAsJsonAsync($"{Base}/departments/{opd.Id}", new UpdateDepartmentRequest(annex.Id, "OPD"), Ct)).StatusCode);
    }
}
