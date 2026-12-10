using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed record RegisterPatientRequest(
    string GivenName, string FamilyName, DateOnly? DateOfBirth, string Sex, string? Phone, string? Email, string? DuplicateOverrideReason);

public sealed record UpdatePatientRequest(string GivenName, string FamilyName, DateOnly? DateOfBirth, string Sex, string? Phone, string? Email);

public sealed record GrantConsentRequest(string Kind, string? Note);

/// <summary>
/// Patient registry: registration with duplicate detection, demographics, consent. Every opening of a patient record
/// and every search is written to the audit trail (identifiers only — never names, dates or search text).
/// </summary>
public sealed partial class PatientService(ClinicDbContext db, ClinicNames names, IRequestContext ctx, TimeProvider clock)
{
    public const string ReadPermission = "clinicos.patients.read";
    public const string RegisterPermission = "clinicos.patients.register";
    public const string ConsentPermission = "clinicos.consent.manage";
    public const string ImportPermission = "clinicos.patients.import";
    public const string MergePermission = "clinicos.patients.merge";
    private static readonly string[] Sexes = ["female", "male", "other", "unknown"];

    [GeneratedRegex(@"^\+?[0-9]{6,15}$")]
    private static partial Regex PhonePattern();

    [GeneratedRegex(@"^[^@\s]{1,64}@[^@\s]{1,190}\.[^@\s]{2,}$")]
    private static partial Regex EmailPattern();

