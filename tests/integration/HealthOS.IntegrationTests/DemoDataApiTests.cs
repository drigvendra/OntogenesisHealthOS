using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthOS.ClinicOS.Core;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Configuration;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Specialty.Dental;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace HealthOS.IntegrationTests;

/// <summary>
/// P1.9 evidence: demo data fills an empty clinic through the normal services, only where the deployment allows it, never
/// on a clinic that already has patients, and never signs anything.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class DemoDataApiTests(PostgresFixture db) : IAsyncLifetime
{
    private ApiHost _api = null!;
    private ApiHost _off = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public ValueTask InitializeAsync()
    {
        _api = new ApiHost(db) { Customize = b => b.UseSetting(DemoDataService.EnabledSetting, "true") };
        _off = new ApiHost(db);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _api.DisposeAsync();
        await _off.DisposeAsync();
    }

    private async Task<(Guid Id, string Email)> NewUserAsync(string label)
    {
        await using var sp = db.BuildServices();
        await using var scope = sp.CreateAsyncScope();
        var email = $"{label}-{Guid.NewGuid():N}@example.invalid";
        var id = await scope.ServiceProvider.GetRequiredService<IUserDirectory>()
            .EnsureUserAsync(new ExternalIdentity("https://idp.test", label + "-" + Guid.NewGuid(), "Synthetic " + label, email), Ct);
        return (id, email);
    }

    private async Task<(Guid Tenant, Guid Admin)> ClinicAsync()
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("d" + Guid.NewGuid().ToString("N")[..10], "Synthetic demo clinic"), Ct)).Read<TenantSummary>();
        var applied = await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest("dental-clinic", "IN", 30), Ct);
        Assert.True(applied.IsSuccessStatusCode, await applied.Content.ReadAsStringAsync(Ct));
        var (admin, email) = await NewUserAsync("dentist");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        return (t.Id, admin);
    }

    private static async Task<T> Ok<T>(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == HttpStatusCode.OK, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    [Fact]
    public async Task Demo_data_fills_an_empty_clinic_once_and_only_where_the_deployment_allows_it()
    {
        var (tenant, admin) = await ClinicAsync();
        var off = _off.As(admin, tenant);
        var on = _api.As(admin, tenant);

        // Switched off for this deployment: not offered, and refused.
        Assert.False((await Ok<ClinicCapabilities>(await off.GetAsync("/api/clinicos/me", Ct))).DemoData);
        Assert.Equal(HttpStatusCode.Forbidden, (await off.PostAsJsonAsync("/api/clinicos/demo-data", new DemoSeedRequest("dental"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await on.PostAsJsonAsync("/api/clinicos/demo-data", new DemoSeedRequest("veterinary"), Ct)).StatusCode);

        Assert.True((await Ok<ClinicCapabilities>(await on.GetAsync("/api/clinicos/me", Ct))).DemoData);
        var seeded = await Ok<DemoSeedResult>(await on.PostAsJsonAsync("/api/clinicos/demo-data", new DemoSeedRequest("dental"), Ct));
        Assert.Empty(seeded.Skipped);
        Assert.True(seeded.Practitioners >= 1);
        Assert.Equal(7, seeded.PriceItems);
        Assert.Equal(25, seeded.Patients); // 24 invented patients and one likely duplicate to practise merging
        Assert.True(seeded.Appointments >= 5, $"{seeded.Appointments} appointments");
        Assert.Equal(1, seeded.Estimates);
        Assert.Equal(3, seeded.FollowUps);
        Assert.Equal(2, seeded.BookingRequests);
        Assert.Equal(2, (await Ok<List<BookingRequestDto>>(await on.GetAsync("/api/clinicos/booking-requests?status=pending", Ct))).Count);

        var patients = await Ok<List<PatientSummary>>(await on.GetAsync("/api/clinicos/patients?q=Sharma", Ct));
        Assert.Equal(2, patients.Count);
        var chart = await Ok<JsonElement>(await on.GetAsync($"/api/clinicos/patients/{seeded.PatientIds[0]}", Ct));
        Assert.Contains(chart.GetProperty("patient").GetProperty("consents").EnumerateArray(), c => c.GetProperty("kind").GetString() == ConsentKinds.Treatment);

        // Nothing is signed by the demo: every note it wrote is still a draft.
        foreach (var id in seeded.PatientIds)
        {
            var encounters = (await Ok<JsonElement>(await on.GetAsync($"/api/clinicos/patients/{id}", Ct))).GetProperty("encounters");
            Assert.All(encounters.EnumerateArray(), e =>
            {
                Assert.Equal("open", e.GetProperty("status").GetString());
                Assert.Equal("draft", e.GetProperty("noteStatus").GetString());
            });
        }

        // Once there are patients, demo data is no longer offered and is refused.
        Assert.False((await Ok<ClinicCapabilities>(await on.GetAsync("/api/clinicos/me", Ct))).DemoData);
        Assert.Equal(HttpStatusCode.Conflict, (await on.PostAsJsonAsync("/api/clinicos/demo-data", new DemoSeedRequest("dental"), Ct)).StatusCode);

        // The dental pack adds findings, plan items and recalls for the same patients, once.
        Assert.Equal(HttpStatusCode.Conflict, (await off.PostAsJsonAsync("/api/specialty/dental/demo-data", new DentalDemoRequest(seeded.PatientIds), Ct)).StatusCode);
        var dental = await Ok<DentalDemoResult>(await on.PostAsJsonAsync("/api/specialty/dental/demo-data", new DentalDemoRequest(seeded.PatientIds), Ct));
        Assert.Empty(dental.Skipped);
        Assert.Equal(9, dental.Findings);
        Assert.Equal(6, dental.PlanItems);
        Assert.Equal(4, dental.Recalls);
        Assert.Equal((1, 2), (dental.PerioCharts, dental.LabOrders));
        Assert.Single(await Ok<List<PerioExamDto>>(await on.GetAsync($"/api/specialty/dental/patients/{seeded.PatientIds[0]}/perio", Ct)));
        Assert.Equal("sent", Assert.Single(await Ok<List<LabOrderDto>>(await on.GetAsync($"/api/specialty/dental/patients/{seeded.PatientIds[0]}/lab-orders", Ct))).Status);
        var dentalChart = await Ok<JsonElement>(await on.GetAsync($"/api/specialty/dental/patients/{seeded.PatientIds[0]}/chart", Ct));
        Assert.Equal(3, dentalChart.GetProperty("findings").GetArrayLength());
        Assert.Equal(HttpStatusCode.Conflict, (await on.PostAsJsonAsync("/api/specialty/dental/demo-data", new DentalDemoRequest(seeded.PatientIds), Ct)).StatusCode);
    }
}
