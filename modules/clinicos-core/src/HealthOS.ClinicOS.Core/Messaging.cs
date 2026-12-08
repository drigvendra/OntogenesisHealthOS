using System.Globalization;
using System.Text.RegularExpressions;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HealthOS.ClinicOS.Core;

public sealed record SendOutcome(bool Sent, string? ProviderMessageId, string? Error);

/// <summary>
/// Delivers a text message to a patient's phone. Implementations are provider adapters (SMS / WhatsApp). Only the
/// development outbox exists until the owner chooses a provider; it never claims to send anything.
/// </summary>
public interface IPatientMessageSender
{
    string Name { get; }

    bool Configured { get; }

    Task<SendOutcome> SendAsync(string channel, string phone, string body, CancellationToken cancellationToken);
}

/// <summary>No provider configured: messages are kept with status "not-sent" so the clinic can see what would have gone out.</summary>
public sealed class DevelopmentOutboxSender : IPatientMessageSender
{
    public string Name => "development-outbox";

    public bool Configured => false;

    public Task<SendOutcome> SendAsync(string channel, string phone, string body, CancellationToken cancellationToken) =>
        Task.FromResult(new SendOutcome(false, null, "No messaging provider is configured; the message was not sent."));
}

public sealed record MessageTemplateRequest(string Kind, string Language, string Body);

public sealed record MessagePreviewRequest(string Kind, string Language, string Body);

