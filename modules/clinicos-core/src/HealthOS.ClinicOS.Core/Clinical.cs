using System.Globalization;
using System.Security.Claims;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Notifications.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed record StartEncounterRequest(Guid? AppointmentId, Guid? PatientId, Guid? PractitionerId);

public sealed record NoteRequest(string? Subjective, string? Objective, string? Assessment, string? Plan);

public sealed record SignNoteRequest(string? SignatureMeaning);

public sealed record AmendNoteRequest(string Reason);

public sealed record CreateFollowUpRequest(Guid PatientId, Guid? EncounterId, string Description, DateOnly? DueOn, Guid? AssignedTo);

public sealed record CompleteFollowUpRequest(string Outcome, bool Cancelled);

/// <summary>
/// Encounters, clinician-signed notes and follow-ups. Safety rules: an encounter needs the patient's treatment consent;
/// only the encounter's own practitioner can sign its note, with a fresh multi-factor sign-in and a stated meaning; a signed
/// note is final (the database refuses changes) and corrections are signed amendments; an encounter closes only with a
/// signed note. Nothing here is written by AI.
/// </summary>
public sealed class ClinicalService(
    ClinicDbContext db, PatientService patients, ClinicNames names, INotifier notifier, IPermissionEvaluator permissions, IRequestContext ctx, TimeProvider clock)
{
    public const string WritePermission = "clinicos.notes.write";
    public const string SignPermission = "clinicos.notes.sign";
    public const string FollowUpPermission = "clinicos.followups.manage";
    public const int MaxNoteLength = 100_000;

    public async Task<ClinicResult<EncounterDto>> StartAsync(StartEncounterRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        Guid patientId, practitionerId;
        Appointment? appointment = null;
        if (req.AppointmentId is { } apptId)
        {
            appointment = await db.Appointments.SingleOrDefaultAsync(a => a.Id == apptId, ct).ConfigureAwait(false);
            if (appointment is null)
            {
                return ClinicResult<EncounterDto>.NotFound("Appointment");
            }

            if (appointment.Status != "checked-in")
            {
                return ClinicResult<EncounterDto>.Fail(ClinicProblems.Conflict, "Check the patient in before starting the encounter.");
            }

            // An appointment booked on a record that has since been merged: the encounter goes to the surviving record.
            (patientId, practitionerId) = (await PatientGroups.SurvivorAsync(db, appointment.PatientId, ct).ConfigureAwait(false), appointment.PractitionerId);
        }
        else if (req is { PatientId: { } pid, PractitionerId: { } prid })
        {
            (patientId, practitionerId) = (pid, prid);
            if (!await db.Patients.AnyAsync(p => p.Id == pid, ct).ConfigureAwait(false))
            {
                return ClinicResult<EncounterDto>.NotFound("Patient");
            }

            if (await PatientGroups.IsMergedAsync(db, pid, ct).ConfigureAwait(false))
            {
                return ClinicResult<EncounterDto>.Fail(ClinicProblems.PatientMerged, PatientGroups.MergedMessage);
            }
        }
        else
        {
            return ClinicResult<EncounterDto>.Invalid("Start from a checked-in appointment, or give the patient and practitioner for a walk-in.");
        }

        if (!await db.Practitioners.AnyAsync(p => p.Id == practitionerId && p.Active, ct).ConfigureAwait(false))
        {
            return ClinicResult<EncounterDto>.Invalid("Choose an active practitioner.");
        }

        if (!await patients.HasConsentAsync(patientId, ConsentKinds.Treatment, ct).ConfigureAwait(false))
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.ConsentRequired, "The patient's consent to treatment is not recorded (or was withdrawn). Record it before starting the encounter.");
        }

        var now = clock.GetUtcNow();
        var e = new Encounter
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PatientId = patientId, AppointmentId = appointment?.Id, PractitionerId = practitionerId,
            StartedAt = now, StartedBy = ctx.UserId!.Value, Status = "open",
        };
        db.Encounters.Add(e);
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.encounter.started", "patient", patientId.ToString(),
                Details: new Dictionary<string, object?> { ["encounterId"] = e.Id, ["appointmentId"] = appointment?.Id }), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.IsUnique(ex))
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.Conflict, "An encounter already exists for this appointment.");
        }

        return ClinicResult<EncounterDto>.Ok((await GetAsync(e.Id, user, ct).ConfigureAwait(false))!);
    }

    public async Task<EncounterDto?> GetAsync(Guid id, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await db.Encounters.AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, ct).ConfigureAwait(false) is not { } e ||
            await patients.OpenAsync(e.PatientId, "encounter", ct).ConfigureAwait(false) is not { } p)
        {
            return null;
        }

        var practitioner = await db.Practitioners.AsNoTracking().SingleAsync(x => x.Id == e.PractitionerId, ct).ConfigureAwait(false);
        var rows = await db.Notes.AsNoTracking().Where(n => n.EncounterId == id).OrderByDescending(n => n.Version).ToListAsync(ct).ConfigureAwait(false);
        var latestSigned = rows.FirstOrDefault(n => n.Status == "signed")?.Version;
        var notes = new List<NoteDto>();
        foreach (var n in rows)
        {
            notes.Add(new NoteDto(n.Id, n.Version, n.AmendsNoteId, n.AmendmentReason, n.Subjective, n.Objective, n.Assessment, n.Plan, n.Status, n.AuthorUserId,
                await names.NameAsync(n.AuthorUserId, ct).ConfigureAwait(false), n.UpdatedAt, n.SignedAt, n.SignedBy, await names.NameAsync(n.SignedBy, ct).ConfigureAwait(false),
                n.SignatureMeaning, n.ContentSha256, n.SignatureSha256, n.Status == "signed" && n.Version < latestSigned));
        }

        var followUps = await FollowUpsAsync(db.FollowUps.Where(f => f.EncounterId == id), ct).ConfigureAwait(false);
        return new EncounterDto(e.Id, e.PatientId, p.GivenName + " " + p.FamilyName, p.Mrn, e.AppointmentId, e.PractitionerId, practitioner.DisplayName,
            practitioner.UserId, e.StartedAt, e.Status, e.ClosedAt, notes, followUps,
            await PrescriptionService.ForEncounterAsync(db, names, id, ct).ConfigureAwait(false),
            await PrescriptionService.AllergiesAsync(db, names, e.PatientId, ct).ConfigureAwait(false));
    }

    /// <summary>Creates or updates the encounter's draft note (the next version).</summary>
    public async Task<ClinicResult<EncounterDto>> SaveNoteAsync(Guid encounterId, NoteRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        var parts = new[] { req.Subjective ?? "", req.Objective ?? "", req.Assessment ?? "", req.Plan ?? "" };
        if (parts.Sum(x => x.Length) > MaxNoteLength)
        {
            return ClinicResult<EncounterDto>.Invalid($"A note is limited to {MaxNoteLength:N0} characters.");
        }

        if (await db.Encounters.AsNoTracking().SingleOrDefaultAsync(e => e.Id == encounterId, ct).ConfigureAwait(false) is not { } e)
        {
            return ClinicResult<EncounterDto>.NotFound("Encounter");
        }

        var now = clock.GetUtcNow();
        var draft = await db.Notes.SingleOrDefaultAsync(n => n.EncounterId == encounterId && n.Status == "draft", ct).ConfigureAwait(false);
        if (draft is null)
        {
            if (e.Status != "open")
            {
                return ClinicResult<EncounterDto>.Fail(ClinicProblems.Conflict, "The encounter is closed; start an amendment to correct its note.");
            }

            if (await db.Notes.AnyAsync(n => n.EncounterId == encounterId, ct).ConfigureAwait(false))
            {
                return ClinicResult<EncounterDto>.Fail(ClinicProblems.Conflict, "The note is signed; start an amendment to change it.");
            }

            draft = new ClinicalNote
            {
                Id = Guid.CreateVersion7(now), TenantId = e.TenantId, EncounterId = e.Id, PatientId = e.PatientId, Version = 1, Status = "draft",
                Subjective = "", Objective = "", Assessment = "", Plan = "", AuthorUserId = ctx.UserId!.Value, CreatedAt = now, UpdatedAt = now,
            };
            db.Notes.Add(draft);
        }

        (draft.Subjective, draft.Objective, draft.Assessment, draft.Plan) = (parts[0], parts[1], parts[2], parts[3]);
        draft.UpdatedAt = now;
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.note.saved", "patient", e.PatientId.ToString(),
                Details: new Dictionary<string, object?> { ["encounterId"] = e.Id, ["noteId"] = draft.Id, ["version"] = draft.Version }), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.IsUnique(ex))
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.Conflict, "Someone else started this note at the same time. Reload and try again.");
        }

        return ClinicResult<EncounterDto>.Ok((await GetAsync(encounterId, user, ct).ConfigureAwait(false))!);
    }

    /// <summary>The encounter's practitioner signs the draft (fresh MFA sign-in, stated meaning). The signature covers the content's SHA-256.</summary>
    public async Task<ClinicResult<EncounterDto>> SignAsync(Guid encounterId, SignNoteRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await db.Encounters.AsNoTracking().SingleOrDefaultAsync(e => e.Id == encounterId, ct).ConfigureAwait(false) is not { } e)
        {
            return ClinicResult<EncounterDto>.NotFound("Encounter");
        }

        if (await db.Notes.SingleOrDefaultAsync(n => n.EncounterId == encounterId && n.Status == "draft", ct).ConfigureAwait(false) is not { } note)
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.Conflict, "There is no draft note to sign.");
        }

        var me = ctx.UserId!.Value;
        var practitioner = await db.Practitioners.AsNoTracking().SingleAsync(p => p.Id == e.PractitionerId, ct).ConfigureAwait(false);
        if (practitioner.UserId != me || !practitioner.Active)
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.Forbidden, "Only the encounter's practitioner can sign its note.");
        }

        if (string.IsNullOrWhiteSpace(note.Assessment) && string.IsNullOrWhiteSpace(note.Plan))
        {
            return ClinicResult<EncounterDto>.Invalid("Record at least the assessment or the plan before signing.");
        }

        var now = clock.GetUtcNow();
        if (!HealthOsClaims.CanSignElectronically(user, now))
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.ReauthenticationRequired, "Signing requires you to sign in again with multi-factor authentication (within the last 5 minutes).");
        }

        if (string.IsNullOrWhiteSpace(req.SignatureMeaning) || req.SignatureMeaning.Length > 200)
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.SignatureMeaningRequired, "State what your signature means, e.g. \"Reviewed and approved\".");
        }

        var content = ClinicDb.Sha256(string.Join('\u001f', note.Subjective, note.Objective, note.Assessment, note.Plan));
        note.Status = "signed";
        note.SignedAt = now;
        note.SignedBy = me;
        note.SignatureMeaning = req.SignatureMeaning.Trim();
        note.ContentSha256 = content;
        note.SignatureSha256 = ClinicDb.Sha256(string.Join('|', note.TenantId, note.Id, note.Version, me, now.ToString("O", CultureInfo.InvariantCulture), note.SignatureMeaning, content));
        note.UpdatedAt = now;
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.note.signed", "patient", e.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["encounterId"] = e.Id, ["noteId"] = note.Id, ["version"] = note.Version, ["signatureSha256"] = note.SignatureSha256 }), ct).ConfigureAwait(false);
        return ClinicResult<EncounterDto>.Ok((await GetAsync(encounterId, user, ct).ConfigureAwait(false))!);
    }

    /// <summary>Starts an amendment: a new draft version with the signed content, which must be signed again.</summary>
    public async Task<ClinicResult<EncounterDto>> AmendAsync(Guid encounterId, AmendNoteRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Length > 1000)
        {
            return ClinicResult<EncounterDto>.Invalid("Give the reason for the amendment (up to 1000 characters).");
        }

        var notes = await db.Notes.AsNoTracking().Where(n => n.EncounterId == encounterId).OrderByDescending(n => n.Version).ToListAsync(ct).ConfigureAwait(false);
        if (notes.Count == 0 || notes[0].Status != "signed")
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.Conflict, "Only a signed note can be amended (finish the current draft first).");
        }

        var basis = notes[0];
        var now = clock.GetUtcNow();
        db.Notes.Add(new ClinicalNote
        {
            Id = Guid.CreateVersion7(now), TenantId = basis.TenantId, EncounterId = encounterId, PatientId = basis.PatientId, Version = basis.Version + 1,
            AmendsNoteId = basis.Id, AmendmentReason = req.Reason.Trim(), Subjective = basis.Subjective, Objective = basis.Objective, Assessment = basis.Assessment,
            Plan = basis.Plan, Status = "draft", AuthorUserId = ctx.UserId!.Value, CreatedAt = now, UpdatedAt = now,
        });
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.note.amendment-started", "patient", basis.PatientId.ToString(),
                Details: new Dictionary<string, object?> { ["encounterId"] = encounterId, ["amends"] = basis.Id, ["version"] = basis.Version + 1 }), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.IsUnique(ex))
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.Conflict, "An amendment is already in progress.");
        }

        return ClinicResult<EncounterDto>.Ok((await GetAsync(encounterId, user, ct).ConfigureAwait(false))!);
    }

    /// <summary>Closes the encounter (needs a signed note and no unsigned draft); its appointment becomes completed.</summary>
    public async Task<ClinicResult<EncounterDto>> CloseAsync(Guid encounterId, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await db.Encounters.SingleOrDefaultAsync(e => e.Id == encounterId, ct).ConfigureAwait(false) is not { } e)
        {
            return ClinicResult<EncounterDto>.NotFound("Encounter");
        }

        if (e.Status != "open")
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.Conflict, "The encounter is already closed.");
        }

        var statuses = await db.Notes.Where(n => n.EncounterId == encounterId).Select(n => n.Status).ToListAsync(ct).ConfigureAwait(false);
        if (!statuses.Contains("signed") || statuses.Contains("draft"))
        {
            return ClinicResult<EncounterDto>.Fail(ClinicProblems.Conflict, "The encounter can be closed only when its note is signed by the practitioner.");
        }

        var now = clock.GetUtcNow();
        e.Status = "closed";
        e.ClosedAt = now;
        e.ClosedBy = ctx.UserId!.Value;
        if (e.AppointmentId is { } apptId && await db.Appointments.SingleOrDefaultAsync(a => a.Id == apptId, ct).ConfigureAwait(false) is { } appt)
        {
            appt.Status = "completed";
            appt.UpdatedAt = now;
        }

        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.encounter.closed", "patient", e.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["encounterId"] = e.Id }), ct).ConfigureAwait(false);
        return ClinicResult<EncounterDto>.Ok((await GetAsync(encounterId, user, ct).ConfigureAwait(false))!);
    }

    public async Task<IReadOnlyList<EncounterSummary>> PatientEncountersAsync(Guid patientId, CancellationToken ct)
    {
        var ids = await PatientGroups.IdsAsync(db, patientId, ct).ConfigureAwait(false);
        return await (from e in db.Encounters.AsNoTracking()
               join pr in db.Practitioners on e.PractitionerId equals pr.Id
               where ids.Contains(e.PatientId)
               orderby e.StartedAt descending
               select new EncounterSummary(e.Id, e.StartedAt, pr.DisplayName, e.Status,
                   db.Notes.Where(n => n.EncounterId == e.Id).OrderByDescending(n => n.Version).Select(n => n.Status).FirstOrDefault()))
            .Take(200).ToListAsync(ct).ConfigureAwait(false);
    }

    // ---------- follow-ups ----------

    public async Task<ClinicResult<FollowUpDto>> CreateFollowUpAsync(CreateFollowUpRequest req, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (string.IsNullOrWhiteSpace(req.Description) || req.Description.Length > 1000 || req.DueOn is not { } due || due < today.AddDays(-1) || due > today.AddYears(2))
        {
            return ClinicResult<FollowUpDto>.Invalid("Describe the follow-up (up to 1000 characters) and give a due date within two years.");
        }

        if (!await db.Patients.AnyAsync(p => p.Id == req.PatientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<FollowUpDto>.NotFound("Patient");
        }

        if (await PatientGroups.IsMergedAsync(db, req.PatientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<FollowUpDto>.Fail(ClinicProblems.PatientMerged, PatientGroups.MergedMessage);
        }

        if (req.EncounterId is { } eid && !await db.Encounters.AnyAsync(e => e.Id == eid && e.PatientId == req.PatientId, ct).ConfigureAwait(false))
        {
            return ClinicResult<FollowUpDto>.Invalid("The encounter does not belong to this patient.");
        }

        if (req.AssignedTo is { } assignee && await names.NameAsync(assignee, ct).ConfigureAwait(false) is null)
        {
            return ClinicResult<FollowUpDto>.Invalid("The follow-up can only be assigned to an active member of this organization.");
        }

        var now = clock.GetUtcNow();
        var f = new FollowUp
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PatientId = req.PatientId, EncounterId = req.EncounterId, Description = req.Description.Trim(),
            DueOn = due, AssignedTo = req.AssignedTo, Status = "open", CreatedAt = now, CreatedBy = ctx.UserId!.Value,
        };
        db.FollowUps.Add(f);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.follow-up.created", "patient", f.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["followUpId"] = f.Id, ["assignedTo"] = f.AssignedTo }), ct).ConfigureAwait(false);
        if (f.AssignedTo is { } to && to != ctx.UserId)
        {
            // No patient details in notifications: they are also emailed.
            await notifier.NotifyAsync(new NotificationRequest([to], "clinicos.follow-up.assigned", "A patient follow-up task is assigned to you", "/clinic/follow-ups"), ct).ConfigureAwait(false);
        }

        return ClinicResult<FollowUpDto>.Ok((await FollowUpsAsync(db.FollowUps.Where(x => x.Id == f.Id), ct).ConfigureAwait(false))[0]);
    }

    public async Task<ClinicResult<FollowUpDto>> CompleteFollowUpAsync(Guid id, CompleteFollowUpRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Outcome) || req.Outcome.Length > 1000)
        {
            return ClinicResult<FollowUpDto>.Invalid("Record the outcome (up to 1000 characters).");
        }

        if (await db.FollowUps.SingleOrDefaultAsync(f => f.Id == id, ct).ConfigureAwait(false) is not { } f)
        {
            return ClinicResult<FollowUpDto>.NotFound("Follow-up");
        }

        if (f.Status != "open")
        {
            return ClinicResult<FollowUpDto>.Fail(ClinicProblems.Conflict, "The follow-up is already finished.");
        }

        f.Status = req.Cancelled ? "cancelled" : "done";
        f.CompletedAt = clock.GetUtcNow();
        f.CompletedBy = ctx.UserId!.Value;
        f.Outcome = req.Outcome.Trim();
        await db.SaveChangesWithAuditAsync(new AuditRecord($"clinicos.follow-up.{f.Status}", "patient", f.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["followUpId"] = f.Id }), ct).ConfigureAwait(false);
        return ClinicResult<FollowUpDto>.Ok((await FollowUpsAsync(db.FollowUps.Where(x => x.Id == f.Id), ct).ConfigureAwait(false))[0]);
    }

    public async Task<List<FollowUpDto>> ListFollowUpsAsync(string? status, bool mine, Guid? patientId, CancellationToken ct)
    {
        var q = db.FollowUps.AsQueryable();
        if (!string.IsNullOrEmpty(status)) { q = q.Where(f => f.Status == status); }
        if (mine) { q = q.Where(f => f.AssignedTo == ctx.UserId); }
        if (patientId is { } p) { var ids = await PatientGroups.IdsAsync(db, p, ct).ConfigureAwait(false); q = q.Where(f => ids.Contains(f.PatientId)); }
        return await FollowUpsAsync(q, ct).ConfigureAwait(false);
    }

    internal async Task<List<FollowUpDto>> FollowUpsAsync(IQueryable<FollowUp> q, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var rows = await (from f in q.AsNoTracking()
                          join p in db.Patients on f.PatientId equals p.Id
                          orderby f.Status, f.DueOn
                          select new { f, Name = p.GivenName + " " + p.FamilyName }).Take(500).ToListAsync(ct).ConfigureAwait(false);
        var result = new List<FollowUpDto>(rows.Count);
        foreach (var r in rows)
        {
            result.Add(new FollowUpDto(r.f.Id, r.f.PatientId, r.Name, r.f.EncounterId, r.f.Description, r.f.DueOn, r.f.AssignedTo,
                await names.NameAsync(r.f.AssignedTo, ct).ConfigureAwait(false), r.f.Status, r.f.Status == "open" && r.f.DueOn < today, r.f.CompletedAt, r.f.Outcome));
        }

        return result;
    }

    public async Task<bool> CanAsync(ClaimsPrincipal user, string permission, CancellationToken ct) =>
        (await permissions.EvaluateAsync(user, permission, ct).ConfigureAwait(false)).Granted;
}
