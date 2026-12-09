using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Configuration;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Context;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>Patient photos: JPEG/PNG checked by content, replaced and removed with audit, and never visible to another clinic.</summary>
[Collection(nameof(DatabaseCollection))]
public sealed class PatientPhotoApiTests(PostgresFixture db) : IAsyncLifetime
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
            new CreateTenantRequest("ph" + Guid.NewGuid().ToString("N")[..9], "Synthetic photo clinic"), Ct)).Read<TenantSummary>();
        Assert.True((await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest("dental-clinic", "IN", 30), Ct)).IsSuccessStatusCode);
        var (admin, email) = await NewUserAsync("admin");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        return (t.Id, admin);
    }

    private static MultipartFormDataContent Upload(byte[] bytes)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "photo.png");
        return form;
    }

    [Fact]
    public async Task A_patient_photo_is_checked_audited_and_stays_in_its_clinic()
    {
        PostgresFixture.SkipIfUnavailable();
        var (tenant, admin) = await ClinicAsync();
        var h = _api.As(admin, tenant);
        var patient = await (await h.PostAsJsonAsync("/api/clinicos/patients", new
        {
            givenName = "Anita", familyName = "Synthetic" + Guid.NewGuid().ToString("N")[..6], dateOfBirth = "1990-02-02", sex = "female", duplicateOverrideReason = "Synthetic test patient",
        }, Ct)).Read<PatientDto>();
        var photo = $"/api/clinicos/patients/{patient.Id}/photo";

        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync(photo, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.PutAsync(photo, Upload("not an image"u8.ToArray()), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.PutAsync(photo, Upload(Png), Ct)).StatusCode);

        var got = await h.GetAsync(photo, Ct);
        Assert.Equal("image/png", got.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Png, await got.Content.ReadAsByteArrayAsync(Ct));
        var chart = JsonSerializer.Deserialize<JsonElement>(await h.GetStringAsync($"/api/clinicos/patients/{patient.Id}", Ct), Json);
        Assert.Equal(JsonValueKind.String, chart.GetProperty("patient").GetProperty("photoUpdatedAt").ValueKind);

        // Another clinic sees nothing, not even at the database.
        var (otherTenant, otherAdmin) = await ClinicAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(otherAdmin, otherTenant).GetAsync(photo, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(otherAdmin, otherTenant).PutAsync(photo, Upload(Png), Ct)).StatusCode);
        await using (var conn = new NpgsqlConnection(db.AppConnectionString))
        {
            await conn.OpenAsync(Ct);
            await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema("clinicos")}\"");
            await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{otherTenant}'");
            Assert.Equal(0L, await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM clinicos.patient_photo WHERE patient_id = '{patient.Id}'"));
        }

        Assert.Equal(HttpStatusCode.NoContent, (await h.DeleteAsync(photo, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync(photo, Ct)).StatusCode);
        var audit = await h.GetStringAsync("/api/core/audit/events?limit=200", Ct);
        foreach (var action in new[] { "clinicos.patient.photo.added", "clinicos.patient.photo.viewed", "clinicos.patient.photo.removed" })
        {
            Assert.Contains(action, audit, StringComparison.Ordinal);
        }
    }
}
