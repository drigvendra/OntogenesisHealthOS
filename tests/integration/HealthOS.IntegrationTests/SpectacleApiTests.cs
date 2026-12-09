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
using HealthOS.Specialty.Vision;
using HealthOS.Specialty.Vision.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>
/// P1.11 evidence: spectacle prescriptions are signed from an eye examination by a permitted prescriber with a fresh
/// multi-factor sign-in, keep the powers they were signed with, are final in the database, print once as the original,
/// can only be voided with a reason, and stay inside their clinic. Eye demo data fills an empty eye clinic once.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class SpectacleApiTests(PostgresFixture db) : IAsyncLifetime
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

    private async Task<Clinic> EyeClinicAsync()
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("e" + Guid.NewGuid().ToString("N")[..10], "Synthetic eye clinic"), Ct)).Read<TenantSummary>();
        var applied = await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest("eye-clinic", "IN", 30), Ct);
        Assert.True(applied.IsSuccessStatusCode, await applied.Content.ReadAsStringAsync(Ct));
        var (admin, email) = await NewUserAsync("ophthalmologist");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        return new Clinic(t.Id, admin);
    }

    private static async Task<T> Ok<T>(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == expected, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    private async Task<Guid> PatientAsync(Clinic c)
    {
        var h = _api.As(c.Admin, c.Tenant);
        var p = await Ok<PatientDto>(await h.PostAsJsonAsync("/api/clinicos/patients", new
        {
            givenName = "Meera", familyName = "Synthetic" + Guid.NewGuid().ToString("N")[..6], dateOfBirth = "1971-03-14", sex = "female",
            duplicateOverrideReason = "Synthetic test patient",
        }, Ct), HttpStatusCode.Created);
        await Ok<PatientDto>(await h.PostAsJsonAsync($"/api/clinicos/patients/{p.Id}/consents", new { kind = "treatment" }, Ct));
        return p.Id;
    }

    private static object Eye(string eye, decimal? sphere, decimal? cylinder = null, int? axis = null, decimal? add = null) =>
        new { eye, values = new Dictionary<string, object> { ["visualAcuity"] = "6/9" }, sphere, cylinder, axis, add };

    [Fact]
    public async Task A_spectacle_prescription_is_signed_from_an_exam_stays_final_and_prints_once_as_the_original()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await EyeClinicAsync();
        var p = await PatientAsync(c);
        var stale = _api.As(c.Admin, c.Tenant);
        var fresh = _api.As(c.Admin, c.Tenant, authenticatedAt: DateTimeOffset.UtcNow);
        var record = await Ok<VisionRecordDto>(await stale.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/exams",
            new { eyes = new[] { Eye("right", -1.25m, -0.50m, 90), Eye("left", -1.00m) } }, Ct));
        var exam = record.Exams.Single();
        Assert.True(record.CanPrescribeSpectacles);
        Task<HttpResponseMessage> Sign(HttpClient h, object body) => h.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/spectacles", body, Ct);

        // A fresh multi-factor sign-in and a stated meaning are required; the request is checked first.
        Assert.Equal(HttpStatusCode.Unauthorized, (await Sign(stale, new { examId = exam.Id, lensType = "single-vision", usage = "distance", signatureMeaning = "Prescribed" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Sign(fresh, new { examId = exam.Id, lensType = "single-vision", usage = "distance" })).StatusCode);
        var invalid = await Sign(fresh, new { examId = exam.Id, lensType = "trifocal", usage = "distance", pupillaryDistanceMm = 63.3m, signatureMeaning = "Prescribed" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problems = await invalid.Content.ReadAsStringAsync(Ct);
        Assert.Contains("lensType", problems, StringComparison.Ordinal);
        Assert.Contains("pupillaryDistanceMm", problems, StringComparison.Ordinal);
        // Progressive lenses need the near addition recorded in the examination.
        Assert.Equal(HttpStatusCode.BadRequest, (await Sign(fresh, new { examId = exam.Id, lensType = "progressive", usage = "constant", signatureMeaning = "Prescribed" })).StatusCode);

        var rx = await Ok<SpectaclePrescriptionDto>(await Sign(fresh, new { examId = exam.Id, lensType = "single-vision", usage = "distance", pupillaryDistanceMm = 63.5m, notes = "Anti-reflective coating", signatureMeaning = "Prescribed" }));
        Assert.Matches(@"^SP-\d{4}-0001$", rx.Number);
        Assert.Equal((-1.25m, -0.50m, 90), (rx.Right!.Sphere!.Value, rx.Right.Cylinder!.Value, rx.Right.Axis!.Value));
        Assert.Equal(-1.00m, rx.Left!.Sphere);
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(12), rx.ValidUntil);
        Assert.Equal("signed", rx.Status);

        // Correcting the examination never changes the prescription already given; the corrected exam cannot be prescribed from.
        record = await Ok<VisionRecordDto>(await stale.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/exams",
            new { eyes = new[] { Eye("right", -1.50m, -0.50m, 90), Eye("left", -1.00m) }, correctsExamId = exam.Id, correctionReason = "Re-checked refraction" }, Ct));
        var kept = Assert.Single(record.Spectacles!);
        Assert.Equal(-1.25m, kept.Right!.Sphere);
        Assert.Equal(HttpStatusCode.Conflict, (await Sign(fresh, new { examId = exam.Id, lensType = "single-vision", usage = "distance", signatureMeaning = "Prescribed" })).StatusCode);

        // The first print is the original, archived; later prints are copies. Both are PDFs.
        var first = await stale.GetAsync($"/api/specialty/vision/patients/{p}/spectacles/{rx.Id}/pdf", Ct);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("application/pdf", first.Content.Headers.ContentType?.MediaType);
        var original = await first.Content.ReadAsByteArrayAsync(Ct);
        var copy = await (await stale.GetAsync($"/api/specialty/vision/patients/{p}/spectacles/{rx.Id}/pdf", Ct)).Content.ReadAsByteArrayAsync(Ct);
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(original, 0, 4));
        Assert.NotEqual(original, copy);

        // The database keeps the signed content final and the archived original fixed; nothing is deleted.
        await using (var conn = new NpgsqlConnection(db.AppConnectionString))
        {
            await conn.OpenAsync(Ct);
            await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(VisionDbContext.SchemaName)}\"");
            await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
            async Task<string> Fails(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, sql))).SqlState;
            Assert.Equal("23514", await Fails($"UPDATE specialty_vision.spectacle_prescription SET right_sphere = -2.00 WHERE id = '{rx.Id}'"));
            Assert.Equal("23514", await Fails($"UPDATE specialty_vision.spectacle_prescription SET core_document_id = '{Guid.NewGuid()}' WHERE id = '{rx.Id}'"));
            Assert.Equal("42501", await Fails("DELETE FROM specialty_vision.spectacle_prescription"));
        }

        // Voiding needs a reason, happens once, and keeps the prescription visible.
        Task<HttpResponseMessage> Void(object body) => stale.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/spectacles/{rx.Id}/void", body, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, (await Void(new { reason = "" })).StatusCode);
        var voided = await Ok<SpectaclePrescriptionDto>(await Void(new { reason = "Wrong patient's refraction selected" }));
        Assert.Equal(("voided", "Wrong patient's refraction selected"), (voided.Status, voided.VoidReason));
        Assert.Equal(HttpStatusCode.Conflict, (await Void(new { reason = "Again" })).StatusCode);

        // A new prescription from the correcting examination takes the next number.
        var corrected = record.Exams.Single(e => e.CorrectsExamId == exam.Id);
        var second = await Ok<SpectaclePrescriptionDto>(await Sign(fresh, new { examId = corrected.Id, lensType = "single-vision", usage = "distance", signatureMeaning = "Prescribed" }));
        Assert.EndsWith("-0002", second.Number, StringComparison.Ordinal);
        Assert.Equal(-1.50m, second.Right!.Sphere);
    }

    [Fact]
    public async Task A_contact_lens_prescription_carries_the_prescribers_powers_and_fit_and_is_final_like_spectacles()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await EyeClinicAsync();
        var p = await PatientAsync(c);
        var fresh = _api.As(c.Admin, c.Tenant, authenticatedAt: DateTimeOffset.UtcNow);
        var exam = (await Ok<VisionRecordDto>(await fresh.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/exams",
            new { eyes = new[] { Eye("right", -4.50m, -1.25m, 180), Eye("left", -4.25m) } }, Ct))).Exams.Single();
        Task<HttpResponseMessage> Sign(object body) => fresh.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/spectacles", body, Ct);

        // Fit values are required per eye with a power and must be in range; spectacle-only fields are refused.
        var bad = await Sign(new
        {
            kind = "contact-lenses", examId = exam.Id, lensType = "soft-toric", usage = "daily-wear", replacement = "monthly", pupillaryDistanceMm = 62m,
            right = new { sphere = -4.25m, cylinder = -1.25m, axis = 180, baseCurve = 11.0m, diameter = 14.5m }, signatureMeaning = "Prescribed",
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var problems = await bad.Content.ReadAsStringAsync(Ct);
        Assert.Contains("right.baseCurve", problems, StringComparison.Ordinal);
        Assert.Contains("pupillaryDistanceMm", problems, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, (await Sign(new { kind = "contact-lenses", examId = exam.Id, lensType = "soft", usage = "daily-wear", replacement = "monthly", signatureMeaning = "Prescribed" })).StatusCode);

        var cl = await Ok<SpectaclePrescriptionDto>(await Sign(new
        {
            kind = "contact-lenses", examId = exam.Id, lensType = "soft-toric", usage = "daily-wear", replacement = "monthly", lensBrand = "Synthetic Toric 30",
            right = new { sphere = -4.25m, cylinder = -1.25m, axis = 180, baseCurve = 8.6m, diameter = 14.5m },
            left = new { sphere = -4.00m, baseCurve = 8.6m, diameter = 14.2m }, signatureMeaning = "Prescribed",
        }));
        Assert.Matches(@"^CL-\d{4}-0001$", cl.Number);
        Assert.Equal(("contact-lenses", "monthly", "Synthetic Toric 30"), (cl.Kind, cl.Replacement, cl.LensBrand));
        Assert.Equal((-4.25m, 8.6m, 14.5m), (cl.Right!.Sphere!.Value, cl.Right.BaseCurve!.Value, cl.Right.Diameter!.Value));
        Assert.Null(cl.Left!.Cylinder);

        // Spectacles from the same exam keep their own numbering.
        var spectacles = await Ok<SpectaclePrescriptionDto>(await Sign(new { examId = exam.Id, lensType = "single-vision", usage = "distance", signatureMeaning = "Prescribed" }));
        Assert.Matches(@"^SP-\d{4}-0001$", spectacles.Number);
        Assert.Equal(-4.50m, spectacles.Right!.Sphere);

        var pdf = await fresh.GetAsync($"/api/specialty/vision/patients/{p}/spectacles/{cl.Id}/pdf", Ct);
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);

        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(VisionDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
        Assert.Equal("23514", (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, $"UPDATE specialty_vision.spectacle_prescription SET right_base_curve = 8.4 WHERE id = '{cl.Id}'"))).SqlState);
    }

    [Fact]
    public async Task Only_permitted_prescribers_sign_and_prescriptions_stay_inside_their_clinic()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await EyeClinicAsync();
        var p = await PatientAsync(c);
        var admin = _api.As(c.Admin, c.Tenant, authenticatedAt: DateTimeOffset.UtcNow);
        var exam = (await Ok<VisionRecordDto>(await admin.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/exams",
            new { eyes = new[] { Eye("right", 0.75m, null, null, 2.00m), Eye("left", 1.00m, null, null, 2.00m) } }, Ct))).Exams.Single();
        var rx = await Ok<SpectaclePrescriptionDto>(await admin.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/spectacles",
            new { examId = exam.Id, lensType = "progressive", usage = "constant", signatureMeaning = "Prescribed" }, Ct));

        // Front desk may see the eye record but neither sign nor void.
        var (desk, deskEmail) = await NewUserAsync("desk");
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/core/identity/members", new { email = deskEmail }, Ct)).StatusCode);
        var roles = await Ok<List<RoleDto>>(await admin.GetAsync("/api/core/identity/roles", Ct));
        Assert.True((await admin.PostAsJsonAsync($"/api/core/identity/members/{desk}/roles", new AssignRoleRequest(roles.Single(r => r.Code == "front-desk").Id, null), Ct)).IsSuccessStatusCode);
        var frontDesk = _api.As(desk, c.Tenant, authenticatedAt: DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.Forbidden, (await frontDesk.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/spectacles",
            new { examId = exam.Id, lensType = "single-vision", usage = "near", signatureMeaning = "Prescribed" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await frontDesk.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/spectacles/{rx.Id}/void", new { reason = "x" }, Ct)).StatusCode);

        // Another clinic can neither print, void nor prescribe for this clinic's patient.
        var other = await EyeClinicAsync();
        var outsider = _api.As(other.Admin, other.Tenant, authenticatedAt: DateTimeOffset.UtcNow);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"/api/specialty/vision/patients/{p}/spectacles/{rx.Id}/pdf", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/spectacles/{rx.Id}/void", new { reason = "x" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/spectacles",
            new { examId = exam.Id, lensType = "single-vision", usage = "near", signatureMeaning = "Prescribed" }, Ct)).StatusCode);

        // And row-level security hides the row from the other clinic even at the database.
        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(VisionDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{other.Tenant}'");
        Assert.Equal(0L, await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM specialty_vision.spectacle_prescription WHERE id = '{rx.Id}'"));
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
        Assert.Equal(1L, await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM specialty_vision.spectacle_prescription WHERE id = '{rx.Id}'"));
    }

    [Fact]
    public async Task Eye_demo_data_fills_an_empty_eye_clinic_once_without_signing_anything()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await EyeClinicAsync();
        var h = _api.As(c.Admin, c.Tenant);
        var seeded = await Ok<DemoSeedResult>(await h.PostAsJsonAsync("/api/clinicos/demo-data", new DemoSeedRequest("eye"), Ct));
        Assert.Empty(seeded.Skipped);
        Assert.Equal(7, seeded.PriceItems);

        var eyes = await Ok<VisionDemoResult>(await h.PostAsJsonAsync("/api/specialty/vision/demo-data", new VisionDemoRequest(seeded.PatientIds), Ct));
        Assert.Empty(eyes.Skipped);
        Assert.Equal((6, 2), (eyes.Exams, eyes.Procedures));
        var first = await Ok<VisionRecordDto>(await h.GetAsync($"/api/specialty/vision/patients/{seeded.PatientIds[0]}/record", Ct));
        Assert.Equal(-1.25m, first.Exams.Single().Right!.Sphere);
        Assert.Empty(first.Spectacles!); // prescriptions are left for a prescriber to sign
        var operated = await Ok<VisionRecordDto>(await h.GetAsync($"/api/specialty/vision/patients/{seeded.PatientIds[3]}/record", Ct));
        Assert.NotEmpty(Assert.Single(operated.Procedures).FollowUps);

        Assert.Equal(HttpStatusCode.Conflict, (await h.PostAsJsonAsync("/api/specialty/vision/demo-data", new VisionDemoRequest(seeded.PatientIds), Ct)).StatusCode);
    }
}
