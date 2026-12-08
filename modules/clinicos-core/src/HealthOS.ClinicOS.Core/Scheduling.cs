using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HealthOS.ClinicOS.Core;

public sealed record AddPractitionerRequest(Guid UserId, string Specialty, string? RegistrationNumber);

public sealed record UpdatePractitionerRequest(string Specialty, string? RegistrationNumber, bool Active);

public sealed record BookAppointmentRequest(Guid PatientId, Guid PractitionerId, DateTimeOffset StartsAt, int? Minutes, string? Reason, string? OutsideHoursReason = null);

public sealed record StatusReasonRequest(string? Reason);

/// <summary>Practitioners and appointments. Double booking is prevented by the database (see migration), not only here.</summary>
public sealed class SchedulingService(ClinicDbContext db, IMemberDirectory members, ISettingsReader settings, WorkingHoursService hours, IRequestContext ctx, TimeProvider clock)
{
    public const string AppointmentsPermission = "clinicos.appointments.manage";
    public const string PractitionersPermission = "clinicos.practitioners.manage";
    public const string DefaultMinutesSetting = "clinicos.appointments.defaultMinutes";

    public async Task<IReadOnlyList<PractitionerDto>> PractitionersAsync(bool activeOnly, CancellationToken ct) =>
        await db.Practitioners.AsNoTracking().Where(p => !activeOnly || p.Active).OrderBy(p => p.DisplayName)
            .Select(p => new PractitionerDto(p.Id, p.UserId, p.DisplayName, p.Specialty, p.RegistrationNumber, p.Active)).ToListAsync(ct).ConfigureAwait(false);

    /// <summary>Members who may become practitioners: those allowed to write clinical notes.</summary>
    public async Task<IReadOnlyList<PersonDto>> CandidatesAsync(CancellationToken ct) =>
        (await members.GetMembersWithPermissionAsync(ClinicalService.WritePermission, ct).ConfigureAwait(false)).Select(m => new PersonDto(m.UserId, m.DisplayName)).ToList();

