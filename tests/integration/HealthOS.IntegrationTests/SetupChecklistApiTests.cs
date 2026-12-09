using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthOS.ClinicOS.Core;
using HealthOS.Core.Configuration;
using HealthOS.Core.Identity;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.CoreApi.Composition;
using HealthOS.Modules.Sdk.Context;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace HealthOS.IntegrationTests;

/// <summary>
/// The setup checklist is assembled from the modules active in each organization, judged from real records (never ticked
/// by hand), and shows each person only the steps they may act on.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class SetupChecklistApiTests(PostgresFixture db) : IAsyncLifetime
{
    private ApiHost _api = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public ValueTask InitializeAsync()
    {
        _api = new ApiHost(db) { Customize = b => b.UseSetting(DemoDataService.EnabledSetting, "true") };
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

    private async Task<(Guid Tenant, Guid Admin)> OrganizationAsync(string template)
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("s" + Guid.NewGuid().ToString("N")[..10], "Synthetic setup clinic"), Ct)).Read<TenantSummary>();
        var applied = await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest(template, "IN", 30), Ct);
        Assert.True(applied.IsSuccessStatusCode, await applied.Content.ReadAsStringAsync(Ct));
        var (admin, email) = await NewUserAsync("admin");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        return (t.Id, admin);
    }

    private static async Task<T> Ok<T>(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == HttpStatusCode.OK, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    private static Dictionary<string, bool> Steps(SetupChecklist c) =>
        c.Groups.SelectMany(g => g.Steps).ToDictionary(s => s.Key, s => s.Done);

    [Fact]
    public async Task The_checklist_follows_the_active_modules_and_ticks_itself_off_from_real_records()
    {
        PostgresFixture.SkipIfUnavailable();
        var (tenant, adminId) = await OrganizationAsync("dental-clinic");
        var admin = _api.As(adminId, tenant);

        var start = await Ok<SetupChecklist>(await admin.GetAsync("/api/core/setup", Ct));
        var modules = start.Groups.Select(g => g.ModuleId).ToList();
        Assert.Contains("clinicos.core", modules);
        Assert.Contains("specialty.dental", modules);
        Assert.DoesNotContain("specialty.vision", modules);
        var steps = Steps(start);
        Assert.True(steps["organization-profile"]);     // onboarding recorded the profile
        Assert.True(steps["dental-plan-workflow"]);     // and published the dental template's definitions
        Assert.True(steps["dental-finding-form"]);
        Assert.False(steps["letterhead"]);
        Assert.False(steps["colleagues"]);
        Assert.False(steps["practitioners"]);
        Assert.False(steps["price-list"]);
        Assert.False(steps["patients"]);
        Assert.True(start.Completed < start.Required);
        Assert.Equal(start.Groups.SelectMany(g => g.Steps).Count(s => !s.Optional), start.Required);

        // A front-desk member sees only steps they can act on: none of the administrator's.
        var (deskId, deskEmail) = await NewUserAsync("desk");
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/core/identity/members", new { email = deskEmail }, Ct)).StatusCode);
        var roles = await Ok<List<RoleDto>>(await admin.GetAsync("/api/core/identity/roles", Ct));
        var frontDesk = roles.Single(r => r.Code == "front-desk");
        Assert.True((await admin.PostAsJsonAsync($"/api/core/identity/members/{deskId}/roles", new AssignRoleRequest(frontDesk.Id, null), Ct)).IsSuccessStatusCode);
        var deskSteps = Steps(await Ok<SetupChecklist>(await _api.As(deskId, tenant).GetAsync("/api/core/setup", Ct)));
        Assert.DoesNotContain("colleagues", deskSteps.Keys);
        Assert.DoesNotContain("letterhead", deskSteps.Keys);
        Assert.DoesNotContain("practitioners", deskSteps.Keys);
        Assert.DoesNotContain("dental-plan-workflow", deskSteps.Keys);

        // Real records tick steps off: the colleague above, a letterhead, and an example clinic (practitioners, hours, prices, patients).
        Assert.True((await admin.PutAsJsonAsync("/api/core/tenancy/profile", new
        {
            displayName = "Synthetic Setup Dental", addressLine1 = "12 Example Road", city = "Mumbai", state = "Maharashtra", postalCode = "400001",
            countryCode = "IN", phone = "+91 22 0000 0000",
        }, Ct)).IsSuccessStatusCode);
        Assert.True((await admin.PostAsJsonAsync("/api/clinicos/demo-data", new DemoSeedRequest("dental"), Ct)).IsSuccessStatusCode);

        var after = await Ok<SetupChecklist>(await admin.GetAsync("/api/core/setup", Ct));
        steps = Steps(after);
        foreach (var key in new[] { "letterhead", "colleagues", "roles", "practitioners", "working-hours", "price-list", "patients" })
        {
            Assert.True(steps[key], key);
        }

        Assert.Equal(after.Required, after.Completed);
    }

    [Fact]
    public async Task An_eye_clinic_gets_the_eye_steps_and_switching_a_pack_off_removes_them()
    {
        PostgresFixture.SkipIfUnavailable();
        var (tenant, adminId) = await OrganizationAsync("eye-clinic");
        var admin = _api.As(adminId, tenant);

        var steps = Steps(await Ok<SetupChecklist>(await admin.GetAsync("/api/core/setup", Ct)));
        Assert.True(steps["vision-follow-up-workflow"]);
        Assert.DoesNotContain("dental-plan-workflow", steps.Keys);
        Assert.Contains("practitioners", steps.Keys);

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync("/api/core/modules/specialty.vision/disable", null, Ct)).StatusCode);
        steps = Steps(await Ok<SetupChecklist>(await admin.GetAsync("/api/core/setup", Ct)));
        Assert.DoesNotContain("vision-follow-up-workflow", steps.Keys);
        Assert.Contains("practitioners", steps.Keys);
    }
}