    /// <summary>Patients matching a name, patient ID, phone (parts of any) or an exact date of birth (YYYY-MM-DD).</summary>
    internal static IQueryable<Patient> Matching(IQueryable<Patient> query, string text)
    {
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dob))
        {
            return query.Where(p => p.DateOfBirth == dob);
        }

        var like = "%" + text.Replace("%", "", StringComparison.Ordinal).Replace("_", "", StringComparison.Ordinal) + "%";
        return query.Where(p => p.Mrn == text.ToUpperInvariant() || EF.Functions.ILike(p.FamilyName, like) || EF.Functions.ILike(p.GivenName, like)
                                || EF.Functions.ILike(p.FamilyName + " " + p.GivenName, like) || EF.Functions.ILike(p.GivenName + " " + p.FamilyName, like)
                                || EF.Functions.ILike(p.Mrn, like) || (p.Phone != null && EF.Functions.ILike(p.Phone, like)));
    }

    public async Task<IReadOnlyList<PatientSummary>> SearchAsync(string? q, CancellationToken ct)
    {
        var text = q?.Trim() ?? "";
        if (text.Length < 2)
        {
            return [];
        }

        var query = Matching(db.Patients.AsNoTracking().Where(p => p.MergedIntoId == null), text);

        var rows = await query.OrderBy(p => p.FamilyName).ThenBy(p => p.GivenName).Take(50)
            .Select(p => new PatientSummary(p.Id, p.Mrn, p.GivenName, p.FamilyName, p.DateOfBirth, p.Sex)).ToListAsync(ct).ConfigureAwait(false);
        await db.AppendAuditAsync(new AuditRecord("clinicos.patients.searched", "patient", null,
            Details: new Dictionary<string, object?> { ["results"] = rows.Count }), ct).ConfigureAwait(false);
        return rows;
    }

    /// <summary>Possible existing records for these details (same date of birth with a matching or similar name, same phone or email).</summary>
    public async Task<IReadOnlyList<DuplicateCandidate>> FindDuplicatesAsync(string givenName, string familyName, DateOnly dob, string? phone, string? email, Guid? excluding, CancellationToken ct)
    {
        var phoneN = NormalizePhone(phone);
        var emailN = email?.Trim().ToLowerInvariant();
        var rows = await db.Patients.AsNoTracking()
            .Where(p => p.MergedIntoId == null && (excluding == null || p.Id != excluding) && (p.DateOfBirth == dob || (phoneN != null && p.Phone == phoneN) || (emailN != null && p.Email == emailN)))
            .Take(200).ToListAsync(ct).ConfigureAwait(false);

        var family = Fold(familyName);
        var given = Fold(givenName);
        var result = new List<DuplicateCandidate>();
        foreach (var p in rows)
        {
            var reasons = new List<string>();
            if (p.DateOfBirth == dob)
            {
                var pf = Fold(p.FamilyName);
                var pg = Fold(p.GivenName);
                if (pf == family && pg == given) { reasons.Add("same name and date of birth"); }
                else if (pf == family || (Similar(pf, family) && Similar(pg, given)) || (pf == given && pg == family)) { reasons.Add("similar name and same date of birth"); }
            }

            if (phoneN is not null && p.Phone == phoneN) { reasons.Add("same phone number"); }
            if (emailN is not null && p.Email == emailN) { reasons.Add("same email address"); }
            if (reasons.Count > 0)
            {
                result.Add(new DuplicateCandidate(p.Id, p.Mrn, p.GivenName, p.FamilyName, p.DateOfBirth, reasons));
            }
        }

        return result;
    }

    public async Task<ClinicResult<PatientDto>> RegisterAsync(RegisterPatientRequest req, CancellationToken ct)
    {
        if (Validate(req.GivenName, req.FamilyName, req.DateOfBirth, req.Sex, req.Phone, req.Email) is { } problem)
        {
            return ClinicResult<PatientDto>.Invalid(problem);
        }

        var duplicates = await FindDuplicatesAsync(req.GivenName, req.FamilyName, req.DateOfBirth!.Value, req.Phone, req.Email, null, ct).ConfigureAwait(false);
        var reason = req.DuplicateOverrideReason?.Trim();
        if (duplicates.Count > 0 && string.IsNullOrEmpty(reason))
        {
            return ClinicResult<PatientDto>.Fail(ClinicProblems.PossibleDuplicate,
                "This patient may already be registered. Open the existing record, or give a reason to register a new one.", duplicates);
        }

        if (reason?.Length > 500)
        {
            return ClinicResult<PatientDto>.Invalid("The reason is limited to 500 characters.");
        }

        var now = clock.GetUtcNow();
        var actor = ctx.UserId!.Value;
        Patient? patient = null;
        await ClinicDb.RetryOnNumberClashAsync(db,
            async () =>
            {
                patient = new Patient
                {
                    Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value,
                    Mrn = await ClinicDb.NextNumberAsync(db.Patients.Select(p => p.Mrn), "P", ct).ConfigureAwait(false),
                    GivenName = req.GivenName.Trim(), FamilyName = req.FamilyName.Trim(), DateOfBirth = req.DateOfBirth!.Value, Sex = req.Sex,
                    Phone = NormalizePhone(req.Phone), Email = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim().ToLowerInvariant(),
                    DuplicateOverrideReason = duplicates.Count > 0 ? reason : null, CreatedAt = now, CreatedBy = actor, UpdatedAt = now, UpdatedBy = actor,
                };
                db.Patients.Add(patient);
            },
            () => db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.patient.registered", "patient", patient!.Id.ToString(),
                Details: new Dictionary<string, object?> { ["mrn"] = patient.Mrn, ["possibleDuplicates"] = duplicates.Select(d => d.Id).ToList() }), ct)).ConfigureAwait(false);
        return ClinicResult<PatientDto>.Ok(await ToDtoAsync(patient!, ct).ConfigureAwait(false));
    }

    public async Task<ClinicResult<PatientDto>> UpdateAsync(Guid id, UpdatePatientRequest req, CancellationToken ct)
    {
        if (Validate(req.GivenName, req.FamilyName, req.DateOfBirth, req.Sex, req.Phone, req.Email) is { } problem)
        {
            return ClinicResult<PatientDto>.Invalid(problem);
        }

        if (await db.Patients.SingleOrDefaultAsync(p => p.Id == id, ct).ConfigureAwait(false) is not { } p)
        {
            return ClinicResult<PatientDto>.NotFound("Patient");
        }

        if (p.MergedIntoId is not null)
        {
            return ClinicResult<PatientDto>.Fail(ClinicProblems.PatientMerged, PatientGroups.MergedMessage);
        }

        var changed = new List<string>();
        void Set<TV>(string field, TV current, TV next, Action<TV> apply)
        {
            if (!EqualityComparer<TV>.Default.Equals(current, next)) { changed.Add(field); apply(next); }
        }

        Set("givenName", p.GivenName, req.GivenName.Trim(), v => p.GivenName = v);
        Set("familyName", p.FamilyName, req.FamilyName.Trim(), v => p.FamilyName = v);
        Set("dateOfBirth", p.DateOfBirth, req.DateOfBirth!.Value, v => p.DateOfBirth = v);
        Set("sex", p.Sex, req.Sex, v => p.Sex = v);
        Set("phone", p.Phone, NormalizePhone(req.Phone), v => p.Phone = v);
        Set("email", p.Email, string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim().ToLowerInvariant(), v => p.Email = v);
        if (changed.Count > 0)
        {
            p.UpdatedAt = clock.GetUtcNow();
            p.UpdatedBy = ctx.UserId!.Value;
            // Field names only: the audit trail never holds the values.
            await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.patient.updated", "patient", p.Id.ToString(),
                Details: new Dictionary<string, object?> { ["fields"] = changed }), ct).ConfigureAwait(false);
        }

        return ClinicResult<PatientDto>.Ok(await ToDtoAsync(p, ct).ConfigureAwait(false));
    }

    /// <summary>Loads a patient and records the access in the audit trail.</summary>
    public async Task<Patient?> OpenAsync(Guid id, string purpose, CancellationToken ct)
    {
        var p = await db.Patients.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, ct).ConfigureAwait(false);
        if (p is not null)
        {
            await db.AppendAuditAsync(new AuditRecord("clinicos.patient.viewed", "patient", id.ToString(),
                Details: new Dictionary<string, object?> { ["purpose"] = purpose }), ct).ConfigureAwait(false);
        }

        return p;
    }

    public async Task<ClinicResult<PatientDto>> GrantConsentAsync(Guid patientId, GrantConsentRequest req, CancellationToken ct)
    {
        if (!ConsentKinds.All.Contains(req.Kind) || req.Note?.Length > 500)
        {
            return ClinicResult<PatientDto>.Invalid($"Consent kind must be one of: {string.Join(", ", ConsentKinds.All)} (note up to 500 characters).");
        }

        if (await db.Patients.AsNoTracking().SingleOrDefaultAsync(p => p.Id == patientId, ct).ConfigureAwait(false) is not { } patient)
        {
            return ClinicResult<PatientDto>.NotFound("Patient");
        }

        if (patient.MergedIntoId is not null)
        {
            return ClinicResult<PatientDto>.Fail(ClinicProblems.PatientMerged, PatientGroups.MergedMessage);
        }

        var consent = new Consent
        {
            Id = Guid.CreateVersion7(clock.GetUtcNow()), TenantId = patient.TenantId, PatientId = patientId, Kind = req.Kind, Status = "granted",
            GrantedAt = clock.GetUtcNow(), GrantedBy = ctx.UserId!.Value, Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(),
        };
        db.Consents.Add(consent);
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.consent.granted", "patient", patientId.ToString(),
                Details: new Dictionary<string, object?> { ["kind"] = req.Kind, ["consentId"] = consent.Id }), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.IsUnique(ex))
        {
            return ClinicResult<PatientDto>.Fail(ClinicProblems.Conflict, "This consent is already recorded as given.");
        }

        return ClinicResult<PatientDto>.Ok(await ToDtoAsync(patient, ct).ConfigureAwait(false));
    }

    public async Task<ClinicResult<PatientDto>> WithdrawConsentAsync(Guid patientId, Guid consentId, CancellationToken ct)
    {
        var group = await PatientGroups.IdsAsync(db, patientId, ct).ConfigureAwait(false);
        if (await db.Consents.SingleOrDefaultAsync(c => c.Id == consentId && group.Contains(c.PatientId), ct).ConfigureAwait(false) is not { } c)
        {
            return ClinicResult<PatientDto>.NotFound("Consent");
        }

        if (c.Status != "granted")
        {
            return ClinicResult<PatientDto>.Fail(ClinicProblems.Conflict, "This consent has already been withdrawn.");
        }

        c.Status = "withdrawn";
        c.WithdrawnAt = clock.GetUtcNow();
        c.WithdrawnBy = ctx.UserId!.Value;
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.consent.withdrawn", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["kind"] = c.Kind, ["consentId"] = c.Id }), ct).ConfigureAwait(false);
        var patient = await db.Patients.AsNoTracking().SingleAsync(p => p.Id == patientId, ct).ConfigureAwait(false);
        return ClinicResult<PatientDto>.Ok(await ToDtoAsync(patient, ct).ConfigureAwait(false));
    }

    public async Task<bool> HasConsentAsync(Guid patientId, string kind, CancellationToken ct)
    {
        var ids = await PatientGroups.IdsAsync(db, patientId, ct).ConfigureAwait(false);
        return await db.Consents.AnyAsync(c => ids.Contains(c.PatientId) && c.Kind == kind && c.Status == "granted", ct).ConfigureAwait(false);
    }

    public async Task<PatientDto> ToDtoAsync(Patient p, CancellationToken ct)
    {
        var consents = new List<ConsentDto>();
        var ids = await PatientGroups.IdsAsync(db, p.Id, ct).ConfigureAwait(false);
        foreach (var c in await db.Consents.AsNoTracking().Where(c => ids.Contains(c.PatientId)).OrderByDescending(c => c.GrantedAt).ToListAsync(ct).ConfigureAwait(false))
        {
            consents.Add(new ConsentDto(c.Id, c.Kind, c.Status, c.GrantedAt, await names.NameAsync(c.GrantedBy, ct).ConfigureAwait(false), c.WithdrawnAt, c.Note));
        }

        var mergedInto = p.MergedIntoId is { } into ? await db.Patients.AsNoTracking().Where(x => x.Id == into).Select(x => x.Mrn).SingleAsync(ct).ConfigureAwait(false) : null;
        var merged = await (from m in db.PatientMerges.AsNoTracking()
                            join x in db.Patients on m.MergedId equals x.Id
                            where m.SurvivorId == p.Id && m.UndoneAt == null
                            orderby m.MergedAt
                            select new MergedRecordRef(m.Id, x.Id, x.Mrn, x.GivenName + " " + x.FamilyName, m.MergedAt, m.Reason)).ToListAsync(ct).ConfigureAwait(false);
        return new PatientDto(p.Id, p.Mrn, p.GivenName, p.FamilyName, p.DateOfBirth, p.Sex, p.Phone, p.Email, p.CreatedAt, consents,
            await PrescriptionService.AllergiesAsync(db, names, p.Id, ct).ConfigureAwait(false), p.MergedIntoId, mergedInto, merged,
            await db.Set<PatientPhoto>().AsNoTracking().Where(x => x.PatientId == p.Id).Select(x => (DateTimeOffset?)x.UpdatedAt).SingleOrDefaultAsync(ct).ConfigureAwait(false));
    }

    internal static string? NormalizePhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
        {
            return null;
        }

        var digits = new string(phone.Where(c => char.IsAsciiDigit(c) || c == '+').ToArray());
        return digits.Length == 0 ? null : digits;
    }

    /// <summary>Case-, accent- and spacing-insensitive form of a name.</summary>
    internal static string Fold(string name)
    {
        var sb = new StringBuilder();
        foreach (var ch in name.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark && char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }

    /// <summary>Same first three letters, or at most one edit apart.</summary>
    internal static bool Similar(string a, string b) =>
        (a.Length >= 3 && b.Length >= 3 && a.AsSpan(0, 3).SequenceEqual(b.AsSpan(0, 3))) || WithinOneEdit(a, b);

    private static bool WithinOneEdit(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 1) { return false; }
        int i = 0, j = 0, edits = 0;
        while (i < a.Length && j < b.Length)
        {
            if (a[i] == b[j]) { i++; j++; continue; }
            if (++edits > 1) { return false; }
            if (a.Length > b.Length) { i++; }
            else if (a.Length < b.Length) { j++; }
            else { i++; j++; }
        }

        return edits + (a.Length - i) + (b.Length - j) <= 1;
    }

    /// <summary>The registration checks, without saving (used by the spreadsheet import preview).</summary>
    public string? ValidateForImport(RegisterPatientRequest req) => Validate(req.GivenName, req.FamilyName, req.DateOfBirth, req.Sex, req.Phone, req.Email);

    private string? Validate(string? given, string? family, DateOnly? dob, string? sex, string? phone, string? email)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(given) || given.Trim().Length > 100) { problems.Add("Given name is required (up to 100 characters)."); }
        if (string.IsNullOrWhiteSpace(family) || family.Trim().Length > 100) { problems.Add("Family name is required (up to 100 characters)."); }
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (dob is not { } d || d > today || d < new DateOnly(1900, 1, 1)) { problems.Add("Date of birth must be a past date after 1900."); }
        if (!Sexes.Contains(sex)) { problems.Add($"Sex must be one of: {string.Join(", ", Sexes)}."); }
        if (NormalizePhone(phone) is { } ph && !PhonePattern().IsMatch(ph)) { problems.Add("Phone must have 6 to 15 digits."); }
        if (!string.IsNullOrWhiteSpace(email) && !EmailPattern().IsMatch(email.Trim())) { problems.Add("Email address is not valid."); }
        return problems.Count == 0 ? null : string.Join(" ", problems);
    }
}
