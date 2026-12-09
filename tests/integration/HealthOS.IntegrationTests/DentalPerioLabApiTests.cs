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
using HealthOS.Specialty.Dental;
using HealthOS.Specialty.Dental.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>
/// Periodontal charts (six sites per tooth, permanent, corrections as new charts, counts as a display aid) and dental lab
/// orders (ordered → sent → received → fitted, or cancelled with a reason; lab slip without the patient's name), each kept
/// inside its clinic.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class DentalPerioLabApiTests(PostgresFixture db) : IAsyncLifetime
{
    private ApiHost _api = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public ValueTask InitializeAsync()
    {
        _api = new ApiHost(db);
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

    private async Task<Clinic> DentalClinicAsync()
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("p" + Guid.NewGuid().ToString("N")[..10], "Synthetic perio clinic"), Ct)).Read<TenantSummary>();
        Assert.True((await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest("dental-clinic", "IN", 30), Ct)).IsSuccessStatusCode);
        var (admin, email) = await NewUserAsync("dentist");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        return new Clinic(t.Id, admin);
    }

    private static async Task<T> Ok<T>(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == expected, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    private async Task<Guid> PatientAsync(Clinic c, bool consent = true)
    {
        var h = _api.As(c.Admin, c.Tenant);
        var p = await Ok<PatientDto>(await h.PostAsJsonAsync("/api/clinicos/patients", new
        {
            givenName = "Kiran", familyName = "Synthetic" + Guid.NewGuid().ToString("N")[..6], dateOfBirth = "1966-09-21", sex = "male",
            duplicateOverrideReason = "Synthetic test patient",
        }, Ct), HttpStatusCode.Created);
        if (consent)
        {
            await Ok<PatientDto>(await h.PostAsJsonAsync($"/api/clinicos/patients/{p.Id}/consents", new { kind = "treatment" }, Ct));
        }

        return p.Id;
    }

    private static object Sites(params (int? Depth, bool Bleeding)[] s) => s.Select(x => new { depth = x.Depth, recession = (int?)1, bleeding = x.Bleeding }).ToArray();

    [Fact]
    public void Periodontal_rules_are_clinical()
    {
        static PerioToothEntry Tooth(int t, int? furcation = null, int depth = 3) =>
            new(t, false, Enumerable.Repeat(new PerioSite(depth, 0, false), 6).ToList(), 0, furcation);
        Assert.Empty(PeriodontalService.Validate([Tooth(16, 2), Tooth(24, 1), Tooth(11)]));
        Assert.NotEmpty(PeriodontalService.Validate([Tooth(11, 1)]));            // no furcation on an incisor
        Assert.NotEmpty(PeriodontalService.Validate([Tooth(55)]));               // primary teeth are not charted
        Assert.NotEmpty(PeriodontalService.Validate([Tooth(16, depth: 16)]));    // depth 0-15 mm
        Assert.NotEmpty(PeriodontalService.Validate([new PerioToothEntry(16, false, [new PerioSite(3, 0, false)], null, null)])); // six sites
        Assert.NotEmpty(PeriodontalService.Validate([new PerioToothEntry(16, true, null, 1, null)])); // missing tooth has no mobility
        Assert.NotEmpty(PeriodontalService.Validate([new PerioToothEntry(16, false, Enumerable.Repeat(new PerioSite(null, null, true), 6).ToList(), null, null)])); // bleeding needs a depth
        var summary = PeriodontalService.Summarize([
            new PerioToothDto(16, false, [new(6, 1, true), new(3, 0, false), new(4, 0, true), new(3, 0, false), new(null, null, false), new(2, 0, false)], 1, 1),
            new PerioToothDto(18, true, [], null, null)]);
        Assert.Equal((1, 5, 2, 40.0m, 1, 1, 3.6m), (summary.TeethPresent, summary.SitesMeasured, summary.BleedingSites, summary.BleedingPercent, summary.SitesDepth4To5, summary.SitesDepth6Plus, summary.MeanDepth!.Value));
    }

    [Fact]
    public async Task Periodontal_charts_are_recorded_with_consent_kept_permanent_and_corrected_by_a_new_chart()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await DentalClinicAsync();
        var h = _api.As(c.Admin, c.Tenant);
        var p = await PatientAsync(c);
        var noConsent = await PatientAsync(c, consent: false);
        var teeth = new object[]
        {
            new { tooth = 16, missing = false, sites = Sites((6, true), (3, false), (4, true), (3, false), (2, false), (3, false)), mobility = 1, furcation = 1 },
            new { tooth = 18, missing = true },
            new { tooth = 11, missing = false, sites = Sites((2, false), (2, false), (2, false), (2, false), (2, false), (2, false)), mobility = 0 },
        };

        Assert.Equal(HttpStatusCode.Conflict, (await h.PostAsJsonAsync($"/api/specialty/dental/patients/{noConsent}/perio", new { teeth }, Ct)).StatusCode);
        var bad = await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/perio", new { teeth = new object[] { new { tooth = 11, missing = false, sites = Sites((2, false)), furcation = 2 } } }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("tooth11", await bad.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        var charts = await Ok<List<PerioExamDto>>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/perio", new { teeth, note = "Synthetic baseline" }, Ct));
        var first = Assert.Single(charts);
        Assert.Equal([18, 16, 11], first.Teeth.Select(t => t.Tooth).ToList()); // chart order: upper right to upper left
        Assert.Equal((2, 12, 2, 1, 1), (first.Summary.TeethPresent, first.Summary.SitesMeasured, first.Summary.BleedingSites, first.Summary.SitesDepth4To5, first.Summary.SitesDepth6Plus));

        // A correction is a new chart; the original stays and is marked as corrected.
        Assert.Equal(HttpStatusCode.BadRequest, (await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/perio", new { teeth, correctsExamId = first.Id }, Ct)).StatusCode);
        charts = await Ok<List<PerioExamDto>>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/perio",
            new { teeth, correctsExamId = first.Id, correctionReason = "Wrong tooth charted as missing" }, Ct));
        Assert.Equal(2, charts.Count);
        Assert.True(charts.Single(x => x.Id == first.Id).Superseded);

        // The database keeps charts permanent and inside the clinic.
        var other = await DentalClinicAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(other.Admin, other.Tenant).GetAsync($"/api/specialty/dental/patients/{p}/perio", Ct)).StatusCode);
        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(DentalDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
        async Task<string> Fails(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, sql))).SqlState;
        Assert.Equal("42501", await Fails($"UPDATE specialty_dental.perio_tooth SET mobility = 3 WHERE exam_id = '{first.Id}'"));
        Assert.Equal("42501", await Fails("DELETE FROM specialty_dental.perio_exam"));
        Assert.Equal("23514", await Fails($"INSERT INTO specialty_dental.perio_tooth (id, tenant_id, exam_id, tooth, missing, sites) VALUES ('{Guid.NewGuid()}', '{c.Tenant}', '{first.Id}', 21, false, '[]')"));
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{other.Tenant}'");
        Assert.Equal(0L, await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM specialty_dental.perio_exam WHERE id = '{first.Id}'"));
    }

    [Fact]
    public async Task Lab_orders_move_from_order_to_fitting_or_are_cancelled_with_a_reason_and_stay_in_their_clinic()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await DentalClinicAsync();
        var h = _api.As(c.Admin, c.Tenant);
        var p = await PatientAsync(c);
        var due = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7);

        var options = await Ok<LabOrderOptions>(await h.GetAsync("/api/specialty/dental/lab-orders/options", Ct));
        Assert.Contains("Crown", options.WorkTypes);
        var bad = await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/lab-orders", new { labName = "", workType = "Crown", teeth = new[] { 19 }, dueOn = "2000-01-01" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var problems = await bad.Content.ReadAsStringAsync(Ct);
        foreach (var field in new[] { "labName", "teeth", "dueOn" })
        {
            Assert.Contains(field, problems, StringComparison.Ordinal);
        }

        var order = await Ok<LabOrderDto>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/lab-orders",
            new { labName = "Synthetic Dental Lab", workType = "Crown", teeth = new[] { 47, 46 }, shade = "a2", material = "Zirconia", dueOn = due, instructions = "Synthetic: light occlusion" }, Ct));
        Assert.Equal(("LAB-000001", "ordered", "A2"), (order.Number, order.Status, order.Shade));
        Assert.Equal([46, 47], order.Teeth);
        Assert.Equal(["send", "cancel"], order.Actions);

        // Steps only in order.
        Assert.Equal(HttpStatusCode.Conflict, (await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/lab-orders/{order.Id}/fit", new { }, Ct)).StatusCode);
        foreach (var (step, status) in new[] { ("send", "sent"), ("receive", "received"), ("fit", "fitted") })
        {
            order = await Ok<LabOrderDto>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/lab-orders/{order.Id}/{step}", new { }, Ct));
            Assert.Equal(status, order.Status);
        }

        Assert.NotNull(order.FittedAt);
        Assert.Equal(HttpStatusCode.Conflict, (await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/lab-orders/{order.Id}/cancel", new { reason = "x" }, Ct)).StatusCode);

        // A second order is cancelled with a reason; open work lists only what is still in progress.
        var second = await Ok<LabOrderDto>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/lab-orders", new { labName = "Synthetic Dental Lab", workType = "Night guard" }, Ct));
        var third = await Ok<LabOrderDto>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/lab-orders", new { labName = "Synthetic Dental Lab", workType = "Partial denture" }, Ct));
        Assert.Equal("LAB-000002", second.Number);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/lab-orders/{second.Id}/cancel", new { reason = "" }, Ct)).StatusCode);
        second = await Ok<LabOrderDto>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/lab-orders/{second.Id}/cancel", new { reason = "Patient chose to wait" }, Ct));
        Assert.Equal(("cancelled", "Patient chose to wait"), (second.Status, second.CancelReason));
        var open = await Ok<List<LabOrderDto>>(await h.GetAsync("/api/specialty/dental/lab-orders/open", Ct));
        Assert.Equal([third.Id], open.Select(o => o.Id).ToList());
        Assert.NotNull(open[0].Mrn);
        Assert.Equal(3, (await Ok<List<LabOrderDto>>(await h.GetAsync($"/api/specialty/dental/patients/{p}/lab-orders", Ct))).Count);

        // The lab slip is a PDF.
        var slip = await h.GetAsync($"/api/specialty/dental/patients/{p}/lab-orders/{order.Id}/slip.pdf", Ct);
        Assert.Equal("application/pdf", slip.Content.Headers.ContentType?.MediaType);

        // Another clinic sees none of it; the database refuses deletion.
        var outsider = await DentalClinicAsync();
        var o = _api.As(outsider.Admin, outsider.Tenant);
        Assert.Equal(HttpStatusCode.NotFound, (await o.GetAsync($"/api/specialty/dental/patients/{p}/lab-orders/{order.Id}/slip.pdf", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await o.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/lab-orders/{third.Id}/send", new { }, Ct)).StatusCode);
        Assert.Empty(await Ok<List<LabOrderDto>>(await o.GetAsync("/api/specialty/dental/lab-orders/open", Ct)));
        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(DentalDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
        Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, "DELETE FROM specialty_dental.lab_order"))).SqlState);
    }
}
