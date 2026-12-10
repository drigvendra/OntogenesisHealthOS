using System.Security.Cryptography;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed class BookingRequest
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Reference { get; set; }
    public Guid PractitionerId { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public int Minutes { get; set; }
    public required string Name { get; set; }
    public required string Phone { get; set; }
    public string? Reason { get; set; }
    public string Status { get; set; } = "pending";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? DecidedBy { get; set; }
    public string? DeclineReason { get; set; }
    public Guid? PatientId { get; set; }
    public Guid? AppointmentId { get; set; }
}

public sealed record PublicPractitioner(Guid Id, string Name, string Specialty, string? Qualification = null, string? Bio = null, bool HasPhoto = false);

public sealed record PublicSlotDay(DateOnly Day, Guid PractitionerId, IReadOnlyList<DateTimeOffset> Slots);

/// <summary>What the clinic's public booking page shows: who the clinic is and the free slots. No patient data.</summary>
public sealed record PublicBookingPage(
    string ClinicName, string? Address, string? Phone, bool HasLogo, string TimeZone, int SlotMinutes, IReadOnlyList<PublicPractitioner> Practitioners, IReadOnlyList<PublicSlotDay> Days,
    bool HasCover = false, string? BrandColor = null);

public sealed record PublicBookingSubmission(Guid PractitionerId, DateTimeOffset StartsAt, string? Name, string? Phone, string? Reason, bool Consent, string? Website);

public sealed record PublicBookingReceipt(string Reference, DateTimeOffset StartsAt, string PractitionerName);

public sealed record BookingRequestDto(
    Guid Id, string Reference, Guid PractitionerId, string PractitionerName, DateTimeOffset StartsAt, int Minutes, string Name, string Phone, string? Reason,
    string Status, DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt, string? DeclineReason, Guid? PatientId, Guid? AppointmentId,
    IReadOnlyList<PatientSummary> PossiblePatients);

public sealed record ConfirmBookingRequest(Guid PatientId);

public sealed record DeclineBookingRequest(string? Reason);

