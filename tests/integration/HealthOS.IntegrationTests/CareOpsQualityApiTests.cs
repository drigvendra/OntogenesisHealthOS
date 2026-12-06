using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthOS.CareOps.Quality;
using HealthOS.CareOps.Quality.Contracts;
using HealthOS.Core.Configuration;
using HealthOS.Core.Documents.Contracts;
using HealthOS.Core.Identity;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Core.Workflows.Contracts;
using HealthOS.Modules.Sdk.Context;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>
/// M5 gate evidence: CareOps Quality end to end on Core + CareOps only (pharma-qa template) — SOP authoring →
/// review → e-signed approval → publish → training acknowledgement → revision; deviations with CAPA; reports;
/// isolation between organizations and database-level controls.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class CareOpsQualityApiTests(PostgresFixture db) : IAsyncLifetime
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

    private sealed record Org(Guid Tenant, Guid Author, Guid Approver, Guid Staff, Guid Op);

    private async Task<(Guid Id, string Email)> NewUserAsync(string label)
    {
        await using var sp = db.BuildServices();
        await using var scope = sp.CreateAsyncScope();
        var email = $"{label}-{Guid.NewGuid():N}@example.invalid";
        var id = await scope.ServiceProvider.GetRequiredService<IUserDirectory>()
            .EnsureUserAsync(new ExternalIdentity("https://idp.test", label + "-" + Guid.NewGuid(), "Synthetic " + label, email), Ct);
        return (id, email);
    }

    /// <summary>
    /// An organization set up from the pharma-qa template (Core + CareOps only), with two administrators (author and
    /// approver) and a staff member who may only read, acknowledge training and report deviations.
    /// </summary>
    private async Task<Org> SetupAsync(bool template = true)
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("q" + Guid.NewGuid().ToString("N")[..10], "Synthetic quality"), Ct)).Read<TenantSummary>();
        if (template)
        {
            var applied = await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest("pharma-qa", "EU-DE", 30), Ct);
            Assert.True(applied.IsSuccessStatusCode, await applied.Content.ReadAsStringAsync(Ct));
        }

        var (author, authorEmail) = await NewUserAsync("author");
        var (approver, approverEmail) = await NewUserAsync("approver");
        foreach (var email in new[] { authorEmail, approverEmail })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        }

        var (staff, staffEmail) = await NewUserAsync("staff");
        var admin = _api.As(author, t.Id);
        if (template)
        {
            Assert.True((await admin.PostAsJsonAsync("/api/core/identity/members", new { email = staffEmail }, Ct)).IsSuccessStatusCode);
            var role = await admin.PostAsJsonAsync("/api/core/identity/roles", new
            {
                code = "staff", name = "Staff",
                permissions = new[] { "careops.documents.read", "careops.training.read", "careops.deviations.report" },
            }, Ct);
            Assert.True(role.IsSuccessStatusCode, await role.Content.ReadAsStringAsync(Ct));
            var roleId = (await role.Content.ReadFromJsonAsync<RoleDto>(Json, Ct))!.Id;
            var assigned = await admin.PostAsJsonAsync($"/api/core/identity/members/{staff}/roles", new { roleId }, Ct);
            Assert.True(assigned.IsSuccessStatusCode, await assigned.Content.ReadAsStringAsync(Ct));
        }

        return new Org(t.Id, author, approver, staff, op);
    }

    private HttpClient Author(Org o) => _api.As(o.Author, o.Tenant);

    private HttpClient Approver(Org o, bool fresh = false) => _api.As(o.Approver, o.Tenant, authenticatedAt: fresh ? DateTimeOffset.UtcNow : null);

    private HttpClient Staff(Org o) => _api.As(o.Staff, o.Tenant, mfa: false);

    private static async Task<T> Ok<T>(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == expected, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    private static async Task<string?> Code(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync(Ct)).RootElement.TryGetProperty("code", out var c) ? c.GetString() : null;

    private static Task<HttpResponseMessage> Act(HttpClient c, Guid docId, string transition, string? meaning = null) =>
        c.PostAsJsonAsync($"/api/careops/documents/{docId}/actions/{transition}", new { comment = "Synthetic review comment", signatureMeaning = meaning }, Ct);

    private const string SopText = "1. Purpose\nClean the synthetic analyser daily.\n\n2. Procedure\nWipe with 70% alcohol and let it dry for five minutes.";

    /// <summary>Creates an SOP and takes it through review and signed approval; returns the document id.</summary>
    private async Task<Guid> ApprovedSopAsync(Org o, string title = "Synthetic analyser cleaning")
    {
        var created = await Ok<DocumentDetailDto>(await Author(o).PostAsJsonAsync("/api/careops/documents", new { type = "sop", title, content = SopText }, Ct), HttpStatusCode.Created);
        var id = created.Document.Id;
        await Ok<RevisionDto>(await Act(Author(o), id, "submit"));
        await Ok<RevisionDto>(await Act(Approver(o, fresh: true), id, "approve", "Approved for use"));
        return id;
    }

    [Fact]
    public async Task Sop_is_authored_reviewed_signed_published_acknowledged_and_revised()
    {
        PostgresFixture.SkipIfUnavailable();
        var o = await SetupAsync();

        // Author drafts SOP-0001; staff cannot see an unpublished document.
        var created = await Ok<DocumentDetailDto>(await Author(o).PostAsJsonAsync("/api/careops/documents",
            new { type = "sop", title = "Synthetic analyser cleaning", content = "Draft" }, Ct), HttpStatusCode.Created);
        var id = created.Document.Id;
        Assert.Equal("SOP-0001", created.Document.Number);
        Assert.Equal(RevisionStatus.Draft, created.Document.LatestStatus);
        Assert.Equal(HttpStatusCode.NotFound, (await Staff(o).GetAsync($"/api/careops/documents/{id}", Ct)).StatusCode);
        Assert.Empty((await Staff(o).GetFromJsonAsync<List<ControlledDocumentDto>>("/api/careops/documents", Json, Ct))!);
        Assert.Equal(HttpStatusCode.Forbidden, (await Staff(o).PostAsJsonAsync("/api/careops/documents", new { type = "sop", title = "Not allowed" }, Ct)).StatusCode);

        var edited = await Ok<RevisionDto>(await Author(o).PutAsJsonAsync($"/api/careops/documents/{id}/draft",
            new { title = "Synthetic analyser cleaning", content = SopText, changeSummary = "First issue" }, Ct));
        Assert.True(edited.CanEdit);

        // Submit: content is locked while in review; the generic workflow API cannot move CareOps items.
        var submitted = await Ok<RevisionDto>(await Act(Author(o), id, "submit"));
        Assert.Equal(RevisionStatus.InReview, submitted.Summary.Status);
        Assert.False(submitted.CanEdit);
        Assert.Matches("^[0-9a-f]{64}$", submitted.ContentSha256!);
        Assert.Equal(HttpStatusCode.Conflict, (await Author(o).PutAsJsonAsync($"/api/careops/documents/{id}/draft",
            new { title = "Changed", content = "Changed while in review" }, Ct)).StatusCode);
        var generic = await Approver(o, fresh: true).PostAsJsonAsync($"/api/core/workflows/instances/{submitted.Workflow!.InstanceId}/transitions/approve",
            new { signatureMeaning = "Approved" }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, generic.StatusCode);
        Assert.Equal(WorkflowProblems.ManagedByModule, await Code(generic));

        // Four-eyes and electronic signature.
        var self = await Act(_api.As(o.Author, o.Tenant, authenticatedAt: DateTimeOffset.UtcNow), id, "approve", "Approved");
        Assert.Equal(QualityProblems.DifferentActorRequired, await Code(self));
        var stale = await Act(Approver(o), id, "approve", "Approved");
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Act(Approver(o, fresh: true), id, "approve")).StatusCode);
        var approved = await Ok<RevisionDto>(await Act(Approver(o, fresh: true), id, "approve", "Approved for use"));
        Assert.Equal(RevisionStatus.Approved, approved.Summary.Status);
        Assert.Equal(o.Approver, approved.Summary.ApprovedBy);
        Assert.Matches("^[0-9a-f]{64}$", approved.ApprovalSignatureSha256!);
        Assert.Contains(approved.Workflow!.History, s => s.SignatureMeaning == "Approved for use");

        // Publish: staff (and everyone holding careops.training.read) get training; an immutable copy goes to core.documents.
        Assert.Equal(HttpStatusCode.Forbidden, (await Staff(o).PostAsJsonAsync($"/api/careops/documents/{id}/publish", new { }, Ct)).StatusCode);
        var published = await Ok<RevisionDto>(await Approver(o).PostAsJsonAsync($"/api/careops/documents/{id}/publish",
            new { trainingPermission = "careops.training.read", trainingDueDays = 7 }, Ct));
        Assert.Equal(RevisionStatus.Published, published.Summary.Status);
        Assert.Equal(Effectiveness.Effective, published.Summary.Effectiveness);
        Assert.Equal(1, published.CoreDocumentVersion);
        var detail = await Ok<DocumentDetailDto>(await Staff(o).GetAsync($"/api/careops/documents/{id}", Ct));
        Assert.Equal(1, detail.Document.EffectiveRevision);
        Assert.NotNull(detail.Document.NextReviewDue);
        var core = await Ok<DocumentInfo>(await Author(o).GetAsync($"/api/core/documents/{detail.Document.CoreDocumentId}", Ct));
        Assert.Equal("SOP-0001-rev1.md", core.Versions.Single().FileName);
        var file = await Author(o).GetStringAsync($"/api/core/documents/{core.Id}/content", Ct);
        Assert.Contains("SOP-0001", file);
        Assert.Contains("Wipe with 70% alcohol", file);
        Assert.Contains(published.ContentSha256!, file);

        // Staff acknowledge their training; acknowledgements are final.
        var mine = (await Staff(o).GetFromJsonAsync<List<TrainingAssignmentDto>>("/api/careops/training/mine", Json, Ct))!;
        var assignment = Assert.Single(mine);
        Assert.Equal(TrainingStatus.Open, assignment.Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Staff(o).PostAsJsonAsync($"/api/careops/training/{assignment.Id}/acknowledge", new { statement = "ok" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Author(o).PostAsJsonAsync($"/api/careops/training/{assignment.Id}/acknowledge", new { statement = TrainingService.Statement }, Ct)).StatusCode);
        var ack = await Ok<TrainingAssignmentDto>(await Staff(o).PostAsJsonAsync($"/api/careops/training/{assignment.Id}/acknowledge", new { statement = TrainingService.Statement }, Ct));
        Assert.Equal(TrainingStatus.Completed, ack.Status);
        Assert.Matches("^[0-9a-f]{64}$", ack.AcknowledgementSha256!);
        Assert.Equal(HttpStatusCode.Conflict, (await Staff(o).PostAsJsonAsync($"/api/careops/training/{assignment.Id}/acknowledge", new { statement = TrainingService.Statement }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Staff(o).GetAsync("/api/careops/training", Ct)).StatusCode);
        var all = (await Author(o).GetFromJsonAsync<List<TrainingAssignmentDto>>($"/api/careops/training?documentId={id}", Json, Ct))!;
        Assert.Equal(3, all.Count);

        // Revision 2 scheduled for the future: revision 1 stays in force until then.
        Assert.Equal(HttpStatusCode.BadRequest, (await Author(o).PostAsJsonAsync($"/api/careops/documents/{id}/revise", new { changeSummary = "" }, Ct)).StatusCode);
        var rev2 = await Ok<RevisionDto>(await Author(o).PostAsJsonAsync($"/api/careops/documents/{id}/revise", new { changeSummary = "Drying time clarified" }, Ct));
        Assert.Equal(2, rev2.Summary.Revision);
        Assert.Equal(SopText, rev2.Content);
        Assert.Equal(HttpStatusCode.Conflict, (await Author(o).PostAsJsonAsync($"/api/careops/documents/{id}/revise", new { changeSummary = "Again" }, Ct)).StatusCode);
        await Ok<RevisionDto>(await Author(o).PutAsJsonAsync($"/api/careops/documents/{id}/draft",
            new { title = "Synthetic analyser cleaning", content = SopText + " Record the cleaning in the log.", changeSummary = "Drying time clarified" }, Ct));
        await Ok<RevisionDto>(await Act(Author(o), id, "submit"));
        await Ok<RevisionDto>(await Act(Approver(o, fresh: true), id, "approve", "Approved for use"));
        var scheduled = await Ok<RevisionDto>(await Approver(o).PostAsJsonAsync($"/api/careops/documents/{id}/publish",
            new { effectiveFrom = DateTimeOffset.UtcNow.AddDays(3), trainingPermission = "careops.training.read" }, Ct));
        Assert.Equal(Effectiveness.Scheduled, scheduled.Summary.Effectiveness);
        detail = await Ok<DocumentDetailDto>(await Staff(o).GetAsync($"/api/careops/documents/{id}", Ct));
        Assert.Equal(1, detail.Document.EffectiveRevision);
        Assert.Equal(Effectiveness.Effective, detail.Revisions.Single(r => r.Revision == 1).Effectiveness);
        mine = (await Staff(o).GetFromJsonAsync<List<TrainingAssignmentDto>>("/api/careops/training/mine", Json, Ct))!;
        Assert.Equal(2, mine.Count);
        Assert.Contains(mine, a => a.Revision == 2 && a.Status == TrainingStatus.Open);
        Assert.Contains(mine, a => a.Revision == 1 && a.Status == TrainingStatus.Completed);

        var audit = await AuditActionsAsync(o.Tenant);
        foreach (var action in new[] { "careops.document.created", "careops.revision.submit", "careops.revision.approve", "careops.revision.published", "careops.training.acknowledged", "careops.revision.started" })
        {
            Assert.Contains(action, audit);
        }

        // Approval and publication produced notifications (in-app inbox).
        var inbox = await Staff(o).GetStringAsync("/api/core/notifications/", Ct);
        Assert.Contains("Training assigned", inbox);
    }

    [Fact]
    public async Task Superseded_training_obsolete_documents_and_send_back()
    {
        PostgresFixture.SkipIfUnavailable();
        var o = await SetupAsync();
        var id = await ApprovedSopAsync(o);
        await Ok<RevisionDto>(await Approver(o).PostAsJsonAsync($"/api/careops/documents/{id}/publish", new { trainingPermission = "careops.training.read" }, Ct));
        var first = Assert.Single((await Staff(o).GetFromJsonAsync<List<TrainingAssignmentDto>>("/api/careops/training/mine", Json, Ct))!);

        // Revision 2: sent back once, edited, then approved and published effective now.
        await Ok<RevisionDto>(await Author(o).PostAsJsonAsync($"/api/careops/documents/{id}/revise", new { changeSummary = "Annual review" }, Ct));
        await Ok<RevisionDto>(await Act(Author(o), id, "submit"));
        var back = await Ok<RevisionDto>(await Act(Approver(o), id, "send-back"));
        Assert.Equal(RevisionStatus.Draft, back.Summary.Status);
        await Ok<RevisionDto>(await Author(o).PutAsJsonAsync($"/api/careops/documents/{id}/draft", new { title = "Synthetic analyser cleaning v2", content = SopText + " Annual review done.", changeSummary = "Annual review" }, Ct));
        await Ok<RevisionDto>(await Act(Author(o), id, "submit"));
        await Ok<RevisionDto>(await Act(Approver(o, fresh: true), id, "approve", "Approved for use"));
        await Ok<RevisionDto>(await Approver(o).PostAsJsonAsync($"/api/careops/documents/{id}/publish", new { trainingPermission = "careops.training.read" }, Ct));

        var detail = await Ok<DocumentDetailDto>(await Staff(o).GetAsync($"/api/careops/documents/{id}", Ct));
        Assert.Equal(2, detail.Document.EffectiveRevision);
        Assert.Equal("Synthetic analyser cleaning v2", detail.Document.Title);
        Assert.Equal(Effectiveness.Superseded, detail.Revisions.Single(r => r.Revision == 1).Effectiveness);
        var core = await Ok<DocumentInfo>(await Author(o).GetAsync($"/api/core/documents/{detail.Document.CoreDocumentId}", Ct));
        Assert.Equal(2, core.CurrentVersion);

        var mine = (await Staff(o).GetFromJsonAsync<List<TrainingAssignmentDto>>("/api/careops/training/mine", Json, Ct))!;
        Assert.Equal(TrainingStatus.Superseded, mine.Single(a => a.Id == first.Id).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Staff(o).PostAsJsonAsync($"/api/careops/training/{first.Id}/acknowledge", new { statement = TrainingService.Statement }, Ct)).StatusCode);

        // A manager can assign the current revision to someone again (already assigned people are skipped).
        var assigned = await Ok<List<TrainingAssignmentDto>>(await Author(o).PostAsJsonAsync("/api/careops/training/assign", new { documentId = id, userIds = new[] { o.Staff } }, Ct));
        Assert.Single(assigned, a => a.UserId == o.Staff && a.Revision == 2);

        // Withdrawing from use: needs a reason; afterwards nothing is open and the document is marked obsolete.
        Assert.Equal(HttpStatusCode.BadRequest, (await Approver(o).PostAsJsonAsync($"/api/careops/documents/{id}/obsolete", new { reason = "" }, Ct)).StatusCode);
        var obsolete = await Ok<DocumentDetailDto>(await Approver(o).PostAsJsonAsync($"/api/careops/documents/{id}/obsolete", new { reason = "Analyser decommissioned" }, Ct));
        Assert.Equal("obsolete", obsolete.Document.Status);
        Assert.All(obsolete.Revisions, r => Assert.Equal(Effectiveness.Obsolete, r.Effectiveness));
        Assert.Equal(HttpStatusCode.Conflict, (await Author(o).PostAsJsonAsync($"/api/careops/documents/{id}/revise", new { changeSummary = "Too late" }, Ct)).StatusCode);
        Assert.All((await Staff(o).GetFromJsonAsync<List<TrainingAssignmentDto>>("/api/careops/training/mine", Json, Ct))!,
            a => Assert.NotEqual(TrainingStatus.Open, a.Status));
    }

    [Fact]
    public async Task Deviation_with_capa_follows_the_rules_and_closes_with_a_signature()
    {
        PostgresFixture.SkipIfUnavailable();
        var o = await SetupAsync();

        // Staff report; a major deviation needs the immediate action.
        Assert.Equal(HttpStatusCode.BadRequest, (await Staff(o).PostAsJsonAsync("/api/careops/deviations",
            new { title = "Synthetic fridge alarm", category = "equipment", impact = "major", description = "Temperature above limit for 2 hours." }, Ct)).StatusCode);
        var dev = await Ok<DeviationDto>(await Staff(o).PostAsJsonAsync("/api/careops/deviations", new
        {
            title = "Synthetic fridge alarm", category = "equipment", impact = "major",
            description = "Temperature above limit for 2 hours.", immediateAction = "Stock moved to backup fridge.",
        }, Ct), HttpStatusCode.Created);
        Assert.Equal("DEV-0001", dev.Number);
        Assert.Equal("open", dev.State);
        Assert.False(dev.Closed);

        // Only deviation managers move it (the workflow step permission); root cause before CAPA.
        Assert.Equal(HttpStatusCode.Forbidden, (await Staff(o).PostAsJsonAsync($"/api/careops/deviations/{dev.Id}/actions/investigate", new { }, Ct)).StatusCode);
        await Ok<DeviationDto>(await Author(o).PostAsJsonAsync($"/api/careops/deviations/{dev.Id}/actions/investigate", new { }, Ct));
        var noRootCause = await Author(o).PostAsJsonAsync($"/api/careops/deviations/{dev.Id}/actions/define-capa", new { }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, noRootCause.StatusCode);
        await Ok<DeviationDto>(await Author(o).PutAsJsonAsync($"/api/careops/deviations/{dev.Id}/root-cause", new { rootCause = "Door seal worn." }, Ct));
        var capa = await Ok<DeviationDto>(await Author(o).PostAsJsonAsync($"/api/careops/deviations/{dev.Id}/actions/define-capa", new { }, Ct));
        Assert.Equal("capa", capa.State);

        // CAPA actions must all be complete, with evidence, before the effectiveness check.
        Assert.Equal(HttpStatusCode.Conflict, (await Author(o).PostAsJsonAsync($"/api/careops/deviations/{dev.Id}/actions/check", new { }, Ct)).StatusCode);
        var withAction = await Ok<DeviationDto>(await Author(o).PostAsJsonAsync($"/api/careops/deviations/{dev.Id}/capa",
            new { kind = "corrective", description = "Replace the door seal.", ownerUserId = o.Staff, dueAt = DateTimeOffset.UtcNow.AddDays(7) }, Ct));
        var action = Assert.Single(withAction.Actions);
        Assert.Equal(HttpStatusCode.Conflict, (await Author(o).PostAsJsonAsync($"/api/careops/deviations/{dev.Id}/actions/check", new { }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Staff(o).PostAsJsonAsync($"/api/careops/deviations/{dev.Id}/capa/{action.Id}/complete", new { note = "" }, Ct)).StatusCode);
        var done = await Ok<DeviationDto>(await Staff(o).PostAsJsonAsync($"/api/careops/deviations/{dev.Id}/capa/{action.Id}/complete", new { note = "Seal replaced; work order WO-SYN-1." }, Ct));
        Assert.NotNull(Assert.Single(done.Actions).CompletedAt);
        await Ok<DeviationDto>(await Author(o).PostAsJsonAsync($"/api/careops/deviations/{dev.Id}/actions/check", new { }, Ct));

        // Closure: another person, with an electronic signature.
        var self = await _api.As(o.Author, o.Tenant, authenticatedAt: DateTimeOffset.UtcNow).PostAsJsonAsync($"/api/careops/deviations/{dev.Id}/actions/close", new { signatureMeaning = "Closed" }, Ct);
        Assert.Equal(WorkflowProblems.DifferentActorRequired, await Code(self));
        var closed = await Ok<DeviationDto>(await Approver(o, fresh: true).PostAsJsonAsync($"/api/careops/deviations/{dev.Id}/actions/close", new { signatureMeaning = "CAPA effective; closed" }, Ct));
        Assert.True(closed.Closed);
        Assert.NotNull(closed.ClosedAt);
        Assert.Matches("^[0-9a-f]{64}$", closed.Workflow!.History[^1].SignatureSha256!);
        Assert.Equal(HttpStatusCode.Conflict, (await Author(o).PutAsJsonAsync($"/api/careops/deviations/{dev.Id}/root-cause", new { rootCause = "Changed later" }, Ct)).StatusCode);

        var report = await Ok<QualitySummaryDto>(await Author(o).GetAsync("/api/careops/reports/summary", Ct));
        Assert.Equal(0, report.Deviations.Open);
        Assert.Equal(1, report.Deviations.ClosedLast90Days);
        Assert.Equal(HttpStatusCode.Forbidden, (await Staff(o).GetAsync("/api/careops/reports/summary", Ct)).StatusCode);
    }

    [Fact]
    public async Task Reports_count_real_records_and_export_a_safe_training_matrix()
    {
        PostgresFixture.SkipIfUnavailable();
        var o = await SetupAsync();
        var empty = await Ok<QualitySummaryDto>(await Author(o).GetAsync("/api/careops/reports/summary", Ct));
        Assert.Equal(0, empty.Documents.Effective);
        Assert.Null(empty.Training.CompletionRate);

        var id = await ApprovedSopAsync(o, "=HYPERLINK(\"synthetic\")");
        await Ok<RevisionDto>(await Approver(o).PostAsJsonAsync($"/api/careops/documents/{id}/publish", new { trainingPermission = "careops.training.read" }, Ct));
        await Ok<DocumentDetailDto>(await Author(o).PostAsJsonAsync("/api/careops/documents", new { type = "policy", title = "Synthetic draft policy" }, Ct), HttpStatusCode.Created);
        var assignment = Assert.Single((await Staff(o).GetFromJsonAsync<List<TrainingAssignmentDto>>("/api/careops/training/mine", Json, Ct))!);
        await Ok<TrainingAssignmentDto>(await Staff(o).PostAsJsonAsync($"/api/careops/training/{assignment.Id}/acknowledge", new { statement = TrainingService.Statement }, Ct));

        var report = await Ok<QualitySummaryDto>(await Author(o).GetAsync("/api/careops/reports/summary", Ct));
        Assert.Equal(1, report.Documents.Effective);
        Assert.Equal(1, report.Documents.Drafting);
        Assert.Equal(3, report.Training.Assigned);
        Assert.Equal(1, report.Training.Completed);
        Assert.Equal(33.3, report.Training.CompletionRate);

        var bytes = await Author(o).GetByteArrayAsync("/api/careops/reports/training-matrix.csv", Ct);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var csv = System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.StartsWith("Document,Title,Revision,Person", csv);
        Assert.Contains("\"'=HYPERLINK(\"\"synthetic\"\")\"", csv);
        Assert.Equal("'+1", TrainingService.Cell("+1"));
        Assert.Equal("\"a,b\"", TrainingService.Cell("a,b"));
    }

    [Fact]
    public async Task Other_organizations_and_unlicensed_tenants_have_no_access()
    {
        PostgresFixture.SkipIfUnavailable();
        var o = await SetupAsync();
        var other = await SetupAsync();
        var id = await ApprovedSopAsync(o);
        var dev = await Ok<DeviationDto>(await Staff(o).PostAsJsonAsync("/api/careops/deviations",
            new { title = "Synthetic label misprint", category = "documentation", impact = "minor", description = "Wrong version on a label." }, Ct), HttpStatusCode.Created);

        Assert.Equal(HttpStatusCode.NotFound, (await Author(other).GetAsync($"/api/careops/documents/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Author(other).GetAsync($"/api/careops/deviations/{dev.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Approver(other, fresh: true).PostAsJsonAsync($"/api/careops/documents/{id}/actions/approve", new { signatureMeaning = "x" }, Ct)).StatusCode);
        Assert.Empty((await Author(other).GetFromJsonAsync<List<ControlledDocumentDto>>("/api/careops/documents", Json, Ct))!);
        Assert.Empty((await Author(other).GetFromJsonAsync<List<DeviationSummary>>("/api/careops/deviations", Json, Ct))!);
        // Numbering is per organization.
        var otherDoc = await Ok<DocumentDetailDto>(await Author(other).PostAsJsonAsync("/api/careops/documents", new { type = "sop", title = "Synthetic other SOP" }, Ct), HttpStatusCode.Created);
        Assert.Equal("SOP-0001", otherDoc.Document.Number);

        // Without the CareOps licence the module does not exist for the tenant.
        var bare = await SetupAsync(template: false);
        Assert.Equal(HttpStatusCode.NotFound, (await Author(bare).GetAsync("/api/careops/documents", Ct)).StatusCode);

        // Licensed but without the approval workflow published: a clear message, not a silent failure.
        Assert.True((await _api.As(bare.Op).PutAsJsonAsync($"/api/platform/tenants/{bare.Tenant}/entitlements", new { feature = "CAREOPS:quality" }, Ct)).IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _api.As(bare.Op).PostAsJsonAsync($"/api/platform/tenants/{bare.Tenant}/modules/careops.quality/enable", new { includeDependencies = true }, Ct)).StatusCode);
        var doc = await Ok<DocumentDetailDto>(await Author(bare).PostAsJsonAsync("/api/careops/documents", new { type = "sop", title = "Synthetic SOP", content = SopText }, Ct), HttpStatusCode.Created);
        var submit = await Act(Author(bare), doc.Document.Id, "submit");
        Assert.Equal(HttpStatusCode.Conflict, submit.StatusCode);
        Assert.Equal(QualityProblems.WorkflowNotConfigured, await Code(submit));
    }

    [Fact]
    public async Task Database_enforces_four_eyes_final_records_and_no_deletion()
    {
        PostgresFixture.SkipIfUnavailable();
        var o = await SetupAsync();
        var id = await ApprovedSopAsync(o);
        await Ok<RevisionDto>(await Approver(o).PostAsJsonAsync($"/api/careops/documents/{id}/publish", new { trainingPermission = "careops.training.read" }, Ct));
        var assignment = Assert.Single((await Staff(o).GetFromJsonAsync<List<TrainingAssignmentDto>>("/api/careops/training/mine", Json, Ct))!);
        await Ok<TrainingAssignmentDto>(await Staff(o).PostAsJsonAsync($"/api/careops/training/{assignment.Id}/acknowledge", new { statement = TrainingService.Statement }, Ct));

        await using var c = new NpgsqlConnection(db.AppConnectionString);
        await c.OpenAsync(Ct);
        await PostgresFixture.Exec(c, $"SET ROLE \"{db.Roles.ForModuleSchema(QualityDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(c, $"SET app.tenant_id = '{o.Tenant}'");

        async Task<string> Fails(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(c, sql))).SqlState;

        Assert.Equal("23514", await Fails($"UPDATE careops_quality.document_revision SET content = 'tampered' WHERE document_id = '{id}'"));
        Assert.Equal("23514", await Fails($"UPDATE careops_quality.document_revision SET status = 'draft' WHERE document_id = '{id}'"));
        Assert.Equal("23514", await Fails($"UPDATE careops_quality.document_revision SET approved_by = created_by WHERE document_id = '{id}'"));
        Assert.Equal("23514", await Fails($"UPDATE careops_quality.training_assignment SET acknowledged_at = NULL, acknowledgement_sha256 = NULL WHERE id = '{assignment.Id}'"));
        Assert.Equal("42501", await Fails("DELETE FROM careops_quality.document_revision"));
        Assert.Equal("42501", await Fails("DELETE FROM careops_quality.training_assignment"));
        Assert.Equal("42501", await Fails("DELETE FROM careops_quality.deviation"));

        // Row-level security: another tenant's context sees none of these rows.
        await PostgresFixture.Exec(c, $"SET app.tenant_id = '{Guid.NewGuid()}'");
        Assert.Equal(0L, await PostgresFixture.Scalar(c, $"SELECT count(*) FROM careops_quality.controlled_document WHERE id = '{id}'"));
    }

    private async Task<List<string>> AuditActionsAsync(Guid tenantId)
    {
        await using var c = new NpgsqlConnection(db.AdminDatabaseConnectionString);
        await c.OpenAsync(Ct);
        await using var cmd = new NpgsqlCommand("SELECT action FROM core_audit.audit_event WHERE tenant_id = @t", c);
        cmd.Parameters.AddWithValue("t", tenantId);
        var actions = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            actions.Add(reader.GetString(0));
        }

        return actions;
    }
}
