using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

/// <summary>One weekly working session in clinic local time. Weekday is ISO: 1 = Monday … 7 = Sunday.</summary>
public sealed record SessionDto(int Weekday, TimeOnly Starts, TimeOnly Ends);

public sealed record TimeOffDto(Guid Id, DateOnly StartsOn, DateOnly EndsOn, string? Reason);

public sealed record WorkingHoursDto(Guid PractitionerId, IReadOnlyList<SessionDto> Sessions, IReadOnlyList<TimeOffDto> TimeOff);

public sealed record SetSessionsRequest(IReadOnlyList<SessionDto> Sessions);

public sealed record AddTimeOffRequest(DateOnly StartsOn, DateOnly EndsOn, string? Reason);

public sealed record CalendarPractitioner(Guid Id, string DisplayName, string Specialty, IReadOnlyList<SessionDto> Sessions, IReadOnlyList<TimeOffDto> TimeOff);

public sealed record CalendarWeekDto(DateOnly WeekStart, string TimeZone, IReadOnlyList<DateOnly> Days, IReadOnlyList<CalendarPractitioner> Practitioners, IReadOnlyList<AppointmentDto> Appointments);

/// <summary>
/// Working hours and time off per practitioner, and the week calendar. Times are clinic local time (the time zone of the
/// clinic's brand profile). A practitioner without any sessions has no hours restriction (the clinic has not set them up).
/// </summary>
public sealed class WorkingHoursService(ClinicDbContext db, IBrandProfileProvider brand, IRequestContext ctx, TimeProvider clock)
{
    public async Task<TimeZoneInfo> ZoneAsync(CancellationToken ct)
    {
        var (profile, _) = await brand.GetAsync(ct).ConfigureAwait(false);
        return TimeZoneInfo.TryFindSystemTimeZoneById(profile.TimeZone, out var z) ? z : TimeZoneInfo.Utc;
    }

    public static int IsoWeekday(DateOnly d) => ((int)d.DayOfWeek + 6) % 7 + 1;

