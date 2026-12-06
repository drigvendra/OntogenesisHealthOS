using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Net.Mail;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Notifications;
using HealthOS.Core.Notifications.Contracts;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Core.Workflows;
using HealthOS.Modules.Sdk.Context;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>Records emails instead of sending them (stands in for the SMTP server).</summary>
internal sealed class RecordingEmailSender : IEmailSender
{
    public ConcurrentQueue<(string To, string Subject, string Body)> Sent { get; } = new();
    public bool Fail { get; set; }

    public Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken)
    {
        if (Fail)
        {
            throw new SmtpException("synthetic SMTP outage");
        }

        Sent.Enqueue((to, subject, body));
        return Task.CompletedTask;
    }
}

/// <summary>M4 evidence for notifications: workflow-driven, recipient-private, email outbox with retries, SLA escalation.</summary>
[Collection(nameof(DatabaseCollection))]
public sealed class NotificationsApiTests(PostgresFixture db) : IAsyncLifetime
{
    private ApiHost _api = null!;
    private readonly RecordingEmailSender _email = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        _api = new ApiHost(db)
        {
            Customize = b =>
            {
                b.UseSetting("Notifications:Email:SmtpHost", "smtp.example.invalid");
                b.UseSetting("Notifications:Email:PublicBaseUrl", "https://healthos.example.invalid");
                b.ConfigureTestServices(s => s.AddSingleton<IEmailSender>(_email));
            },
        };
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

