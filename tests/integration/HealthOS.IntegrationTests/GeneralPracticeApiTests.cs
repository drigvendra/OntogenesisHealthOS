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
using HealthOS.Specialty.General;
using HealthOS.Specialty.General.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>
/// General practice pack: vital signs are checked, permanent and corrected by a new set; values outside the usual adult range
/// are flagged; medical certificates are signed with a fresh multi-factor sign-in, final in the database, print once as the
/// original, can only be voided with a reason, and everything stays inside its clinic.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class GeneralPracticeApiTests(PostgresFixture db) : IAsyncLifetime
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

    private sealed record Clinic(Guid Tenant, Guid Admin);

    private async Task<(Guid Id, string Email)> NewUserAsync(string label)
    {
        await using var sp = db.BuildServices();
        await using var scope = sp.CreateAsyncScope();
        var email = $"{label}-{Guid.NewGuid():N}@example.invalid";
        var id = await scope.ServiceProvider.GetRequiredService<IUserDirectory>()
            .EnsureUserAsync(new ExternalIdentity("https://idp.test", label + "-" + Guid.NewGuid(), "Synthetic " + label, email), Ct);
        return (id, email);
    }

    private async Task<Clinic> GeneralClinicAsync()
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("g" + Guid.NewGuid().ToString("N")[..10], "Synthetic family clinic"), Ct)).Read<TenantSummary>();
        var applied = await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest("general-clinic", "IN", 30), Ct);
        Assert.True(applied.IsSuccessStatusCode, await applied.Content.ReadAsStringAsync(Ct));
        var (admin, email) = await NewUserAsync("physician");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        return new Clinic(t.Id, admin);
    }

    private static async Task<T> Ok<T>(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == expected, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    private async Task<Guid> PatientAsync(Clinic c, string dateOfBirth = "1968-07-02", bool consent = true)
    {
        var h = _api.As(c.Admin, c.Tenant);
        var p = await Ok<PatientDto>(await h.PostAsJsonAsync("/api/clinicos/patients", new
        {
            givenName = "Ravi", familyName = "Synthetic" + Guid.NewGuid().ToString("N")[..6], dateOfBirth, sex = "male",
            duplicateOverrideReason = "Synthetic test patient",
        }, Ct), HttpStatusCode.Created);
        if (consent)
        {
            await Ok<PatientDto>(await h.PostAsJsonAsync($"/api/clinicos/patients/{p.Id}/consents", new { kind = "treatment" }, Ct));
        }

        return p.Id;
    }

    [Fact]
    public async Task Vital_signs_are_checked_flagged_for_adults_and_corrected_by_a_new_set()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await GeneralClinicAsync();
        var p = await PatientAsync(c);
        var h = _api.As(c.Admin, c.Tenant);
        Task<HttpResponseMessage> Vitals(Guid patient, object body) => h.PostAsJsonAsync($"/api/specialty/general/patients/{patient}/vitals", body, Ct);

        // Impossible or half-given readings are refused, each named.
        var bad = await Vitals(p, new { systolic = 80, diastolic = 120, temperature = 37.2m, pulse = 300, bloodSugarMgDl = 140 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var problems = await bad.Content.ReadAsStringAsync(Ct);
        foreach (var field in new[] { "diastolic", "temperatureUnit", "pulse", "sugarTiming" })
        {
            Assert.Contains(field, problems, StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await Vitals(p, new { note = "nothing measured" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Vitals(p, new { pulse = 72, takenAt = DateTimeOffset.UtcNow.AddDays(-10) })).StatusCode);
        // No consent, no readings.
        Assert.Equal(HttpStatusCode.Conflict, (await Vitals(await PatientAsync(c, consent: false), new { pulse = 72 })).StatusCode);

        var record = await Ok<GeneralRecordDto>(await Vitals(p, new
        {
            systolic = 150, diastolic = 96, pulse = 88, temperature = 101.0m, temperatureUnit = "F", respiratoryRate = 18, spo2 = 94,
            weightKg = 80.0m, heightCm = 170.0m, bloodSugarMgDl = 132, sugarTiming = "fasting", note = "After a short walk",
        }));
        Assert.True(record.CanRecordVitals);
        Assert.True(record.CanSignCertificates);
        var set = Assert.Single(record.Vitals);
        Assert.Equal((150, 96, "F"), (set.Systolic!.Value, set.Diastolic!.Value, set.TemperatureUnit));
        Assert.Equal(27.7m, set.Bmi);
        Assert.Equal(["bp-high", "temperature", "spo2", "sugar-high"], set.Flags);

        // A child's pulse of 110 is not flagged against adult ranges; a low sugar is flagged at any age.
        var child = await PatientAsync(c, DateTime.UtcNow.AddYears(-6).ToString("yyyy-MM-dd"));
        var kid = Assert.Single((await Ok<GeneralRecordDto>(await Vitals(child, new { pulse = 110, bloodSugarMgDl = 60, sugarTiming = "random" }))).Vitals);
        Assert.Equal(["sugar-low"], kid.Flags);

        // A correction is a new set that names the old one and gives a reason; the old one is kept and marked.
        Assert.Equal(HttpStatusCode.BadRequest, (await Vitals(p, new { systolic = 130, diastolic = 84, correctsId = set.Id })).StatusCode);
        record = await Ok<GeneralRecordDto>(await Vitals(p, new { systolic = 130, diastolic = 84, correctsId = set.Id, correctionReason = "Wrong cuff size" }));
        Assert.Equal(2, record.Vitals.Count);
        Assert.True(record.Vitals.Single(v => v.Id == set.Id).Superseded);
        Assert.Equal(HttpStatusCode.Conflict, (await Vitals(p, new { systolic = 128, diastolic = 82, correctsId = set.Id, correctionReason = "Again" })).StatusCode);

        // The database keeps readings permanent and inside their clinic.
        var other = await GeneralClinicAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(other.Admin, other.Tenant).GetAsync($"/api/specialty/general/patients/{p}/record", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(other.Admin, other.Tenant).PostAsJsonAsync($"/api/specialty/general/patients/{p}/vitals", new { pulse = 70 }, Ct)).StatusCode);
        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(GeneralDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, $"UPDATE specialty_general.vital_signs SET pulse = 70 WHERE id = '{set.Id}'"))).SqlState);
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, "DELETE FROM specialty_general.vital_signs"))).SqlState);
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{other.Tenant}'");
        Assert.Equal(0L, await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM specialty_general.vital_signs WHERE patient_id = '{p}'"));
    }

    [Fact]
    public async Task A_medical_certificate_is_signed_stays_final_prints_once_as_the_original_and_is_voided_with_a_reason()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await GeneralClinicAsync();
        var p = await PatientAsync(c);
        var stale = _api.As(c.Admin, c.Tenant);
        var fresh = _api.As(c.Admin, c.Tenant, authenticatedAt: DateTimeOffset.UtcNow);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Task<HttpResponseMessage> Sign(HttpClient h, object body) => h.PostAsJsonAsync($"/api/specialty/general/patients/{p}/certificates", body, Ct);

        // A fresh multi-factor sign-in and a stated meaning are required; the dates are checked first.
        var sick = new { kind = "sick-leave", fromDate = today, toDate = today.AddDays(2), condition = "acute viral fever", signatureMeaning = "Certified" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await Sign(stale, sick)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Sign(fresh, new { kind = "sick-leave", fromDate = today, toDate = today.AddDays(2) })).StatusCode);
        var invalid = await Sign(fresh, new { kind = "sick-leave", fromDate = today, toDate = today.AddDays(-1), examinedOn = today.AddDays(1), signatureMeaning = "Certified" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problems = await invalid.Content.ReadAsStringAsync(Ct);
        Assert.Contains("toDate", problems, StringComparison.Ordinal);
        Assert.Contains("examinedOn", problems, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, (await Sign(fresh, new { kind = "sick-leave", fromDate = today, toDate = today.AddDays(90), signatureMeaning = "Certified" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Sign(fresh, new { kind = "general", signatureMeaning = "Certified" })).StatusCode);

        var mc = await Ok<CertificateDto>(await Sign(fresh, sick));
        Assert.Matches(@"^MC-\d{4}-0001$", mc.Number);
        Assert.Equal((3, "signed", "acute viral fever"), (mc.Days!.Value, mc.Status, mc.Condition));
        var fit = await Ok<CertificateDto>(await Sign(fresh, new { kind = "fitness", fromDate = today.AddDays(3), purpose = "joining a new job", signatureMeaning = "Certified" }));
        Assert.EndsWith("-0002", fit.Number, StringComparison.Ordinal);
        Assert.Null(fit.ToDate);
        var own = await Ok<CertificateDto>(await Sign(fresh, new { kind = "general", body = "Advised rest from strenuous sport for two weeks.", condition = "dropped", signatureMeaning = "Certified" }));
        Assert.Null(own.Condition);

        // The first print is the original, archived; later prints are copies.
        var first = await stale.GetAsync($"/api/specialty/general/patients/{p}/certificates/{mc.Id}/pdf", Ct);
        Assert.Equal("application/pdf", first.Content.Headers.ContentType?.MediaType);
        var original = await first.Content.ReadAsByteArrayAsync(Ct);
        var copy = await (await stale.GetAsync($"/api/specialty/general/patients/{p}/certificates/{mc.Id}/pdf", Ct)).Content.ReadAsByteArrayAsync(Ct);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(original, 0, 4));
        Assert.NotEqual(original, copy);

        // The record and the clinic's register list them.
        var record = await Ok<GeneralRecordDto>(await stale.GetAsync($"/api/specialty/general/patients/{p}/record", Ct));
        Assert.Equal(3, record.Certificates.Count);
        var register = await Ok<List<CertificateDto>>(await stale.GetAsync("/api/specialty/general/certificates?days=7", Ct));
        Assert.Equal(record.Mrn, register.Single(x => x.Id == mc.Id).Mrn);

        // The database keeps signed content final and the archived original fixed; nothing is deleted.
        await using (var conn = new NpgsqlConnection(db.AppConnectionString))
        {
            await conn.OpenAsync(Ct);
            await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(GeneralDbContext.SchemaName)}\"");
            await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
            async Task<string> Fails(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, sql))).SqlState;
            Assert.Equal("23514", await Fails($"UPDATE specialty_general.medical_certificate SET to_date = to_date + 5 WHERE id = '{mc.Id}'"));
            Assert.Equal("23514", await Fails($"UPDATE specialty_general.medical_certificate SET core_document_id = '{Guid.NewGuid()}' WHERE id = '{mc.Id}'"));
            Assert.Equal("42501", await Fails("DELETE FROM specialty_general.medical_certificate"));
        }

        // Voiding needs a reason, happens once, and keeps the certificate visible.
        Task<HttpResponseMessage> Void(object body) => stale.PostAsJsonAsync($"/api/specialty/general/patients/{p}/certificates/{mc.Id}/void", body, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, (await Void(new { reason = "" })).StatusCode);
        var voided = await Ok<CertificateDto>(await Void(new { reason = "Dates written wrongly" }));
        Assert.Equal(("voided", "Dates written wrongly"), (voided.Status, voided.VoidReason));
        Assert.Equal(HttpStatusCode.Conflict, (await Void(new { reason = "Again" })).StatusCode);
    }

    [Fact]
    public async Task Front_desk_records_vitals_but_cannot_sign_and_certificates_stay_inside_their_clinic()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await GeneralClinicAsync();
        var p = await PatientAsync(c);
        var admin = _api.As(c.Admin, c.Tenant, authenticatedAt: DateTimeOffset.UtcNow);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var mc = await Ok<CertificateDto>(await admin.PostAsJsonAsync($"/api/specialty/general/patients/{p}/certificates",
            new { kind = "fitness", fromDate = today, signatureMeaning = "Certified" }, Ct));

        var (desk, deskEmail) = await NewUserAsync("desk");
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/core/identity/members", new { email = deskEmail }, Ct)).StatusCode);
        var roles = await Ok<List<RoleDto>>(await admin.GetAsync("/api/core/identity/roles", Ct));
        Assert.True((await admin.PostAsJsonAsync($"/api/core/identity/members/{desk}/roles", new AssignRoleRequest(roles.Single(r => r.Code == "front-desk").Id, null), Ct)).IsSuccessStatusCode);
        var frontDesk = _api.As(desk, c.Tenant, authenticatedAt: DateTimeOffset.UtcNow);
        var record = await Ok<GeneralRecordDto>(await frontDesk.PostAsJsonAsync($"/api/specialty/general/patients/{p}/vitals", new { systolic = 122, diastolic = 78, weightKg = 64.5m }, Ct));
        Assert.False(record.CanSignCertificates);
        Assert.Equal(HttpStatusCode.Forbidden, (await frontDesk.PostAsJsonAsync($"/api/specialty/general/patients/{p}/certificates",
            new { kind = "fitness", fromDate = today, signatureMeaning = "Certified" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await frontDesk.PostAsJsonAsync($"/api/specialty/general/patients/{p}/certificates/{mc.Id}/void", new { reason = "x" }, Ct)).StatusCode);

        var other = await GeneralClinicAsync();
        var outsider = _api.As(other.Admin, other.Tenant, authenticatedAt: DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"/api/specialty/general/patients/{p}/certificates/{mc.Id}/pdf", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsJsonAsync($"/api/specialty/general/patients/{p}/certificates/{mc.Id}/void", new { reason = "x" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsJsonAsync($"/api/specialty/general/patients/{p}/certificates",
            new { kind = "fitness", fromDate = today, signatureMeaning = "Certified" }, Ct)).StatusCode);
        Assert.DoesNotContain(await Ok<List<CertificateDto>>(await outsider.GetAsync("/api/specialty/general/certificates", Ct)), x => x.Id == mc.Id);

        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(GeneralDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{other.Tenant}'");
        Assert.Equal(0L, await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM specialty_general.medical_certificate WHERE id = '{mc.Id}'"));
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
        Assert.Equal(1L, await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM specialty_general.medical_certificate WHERE id = '{mc.Id}'"));
    }

    [Fact]
    public async Task The_diagnosis_list_keeps_each_condition_once_never_deletes_and_lists_patients_by_condition()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await GeneralClinicAsync();
        var p = await PatientAsync(c);
        var q = await PatientAsync(c);
        var h = _api.As(c.Admin, c.Tenant);
        Task<HttpResponseMessage> Add(Guid patient, object body) => h.PostAsJsonAsync($"/api/specialty/general/patients/{patient}/conditions", body, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, (await Add(p, new { name = "  " })).StatusCode);
        var list = await Ok<List<ConditionDto>>(await Add(p, new { name = "Hypertension", since = "2019", note = "On treatment" }));
        var htn = Assert.Single(list);
        Assert.Equal(("Hypertension", "2019", "active"), (htn.Name, htn.Since, htn.Status));
        // The same condition is active only once per patient (spacing and case do not matter).
        Assert.Equal(HttpStatusCode.Conflict, (await Add(p, new { name = "  hypertension " })).StatusCode);
        await Ok<List<ConditionDto>>(await Add(p, new { name = "Type 2 diabetes" }));
        await Ok<List<ConditionDto>>(await Add(q, new { name = "hypertension" }));
        await Ok<GeneralRecordDto>(await h.PostAsJsonAsync($"/api/specialty/general/patients/{q}/vitals", new { systolic = 152, diastolic = 94 }, Ct));

        // Resolved, then active again; entered in error needs a reason and is final.
        Task<HttpResponseMessage> Status(Guid id, object body) => h.PostAsJsonAsync($"/api/specialty/general/patients/{p}/conditions/{id}/status", body, Ct);
        list = await Ok<List<ConditionDto>>(await Status(htn.Id, new { status = "resolved" }));
        Assert.Equal("resolved", list.Single(x => x.Id == htn.Id).Status);
        list = await Ok<List<ConditionDto>>(await Status(htn.Id, new { status = "active" }));
        var diabetes = list.Single(x => x.Name == "Type 2 diabetes");
        Assert.Equal(HttpStatusCode.BadRequest, (await Status(diabetes.Id, new { status = "entered-in-error" })).StatusCode);
        list = await Ok<List<ConditionDto>>(await Status(diabetes.Id, new { status = "entered-in-error", reason = "Recorded for the wrong patient" }));
        Assert.Equal("entered-in-error", list.Last().Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Status(diabetes.Id, new { status = "active" })).StatusCode);
        var record = await Ok<GeneralRecordDto>(await h.GetAsync($"/api/specialty/general/patients/{p}/record", Ct));
        Assert.True(record.CanEditConditions);
        Assert.Equal(["Hypertension", "Type 2 diabetes"], record.Conditions!.Select(x => x.Name));

        // The clinic's counts and the patients with a condition (least recently measured first, with their latest BP).
        var summary = await Ok<List<ConditionCountDto>>(await h.GetAsync("/api/specialty/general/conditions", Ct));
        Assert.Equal(2, summary.Single(x => x.Name.Equals("hypertension", StringComparison.OrdinalIgnoreCase)).Patients);
        Assert.DoesNotContain(summary, x => x.Name == "Type 2 diabetes");
        var patients = await Ok<List<ConditionPatientDto>>(await h.GetAsync("/api/specialty/general/conditions/patients?name=Hypertension", Ct));
        Assert.Equal([p, q], patients.Select(x => x.PatientId));
        Assert.Equal((152, 94), (patients[1].LastSystolic!.Value, patients[1].LastDiastolic!.Value));

        // Front desk can read but not change the list; another clinic sees nothing; the database keeps names and rows.
        var (desk, deskEmail) = await NewUserAsync("desk");
        Assert.Equal(HttpStatusCode.Created, (await h.PostAsJsonAsync("/api/core/identity/members", new { email = deskEmail }, Ct)).StatusCode);
        var roles = await Ok<List<RoleDto>>(await h.GetAsync("/api/core/identity/roles", Ct));
        Assert.True((await h.PostAsJsonAsync($"/api/core/identity/members/{desk}/roles", new AssignRoleRequest(roles.Single(r => r.Code == "front-desk").Id, null), Ct)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _api.As(desk, c.Tenant).PostAsJsonAsync($"/api/specialty/general/patients/{p}/conditions", new { name = "Asthma" }, Ct)).StatusCode);
        Assert.False((await Ok<GeneralRecordDto>(await _api.As(desk, c.Tenant).GetAsync($"/api/specialty/general/patients/{p}/record", Ct))).CanEditConditions);
        var other = await GeneralClinicAsync();
        var outsider = _api.As(other.Admin, other.Tenant);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsJsonAsync($"/api/specialty/general/patients/{p}/conditions/{htn.Id}/status", new { status = "resolved" }, Ct)).StatusCode);
        Assert.Empty(await Ok<List<ConditionPatientDto>>(await outsider.GetAsync("/api/specialty/general/conditions/patients?name=Hypertension", Ct)));

        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(GeneralDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
        async Task<string> Fails(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, sql))).SqlState;
        Assert.Equal("23514", await Fails($"UPDATE specialty_general.patient_condition SET name = 'Asthma' WHERE id = '{htn.Id}'"));
        Assert.Equal("23514", await Fails($"UPDATE specialty_general.patient_condition SET status = 'active' WHERE id = '{diabetes.Id}'"));
        Assert.Equal("42501", await Fails("DELETE FROM specialty_general.patient_condition"));
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{other.Tenant}'");
        Assert.Equal(0L, await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM specialty_general.patient_condition WHERE patient_id = '{p}'"));
    }

    [Fact]
    public async Task General_demo_data_adds_vital_sign_trends_once_and_signs_nothing()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await GeneralClinicAsync();
        var h = _api.As(c.Admin, c.Tenant);
        var demo = await Ok<DemoSeedResult>(await h.PostAsJsonAsync("/api/clinicos/demo-data", new { profile = "general" }, Ct));
        var seeded = await Ok<GeneralDemoResult>(await h.PostAsJsonAsync("/api/specialty/general/demo-data", new { patientIds = demo.PatientIds }, Ct));
        Assert.True(seeded.VitalSigns >= 9, string.Join("; ", seeded.Skipped));
        var record = await Ok<GeneralRecordDto>(await h.GetAsync($"/api/specialty/general/patients/{demo.PatientIds[0]}/record", Ct));
        Assert.Equal(3, record.Vitals.Count);
        Assert.Empty(record.Certificates);
        Assert.Equal(HttpStatusCode.Conflict, (await h.PostAsJsonAsync("/api/specialty/general/demo-data", new { patientIds = demo.PatientIds }, Ct)).StatusCode);
    }
}
