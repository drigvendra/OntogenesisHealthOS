using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Configuration;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.CoreApi.Composition;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Specialty.Dental;
using HealthOS.Specialty.Dental.Contracts;
using HealthOS.Specialty.Vision;
using HealthOS.Specialty.Vision.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>
/// M7 gate evidence: the Dental and Vision packs are activated and deactivated per clinic without code changes, ClinicOS keeps
/// working, records survive deactivation; dental charting and laterality-aware eye examinations follow their rules.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class SpecialtyPacksApiTests(PostgresFixture db) : IAsyncLifetime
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

    private sealed record Clinic(Guid Tenant, Guid Admin, Guid Op);

    private async Task<(Guid Id, string Email)> NewUserAsync(string label)
    {
        await using var sp = db.BuildServices();
        await using var scope = sp.CreateAsyncScope();
        var email = $"{label}-{Guid.NewGuid():N}@example.invalid";
        var id = await scope.ServiceProvider.GetRequiredService<IUserDirectory>()
            .EnsureUserAsync(new ExternalIdentity("https://idp.test", label + "-" + Guid.NewGuid(), "Synthetic " + label, email), Ct);
        return (id, email);
    }

    private async Task<Clinic> ClinicAsync(string template)
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("s" + Guid.NewGuid().ToString("N")[..10], "Synthetic " + template), Ct)).Read<TenantSummary>();
        var applied = await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest(template, template == "eye-clinic" ? "EU-FR" : "IN", 30), Ct);
        Assert.True(applied.IsSuccessStatusCode, await applied.Content.ReadAsStringAsync(Ct));
        var (admin, email) = await NewUserAsync("clinician");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        return new Clinic(t.Id, admin, op);
    }

    private HttpClient As(Clinic c) => _api.As(c.Admin, c.Tenant);

    private static async Task<T> Ok<T>(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == expected, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    private async Task<Guid> PatientAsync(Clinic c, bool consent = true)
    {
        var p = await Ok<PatientDto>(await As(c).PostAsJsonAsync("/api/clinicos/patients", new
        {
            givenName = "Ravi", familyName = "Synthetic" + Guid.NewGuid().ToString("N")[..6], dateOfBirth = "1979-06-0" + Random.Shared.Next(1, 9), sex = "male",
            // Test patients share a name pattern; registering them is deliberate, whatever the duplicate check finds.
            duplicateOverrideReason = "Synthetic test patient",
        }, Ct), HttpStatusCode.Created);
        if (consent)
        {
            await Ok<PatientDto>(await As(c).PostAsJsonAsync($"/api/clinicos/patients/{p.Id}/consents", new { kind = "treatment" }, Ct));
        }

        return p.Id;
    }

    private static Task<HttpResponseMessage> Finding(HttpClient h, Guid patient, object values) =>
        h.PostAsJsonAsync($"/api/specialty/dental/patients/{patient}/findings", new { values }, Ct);

    [Fact]
    public async Task Packs_are_activated_per_clinic_and_disabling_keeps_records_and_clinicos_running()
    {
        PostgresFixture.SkipIfUnavailable();
        var dental = await ClinicAsync("dental-clinic");
        var eye = await ClinicAsync("eye-clinic");
        var general = await ClinicAsync("general-clinic");

        var dp = await PatientAsync(dental);
        var ep = await PatientAsync(eye);
        var gp = await PatientAsync(general);

        // Each clinic sees only its own pack; all three run ClinicOS.
        Assert.Equal(HttpStatusCode.OK, (await As(dental).GetAsync($"/api/specialty/dental/patients/{dp}/chart", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(dental).GetAsync($"/api/specialty/vision/patients/{dp}/record", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await As(eye).GetAsync($"/api/specialty/vision/patients/{ep}/record", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(eye).GetAsync($"/api/specialty/dental/patients/{ep}/chart", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(general).GetAsync($"/api/specialty/dental/patients/{gp}/chart", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(general).GetAsync($"/api/specialty/vision/patients/{gp}/record", Ct)).StatusCode);
        Assert.Equal(["clinicos.core", "specialty.dental"], await NavModulesAsync(dental));
        Assert.Equal(["clinicos.core", "specialty.vision"], await NavModulesAsync(eye));
        Assert.Equal(["clinicos.core", "specialty.general"], await NavModulesAsync(general));
        Assert.Equal(HttpStatusCode.OK, (await As(general).GetAsync($"/api/specialty/general/patients/{gp}/record", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(dental).GetAsync($"/api/specialty/general/patients/{dp}/record", Ct)).StatusCode);
        // A patient of another clinic is invisible to the pack.
        Assert.Equal(HttpStatusCode.NotFound, (await As(dental).GetAsync($"/api/specialty/dental/patients/{gp}/chart", Ct)).StatusCode);

        // Record a finding, then switch the Dental pack off for this clinic only.
        await Ok<DentalChartDto>(await Finding(As(dental), dp, new { tooth = 36, surface = new[] { "occlusal" }, finding = "caries" }));
        Assert.Equal(HttpStatusCode.OK, (await As(dental).PostAsync("/api/core/modules/specialty.dental/disable", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await As(dental).GetAsync($"/api/specialty/dental/patients/{dp}/chart", Ct)).StatusCode);
        Assert.Equal(["clinicos.core"], await NavModulesAsync(dental));
        // ClinicOS carries on: open the patient, register another, book with no pack.
        Assert.Equal(HttpStatusCode.OK, (await As(dental).GetAsync($"/api/clinicos/patients/{dp}", Ct)).StatusCode);
        await PatientAsync(dental);

        // Switching it back on restores the chart unchanged (records were kept).
        Assert.Equal(HttpStatusCode.OK, (await As(dental).PostAsJsonAsync("/api/core/modules/specialty.dental/enable", new { includeDependencies = false }, Ct)).StatusCode);
        var chart = await Ok<DentalChartDto>(await As(dental).GetAsync($"/api/specialty/dental/patients/{dp}/chart", Ct));
        Assert.Equal("caries", Assert.Single(chart.Teeth).Condition);

        // The other clinics were unaffected throughout.
        Assert.Equal(HttpStatusCode.OK, (await As(eye).GetAsync($"/api/specialty/vision/patients/{ep}/record", Ct)).StatusCode);
    }

    [Fact]
    public async Task Dental_chart_uses_the_published_form_and_keeps_findings_permanent()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await ClinicAsync("dental-clinic");
        var h = As(c);
        var noConsent = await PatientAsync(c, consent: false);
        var nc = await Finding(h, noConsent, new { tooth = 11, finding = "caries" });
        Assert.Equal(HttpStatusCode.Conflict, nc.StatusCode);
        Assert.Contains(DentalProblems.ConsentRequired, await nc.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        var p = await PatientAsync(c);
        Assert.Equal(HttpStatusCode.BadRequest, (await Finding(h, p, new { tooth = 19, finding = "caries" })).StatusCode);
        var other = await Finding(h, p, new { tooth = 21, finding = "other" });
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
        Assert.Contains("findingNote", await other.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, (await Finding(h, p, new { tooth = 21, finding = "erosion" })).StatusCode);

        var chart = await Ok<DentalChartDto>(await Finding(h, p, new { tooth = 46, surface = new[] { "mesial", "occlusal" }, finding = "caries", recallMonths = 6 }));
        Assert.Equal("published", chart.Form.Source);
        var tooth = Assert.Single(chart.Teeth);
        Assert.Equal((46, "MO"), (tooth.Tooth, tooth.Surfaces));
        Assert.Single(chart.Recalls, r => r.Status == "open" && r.DueOn > DateOnly.FromDateTime(DateTime.UtcNow.AddMonths(5)));
        await Ok<DentalChartDto>(await Finding(h, p, new { tooth = 55, finding = "missing" }));

        // Without code changes: publish a new form version that adds an option, and it is accepted.
        var form = new
        {
            code = "dental-finding", title = "Tooth finding",
            fields = new object[]
            {
                new { id = "tooth", label = "Tooth (FDI notation)", type = "Integer", required = true, min = 11, max = 85 },
                new { id = "surface", label = "Surfaces", type = "MultiChoice", options = new[] { "mesial", "distal", "occlusal", "buccal", "lingual" } },
                new { id = "finding", label = "Finding", type = "Choice", required = true, options = new[] { "caries", "fracture", "missing", "restoration", "erosion", "other" } },
                new { id = "findingNote", label = "Describe the finding", type = "Text", maxLength = 300 },
            },
        };
        Assert.Equal(HttpStatusCode.Created, (await h.PostAsJsonAsync("/api/core/configuration/forms", form, Ct)).StatusCode);
        chart = await Ok<DentalChartDto>(await Finding(h, p, new { tooth = 11, finding = "erosion" }));
        Assert.Contains("erosion", chart.Form.Conditions);
        Assert.Equal(2, chart.Form.Version);

        // A mistaken finding is marked as entered in error; the tooth falls back to its previous state.
        await Ok<DentalChartDto>(await Finding(h, p, new { tooth = 46, finding = "fracture" }));
        var wrong = (await Ok<DentalChartDto>(await h.GetAsync($"/api/specialty/dental/patients/{p}/chart", Ct))).Findings.First(f => f.Tooth == 46);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/findings/{wrong.Id}/entered-in-error", new { reason = "" }, Ct)).StatusCode);
        chart = await Ok<DentalChartDto>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/findings/{wrong.Id}/entered-in-error", new { reason = "Synthetic: wrong tooth" }, Ct));
        Assert.Equal("caries", chart.Teeth.Single(t => t.Tooth == 46).Condition);
        Assert.True(chart.Findings.Single(f => f.Id == wrong.Id).EnteredInError);

        // Treatment plan item through the published treatment-plan workflow (managed by the pack).
        chart = await Ok<DentalChartDto>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/plan", new { tooth = 46, surfaces = new[] { "M", "O" }, procedure = "Composite filling" }, Ct));
        var item = Assert.Single(chart.Plan);
        Assert.Equal("proposed", item.Stage);
        Assert.Contains(item.Available, a => a.Id == "accept");
        var generic = await _api.As(c.Admin, c.Tenant).GetFromJsonAsync<List<JsonElement>>("/api/core/workflows/instances?open=true", Json, Ct);
        Assert.Contains(generic!, w => w.GetProperty("managedBy").GetString() == "specialty.dental");
        foreach (var step in new[] { "accept", "start", "complete" })
        {
            chart = await Ok<DentalChartDto>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/plan/{item.Id}/actions/{step}", new { }, Ct));
        }

        Assert.True(Assert.Single(chart.Plan).Finished);
        Assert.Equal("completed", chart.Plan[0].Stage);

        // Recalls due list and closing a recall.
        var due = await h.GetFromJsonAsync<List<RecallDto>>("/api/specialty/dental/recalls/due?days=365", Json, Ct);
        var recall = Assert.Single(due!);
        Assert.NotNull(recall.Mrn);
        // The recall queued a patient reminder in ClinicOS (sent before the due date, through the clinic's provider).
        var reminder = Assert.Single(await h.GetFromJsonAsync<List<PatientMessageDto>>($"/api/clinicos/messages?patientId={p}", Json, Ct) ?? []);
        Assert.Equal((MessageKinds.RecallReminder, "queued", recall.Id), (reminder.Kind, reminder.Status, reminder.SubjectId));
        Assert.Equal(recall.DueOn.AddDays(-3), DateOnly.FromDateTime(reminder.ScheduledFor.ToOffset(TimeSpan.FromHours(5.5)).DateTime));
        chart = await Ok<DentalChartDto>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/recalls/{recall.Id}/close", new { cancelled = false }, Ct));
        Assert.Equal("done", chart.Recalls.Single().Status);
        Assert.Equal("cancelled", (await h.GetFromJsonAsync<List<PatientMessageDto>>($"/api/clinicos/messages?patientId={p}", Json, Ct))!.Single().Status);

        // The database keeps findings permanent.
        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(DentalDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
        var e1 = await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, $"UPDATE specialty_dental.tooth_finding SET condition = 'sound' WHERE patient_id = '{p}'"));
        Assert.Equal("23514", e1.SqlState);
        var e2 = await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, $"INSERT INTO specialty_dental.tooth_finding (id, tenant_id, patient_id, tooth, condition, recorded_at, recorded_by) VALUES ('{Guid.NewGuid()}', '{c.Tenant}', '{p}', 19, 'caries', now(), '{c.Admin}')"));
        Assert.Equal("23514", e2.SqlState);
        var e3 = await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, "DELETE FROM specialty_dental.tooth_finding"));
        Assert.Equal("42501", e3.SqlState);
    }

    [Fact]
    public async Task Dental_images_are_stored_immutably_checked_by_content_and_audited()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await ClinicAsync("dental-clinic");
        var h = As(c);
        var p = await PatientAsync(c);
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        var dicom = new byte[200];
        "DICM"u8.CopyTo(dicom.AsSpan(128));

        Task<HttpResponseMessage> Upload(byte[] bytes, string fileName, string kind, string? tooth = null)
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            form.Add(file, "file", fileName);
            form.Add(new StringContent(kind), "kind");
            if (tooth is not null) { form.Add(new StringContent(tooth), "tooth"); }
            form.Add(new StringContent("Synthetic image"), "note");
            return h.PostAsync($"/api/specialty/dental/patients/{p}/images", form, Ct);
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await Upload("not an image"u8.ToArray(), "xray.png", "xray-iopa", "46")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(png, "xray.png", "xray-unknown", "46")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(png, "xray.png", "xray-iopa", "19")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(png, "notes.txt", "other")).StatusCode);

        var xray = await Ok<DentalImageDto>(await Upload(png, "iopa-46.png", "xray-iopa", "46"));
        Assert.Equal(("xray-iopa", 46, "image/png", true), (xray.Kind, xray.Tooth, xray.ContentType, xray.Viewable));
        var scan = await Ok<DentalImageDto>(await Upload(dicom, "cbct.dcm", "xray-cbct"));
        Assert.Equal(("application/dicom", false), (scan.ContentType, scan.Viewable));

        Assert.Equal(png, await h.GetByteArrayAsync($"/api/specialty/dental/patients/{p}/images/{xray.Id}/content", Ct));
        var chart = await Ok<DentalChartDto>(await h.GetAsync($"/api/specialty/dental/patients/{p}/chart", Ct));
        Assert.Equal(2, chart.Images!.Count);

        var marked = await Ok<List<DentalImageDto>>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/images/{scan.Id}/entered-in-error", new { reason = "Synthetic: wrong patient" }, Ct));
        Assert.True(marked.Single(i => i.Id == scan.Id).EnteredInError);
        Assert.Equal(HttpStatusCode.Conflict, (await h.PostAsJsonAsync($"/api/specialty/dental/patients/{p}/images/{scan.Id}/entered-in-error", new { reason = "again" }, Ct)).StatusCode);

        // Another clinic cannot open the image.
        var other = await ClinicAsync("dental-clinic");
        Assert.Equal(HttpStatusCode.NotFound, (await As(other).GetAsync($"/api/specialty/dental/patients/{p}/images/{xray.Id}/content", Ct)).StatusCode);

        await using var conn = new NpgsqlConnection(db.AdminDatabaseConnectionString);
        await conn.OpenAsync(Ct);
        Assert.True((long)(await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM core_audit.audit_event WHERE tenant_id = '{c.Tenant}' AND action = 'specialty.dental.image.viewed'"))! >= 1);
        Assert.Equal("phi", await PostgresFixture.Scalar(conn, $"SELECT d.classification FROM core_documents.document d JOIN specialty_dental.image i ON i.core_document_id = d.id WHERE i.id = '{xray.Id}'"));
    }

    [Fact]
    public async Task Eye_exams_are_laterality_aware_and_procedure_follow_ups_are_scheduled()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await ClinicAsync("eye-clinic");
        var h = As(c);
        var p = await PatientAsync(c);
        Task<HttpResponseMessage> Exam(object body) => h.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/exams", body, Ct);

        // Laterality must be explicit and each eye recorded once.
        Assert.Equal(HttpStatusCode.BadRequest, (await Exam(new { eyes = new[] { new { eye = "both" } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Exam(new { eyes = new[] { new { eye = "right" }, new { eye = "right" } } })).StatusCode);
        // Clinical step sizes and the published eye-exam form (IOP needs its method).
        var bad = await Exam(new
        {
            eyes = new object[]
            {
                new { eye = "right", values = new Dictionary<string, object> { ["visualAcuity"] = "6/6", ["iop"] = 24 }, sphere = -1.10m },
                new { eye = "left", values = new Dictionary<string, object> { ["visualAcuity"] = "six" }, cylinder = -0.75m },
            },
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var problems = await bad.Content.ReadAsStringAsync(Ct);
        foreach (var key in new[] { "right.iopMethod", "right.sphere", "left.visualAcuity", "left.axis" })
        {
            Assert.Contains(key, problems, StringComparison.Ordinal);
        }

        var record = await Ok<VisionRecordDto>(await Exam(new
        {
            eyes = new object[]
            {
                new { eye = "right", values = new Dictionary<string, object> { ["visualAcuity"] = "6/9", ["iop"] = 24, ["iopMethod"] = "Goldmann" }, sphere = -1.25m, cylinder = -0.5m, axis = 90 },
                new { eye = "left", values = new Dictionary<string, object> { ["visualAcuity"] = "6/6", ["iop"] = 16, ["iopMethod"] = "Goldmann", ["dilated"] = true }, sphere = -1.00m },
            },
        }));
        var exam = Assert.Single(record.Exams);
        Assert.Equal(("6/9", 24m, true, 90), (exam.Right!.VisualAcuity, exam.Right.IopMmHg, exam.Right.IopAboveReference, exam.Right.Axis));
        Assert.Equal(("6/6", false, (decimal?)null), (exam.Left!.VisualAcuity, exam.Left.IopAboveReference, exam.Left.Cylinder));
        Assert.True(exam.Left.Details["dilated"].GetBoolean());
        Assert.StartsWith("published", record.FormSource, StringComparison.Ordinal);

        // A correction is a new exam; the original is kept and shown as superseded.
        Assert.Equal(HttpStatusCode.BadRequest, (await Exam(new { eyes = new[] { new { eye = "left" } }, correctsExamId = exam.Id })).StatusCode);
        record = await Ok<VisionRecordDto>(await Exam(new
        {
            eyes = new object[] { new { eye = "left", values = new Dictionary<string, object> { ["visualAcuity"] = "6/7.5" } } },
            correctsExamId = exam.Id, correctionReason = "Synthetic: acuity misread",
        }));
        Assert.Equal(2, record.Exams.Count);
        Assert.True(record.Exams.Single(e => e.Id == exam.Id).Superseded);

        // Procedure on the right eye schedules follow-ups (default 1, 7 and 30 days) on the published workflow.
        Assert.Equal(HttpStatusCode.BadRequest, (await h.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/procedures", new { eye = "OD", name = "Synthetic laser" }, Ct)).StatusCode);
        record = await Ok<VisionRecordDto>(await h.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/procedures", new { eye = "right", name = "Synthetic YAG laser" }, Ct));
        var procedure = Assert.Single(record.Procedures);
        Assert.Equal("right", procedure.Eye);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Assert.Equal([today.AddDays(1), today.AddDays(7), today.AddDays(30)], procedure.FollowUps.Select(f => f.DueOn));
        var first = procedure.FollowUps[0];
        Assert.Equal("scheduled", first.State);

        Assert.Equal(HttpStatusCode.BadRequest, (await h.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/follow-ups/{first.Id}/actions/review", new { comment = "" }, Ct)).StatusCode);
        await Ok<VisionRecordDto>(await h.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/follow-ups/{first.Id}/actions/review", new { comment = "Synthetic: settled well" }, Ct));
        record = await Ok<VisionRecordDto>(await h.PostAsJsonAsync($"/api/specialty/vision/patients/{p}/follow-ups/{first.Id}/actions/close", new { }, Ct));
        var closed = record.Procedures[0].FollowUps[0];
        Assert.True(closed.Closed);
        Assert.Equal("Synthetic: settled well", closed.ReviewNote);
        var due = await h.GetFromJsonAsync<List<ProcedureFollowUpDto>>("/api/specialty/vision/follow-ups/due?days=10", Json, Ct);
        Assert.Equal(today.AddDays(7), Assert.Single(due!).DueOn);

        // The database enforces laterality, ranges and permanence.
        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(VisionDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
        async Task<string> Fails(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, sql))).SqlState;
        Assert.Equal("23514", await Fails($"INSERT INTO specialty_vision.eye_measurement (id, tenant_id, exam_id, eye) VALUES ('{Guid.NewGuid()}', '{c.Tenant}', '{exam.Id}', 'both')"));
        Assert.Equal("23514", await Fails($"INSERT INTO specialty_vision.eye_measurement (id, tenant_id, exam_id, eye, cylinder) VALUES ('{Guid.NewGuid()}', '{c.Tenant}', '{record.Exams[0].Id}', 'right', -1.00)"));
        Assert.Equal("23505", await Fails($"INSERT INTO specialty_vision.eye_measurement (id, tenant_id, exam_id, eye) VALUES ('{Guid.NewGuid()}', '{c.Tenant}', '{exam.Id}', 'right')"));
        Assert.Equal("42501", await Fails($"UPDATE specialty_vision.eye_measurement SET iop_mmhg = 10 WHERE exam_id = '{exam.Id}'"));
        Assert.Equal("42501", await Fails("DELETE FROM specialty_vision.eye_exam"));
    }

    [Fact]
    public void Refraction_rules_follow_clinical_step_sizes()
    {
        Assert.Empty(VisionService.Refraction(new EyeEntry("right", null, -2.25m, -0.75m, 180, 1.50m)));
        Assert.Contains(VisionService.Refraction(new EyeEntry("right", null, -2.30m, null, null, null)), e => e.Field == "sphere");
        Assert.Contains(VisionService.Refraction(new EyeEntry("right", null, null, -1m, 0, null)), e => e.Field == "axis");
        Assert.Contains(VisionService.Refraction(new EyeEntry("right", null, null, null, 90, null)), e => e.Field == "axis");
        Assert.True(DentalService.IsFdiTooth(18) && DentalService.IsFdiTooth(85) && !DentalService.IsFdiTooth(19) && !DentalService.IsFdiTooth(56) && !DentalService.IsFdiTooth(90));
    }

    private async Task<List<string>> NavModulesAsync(Clinic c) =>
        (await (await As(c).GetAsync("/api/core/navigation", Ct)).Read<List<NavigationItem>>())
        .Where(n => n.Kind != "platform").Select(n => n.ModuleId).Distinct().Order().ToList();
}