    private async Task<(Guid Tenant, Guid Author, Guid Reviewer, string ReviewerEmail)> SetupAsync()
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("n" + Guid.NewGuid().ToString("N")[..10], "Synthetic notifications"), Ct)).Read<TenantSummary>();
        var (author, authorEmail) = await NewUserAsync("author");
        var (reviewer, reviewerEmail) = await NewUserAsync("reviewer");
        foreach (var email in new[] { authorEmail, reviewerEmail })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        }

        var definition = new
        {
            code = "change-review",
            title = "Change review",
            initialState = "draft",
            states = new object[]
            {
                new { id = "draft", label = "Draft" },
                new { id = "in-review", label = "In review", slaHours = 24 },
                new { id = "done", label = "Done", terminal = true },
            },
            transitions = new object[]
            {
                new { id = "submit", from = "draft", to = "in-review", label = "Submit", permission = "core.workflows.instances.start" },
                new { id = "accept", from = "in-review", to = "done", label = "Accept", permission = "core.workflows.instances.start", requiresDifferentActor = true },
            },
        };
        Assert.Equal(HttpStatusCode.Created, (await _api.As(author, t.Id).PostAsJsonAsync("/api/core/configuration/workflows", definition, Ct)).StatusCode);
        return (t.Id, author, reviewer, reviewerEmail);
    }

    private async Task<Guid> StartAndSubmitAsync(HttpClient author, string subjectId = "SYN-CHG-1")
    {
        var started = await (await author.PostAsJsonAsync("/api/core/workflows/instances",
            new { definitionCode = "change-review", subjectType = "synthetic-change", subjectId }, Ct)).Read<HealthOS.Core.Workflows.Contracts.WorkflowInstanceDto>();
        Assert.Equal(HttpStatusCode.OK, (await author.PostAsJsonAsync($"/api/core/workflows/instances/{started.Id}/transitions/submit", new { }, Ct)).StatusCode);
        return started.Id;
    }

    private Task<List<NotificationDto>> InboxAsync(Guid user, Guid tenant) =>
        _api.As(user, tenant).GetFromJsonAsync<List<NotificationDto>>("/api/core/notifications", Ct)!;

    [Fact]
    public async Task Next_step_holders_are_notified_privately_and_can_mark_read()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, author, reviewer, _) = await SetupAsync();
        var id = await StartAndSubmitAsync(_api.As(author, t));

        var inbox = await InboxAsync(reviewer, t);
        var note = Assert.Single(inbox, n => n.Link == $"/workflows/{id}" && n.Category == "workflow.action" && n.Title.Contains("In review", StringComparison.Ordinal));
        Assert.DoesNotContain("SYN-CHG-1", note.Title, StringComparison.Ordinal);

        // The actor is not told about their own step, and cannot see or touch the reviewer's notification.
        Assert.DoesNotContain(await InboxAsync(author, t), n => n.Title.Contains("In review", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(author, t).PostAsync($"/api/core/notifications/{note.Id}/read", null, Ct)).StatusCode);

        var count = await _api.As(reviewer, t).GetFromJsonAsync<Dictionary<string, int>>("/api/core/notifications/unread-count", Ct);
        Assert.True(count!["count"] >= 1);
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(reviewer, t).PostAsync($"/api/core/notifications/{note.Id}/read", null, Ct)).StatusCode);
        Assert.NotNull(Assert.Single(await InboxAsync(reviewer, t), n => n.Id == note.Id).ReadAt);

        // Completing the item tells the person who started it.
        Assert.Equal(HttpStatusCode.OK, (await _api.As(reviewer, t).PostAsJsonAsync($"/api/core/workflows/instances/{id}/transitions/accept", new { }, Ct)).StatusCode);
        Assert.Contains(await InboxAsync(author, t), n => n.Category == "workflow.completed" && n.Link == $"/workflows/{id}");

        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(author, t).PostAsync("/api/core/notifications/read-all", null, Ct)).StatusCode);
        Assert.All(await InboxAsync(author, t), n => Assert.NotNull(n.ReadAt));
    }

    [Fact]
    public async Task Notifications_stay_in_their_tenant()
    {
        PostgresFixture.SkipIfUnavailable();
        var (a, authorA, reviewerA, _) = await SetupAsync();
        var (b, _, reviewerB, _) = await SetupAsync();
        await StartAndSubmitAsync(_api.As(authorA, a));

        Assert.NotEmpty(await InboxAsync(reviewerA, a));
        Assert.Empty(await InboxAsync(reviewerB, b));

        // At the database level, a session for one user cannot read another user's notifications.
        await using var c = new NpgsqlConnection(db.AppConnectionString);
        await c.OpenAsync(Ct);
        await PostgresFixture.Exec(c, $"SET ROLE \"{db.Roles.ForModuleSchema(NotificationsDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(c, $"SELECT set_config('app.tenant_id', '{a}', false), set_config('app.user_id', '{authorA}', false)");
        await using var cmd = new NpgsqlCommand($"SELECT count(*) FROM core_notifications.notification WHERE recipient_user_id = '{reviewerA}'", c);
        Assert.Equal(0L, (long)(await cmd.ExecuteScalarAsync(Ct))!);
        var delete = await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(c, "DELETE FROM core_notifications.notification"));
        Assert.Equal("42501", delete.SqlState);
    }

    [Fact]
    public async Task Emails_carry_only_a_subject_and_link_and_are_retried()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, author, _, reviewerEmail) = await SetupAsync();
        var channels = await _api.As(author, t).GetFromJsonAsync<NotificationChannels>("/api/core/notifications/channels", Ct);
        Assert.True(channels!.Email);

        _email.Fail = true;
        var id = await StartAndSubmitAsync(_api.As(author, t), "SYN-CHG-SECRET");
        var dispatcher = _api.Services.GetRequiredService<EmailDispatcher>();
        Assert.Equal(0, await dispatcher.DispatchOnceAsync(Ct));

        await using (var c = new NpgsqlConnection(db.AdminDatabaseConnectionString))
        {
            await c.OpenAsync(Ct);
            await using var check = new NpgsqlCommand("SELECT status, attempts FROM core_notifications.email_outbox WHERE to_address = @a", c);
            check.Parameters.AddWithValue("a", reviewerEmail);
            await using (var r = await check.ExecuteReaderAsync(Ct))
            {
                Assert.True(await r.ReadAsync(Ct));
                Assert.Equal("pending", r.GetString(0));
                Assert.Equal(1, r.GetInt32(1));
            }

            // Make the retry due now instead of waiting for the back-off.
            await PostgresFixture.Exec(c, $"UPDATE core_notifications.email_outbox SET next_attempt_at = now() WHERE to_address = '{reviewerEmail}'");
        }

        _email.Fail = false;
        Assert.True(await dispatcher.DispatchOnceAsync(Ct) >= 1);
        var mail = Assert.Single(_email.Sent, m => m.To == reviewerEmail); // nothing on start; one email for "In review"
        Assert.Contains("In review", mail.Subject, StringComparison.Ordinal);
        Assert.Contains($"https://healthos.example.invalid/workflows/{id}", mail.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("SYN-CHG-SECRET", mail.Subject + mail.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Overdue_items_are_escalated_once()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, author, reviewer, _) = await SetupAsync();
        var id = await StartAndSubmitAsync(_api.As(author, t));

        await using (var c = new NpgsqlConnection(db.AdminDatabaseConnectionString))
        {
            await c.OpenAsync(Ct);
            await PostgresFixture.Exec(c, $"UPDATE core_workflows.workflow_instance SET due_at = now() - interval '1 hour' WHERE id = '{id}'");
        }

        var overdue = await _api.As(author, t).GetFromJsonAsync<List<WorkflowSummary>>("/api/core/workflows/overdue", Ct);
        Assert.Contains(overdue!, w => w.Id == id && w.Overdue);

        var monitor = _api.Services.GetRequiredService<SlaMonitor>();
        Assert.True(await monitor.RunOnceAsync(Ct) >= 1);
        await monitor.RunOnceAsync(Ct); // a second pass must not notify again

        foreach (var user in new[] { author, reviewer })
        {
            Assert.Single(await InboxAsync(user, t), n => n.Category == "workflow.overdue" && n.Link == $"/workflows/{id}");
        }

        var events = await (await _api.As(author, t).GetAsync("/api/core/audit/events", Ct)).Read<List<HealthOS.Core.Audit.AuditEventDto>>();
        Assert.Single(events, e => e.Action == "core.workflows.sla.breached" && e.ResourceId == id.ToString());
    }
}
