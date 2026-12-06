using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Core.Workflows;
using HealthOS.Core.Workflows.Contracts;
using HealthOS.Modules.Sdk.Context;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>M4 evidence for the workflow engine: state checks, permissions, four-eyes, guards, e-signatures, SLAs, isolation.</summary>
[Collection(nameof(DatabaseCollection))]
public sealed class WorkflowsApiTests(PostgresFixture db) : IAsyncLifetime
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

    private async Task<(Guid Id, string Email)> NewUserAsync(string label)
    {
        await using var sp = db.BuildServices();
        await using var scope = sp.CreateAsyncScope();
        var email = $"{label}-{Guid.NewGuid():N}@example.invalid";
        var id = await scope.ServiceProvider.GetRequiredService<IUserDirectory>()
            .EnsureUserAsync(new ExternalIdentity("https://idp.test", label + "-" + Guid.NewGuid(), "Synthetic " + label, email), Ct);
        return (id, email);
    }

    /// <summary>A tenant with two administrators (author and reviewer) and a published SOP-style workflow.</summary>
    private async Task<(Guid Tenant, Guid Author, Guid Reviewer)> SetupAsync()
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("w" + Guid.NewGuid().ToString("N")[..10], "Synthetic workflows"), Ct)).Read<TenantSummary>();
        var (author, authorEmail) = await NewUserAsync("author");
        var (reviewer, reviewerEmail) = await NewUserAsync("reviewer");
        foreach (var email in new[] { authorEmail, reviewerEmail })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        }

        var definition = new
        {
            code = "sop-approval",
            title = "SOP approval",
            initialState = "draft",
            states = new object[]
            {
                new { id = "draft", label = "Draft" },
                new { id = "in-review", label = "In review", slaHours = 72 },
                new { id = "approved", label = "Approved", terminal = true },
            },
            transitions = new object[]
            {
                new
                {
                    id = "submit", from = "draft", to = "in-review", label = "Submit for review", permission = "core.workflows.instances.start",
                    guard = new { field = "hasTitle", op = "equals", value = true },
                },
                new { id = "return", from = "in-review", to = "draft", label = "Return to author", permission = "core.workflows.instances.start", requiresDifferentActor = true },
                new
                {
                    id = "approve", from = "in-review", to = "approved", label = "Approve", permission = "core.workflows.instances.start",
                    requiresDifferentActor = true, requiresESignature = true,
                },
            },
        };
        var published = await _api.As(author, t.Id).PostAsJsonAsync("/api/core/configuration/workflows", definition, Ct);
        Assert.True(published.StatusCode == HttpStatusCode.Created, await published.Content.ReadAsStringAsync(Ct));
        return (t.Id, author, reviewer);
    }

    private async Task<WorkflowInstanceDto> StartAsync(HttpClient c, bool hasTitle = true)
    {
        var r = await c.PostAsJsonAsync("/api/core/workflows/instances",
            new { definitionCode = "sop-approval", subjectType = "synthetic-sop", subjectId = Guid.NewGuid().ToString(), data = new { hasTitle } }, Ct);
        Assert.True(r.StatusCode == HttpStatusCode.Created, await r.Content.ReadAsStringAsync(Ct));
        return (await r.Content.ReadFromJsonAsync<WorkflowInstanceDto>(Json, Ct))!;
    }

    private static Task<HttpResponseMessage> Take(HttpClient c, Guid id, string transition, string? meaning = null) =>
        c.PostAsJsonAsync($"/api/core/workflows/instances/{id}/transitions/{transition}", new { comment = "Synthetic comment", signatureMeaning = meaning }, Ct);

    private static async Task<string?> ProblemCode(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync(Ct)).RootElement.TryGetProperty("code", out var c) ? c.GetString() : null;

    [Fact]
    public async Task Full_approval_with_four_eyes_and_electronic_signature()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, author, reviewer) = await SetupAsync();
        var a = _api.As(author, t);

        var wf = await StartAsync(a);
        Assert.Equal("draft", wf.State);
        Assert.Equal(1, wf.DefinitionVersion);
        Assert.Contains(wf.Available, x => x.Id == "submit");

        Assert.Equal(HttpStatusCode.OK, (await Take(a, wf.Id, "submit")).StatusCode);

        // The author cannot approve their own submission.
        var self = await Take(_api.As(author, t, authenticatedAt: DateTimeOffset.UtcNow), wf.Id, "approve", "Approved");
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal(WorkflowProblems.DifferentActorRequired, await ProblemCode(self));

        // The reviewer needs a fresh sign-in to sign ...
        var stale = await Take(_api.As(reviewer, t, authenticatedAt: DateTimeOffset.UtcNow.AddMinutes(-30)), wf.Id, "approve", "Approved");
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        Assert.Equal(WorkflowProblems.ReauthenticationRequired, await ProblemCode(stale));
        var noMfa = await Take(_api.As(reviewer, t, mfa: false, authenticatedAt: DateTimeOffset.UtcNow), wf.Id, "approve", "Approved");
        Assert.Equal(WorkflowProblems.ReauthenticationRequired, await ProblemCode(noMfa));

        // ... and must state what the signature means.
        var fresh = _api.As(reviewer, t, authenticatedAt: DateTimeOffset.UtcNow);
        Assert.Equal(WorkflowProblems.SignatureMeaningRequired, await ProblemCode(await Take(fresh, wf.Id, "approve")));

        var signed = await Take(fresh, wf.Id, "approve", "Approved as reviewer");
        Assert.True(signed.StatusCode == HttpStatusCode.OK, await signed.Content.ReadAsStringAsync(Ct));
        var done = (await signed.Content.ReadFromJsonAsync<WorkflowInstanceDto>(Json, Ct))!;
        Assert.True(done.Completed);
        Assert.Equal("approved", done.State);
        Assert.Empty(done.Available);
        Assert.Equal(2, done.History.Count);
        var signature = done.History[^1];
        Assert.Equal(reviewer, signature.ActorUserId);
        Assert.Equal("Approved as reviewer", signature.SignatureMeaning);
        Assert.Matches("^[0-9a-f]{64}$", signature.SignatureSha256!);
        Assert.Null(done.History[0].SignatureSha256);

        // A completed workflow cannot move again.
        Assert.Equal(WorkflowProblems.InvalidTransition, await ProblemCode(await Take(fresh, wf.Id, "return")));

        var audit = await AuditActionsAsync(t);
        Assert.Contains("core.workflows.instance.started", audit);
        Assert.Contains("core.workflows.transition.taken", audit);
        Assert.Contains("core.workflows.transition.signed", audit);
    }

    [Fact]
    public async Task Guards_states_and_sla_are_enforced()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, author, _) = await SetupAsync();
        var a = _api.As(author, t);

        var untitled = await StartAsync(a, hasTitle: false);
        Assert.DoesNotContain(untitled.Available, x => x.Id == "submit");
        Assert.Equal(WorkflowProblems.GuardFailed, await ProblemCode(await Take(a, untitled.Id, "submit")));

        var wf = await StartAsync(a);
        Assert.Null(wf.DueAt);
        Assert.Equal(WorkflowProblems.InvalidTransition, await ProblemCode(await Take(a, wf.Id, "approve", "Approved")));
        Assert.Equal(HttpStatusCode.NotFound, (await Take(a, Guid.NewGuid(), "submit")).StatusCode);

        var submitted = (await (await Take(a, wf.Id, "submit")).Content.ReadFromJsonAsync<WorkflowInstanceDto>(Json, Ct))!;
        Assert.NotNull(submitted.DueAt);
        Assert.InRange(submitted.DueAt!.Value - submitted.StateEnteredAt, TimeSpan.FromHours(72) - TimeSpan.FromSeconds(1), TimeSpan.FromHours(72) + TimeSpan.FromSeconds(1));
        Assert.False(submitted.Overdue);

        Assert.Equal(HttpStatusCode.BadRequest, (await a.PostAsJsonAsync("/api/core/workflows/instances",
            new { definitionCode = "no-such-flow", subjectType = "synthetic-sop", subjectId = "x" }, Ct)).StatusCode);

        var list = await a.GetFromJsonAsync<List<WorkflowSummary>>("/api/core/workflows/instances?open=true", Json, Ct);
        Assert.Equal(2, list!.Count);
    }

    [Fact]
    public async Task Instances_are_pinned_to_their_definition_version()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, author, _) = await SetupAsync();
        var a = _api.As(author, t);
        var wf = await StartAsync(a);

        // Publishing v2 without the "submit" transition leaves running v1 items unaffected.
        var v2 = new
        {
            code = "sop-approval", title = "SOP approval", initialState = "draft",
            states = new object[] { new { id = "draft", label = "Draft" }, new { id = "approved", label = "Approved", terminal = true } },
            transitions = new object[] { new { id = "approve", from = "draft", to = "approved", label = "Approve", permission = "core.workflows.instances.start" } },
        };
        Assert.Equal(HttpStatusCode.Created, (await a.PostAsJsonAsync("/api/core/configuration/workflows", v2, Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await Take(a, wf.Id, "submit")).StatusCode);
        var newer = await StartAsync(a);
        Assert.Equal(2, newer.DefinitionVersion);
    }

    [Fact]
    public async Task Members_without_permission_and_other_tenants_cannot_act()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, author, _) = await SetupAsync();
        var (other, otherAuthor, _) = await SetupAsync();
        var wf = await StartAsync(_api.As(author, t));

        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(otherAuthor, other).GetAsync($"/api/core/workflows/instances/{wf.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Take(_api.As(otherAuthor, other), wf.Id, "submit")).StatusCode);
        Assert.Empty((await _api.As(otherAuthor, other).GetFromJsonAsync<List<WorkflowSummary>>("/api/core/workflows/instances", Json, Ct))!);

        // Signed-in user who is not a member of the tenant.
        var (stranger, _) = await NewUserAsync("stranger");
        Assert.NotEqual(HttpStatusCode.OK, (await _api.As(stranger, t).GetAsync($"/api/core/workflows/instances/{wf.Id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task History_is_append_only()
    {
        PostgresFixture.SkipIfUnavailable();
        await using var c = new NpgsqlConnection(db.AppConnectionString);
        await c.OpenAsync(Ct);
        await PostgresFixture.Exec(c, $"SET ROLE \"{db.Roles.ForModuleSchema(WorkflowsDbContext.SchemaName)}\"");
        var update = await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(c, "UPDATE core_workflows.workflow_step SET comment = 'changed'"));
        Assert.Equal("42501", update.SqlState);
        var delete = await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(c, "DELETE FROM core_workflows.workflow_instance"));
        Assert.Equal("42501", delete.SqlState);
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