    public async Task<ClinicResult<PractitionerDto>> AddPractitionerAsync(AddPractitionerRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Specialty) || req.Specialty.Length > 100 || req.RegistrationNumber?.Length > 50)
        {
            return ClinicResult<PractitionerDto>.Invalid("Give a specialty (up to 100 characters); the registration number is limited to 50.");
        }

        if (await members.FindActiveMemberAsync(req.UserId, ct).ConfigureAwait(false) is not { } member)
        {
            return ClinicResult<PractitionerDto>.Invalid("The practitioner must be an active member of this organization.");
        }

        var p = new Practitioner
        {
            Id = Guid.CreateVersion7(clock.GetUtcNow()), TenantId = ctx.TenantId!.Value, UserId = req.UserId,
            DisplayName = member.DisplayName ?? member.Email ?? req.UserId.ToString(), Specialty = req.Specialty.Trim(),
            RegistrationNumber = string.IsNullOrWhiteSpace(req.RegistrationNumber) ? null : req.RegistrationNumber.Trim(), Active = true, CreatedAt = clock.GetUtcNow(),
        };
        db.Practitioners.Add(p);
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.practitioner.added", "practitioner", p.Id.ToString(),
                Details: new Dictionary<string, object?> { ["userId"] = p.UserId }), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.IsUnique(ex))
        {
            return ClinicResult<PractitionerDto>.Fail(ClinicProblems.Conflict, "This member is already a practitioner.");
        }

        return ClinicResult<PractitionerDto>.Ok(new PractitionerDto(p.Id, p.UserId, p.DisplayName, p.Specialty, p.RegistrationNumber, p.Active));
    }

    public async Task<ClinicResult<PractitionerDto>> UpdatePractitionerAsync(Guid id, UpdatePractitionerRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Specialty) || req.Specialty.Length > 100 || req.RegistrationNumber?.Length > 50)
        {
            return ClinicResult<PractitionerDto>.Invalid("Give a specialty (up to 100 characters); the registration number is limited to 50.");
        }

        if (await db.Practitioners.SingleOrDefaultAsync(p => p.Id == id, ct).ConfigureAwait(false) is not { } p)
        {
            return ClinicResult<PractitionerDto>.NotFound("Practitioner");
        }

        p.Specialty = req.Specialty.Trim();
        p.RegistrationNumber = string.IsNullOrWhiteSpace(req.RegistrationNumber) ? null : req.RegistrationNumber.Trim();
        p.Active = req.Active;
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.practitioner.updated", "practitioner", p.Id.ToString(),
            Details: new Dictionary<string, object?> { ["active"] = p.Active }), ct).ConfigureAwait(false);
        return ClinicResult<PractitionerDto>.Ok(new PractitionerDto(p.Id, p.UserId, p.DisplayName, p.Specialty, p.RegistrationNumber, p.Active));
    }

    /// <summary>Appointments starting in [from, to) — the caller passes its local day's bounds.</summary>
    public async Task<IReadOnlyList<AppointmentDto>> ListAsync(DateTimeOffset? from, DateTimeOffset? to, Guid? practitionerId, Guid? patientId, CancellationToken ct)
    {
        var q = db.Appointments.AsNoTracking();
        if (from is { } f) { q = q.Where(a => a.StartsAt >= f); }
        if (to is { } t) { q = q.Where(a => a.StartsAt < t); }

        if (practitionerId is { } pr) { q = q.Where(a => a.PractitionerId == pr); }
        if (patientId is { } pa) { var ids = await PatientGroups.IdsAsync(db, pa, ct).ConfigureAwait(false); q = q.Where(a => ids.Contains(a.PatientId)); }
        return await ProjectAsync(q.OrderBy(a => a.StartsAt).Take(500), ct).ConfigureAwait(false);
    }

    public async Task<ClinicResult<AppointmentDto>> BookAsync(BookAppointmentRequest req, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var minutes = req.Minutes ?? (int)(await settings.GetAsync(DefaultMinutesSetting, null, ct).ConfigureAwait(false)).Value.GetInt64();
        if (minutes is < 5 or > 480)
        {
            return ClinicResult<AppointmentDto>.Invalid("An appointment lasts between 5 minutes and 8 hours.");
        }

        if (req.StartsAt < now.AddHours(-12) || req.StartsAt > now.AddYears(1))
        {
            return ClinicResult<AppointmentDto>.Invalid("The start time must be within the next year (or earlier today for a walk-in).");
        }

        if (req.Reason?.Length > 500)
        {
            return ClinicResult<AppointmentDto>.Invalid("The reason is limited to 500 characters.");
        }

        if (!await db.Patients.AnyAsync(p => p.Id == req.PatientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<AppointmentDto>.NotFound("Patient");
        }

        if (await PatientGroups.IsMergedAsync(db, req.PatientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<AppointmentDto>.Fail(ClinicProblems.PatientMerged, PatientGroups.MergedMessage);
        }

        if (!await db.Practitioners.AnyAsync(p => p.Id == req.PractitionerId && p.Active, ct).ConfigureAwait(false))
        {
            return ClinicResult<AppointmentDto>.Invalid("Choose an active practitioner.");
        }

        // Outside working hours or on time off: refused unless the booker gives a reason (walk-in, emergency); the reason is kept.
        var outside = await hours.OutsideHoursAsync(req.PractitionerId, req.StartsAt, req.StartsAt.AddMinutes(minutes), ct).ConfigureAwait(false);
        var outsideReason = req.OutsideHoursReason?.Trim();
        if (outside is not null && string.IsNullOrEmpty(outsideReason))
        {
            return ClinicResult<AppointmentDto>.Fail(ClinicProblems.OutsideHours, outside + " Give a reason to book anyway.");
        }

        if (outsideReason?.Length > 300)
        {
            return ClinicResult<AppointmentDto>.Invalid("The reason for booking outside hours is limited to 300 characters.");
        }

        var a = new Appointment
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PatientId = req.PatientId, PractitionerId = req.PractitionerId,
            StartsAt = req.StartsAt, EndsAt = req.StartsAt.AddMinutes(minutes), Reason = string.IsNullOrWhiteSpace(req.Reason) ? null : req.Reason.Trim(),
            Status = "booked", OutsideHoursReason = outside is null ? null : outsideReason, CreatedAt = now, CreatedBy = ctx.UserId!.Value, UpdatedAt = now,
        };
        db.Appointments.Add(a);
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.appointment.booked", "patient", a.PatientId.ToString(),
                Details: new Dictionary<string, object?> { ["appointmentId"] = a.Id, ["practitionerId"] = a.PractitionerId, ["outsideHours"] = a.OutsideHoursReason is not null }), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.Is(ex, PostgresErrorCodes.ExclusionViolation))
        {
            return ClinicResult<AppointmentDto>.Fail(ClinicProblems.DoubleBooked, "The practitioner already has an appointment at this time.");
        }

        return ClinicResult<AppointmentDto>.Ok((await ProjectAsync(db.Appointments.AsNoTracking().Where(x => x.Id == a.Id), ct).ConfigureAwait(false))[0]);
    }

    /// <summary>check-in (booked → checked-in), cancel (booked or checked-in), no-show (booked, after the start time).</summary>
    public async Task<ClinicResult<AppointmentDto>> ChangeStatusAsync(Guid id, string action, string? reason, CancellationToken ct)
    {
        if (await db.Appointments.SingleOrDefaultAsync(a => a.Id == id, ct).ConfigureAwait(false) is not { } a)
        {
            return ClinicResult<AppointmentDto>.NotFound("Appointment");
        }

        var now = clock.GetUtcNow();
        var hasEncounter = await db.Encounters.AnyAsync(e => e.AppointmentId == id, ct).ConfigureAwait(false);
        switch (action)
        {
            case "check-in" when a.Status == "booked":
                a.Status = "checked-in";
                a.CheckedInAt = now;
                break;
            case "cancel" when a.Status is "booked" or "checked-in" && !hasEncounter:
                if (string.IsNullOrWhiteSpace(reason) || reason.Length > 500)
                {
                    return ClinicResult<AppointmentDto>.Invalid("Give the reason for cancelling (up to 500 characters).");
                }

                a.Status = "cancelled";
                a.StatusReason = reason.Trim();
                break;
            case "no-show" when a.Status == "booked" && a.StartsAt <= now:
                a.Status = "no-show";
                break;
            default:
                return ClinicResult<AppointmentDto>.Fail(ClinicProblems.Conflict, $"'{action}' is not possible for an appointment that is {a.Status}.");
        }

        a.UpdatedAt = now;
        await db.SaveChangesWithAuditAsync(new AuditRecord($"clinicos.appointment.{action}", "patient", a.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["appointmentId"] = a.Id }), ct).ConfigureAwait(false);
        return ClinicResult<AppointmentDto>.Ok((await ProjectAsync(db.Appointments.AsNoTracking().Where(x => x.Id == a.Id), ct).ConfigureAwait(false))[0]);
    }

    internal async Task<List<AppointmentDto>> ProjectAsync(IQueryable<Appointment> q, CancellationToken ct) =>
        await (from a in q
               join p in db.Patients on a.PatientId equals p.Id
               join pr in db.Practitioners on a.PractitionerId equals pr.Id
               select new AppointmentDto(a.Id, a.PatientId, p.GivenName + " " + p.FamilyName, p.Mrn, a.PractitionerId, pr.DisplayName,
                   a.StartsAt, a.EndsAt, a.Reason, a.Status, a.StatusReason,
                   db.Encounters.Where(e => e.AppointmentId == a.Id).Select(e => (Guid?)e.Id).FirstOrDefault()))
            .ToListAsync(ct).ConfigureAwait(false);
}