/// <summary>
/// Online booking. When the clinic switches it on (<c>clinicos.booking.enabled</c>), its public page lists free slots of active
/// practitioners within their working hours (minus time off, appointments and pending requests) for the coming days. A visitor
/// asks for a slot with a name and mobile number and agrees to be contacted; nothing is booked until the front desk confirms
/// the request for a registered patient (which books it through the normal rules) or declines it. Abuse limits: a hidden
/// honeypot field, at most three open requests per mobile number and sixty new requests per clinic per hour.
/// </summary>
public sealed class BookingService(
    ClinicDbContext db, SchedulingService scheduling, WorkingHoursService hours, IBrandProfileProvider brand, ISettingsReader settings,
    IRequestContext ctx, TimeProvider clock)
{
    public const string EnabledSetting = "clinicos.booking.enabled";
    public const string DaysAheadSetting = "clinicos.booking.daysAhead";

    public async Task<bool> EnabledAsync(CancellationToken ct) =>
        (await settings.GetAsync(EnabledSetting, null, ct).ConfigureAwait(false)).Value.ValueKind == System.Text.Json.JsonValueKind.True;

    public async Task<ClinicResult<PublicBookingPage>> PageAsync(CancellationToken ct)
    {
        if (!await EnabledAsync(ct).ConfigureAwait(false))
        {
            return ClinicResult<PublicBookingPage>.NotFound("Online booking");
        }

        var (p, _) = await brand.GetAsync(ct).ConfigureAwait(false);
        var minutes = await SlotMinutesAsync(ct).ConfigureAwait(false);
        var practitioners = await (from x in db.Practitioners.AsNoTracking()
                                   where x.Active
                                   join pp in db.Set<PractitionerProfile>() on x.Id equals pp.PractitionerId into profiles
                                   from pp in profiles.DefaultIfEmpty()
                                   orderby x.DisplayName
                                   select new PublicPractitioner(x.Id, x.DisplayName, x.Specialty, pp == null ? null : pp.Qualification, pp == null ? null : pp.Bio,
                                       pp != null && pp.Photo != null))
            .ToListAsync(ct).ConfigureAwait(false);
        var days = await FreeSlotsAsync(practitioners.Select(x => x.Id).ToList(), minutes, ct).ConfigureAwait(false);
        var address = string.Join(", ", new[] { p.AddressLine1, p.City }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return ClinicResult<PublicBookingPage>.Ok(new PublicBookingPage(p.DisplayName, address.Length == 0 ? null : address, p.Phone, p.HasLogo, p.TimeZone, minutes,
            practitioners.Where(x => days.Any(d => d.PractitionerId == x.Id)).ToList(), days, p.HasCover, p.BrandColor));
    }

    /// <summary>The clinic's logo or cover photo, or an active doctor's photo, for its public booking page (only while booking is on).</summary>
    public async Task<IResult> PublicImageAsync(string kind, Guid? practitionerId, PractitionerProfileService profiles, CancellationToken ct)
    {
        if (!await EnabledAsync(ct).ConfigureAwait(false))
        {
            return Results.NotFound();
        }

        if (practitionerId is { } id)
        {
            return await db.Practitioners.AsNoTracking().AnyAsync(x => x.Id == id && x.Active, ct).ConfigureAwait(false)
                ? await profiles.PhotoAsync(id, ct).ConfigureAwait(false)
                : Results.NotFound();
        }

        return await brand.ImageAsync(kind, ct).ConfigureAwait(false) is { } image ? Results.File(image.Content, image.ContentType) : Results.NotFound();
    }

    public async Task<ClinicResult<PublicBookingReceipt>> RequestAsync(PublicBookingSubmission req, CancellationToken ct)
    {
        if (!await EnabledAsync(ct).ConfigureAwait(false))
        {
            return ClinicResult<PublicBookingReceipt>.NotFound("Online booking");
        }

        // Honeypot: people never see this field; automated form fillers do. Answer as if accepted, store nothing.
        if (!string.IsNullOrEmpty(req.Website))
        {
            return ClinicResult<PublicBookingReceipt>.Ok(new PublicBookingReceipt("--------", req.StartsAt, ""));
        }

        var name = req.Name?.Trim() ?? "";
        var phone = ShareService.WhatsAppNumber(req.Phone);
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (name.Length is < 2 or > 100)
        {
            errors["name"] = ["Your name (2 to 100 characters)."];
        }

        if (phone is null)
        {
            errors["phone"] = ["An Indian mobile number (10 digits)."];
        }

        if (req.Reason is { Length: > 200 })
        {
            errors["reason"] = ["At most 200 characters."];
        }

        if (!req.Consent)
        {
            errors["consent"] = ["Please agree to be contacted about your appointment."];
        }

        if (errors.Count > 0)
        {
            return ClinicResult<PublicBookingReceipt>.Invalid(string.Join(" ", errors.Values.SelectMany(v => v)));
        }

        var now = clock.GetUtcNow();
        if (await db.Set<BookingRequest>().CountAsync(b => b.Phone == phone && b.Status == "pending", ct).ConfigureAwait(false) >= 3
            || await db.Set<BookingRequest>().CountAsync(b => b.CreatedAt > now.AddHours(-1), ct).ConfigureAwait(false) >= 60)
        {
            return ClinicResult<PublicBookingReceipt>.Fail(ClinicProblems.Conflict, "Too many booking requests. Please call the clinic instead.");
        }

        var practitioner = await db.Practitioners.AsNoTracking().SingleOrDefaultAsync(x => x.Id == req.PractitionerId && x.Active, ct).ConfigureAwait(false);
        var minutes = await SlotMinutesAsync(ct).ConfigureAwait(false);
        var free = practitioner is null ? [] : await FreeSlotsAsync([practitioner.Id], minutes, ct).ConfigureAwait(false);
        if (practitioner is null || !free.SelectMany(d => d.Slots).Contains(req.StartsAt.ToUniversalTime()))
        {
            return ClinicResult<PublicBookingReceipt>.Fail(ClinicProblems.Conflict, "That time is no longer free. Please choose another.");
        }

        var request = new BookingRequest
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, Reference = NewReference(), PractitionerId = practitioner.Id, StartsAt = req.StartsAt.ToUniversalTime(),
            Minutes = minutes, Name = name, Phone = phone!, Reason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim(), CreatedAt = now,
        };
        db.Set<BookingRequest>().Add(request);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.booking.requested", "booking-request", request.Id.ToString(),
            Details: new Dictionary<string, object?> { ["reference"] = request.Reference, ["practitionerId"] = practitioner.Id }), ct).ConfigureAwait(false);
        return ClinicResult<PublicBookingReceipt>.Ok(new PublicBookingReceipt(request.Reference, request.StartsAt, practitioner.DisplayName));
    }

    public async Task<IReadOnlyList<BookingRequestDto>> ListAsync(string? status, CancellationToken ct)
    {
        var query = db.Set<BookingRequest>().AsNoTracking();
        query = status is "pending" or "confirmed" or "declined" ? query.Where(b => b.Status == status) : query;
        var rows = await query.OrderBy(b => b.Status != "pending").ThenBy(b => b.StartsAt).Take(200).ToListAsync(ct).ConfigureAwait(false);
        var names = await db.Practitioners.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct).ConfigureAwait(false);
        var result = new List<BookingRequestDto>();
        foreach (var b in rows)
        {
            // Registered patients with the same mobile number, so the front desk can confirm for the right person.
            var matches = b.Status == "pending"
                ? (await db.Patients.AsNoTracking().Where(p => p.MergedIntoId == null && p.Phone != null).ToListAsync(ct).ConfigureAwait(false))
                    .Where(p => ShareService.WhatsAppNumber(p.Phone) == b.Phone).Take(5)
                    .Select(p => new PatientSummary(p.Id, p.Mrn, p.GivenName, p.FamilyName, p.DateOfBirth, p.Sex)).ToList()
                : [];
            result.Add(new BookingRequestDto(b.Id, b.Reference, b.PractitionerId, names.GetValueOrDefault(b.PractitionerId, ""), b.StartsAt, b.Minutes, b.Name, b.Phone,
                b.Reason, b.Status, b.CreatedAt, b.DecidedAt, b.DeclineReason, b.PatientId, b.AppointmentId, matches));
        }

        return result;
    }

    public async Task<ClinicResult<AppointmentDto>> ConfirmAsync(Guid id, ConfirmBookingRequest req, CancellationToken ct)
    {
        if (await db.Set<BookingRequest>().SingleOrDefaultAsync(b => b.Id == id, ct).ConfigureAwait(false) is not { } b)
        {
            return ClinicResult<AppointmentDto>.NotFound("Booking request");
        }

        if (b.Status != "pending")
        {
            return ClinicResult<AppointmentDto>.Fail(ClinicProblems.Conflict, $"This request is already {b.Status}.");
        }

        var booked = await scheduling.BookAsync(new BookAppointmentRequest(req.PatientId, b.PractitionerId, b.StartsAt, b.Minutes,
            b.Reason is null ? $"Online booking {b.Reference}" : $"{b.Reason} (online booking {b.Reference})"), ct).ConfigureAwait(false);
        if (booked.Value is not { } appointment)
        {
            return booked;
        }

        (b.Status, b.DecidedAt, b.DecidedBy, b.PatientId, b.AppointmentId) = ("confirmed", clock.GetUtcNow(), ctx.UserId, req.PatientId, appointment.Id);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.booking.confirmed", "patient", req.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["bookingRequestId"] = b.Id, ["appointmentId"] = appointment.Id }), ct).ConfigureAwait(false);
        return booked;
    }

    public async Task<ClinicResult<BookingRequestDto>> DeclineAsync(Guid id, DeclineBookingRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Length > 300)
        {
            return ClinicResult<BookingRequestDto>.Invalid("Give the reason (up to 300 characters); tell the person when you call them back.");
        }

        if (await db.Set<BookingRequest>().SingleOrDefaultAsync(b => b.Id == id, ct).ConfigureAwait(false) is not { } b)
        {
            return ClinicResult<BookingRequestDto>.NotFound("Booking request");
        }

        if (b.Status != "pending")
        {
            return ClinicResult<BookingRequestDto>.Fail(ClinicProblems.Conflict, $"This request is already {b.Status}.");
        }

        (b.Status, b.DecidedAt, b.DecidedBy, b.DeclineReason) = ("declined", clock.GetUtcNow(), ctx.UserId, req.Reason.Trim());
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.booking.declined", "booking-request", b.Id.ToString()), ct).ConfigureAwait(false);
        return ClinicResult<BookingRequestDto>.Ok((await ListAsync(null, ct).ConfigureAwait(false)).Single(x => x.Id == id));
    }

    private async Task<int> SlotMinutesAsync(CancellationToken ct) =>
        Math.Clamp((int)(await settings.GetAsync(SchedulingService.DefaultMinutesSetting, null, ct).ConfigureAwait(false)).Value.GetInt64(), 10, 120);

    /// <summary>Free slots from the next hour on, for the configured number of days, in the clinic's time zone.</summary>
    private async Task<List<PublicSlotDay>> FreeSlotsAsync(IReadOnlyList<Guid> practitionerIds, int minutes, CancellationToken ct)
    {
        var zone = await hours.ZoneAsync(ct).ConfigureAwait(false);
        var daysAhead = Math.Clamp((int)(await settings.GetAsync(DaysAheadSetting, null, ct).ConfigureAwait(false)).Value.GetInt64(), 1, 60);
        var now = clock.GetUtcNow();
        var earliest = now.AddHours(1);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var until = now.AddDays(daysAhead + 1);
        var sessions = await db.PractitionerSessions.AsNoTracking().Where(s => practitionerIds.Contains(s.PractitionerId)).ToListAsync(ct).ConfigureAwait(false);
        var timeOff = await db.PractitionerTimeOff.AsNoTracking().Where(t => practitionerIds.Contains(t.PractitionerId)).ToListAsync(ct).ConfigureAwait(false);
        var busy = await db.Appointments.AsNoTracking()
            .Where(a => practitionerIds.Contains(a.PractitionerId) && a.Status != "cancelled" && a.EndsAt > now && a.StartsAt < until)
            .Select(a => new { a.PractitionerId, a.StartsAt, a.EndsAt }).ToListAsync(ct).ConfigureAwait(false);
        var pending = await db.Set<BookingRequest>().AsNoTracking()
            .Where(b => practitionerIds.Contains(b.PractitionerId) && b.Status == "pending" && b.StartsAt > now)
            .Select(b => new { b.PractitionerId, b.StartsAt, EndsAt = b.StartsAt.AddMinutes(b.Minutes) }).ToListAsync(ct).ConfigureAwait(false);

        var result = new List<PublicSlotDay>();
        foreach (var pid in practitionerIds)
        {
            for (var day = today; day <= today.AddDays(daysAhead); day = day.AddDays(1))
            {
                if (timeOff.Any(t => t.PractitionerId == pid && t.StartsOn <= day && t.EndsOn >= day))
                {
                    continue;
                }

                var slots = new List<DateTimeOffset>();
                foreach (var s in sessions.Where(s => s.PractitionerId == pid && s.Weekday == WorkingHoursService.IsoWeekday(day)).OrderBy(s => s.Starts))
                {
                    for (var t = s.Starts; t.AddMinutes(minutes) <= s.Ends && t.AddMinutes(minutes) > t; t = t.AddMinutes(minutes))
                    {
                        var local = day.ToDateTime(t);
                        var start = new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
                        var end = start.AddMinutes(minutes);
                        if (start < earliest
                            || busy.Any(a => a.PractitionerId == pid && a.StartsAt < end && a.EndsAt > start)
                            || pending.Any(b => b.PractitionerId == pid && b.StartsAt < end && b.EndsAt > start))
                        {
                            continue;
                        }

                        slots.Add(start);
                    }
                }

                if (slots.Count > 0)
                {
                    result.Add(new PublicSlotDay(day, pid, slots));
                }
            }
        }

        return result;
    }

    private static string NewReference()
    {
        const string alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
        return "B-" + string.Concat(Enumerable.Range(0, 6).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]));
    }
}
