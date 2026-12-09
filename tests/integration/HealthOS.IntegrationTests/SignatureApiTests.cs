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
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>Signatures captured on screen: only for the patient's own granted consent or decided estimate, PNG only, permanent, in their clinic.</summary>
[Collection(nameof(DatabaseCollection))]
public sealed class SignatureApiTests(PostgresFixture db) : IAsyncLifetime
{
    private ApiHost _api = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Any real PNG of more than 100 bytes stands in for a drawn signature.
    private static readonly byte[] Png = HealthOS.Platform.Documents.PaymentQr.Png("synthetic signature placeholder for a test");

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
            new CreateTenantRequest("sg" + Guid.NewGuid().ToString("N")[..9], "Synthetic Sign Dental"), Ct)).Read<TenantSummary>();
        Assert.True((await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest("dental-clinic", "IN", 30), Ct)).IsSuccessStatusCode);
        var (admin, email) = await NewUserAsync("admin");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        return (t.Id, admin);
    }

    private static async Task<T> Ok<T>(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == expected, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    [Fact]
    public async Task A_patient_signs_a_consent_on_screen_and_the_signature_is_permanent_and_private_to_the_clinic()
    {
        PostgresFixture.SkipIfUnavailable();
        var (tenant, admin) = await ClinicAsync();
        var h = _api.As(admin, tenant);
        async Task<PatientDto> PatientAsync() => await Ok<PatientDto>(await h.PostAsJsonAsync("/api/clinicos/patients", new
        {
            givenName = "Leela", familyName = "Synthetic" + Guid.NewGuid().ToString("N")[..6], dateOfBirth = "1975-07-07", sex = "female", duplicateOverrideReason = "Synthetic test patient",
        }, Ct), HttpStatusCode.Created);
        var patient = await PatientAsync();
        var other = await PatientAsync();
        var consent = (await Ok<PatientDto>(await h.PostAsJsonAsync($"/api/clinicos/patients/{patient.Id}/consents", new { kind = "treatment" }, Ct))).Consents.Single();
        const string statement = "I agree to be examined and treated by the dentists and staff of Synthetic Sign Dental.";
        object Body(Guid subject, byte[] image, string relation = "patient") =>
            new { subjectKind = "consent", subjectId = subject, signerName = "Leela Synthetic", signerRelation = relation, statement, pngBase64 = Convert.ToBase64String(image) };
        Task<HttpResponseMessage> Capture(Guid patientId, object body) => h.PostAsJsonAsync($"/api/clinicos/patients/{patientId}/signatures", body, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, (await Capture(patient.Id, Body(consent.Id, new byte[500]))).StatusCode);          // not a PNG
        Assert.Equal(HttpStatusCode.BadRequest, (await Capture(patient.Id, Body(consent.Id, Png, relation: "friend"))).StatusCode); // unknown relation
        Assert.Equal(HttpStatusCode.NotFound, (await Capture(other.Id, Body(consent.Id, Png))).StatusCode);                        // someone else's consent

        var sig = await Ok<SignatureDto>(await Capture(patient.Id, Body(consent.Id, Png)));
        Assert.Equal(64, sig.ImageSha256.Length);
        Assert.Equal(statement, Assert.Single(await Ok<List<SignatureDto>>(await h.GetAsync($"/api/clinicos/patients/{patient.Id}/signatures", Ct))).Statement);
        var image = await h.GetAsync($"/api/clinicos/patients/{patient.Id}/signatures/{sig.Id}/image", Ct);
        Assert.Equal(Png, await image.Content.ReadAsByteArrayAsync(Ct));

        // Another clinic sees nothing; the database refuses changes and deletion.
        var (otherTenant, otherAdmin) = await ClinicAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(otherAdmin, otherTenant).GetAsync($"/api/clinicos/patients/{patient.Id}/signatures/{sig.Id}/image", Ct)).StatusCode);
        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(ClinicDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{tenant}'");
        async Task<string> Fails(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, sql))).SqlState;
        Assert.Equal("42501", await Fails($"UPDATE clinicos.patient_signature SET signer_name = 'Someone else' WHERE id = '{sig.Id}'"));
        Assert.Equal("42501", await Fails("DELETE FROM clinicos.patient_signature"));
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{otherTenant}'");
        Assert.Equal(0L, await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM clinicos.patient_signature WHERE id = '{sig.Id}'"));
    }
}
