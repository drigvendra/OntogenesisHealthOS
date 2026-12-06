using System.Net.Mail;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Notifications.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HealthOS.Core.Notifications;

public sealed class Notification
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid RecipientUserId { get; set; }
    public required string Category { get; set; }
    public required string Title { get; set; }
    public string? Link { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ReadAt { get; set; }
}

public static class EmailStatus
{
    public const string Pending = "pending";
    public const string Sent = "sent";
    public const string Failed = "failed";
}

public sealed class OutboxEmail
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string ToAddress { get; set; }
    public required string Subject { get; set; }
    public string? Link { get; set; }
    public string Status { get; set; } = EmailStatus.Pending;
    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
}

public sealed class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "core_notifications";

    protected override string Schema => SchemaName;

    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<OutboxEmail> Outbox => Set<OutboxEmail>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<Notification>(e =>
        {
            e.ToTable("notification");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.RecipientUserId).HasColumnName("recipient_user_id");
            e.Property(x => x.Category).HasColumnName("category");
            e.Property(x => x.Title).HasColumnName("title");
            e.Property(x => x.Link).HasColumnName("link");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.ReadAt).HasColumnName("read_at");
        });
        modelBuilder.Entity<OutboxEmail>(e =>
        {
            e.ToTable("email_outbox");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.ToAddress).HasColumnName("to_address");
            e.Property(x => x.Subject).HasColumnName("subject");
            e.Property(x => x.Link).HasColumnName("link");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.Attempts).HasColumnName("attempts");
            e.Property(x => x.NextAttemptAt).HasColumnName("next_attempt_at");
            e.Property(x => x.LastError).HasColumnName("last_error");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.SentAt).HasColumnName("sent_at");
        });
    }
}

public sealed class EmailOptions
{
    /// <summary>SMTP host; empty disables email (in-app notifications still work).</summary>
    public string? SmtpHost { get; set; }
    public int SmtpPort { get; set; } = 25;
    public bool EnableSsl { get; set; }
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "healthos@example.invalid";

    /// <summary>Public base URL used to make links in emails absolute, e.g. https://healthos.example.</summary>
    public string? PublicBaseUrl { get; set; }

    /// <summary>Run the background sender (tests switch it off and dispatch explicitly).</summary>
    public bool RunDispatcher { get; set; } = true;

    public bool Enabled => !string.IsNullOrWhiteSpace(SmtpHost);
}

public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken);
}

internal sealed class SmtpEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string body, CancellationToken cancellationToken)
    {
        var o = options.Value;
        using var client = new SmtpClient(o.SmtpHost, o.SmtpPort) { EnableSsl = o.EnableSsl };
        if (!string.IsNullOrEmpty(o.UserName))
        {
            client.Credentials = new System.Net.NetworkCredential(o.UserName, o.Password);
        }

        using var message = new MailMessage(o.From, to, subject, body);
        await client.SendMailAsync(message, cancellationToken).ConfigureAwait(false);
    }
}

internal sealed class Notifier(
    NotificationsDbContext db, IMemberDirectory members, IRequestContext ctx, ISettingsReader settings, IOptions<EmailOptions> email, TimeProvider clock) : INotifier
{
    public async Task<int> NotifyAsync(NotificationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (ctx.TenantId is not { } tenantId || request.RecipientUserIds.Count == 0)
        {
            return 0;
        }

        var title = request.Title.Length > 200 ? request.Title[..200] : request.Title;
        var link = request.Link is { Length: > 0 and <= 400 } l && l.StartsWith('/') ? l : null;
        var sendEmail = email.Value.Enabled &&
                        (await settings.GetAsync("core.notifications.email.enabled", null, cancellationToken).ConfigureAwait(false)).Value.GetBoolean();
        var now = clock.GetUtcNow();
        var count = 0;
        foreach (var userId in request.RecipientUserIds.Distinct())
        {
            if (await members.FindActiveMemberAsync(userId, cancellationToken).ConfigureAwait(false) is not { } member)
            {
                continue;
            }

            db.Notifications.Add(new Notification
            {
                Id = Guid.CreateVersion7(now), TenantId = tenantId, RecipientUserId = userId, Category = request.Category,
                Title = title, Link = link, CreatedAt = now,
            });
            if (sendEmail && !string.IsNullOrWhiteSpace(member.Email))
            {
                db.Outbox.Add(new OutboxEmail
                {
                    Id = Guid.CreateVersion7(now), TenantId = tenantId, ToAddress = member.Email, Subject = title, Link = link,
                    NextAttemptAt = now, CreatedAt = now,
                });
            }

            count++;
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return count;
    }
}

/// <summary>
/// Sends queued emails with retries (1, 2, 4, 8 minutes; failed after 5 attempts). Runs in platform scope:
/// the outbox holds only addresses, subjects and links.
/// </summary>
public sealed class EmailDispatcher(IServiceScopeFactory scopes, IOptions<EmailOptions> options, TimeProvider clock, ILogger<EmailDispatcher> log) : BackgroundService
{
    public const int MaxAttempts = 5;
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled || !options.Value.RunDispatcher)
        {
            log.LogInformation("Email is disabled (no SMTP host configured); notifications are in-app only.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DispatchOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Email dispatch cycle failed; retrying later.");
            }

            await Task.Delay(Interval, clock, stoppingToken).ConfigureAwait(false);
        }
    }

    /// <returns>Number of emails sent.</returns>
    public async Task<int> DispatchOnceAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationsDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
        var now = clock.GetUtcNow();
        var due = await db.Outbox.Where(e => e.Status == EmailStatus.Pending && e.NextAttemptAt <= now)
            .OrderBy(e => e.NextAttemptAt).Take(50).ToListAsync(ct).ConfigureAwait(false);
        var sent = 0;
        foreach (var e in due)
        {
            e.Attempts++;
            try
            {
                await sender.SendAsync(e.ToAddress, e.Subject, Body(e), ct).ConfigureAwait(false);
                e.Status = EmailStatus.Sent;
                e.SentAt = clock.GetUtcNow();
                e.LastError = null;
                sent++;
            }
            catch (Exception ex) when (ex is SmtpException or InvalidOperationException or IOException)
            {
                e.LastError = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
                e.Status = e.Attempts >= MaxAttempts ? EmailStatus.Failed : EmailStatus.Pending;
                e.NextAttemptAt = clock.GetUtcNow().AddMinutes(Math.Pow(2, e.Attempts - 1));
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        return sent;
    }

    private string Body(OutboxEmail e)
    {
        var link = e.Link is null ? null : (options.Value.PublicBaseUrl?.TrimEnd('/') ?? string.Empty) + e.Link;
        return $"{e.Subject}\n\n" +
               (link is null ? "Sign in to HealthOS to see the details." : $"Open in HealthOS: {link}") +
               "\n\nYou receive this because you are a member of an organization in HealthOS. Details are only shown after you sign in.";
    }
}