/// <summary>
/// Patient reminders. Appointment reminders are queued automatically for booked appointments within the configured
/// window; packs queue others through <see cref="IPatientMessaging"/>. At dispatch the patient's communication consent and
/// phone number are checked, the clinic's template (or the built-in one) is filled in, and the message goes to the
/// configured provider. Messages contain no clinical information.
/// </summary>
public sealed partial class MessagingService(
    ClinicDbContext db, IPatientMessageSender sender, ISettingsReader settings, IBrandProfileProvider brand, IRequestContext ctx, TimeProvider clock)
    : IPatientMessaging
{
    public const string ViewPermission = "clinicos.appointments.manage";
    public const string ManagePermission = "clinicos.messages.manage";
    public static readonly IReadOnlyList<string> Placeholders = ["firstName", "clinicName", "clinicPhone", "date", "time", "practitioner"];
    public static readonly string[] Languages = ["en", "hi"];

    [GeneratedRegex(@"\{([A-Za-z]+)\}")]
    private static partial Regex Placeholder();

    /// <summary>Built-in wording; clinics can replace it per kind and language. No clinical details, ever.</summary>
    public static string DefaultTemplate(string kind, string language) => (kind, language) switch
    {
        (MessageKinds.AppointmentReminder, "hi") => "नमस्ते {firstName}, {clinicName} में आपकी अपॉइंटमेंट {date} को {time} बजे है। बदलाव के लिए {clinicPhone} पर कॉल करें।",
        (MessageKinds.RecallReminder, "hi") => "नमस्ते {firstName}, {clinicName} में आपकी जाँच का समय हो गया है ({date})। अपॉइंटमेंट के लिए {clinicPhone} पर कॉल करें।",
        (MessageKinds.RecallReminder, _) => "Hello {firstName}, you are due for a check-up at {clinicName} ({date}). Call {clinicPhone} to book.",
        _ => "Hello {firstName}, this is a reminder of your appointment at {clinicName} on {date} at {time}. To change it, call {clinicPhone}.",
    };

    // ---------- contract for packs ----------

    public async Task QueueAsync(Guid patientId, string kind, Guid subjectId, DateTimeOffset eventAt, CancellationToken cancellationToken)
    {
        var lead = kind == MessageKinds.RecallReminder
            ? TimeSpan.FromDays(await IntAsync("clinicos.reminders.recallDaysBefore", cancellationToken).ConfigureAwait(false))
            : TimeSpan.FromHours(await IntAsync("clinicos.reminders.appointmentHoursBefore", cancellationToken).ConfigureAwait(false));
        await UpsertAsync(patientId, kind, subjectId, eventAt, eventAt - lead, cancellationToken).ConfigureAwait(false);
    }

    public async Task QueueForDayAsync(Guid patientId, string kind, Guid subjectId, DateOnly day, CancellationToken cancellationToken)
    {
        var (profile, _) = await brand.GetAsync(cancellationToken).ConfigureAwait(false);
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(profile.TimeZone, out var z) ? z : TimeZoneInfo.Utc;
        var local = day.ToDateTime(new TimeOnly(10, 0));
        await QueueAsync(patientId, kind, subjectId, new DateTimeOffset(local, zone.GetUtcOffset(local)), cancellationToken).ConfigureAwait(false);
    }

    public async Task CancelAsync(string kind, Guid subjectId, string reason, CancellationToken cancellationToken)
    {
        if (await db.PatientMessages.SingleOrDefaultAsync(m => m.Kind == kind && m.SubjectId == subjectId && m.Status == "queued", cancellationToken).ConfigureAwait(false) is { } m)
        {
            (m.Status, m.StatusReason, m.ProcessedAt) = ("cancelled", reason.Length > 300 ? reason[..300] : reason, clock.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    // ---------- run: queue appointment reminders, then dispatch what is due ----------

    public sealed record RunResult(int Queued, int Processed);

    public async Task<RunResult> RunAsync(CancellationToken ct)
    {
        if (!(await settings.GetAsync("clinicos.reminders.enabled", null, ct).ConfigureAwait(false)).Value.GetBoolean())
        {
            return new RunResult(0, 0);
        }

        var now = clock.GetUtcNow();
        var hours = await IntAsync("clinicos.reminders.appointmentHoursBefore", ct).ConfigureAwait(false);
        var horizon = now.AddHours(hours);
        var upcoming = await db.Appointments.AsNoTracking()
            .Where(a => a.Status == "booked" && a.StartsAt > now && a.StartsAt <= horizon
                        && !db.PatientMessages.Any(m => m.Kind == MessageKinds.AppointmentReminder && m.SubjectId == a.Id))
            .OrderBy(a => a.StartsAt).Take(500).ToListAsync(ct).ConfigureAwait(false);
        foreach (var a in upcoming)
        {
            await UpsertAsync(a.PatientId, MessageKinds.AppointmentReminder, a.Id, a.StartsAt, a.StartsAt.AddHours(-hours), ct).ConfigureAwait(false);
        }

        now = clock.GetUtcNow(); // reminders queued above are due now too
        var due = await db.PatientMessages.Where(m => m.Status == "queued" && m.ScheduledFor <= now).OrderBy(m => m.ScheduledFor).Take(200).ToListAsync(ct).ConfigureAwait(false);
        foreach (var m in due)
        {
            await DispatchAsync(m, now, ct).ConfigureAwait(false);
        }

        return new RunResult(upcoming.Count, due.Count);
    }

    private async Task DispatchAsync(PatientMessage m, DateTimeOffset now, CancellationToken ct)
    {
        var patient = await db.Patients.AsNoTracking().SingleAsync(p => p.Id == m.PatientId, ct).ConfigureAwait(false);
        var stillRelevant = m.Kind != MessageKinds.AppointmentReminder
            || await db.Appointments.AnyAsync(a => a.Id == m.SubjectId && a.Status == "booked", ct).ConfigureAwait(false);
        var group = await PatientGroups.IdsAsync(db, m.PatientId, ct).ConfigureAwait(false);
        var consent = await db.Consents.AnyAsync(c => group.Contains(c.PatientId) && c.Kind == ConsentKinds.Communication && c.Status == "granted", ct).ConfigureAwait(false);
        string? skip = !stillRelevant ? "The appointment is no longer booked."
            : m.EventAt < now ? "The event has already passed."
            : !consent ? "The patient has not given consent to be contacted (communication)."
            : patient.Phone is null ? "No phone number is recorded for the patient."
            : null;
        if (skip is not null)
        {
            (m.Status, m.StatusReason, m.ProcessedAt) = (stillRelevant ? "skipped" : "cancelled", skip, now);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return;
        }

        var channel = (await settings.GetAsync("clinicos.reminders.channel", null, ct).ConfigureAwait(false)).Value.GetString() ?? "sms";
        var language = (await settings.GetAsync("clinicos.reminders.language", null, ct).ConfigureAwait(false)).Value.GetString() ?? "en";
        var template = await db.MessageTemplates.AsNoTracking().Where(t => t.Kind == m.Kind && t.Language == language).Select(t => t.Body).SingleOrDefaultAsync(ct).ConfigureAwait(false)
                       ?? DefaultTemplate(m.Kind, language);
        var values = await ValuesAsync(patient.GivenName, m, ct).ConfigureAwait(false);
        var body = Render(template, values);
        m.Attempts++;
        var outcome = await sender.SendAsync(channel, patient.Phone!, body, ct).ConfigureAwait(false);
        (m.Channel, m.Recipient, m.Body, m.Provider, m.ProcessedAt) = (channel, Mask(patient.Phone!), body, sender.Name, now);
        m.Status = outcome.Sent ? "sent" : sender.Configured ? "failed" : "not-sent";
        m.ProviderMessageId = outcome.Sent ? outcome.ProviderMessageId : null;
        m.StatusReason = outcome.Sent ? null : outcome.Error;
        await db.SaveChangesWithAuditAsync(new AuditRecord($"clinicos.message.{m.Status}", "patient", m.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["messageId"] = m.Id, ["kind"] = m.Kind, ["channel"] = channel, ["provider"] = sender.Name }), ct).ConfigureAwait(false);
    }

    private async Task<Dictionary<string, string>> ValuesAsync(string firstName, PatientMessage m, CancellationToken ct)
    {
        var (profile, _) = await brand.GetAsync(ct).ConfigureAwait(false);
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(profile.TimeZone, out var z) ? z : TimeZoneInfo.Utc;
        var local = TimeZoneInfo.ConvertTime(m.EventAt, zone);
        var practitioner = m.Kind == MessageKinds.AppointmentReminder
            ? await (from a in db.Appointments join p in db.Practitioners on a.PractitionerId equals p.Id where a.Id == m.SubjectId select p.DisplayName).SingleOrDefaultAsync(ct).ConfigureAwait(false)
            : null;
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["firstName"] = firstName, ["clinicName"] = profile.DisplayName, ["clinicPhone"] = profile.Phone ?? "the clinic",
            ["date"] = local.ToString("d MMM yyyy", CultureInfo.InvariantCulture), ["time"] = local.ToString("h:mm tt", CultureInfo.InvariantCulture),
            ["practitioner"] = practitioner ?? "",
        };
    }

    public static string Render(string template, IReadOnlyDictionary<string, string> values) =>
        Placeholder().Replace(template, match => values.TryGetValue(match.Groups[1].Value, out var v) ? v : match.Value);

    // ---------- outbox, templates, status ----------

    public async Task<IReadOnlyList<PatientMessageDto>> ListAsync(string? status, Guid? patientId, CancellationToken ct)
    {
        var q = db.PatientMessages.AsNoTracking();
        if (!string.IsNullOrEmpty(status)) { q = q.Where(m => m.Status == status); }
        if (patientId is { } pid) { var ids = await PatientGroups.IdsAsync(db, pid, ct).ConfigureAwait(false); q = q.Where(m => ids.Contains(m.PatientId)); }
        return await (from m in q
                      join p in db.Patients on m.PatientId equals p.Id
                      orderby m.ScheduledFor descending
                      select new PatientMessageDto(m.Id, m.PatientId, p.GivenName + " " + p.FamilyName, m.Kind, m.SubjectId, m.ScheduledFor, m.EventAt, m.Status, m.StatusReason,
                          m.Channel, m.Recipient, m.Body, m.Provider, m.Attempts, m.CreatedAt, m.ProcessedAt)).Take(500).ToListAsync(ct).ConfigureAwait(false);
    }

    public async Task<MessagingStatusDto> StatusAsync(CancellationToken ct) =>
        new((await settings.GetAsync("clinicos.reminders.enabled", null, ct).ConfigureAwait(false)).Value.GetBoolean(),
            (await settings.GetAsync("clinicos.reminders.channel", null, ct).ConfigureAwait(false)).Value.GetString() ?? "sms",
            (await settings.GetAsync("clinicos.reminders.language", null, ct).ConfigureAwait(false)).Value.GetString() ?? "en",
            sender.Name, sender.Configured,
            await IntAsync("clinicos.reminders.appointmentHoursBefore", ct).ConfigureAwait(false), await IntAsync("clinicos.reminders.recallDaysBefore", ct).ConfigureAwait(false));

    public async Task<IReadOnlyList<MessageTemplateDto>> TemplatesAsync(CancellationToken ct)
    {
        var custom = await db.MessageTemplates.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        return (from kind in MessageKinds.All
                from lang in Languages
                let c = custom.FirstOrDefault(t => t.Kind == kind && t.Language == lang)
                select new MessageTemplateDto(kind, lang, c?.Body ?? DefaultTemplate(kind, lang), c is not null, Placeholders)).ToList();
    }

    public async Task<ClinicResult<MessageTemplateDto>> SaveTemplateAsync(MessageTemplateRequest req, CancellationToken ct)
    {
        if (ValidateTemplate(req.Kind, req.Language, req.Body) is { } problem)
        {
            return ClinicResult<MessageTemplateDto>.Invalid(problem);
        }

        var t = await db.MessageTemplates.SingleOrDefaultAsync(x => x.Kind == req.Kind && x.Language == req.Language, ct).ConfigureAwait(false);
        if (t is null)
        {
            t = new MessageTemplate { Id = Guid.CreateVersion7(clock.GetUtcNow()), TenantId = ctx.TenantId!.Value, Kind = req.Kind, Language = req.Language, Body = req.Body };
            db.MessageTemplates.Add(t);
        }

        (t.Body, t.UpdatedAt, t.UpdatedBy) = (req.Body.Trim(), clock.GetUtcNow(), ctx.UserId!.Value);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.message-template.saved", "message-template", t.Id.ToString(),
            Details: new Dictionary<string, object?> { ["kind"] = t.Kind, ["language"] = t.Language }), ct).ConfigureAwait(false);
        return ClinicResult<MessageTemplateDto>.Ok(new MessageTemplateDto(t.Kind, t.Language, t.Body, true, Placeholders));
    }

    /// <summary>Fills a template with sample values (never real patient data).</summary>
    public async Task<ClinicResult<string>> PreviewAsync(MessagePreviewRequest req, CancellationToken ct)
    {
        if (ValidateTemplate(req.Kind, req.Language, req.Body) is { } problem)
        {
            return ClinicResult<string>.Invalid(problem);
        }

        var (profile, _) = await brand.GetAsync(ct).ConfigureAwait(false);
        return ClinicResult<string>.Ok(Render(req.Body, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["firstName"] = "Asha", ["clinicName"] = profile.DisplayName, ["clinicPhone"] = profile.Phone ?? "the clinic",
            ["date"] = "12 Jan 2027", ["time"] = "10:30 AM", ["practitioner"] = "Dr Example",
        }));
    }

    internal static string? ValidateTemplate(string kind, string language, string body)
    {
        if (!MessageKinds.All.Contains(kind) || !Languages.Contains(language))
        {
            return "Unknown message kind or language.";
        }

        if (string.IsNullOrWhiteSpace(body) || body.Trim().Length > 600)
        {
            return "The message must have text (up to 600 characters).";
        }

        var unknown = Placeholder().Matches(body).Select(m => m.Groups[1].Value).Where(p => !Placeholders.Contains(p)).Distinct().ToList();
        return unknown.Count > 0 ? $"Unknown placeholder(s): {string.Join(", ", unknown.Select(u => "{" + u + "}"))}. Use: {string.Join(", ", Placeholders.Select(p => "{" + p + "}"))}." : null;
    }

    private async Task UpsertAsync(Guid patientId, string kind, Guid subjectId, DateTimeOffset eventAt, DateTimeOffset scheduledFor, CancellationToken ct)
    {
        var existing = await db.PatientMessages.SingleOrDefaultAsync(m => m.Kind == kind && m.SubjectId == subjectId, ct).ConfigureAwait(false);
        if (existing is { Status: not "queued" })
        {
            return;
        }

        var now = clock.GetUtcNow();
        if (existing is null)
        {
            db.PatientMessages.Add(new PatientMessage
            {
                Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PatientId = patientId, Kind = kind, SubjectId = subjectId,
                ScheduledFor = scheduledFor < now ? now : scheduledFor, EventAt = eventAt, Status = "queued", CreatedAt = now,
            });
        }
        else
        {
            (existing.ScheduledFor, existing.EventAt) = (scheduledFor < now ? now : scheduledFor, eventAt);
        }

        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.IsUnique(ex))
        {
            db.ChangeTracker.Clear(); // queued concurrently: one message per subject is enough
        }
    }

    private async Task<int> IntAsync(string key, CancellationToken ct) => (int)(await settings.GetAsync(key, null, ct).ConfigureAwait(false)).Value.GetInt64();

    /// <summary>Only the last four digits are kept in the outbox list.</summary>
    internal static string Mask(string phone) => phone.Length <= 4 ? phone : new string('•', phone.Length - 4) + phone[^4..];
}

