using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthOS.ClinicOS.Core;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Configuration;
using HealthOS.Core.Identity;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Context;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>
/// Doctor profiles (photo, introduction, qualifications, own signature image) and the clinic's cover photo: who may change
/// what, what the public booking page shows (only while booking is on), and that nothing crosses to another clinic.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class ProfileImagesApiTests(PostgresFixture db) : IAsyncLifetime
{
    private ApiHost _api = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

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

    private async Task<(TenantSummary Tenant, Guid Admin)> ClinicAsync()
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("pi" + Guid.NewGuid().ToString("N")[..9], "Synthetic Profile Dental"), Ct)).Read<TenantSummary>();
        Assert.True((await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest("dental-clinic", "IN", 30), Ct)).IsSuccessStatusCode);
        var (admin, email) = await NewUserAsync("owner");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        return (t, admin);
    }

    private static async Task<T> Ok<T>(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == expected, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    private static MultipartFormDataContent Upload(byte[] bytes)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "image.png");
        return form;
    }

    private HttpClient Anonymous()
    {
        var c = _api.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        c.DefaultRequestHeaders.Add("X-CSRF", "1");
        return c;
    }

    [Fact]
    public async Task Doctors_keep_their_own_signature_and_the_public_page_shows_photos_only_while_booking_is_on()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, admin) = await ClinicAsync();
        var h = _api.As(admin, t.Id);

        // A second doctor who may only read patients.
        var (doctor, email) = await NewUserAsync("doctor");
        Assert.Equal(HttpStatusCode.Created, (await h.PostAsJsonAsync("/api/core/identity/members", new { email }, Ct)).StatusCode);
        var role = await (await h.PostAsJsonAsync("/api/core/identity/roles", new CreateRoleRequest("doc-" + Guid.NewGuid().ToString("N")[..6], "Doctor", ["clinicos.patients.read"]), Ct)).Read<RoleDto>();
        Assert.Equal(HttpStatusCode.NoContent, (await h.PostAsJsonAsync($"/api/core/identity/members/{doctor}/roles", new AssignRoleRequest(role.Id, null), Ct)).StatusCode);
        var owner = await Ok<PractitionerDto>(await h.PostAsJsonAsync("/api/clinicos/practitioners", new { userId = admin, specialty = "Dentist" }, Ct), HttpStatusCode.Created);
        var other = await Ok<PractitionerDto>(await h.PostAsJsonAsync("/api/clinicos/practitioners", new { userId = doctor, specialty = "Orthodontist" }, Ct), HttpStatusCode.Created);
        Assert.True((await h.PutAsJsonAsync($"/api/clinicos/practitioners/{other.Id}/hours",
            new { sessions = Enumerable.Range(1, 7).Select(d => new { weekday = d, starts = "00:00:00", ends = "23:30:00" }) }, Ct)).IsSuccessStatusCode);
        var d = _api.As(doctor, t.Id);

        // The manager edits the doctor's introduction and photo, but cannot add the doctor's signature; the doctor can.
        var profile = await Ok<PractitionerProfileDto>(await h.PutAsJsonAsync($"/api/clinicos/practitioners/{other.Id}/profile",
            new UpdatePractitionerProfileRequest("Straightens smiles for children and adults.", "BDS, MDS (Orthodontics)"), Ct));
        Assert.Equal("BDS, MDS (Orthodontics)", profile.Qualification);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.PutAsJsonAsync($"/api/clinicos/practitioners/{other.Id}/profile", new UpdatePractitionerProfileRequest(new string('x', 601), null), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.PutAsync($"/api/clinicos/practitioners/{other.Id}/photo", Upload(Png), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.PutAsync($"/api/clinicos/practitioners/{other.Id}/signature", Upload(Png), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await d.PutAsync($"/api/clinicos/practitioners/{other.Id}/signature", Upload("no image"u8.ToArray()), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await d.PutAsync($"/api/clinicos/practitioners/{other.Id}/signature", Upload(Png), Ct)).StatusCode);
        Assert.Equal(Png, await (await h.GetAsync($"/api/clinicos/practitioners/{other.Id}/signature", Ct)).Content.ReadAsByteArrayAsync(Ct));
        // The doctor may not change a colleague's profile.
        Assert.Equal(HttpStatusCode.Forbidden, (await d.PutAsJsonAsync($"/api/clinicos/practitioners/{owner.Id}/profile", new UpdatePractitionerProfileRequest("x", null), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await d.GetAsync($"/api/clinicos/practitioners/{owner.Id}/signature", Ct)).StatusCode);
        var list = await Ok<List<PractitionerProfileDto>>(await h.GetAsync("/api/clinicos/practitioner-profiles", Ct));
        Assert.Contains(list, p => p.PractitionerId == other.Id && p.HasPhoto && p.HasSignature);

        // Cover photo: needs a saved profile; then members see it.
        Assert.Equal(HttpStatusCode.Conflict, (await h.PutAsync("/api/core/tenancy/profile/cover", Upload(Png), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.PutAsJsonAsync("/api/core/tenancy/profile", new { displayName = "Synthetic Profile Dental", countryCode = "IN", brandColor = "#0F766E" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.PutAsync("/api/core/tenancy/profile/cover", Upload(Png), Ct)).StatusCode);
        var brand = JsonSerializer.Deserialize<JsonElement>(await h.GetStringAsync("/api/core/tenancy/brand", Ct), Json);
        Assert.True(brand.GetProperty("hasCover").GetBoolean());
        Assert.Equal(Png, await (await d.GetAsync("/api/core/tenancy/brand/cover", Ct)).Content.ReadAsByteArrayAsync(Ct));

        // Public page: nothing while booking is off; then cover, logo-less clinic, doctor photo and introduction.
        var anon = Anonymous();
        var page = $"/api/public/clinics/{t.Code}/booking";
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{page}/cover", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{page}/practitioners/{other.Id}/photo", Ct)).StatusCode);
        var draft = JsonDocument.Parse(await (await h.PostAsJsonAsync("/api/core/configuration/drafts", new
        {
            summary = "Synthetic: online booking on", entries = new[] { new { key = BookingService.EnabledSetting, scope = "Organization", scopeKey = "*", value = true } },
        }, Ct)).Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await h.PostAsync($"/api/core/configuration/drafts/{draft}/approve", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.PostAsync($"/api/core/configuration/drafts/{draft}/publish", null, Ct)).StatusCode);

        var p = await Ok<PublicBookingPage>(await anon.GetAsync(page, Ct));
        Assert.True(p.HasCover);
        Assert.Equal("#0F766E", p.BrandColor);
        var shown = Assert.Single(p.Practitioners, x => x.Id == other.Id);
        Assert.True(shown.HasPhoto);
        Assert.Equal("Straightens smiles for children and adults.", shown.Bio);
        Assert.Equal(Png, await (await anon.GetAsync($"{page}/cover", Ct)).Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(Png, await (await anon.GetAsync($"{page}/practitioners/{other.Id}/photo", Ct)).Content.ReadAsByteArrayAsync(Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync($"{page}/logo", Ct)).StatusCode);

        // Another clinic sees none of it.
        var (t2, admin2) = await ClinicAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(admin2, t2.Id).GetAsync($"/api/clinicos/practitioners/{other.Id}/photo", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(admin2, t2.Id).PutAsync($"/api/clinicos/practitioners/{other.Id}/photo", Upload(Png), Ct)).StatusCode);
        await using (var conn = new NpgsqlConnection(db.AppConnectionString))
        {
            await conn.OpenAsync(Ct);
            await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema("clinicos")}\"");
            await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{t2.Id}'");
            Assert.Equal(0L, await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM clinicos.practitioner_profile WHERE practitioner_id = '{other.Id}'"));
        }

        var audit = await h.GetStringAsync("/api/core/audit/events?limit=200", Ct);
        foreach (var action in new[] { "clinicos.practitioner.profile.updated", "clinicos.practitioner.signature.updated", "core.tenancy.brand-profile.cover-updated" })
        {
            Assert.Contains(action, audit, StringComparison.Ordinal);
        }
    }
}