    public async Task<ClinicResult<WorkingHoursDto>> GetAsync(Guid practitionerId, CancellationToken ct)
    {
        if (!await db.Practitioners.AnyAsync(p => p.Id == practitionerId, ct).ConfigureAwait(false))
        {
            return ClinicResult<WorkingHoursDto>.NotFound("Practitioner");
        }

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), await ZoneAsync(ct).ConfigureAwait(false)).DateTime);
        var sessions = await Sessions(practitionerId).ToListAsync(ct).ConfigureAwait(false);
        var off = await db.PractitionerTimeOff.AsNoTracking().Where(t => t.PractitionerId == practitionerId && t.EndsOn >= today)
            .OrderBy(t => t.StartsOn).Select(t => new TimeOffDto(t.Id, t.StartsOn, t.EndsOn, t.Reason)).ToListAsync(ct).ConfigureAwait(false);
        return ClinicResult<WorkingHoursDto>.Ok(new WorkingHoursDto(practitionerId, sessions, off));
    }

    /// <summary>Replaces the weekly sessions (an empty list removes the hours restriction).</summary>
    public async Task<ClinicResult<WorkingHoursDto>> SetSessionsAsync(Guid practitionerId, SetSessionsRequest req, CancellationToken ct)
    {
        if (!await db.Practitioners.AnyAsync(p => p.Id == practitionerId, ct).ConfigureAwait(false))
        {
            return ClinicResult<WorkingHoursDto>.NotFound("Practitioner");
        }

        var sessions = req.Sessions ?? [];
        if (sessions.Count > 50)
        {
            return ClinicResult<WorkingHoursDto>.Invalid("At most 50 sessions a week.");
        }

        foreach (var s in sessions)
        {
            if (s.Weekday is < 1 or > 7 || s.Ends <= s.Starts)
            {
                return ClinicResult<WorkingHoursDto>.Invalid("Each session needs a weekday (1 = Monday … 7 = Sunday) and an end after its start.");
            }
        }

        foreach (var day in sessions.GroupBy(s => s.Weekday))
        {
            var ordered = day.OrderBy(s => s.Starts).ToList();
            for (var i = 1; i < ordered.Count; i++)
            {
                if (ordered[i].Starts < ordered[i - 1].Ends)
                {
                    return ClinicResult<WorkingHoursDto>.Invalid($"Sessions on {DayName(day.Key)} overlap.");
                }
            }
        }

        db.PractitionerSessions.RemoveRange(await db.PractitionerSessions.Where(s => s.PractitionerId == practitionerId).ToListAsync(ct).ConfigureAwait(false));
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        db.PractitionerSessions.AddRange(sessions.Select(s => new PractitionerSession
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PractitionerId = practitionerId, Weekday = (short)s.Weekday, Starts = s.Starts, Ends = s.Ends,
        }));
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.practitioner.hours-set", "practitioner", practitionerId.ToString(),
            Details: new Dictionary<string, object?> { ["sessions"] = sessions.Count }), ct).ConfigureAwait(false);
        return await GetAsync(practitionerId, ct).ConfigureAwait(false);
    }

    public async Task<ClinicResult<WorkingHoursDto>> AddTimeOffAsync(Guid practitionerId, AddTimeOffRequest req, CancellationToken ct)
    {
        if (!await db.Practitioners.AnyAsync(p => p.Id == practitionerId, ct).ConfigureAwait(false))
        {
            return ClinicResult<WorkingHoursDto>.NotFound("Practitioner");
        }

        if (req.EndsOn < req.StartsOn || req.EndsOn.DayNumber - req.StartsOn.DayNumber > 366)
        {
            return ClinicResult<WorkingHoursDto>.Invalid("Time off ends on or after its first day and lasts at most a year.");
        }

        if (req.Reason?.Length > 200)
        {
            return ClinicResult<WorkingHoursDto>.Invalid("The note is limited to 200 characters.");
        }

        var now = clock.GetUtcNow();
        var t = new PractitionerTimeOff
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PractitionerId = practitionerId, StartsOn = req.StartsOn, EndsOn = req.EndsOn,
            Reason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim(), CreatedAt = now, CreatedBy = ctx.UserId!.Value,
        };
        db.PractitionerTimeOff.Add(t);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.practitioner.time-off-added", "practitioner", practitionerId.ToString(),
            Details: new Dictionary<string, object?> { ["timeOffId"] = t.Id, ["from"] = t.StartsOn.ToString("O"), ["to"] = t.EndsOn.ToString("O") }), ct).ConfigureAwait(false);
        return await GetAsync(practitionerId, ct).ConfigureAwait(false);
    }

    public async Task<ClinicResult<WorkingHoursDto>> RemoveTimeOffAsync(Guid practitionerId, Guid timeOffId, CancellationToken ct)
    {
        if (await db.PractitionerTimeOff.SingleOrDefaultAsync(t => t.Id == timeOffId && t.PractitionerId == practitionerId, ct).ConfigureAwait(false) is not { } t)
        {
            return ClinicResult<WorkingHoursDto>.NotFound("Time off");
        }

        db.PractitionerTimeOff.Remove(t);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.practitioner.time-off-removed", "practitioner", practitionerId.ToString(),
            Details: new Dictionary<string, object?> { ["timeOffId"] = t.Id }), ct).ConfigureAwait(false);
        return await GetAsync(practitionerId, ct).ConfigureAwait(false);
    }

    /// <summary>Null when [startsAt, endsAt) lies inside one working session and not in time off; otherwise why not.</summary>
    public async Task<string?> OutsideHoursAsync(Guid practitionerId, DateTimeOffset startsAt, DateTimeOffset endsAt, CancellationToken ct)
    {
        var sessions = await Sessions(practitionerId).ToListAsync(ct).ConfigureAwait(false);
        var zone = await ZoneAsync(ct).ConfigureAwait(false);
        var start = TimeZoneInfo.ConvertTime(startsAt, zone);
        var end = TimeZoneInfo.ConvertTime(endsAt, zone);
        var day = DateOnly.FromDateTime(start.DateTime);
        if (await db.PractitionerTimeOff.AnyAsync(t => t.PractitionerId == practitionerId && t.StartsOn <= day && t.EndsOn >= day, ct).ConfigureAwait(false))
        {
            return "The practitioner is on time off that day.";
        }

        if (sessions.Count == 0)
        {
            return null;
        }

        var weekday = IsoWeekday(day);
        var from = TimeOnly.FromDateTime(start.DateTime);
        var to = TimeOnly.FromDateTime(end.DateTime);
        var fits = DateOnly.FromDateTime(end.DateTime) == day || (DateOnly.FromDateTime(end.DateTime) == day.AddDays(1) && to == TimeOnly.MinValue);
        if (fits && sessions.Any(s => s.Weekday == weekday && s.Starts <= from && (to == TimeOnly.MinValue ? s.Ends == TimeOnly.MaxValue : to <= s.Ends)))
        {
            return null;
        }

        var hours = sessions.Where(s => s.Weekday == weekday).Select(s => $"{s.Starts:HH\\:mm}–{s.Ends:HH\\:mm}").ToList();
        return hours.Count == 0
            ? $"The practitioner does not work on {DayName(weekday)}s."
            : $"Outside the practitioner's hours on {DayName(weekday)} ({string.Join(", ", hours)}).";
    }

    public async Task<CalendarWeekDto> WeekAsync(DateOnly? anyDay, Guid? practitionerId, SchedulingService scheduling, CancellationToken ct)
    {
        var zone = await ZoneAsync(ct).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
        var day = anyDay ?? today;
        var weekStart = day.AddDays(1 - IsoWeekday(day));
        var weekEnd = weekStart.AddDays(7);
        var days = Enumerable.Range(0, 7).Select(i => weekStart.AddDays(i)).ToList();
        DateTimeOffset Bound(DateOnly d) => new(d.ToDateTime(TimeOnly.MinValue), zone.GetUtcOffset(d.ToDateTime(TimeOnly.MinValue)));

        var practitioners = await db.Practitioners.AsNoTracking().Where(p => p.Active && (practitionerId == null || p.Id == practitionerId))
            .OrderBy(p => p.DisplayName).ToListAsync(ct).ConfigureAwait(false);
        var ids = practitioners.Select(p => p.Id).ToList();
        var sessions = await db.PractitionerSessions.AsNoTracking().Where(s => ids.Contains(s.PractitionerId)).ToListAsync(ct).ConfigureAwait(false);
        var off = await db.PractitionerTimeOff.AsNoTracking().Where(t => ids.Contains(t.PractitionerId) && t.StartsOn < weekEnd && t.EndsOn >= weekStart)
            .ToListAsync(ct).ConfigureAwait(false);
        var appointments = await scheduling.ListAsync(Bound(weekStart), Bound(weekEnd), practitionerId, null, ct).ConfigureAwait(false);
        return new CalendarWeekDto(weekStart, zone.Id, days,
            practitioners.Select(p => new CalendarPractitioner(p.Id, p.DisplayName, p.Specialty,
                sessions.Where(s => s.PractitionerId == p.Id).OrderBy(s => s.Weekday).ThenBy(s => s.Starts).Select(s => new SessionDto(s.Weekday, s.Starts, s.Ends)).ToList(),
                off.Where(t => t.PractitionerId == p.Id).Select(t => new TimeOffDto(t.Id, t.StartsOn, t.EndsOn, t.Reason)).ToList())).ToList(),
            appointments.Where(a => ids.Contains(a.PractitionerId)).ToList());
    }

    private IQueryable<SessionDto> Sessions(Guid practitionerId) =>
        db.PractitionerSessions.AsNoTracking().Where(s => s.PractitionerId == practitionerId).OrderBy(s => s.Weekday).ThenBy(s => s.Starts)
            .Select(s => new SessionDto(s.Weekday, s.Starts, s.Ends));

    private static string DayName(int isoWeekday) => ((DayOfWeek)(isoWeekday % 7)).ToString();
}