/// <summary>
/// Runs reminders for every active tenant where ClinicOS is active, in that tenant's own context (row-level security applies).
/// Configuration <c>ClinicOS:Reminders:RunWorker</c> (default true) and <c>IntervalMinutes</c> (default 5).
/// </summary>
public sealed class ReminderWorker(IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock, ILogger<ReminderWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("ClinicOS:Reminders:RunWorker", true))
        {
            return;
        }

        var interval = TimeSpan.FromMinutes(Math.Max(1, configuration.GetValue("ClinicOS:Reminders:IntervalMinutes", 5)));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning(ex, "Reminder run failed; retrying at the next interval.");
            }

            await Task.Delay(interval, clock, stoppingToken).ConfigureAwait(false);
        }
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        IReadOnlyList<Guid> tenants;
        await using (var scope = scopes.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            tenants = await scope.ServiceProvider.GetRequiredService<ITenantDirectory>().GetActiveIdsAsync(ct).ConfigureAwait(false);
        }

        foreach (var tenantId in tenants)
        {
            await using var scope = scopes.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<RequestContext>().SetTenant(tenantId);
            var activation = await scope.ServiceProvider.GetRequiredService<IModuleActivation>().GetAsync("clinicos.core", ct).ConfigureAwait(false);
            if (activation?.State == ActivationState.Active)
            {
                await scope.ServiceProvider.GetRequiredService<MessagingService>().RunAsync(ct).ConfigureAwait(false);
            }
        }
    }
}
