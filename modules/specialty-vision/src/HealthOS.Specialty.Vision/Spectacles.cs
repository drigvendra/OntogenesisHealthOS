using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Documents.Contracts;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using HealthOS.Platform.Documents;
using HealthOS.Specialty.Vision.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace HealthOS.Specialty.Vision;

public sealed record SpectacleRequest(
    Guid ExamId, string? LensType, string? Usage, decimal? PupillaryDistanceMm, string? Notes, string? SignatureMeaning,
    string? Kind = null, ContactLensEye? Right = null, ContactLensEye? Left = null, string? LensBrand = null, string? Replacement = null);

/// <summary>One eye of a contact-lens prescription, entered by the prescriber (contact-lens powers differ from spectacle powers).</summary>
public sealed record ContactLensEye(decimal? Sphere, decimal? Cylinder, int? Axis, decimal? Add, decimal? BaseCurve, decimal? Diameter);

public sealed record VoidSpectacleRequest(string? Reason);

public sealed record SpectaclePdf(byte[] Bytes, string FileName, bool Original);

/// <summary>
/// Spectacle prescriptions written from an eye examination by a member allowed to prescribe them (an ophthalmologist or
/// optometrist). Signing needs a fresh multi-factor sign-in and a stated meaning; the lens powers are copied from the
/// examination at that moment, so a later correction of the examination never changes a prescription already given to a
/// patient. A signed prescription is final (the database refuses changes); a mistake is voided with a reason. The first
/// PDF is the original, archived in core.documents as PHI; later prints say "DUPLICATE COPY". No lens power is suggested
/// or calculated: the prescriber's examination values are printed as recorded.
/// </summary>
public sealed class SpectacleService(
    VisionDbContext db, IClinicRecords clinic, IMemberDirectory members, IBrandProfileProvider brand, IDocumentStore store, IPdfRenderer renderer,
    ISettingsReader settings, IOptions<DocumentOptions> options, IRequestContext ctx, TimeProvider clock)
{
    public const string SignPermission = "specialty.vision.spectacles.sign";
    public const string ValidMonthsSetting = "specialty.vision.spectacles.validMonths";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<VisionResult<SpectaclePrescriptionDto>> SignAsync(Guid patientId, SpectacleRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        var kind = req.Kind ?? PrescriptionKinds.Spectacles;
        var contacts = kind == PrescriptionKinds.ContactLenses;
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        if (kind is not (PrescriptionKinds.Spectacles or PrescriptionKinds.ContactLenses))
        {
            errors["kind"] = "Spectacles or contact lenses.";
        }
        else if (contacts)
        {
            ValidateContacts(req, errors);
        }
        else
        {
            if (req.LensType is null || !LensTypes.All.Contains(req.LensType))
            {
                errors["lensType"] = "Choose single vision, bifocal or progressive.";
            }

            if (req.Usage is null || !LensUsages.All.Contains(req.Usage))
            {
                errors["usage"] = "Choose distance, near or constant wear.";
            }
        }

        if (req.PupillaryDistanceMm is { } pd && (pd < 40 || pd > 80 || pd * 10 % 5 != 0))
        {
            errors["pupillaryDistanceMm"] = "Between 40 and 80 mm, in 0.5 mm steps.";
        }

        if (req.Notes is { Length: > 500 })
        {
            errors["notes"] = "At most 500 characters.";
        }

        if (errors.Count > 0)
        {
            return VisionResult<SpectaclePrescriptionDto>.Fail(VisionProblems.Validation, "Check the highlighted fields.", errors);
        }

        if (await clinic.OpenPatientAsync(patientId, "spectacle-prescription", ct).ConfigureAwait(false) is not { } patient)
        {
            return VisionResult<SpectaclePrescriptionDto>.Fail(VisionProblems.NotFound, "Patient not found.");
        }

        if (patient.MergedIntoId is not null)
        {
            return VisionResult<SpectaclePrescriptionDto>.Fail(ClinicProblems.PatientMerged, "This record was merged into another patient record. Open that record to add anything new.");
        }

        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        var exam = await db.Exams.AsNoTracking().SingleOrDefaultAsync(e => e.Id == req.ExamId && group.Contains(e.PatientId), ct).ConfigureAwait(false);
        if (exam is null)
        {
            return VisionResult<SpectaclePrescriptionDto>.Fail(VisionProblems.Validation, "The examination does not belong to this patient.");
        }

        if (await db.Exams.AnyAsync(e => e.CorrectsExamId == exam.Id, ct).ConfigureAwait(false))
        {
            return VisionResult<SpectaclePrescriptionDto>.Fail(VisionProblems.Conflict, "This examination was corrected. Write the prescription from the correcting examination.");
        }

        var eyes = await db.Measurements.AsNoTracking().Where(m => m.ExamId == exam.Id).ToListAsync(ct).ConfigureAwait(false);
        var right = eyes.SingleOrDefault(m => m.Eye == Eyes.Right);
        var left = eyes.SingleOrDefault(m => m.Eye == Eyes.Left);
        static bool HasPower(EyeMeasurement? m) => m is not null && (m.Sphere is not null || m.Cylinder is not null);
        if (contacts)
        {
            // Contact lenses are fitted from an examination of the eye; the powers are the prescriber's own.
        }
        else if (!HasPower(right) && !HasPower(left))
        {
            return VisionResult<SpectaclePrescriptionDto>.Fail(VisionProblems.Validation, "The examination has no refraction. Record sphere or cylinder for at least one eye first.");
        }

        if (!contacts && req.LensType is LensTypes.Bifocal or LensTypes.Progressive && new[] { right, left }.Any(m => HasPower(m) && m!.AddPower is null))
        {
            return VisionResult<SpectaclePrescriptionDto>.Fail(VisionProblems.Validation, "Bifocal and progressive lenses need a near addition (Add) for each eye with a power. Record it in the examination first.");
        }

        var now = clock.GetUtcNow();
        if (!HealthOsClaims.CanSignElectronically(user, now))
        {
            return VisionResult<SpectaclePrescriptionDto>.Fail(ReauthenticationRequired, "Signing requires you to sign in again with multi-factor authentication (within the last 5 minutes).");
        }

        if (string.IsNullOrWhiteSpace(req.SignatureMeaning) || req.SignatureMeaning.Length > 200)
        {
            return VisionResult<SpectaclePrescriptionDto>.Fail(SignatureMeaningRequired, "State what your signature means, e.g. \"Prescribed\".");
        }

        var months = (int)(await settings.GetAsync(ValidMonthsSetting, null, ct).ConfigureAwait(false)).Value.GetDecimal();
        var me = ctx.UserId!.Value;
        var rx = new SpectaclePrescription
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PatientId = patientId, ExamId = exam.Id, Number = "", LensType = req.LensType!, Usage = req.Usage!,
            PdMm = req.PupillaryDistanceMm, Notes = string.IsNullOrWhiteSpace(req.Notes) ? null : req.Notes.Trim(),
            RightSphere = contacts ? req.Right?.Sphere : right?.Sphere, RightCylinder = contacts ? NoZero(req.Right?.Cylinder) : right?.Cylinder,
            RightAxis = contacts ? (NoZero(req.Right?.Cylinder) is null ? null : (short?)req.Right!.Axis) : right?.Axis, RightAdd = contacts ? req.Right?.Add : right?.AddPower,
            RightAcuity = right?.VisualAcuity,
            LeftSphere = contacts ? req.Left?.Sphere : left?.Sphere, LeftCylinder = contacts ? NoZero(req.Left?.Cylinder) : left?.Cylinder,
            LeftAxis = contacts ? (NoZero(req.Left?.Cylinder) is null ? null : (short?)req.Left!.Axis) : left?.Axis, LeftAdd = contacts ? req.Left?.Add : left?.AddPower,
            LeftAcuity = left?.VisualAcuity,
            Kind = kind, RightBaseCurve = contacts ? req.Right?.BaseCurve : null, RightDiameter = contacts ? req.Right?.Diameter : null,
            LeftBaseCurve = contacts ? req.Left?.BaseCurve : null, LeftDiameter = contacts ? req.Left?.Diameter : null,
            LensBrand = contacts && !string.IsNullOrWhiteSpace(req.LensBrand) ? req.LensBrand.Trim() : null, Replacement = contacts ? req.Replacement : null,
            ValidUntil = DateOnly.FromDateTime(now.UtcDateTime).AddMonths(Math.Clamp(months, 1, 36)), SignedAt = now, SignedBy = me,
            SignatureMeaning = req.SignatureMeaning.Trim(), ContentSha256 = "", SignatureSha256 = "",
        };
        rx.ContentSha256 = Sha256(JsonSerializer.Serialize(new
        {
            rx.ExamId, rx.Kind, rx.LensType, rx.Usage, rx.PdMm, rx.Notes, rx.RightSphere, rx.RightCylinder, rx.RightAxis, rx.RightAdd, rx.LeftSphere, rx.LeftCylinder, rx.LeftAxis, rx.LeftAdd,
            rx.RightBaseCurve, rx.RightDiameter, rx.LeftBaseCurve, rx.LeftDiameter, rx.LensBrand, rx.Replacement, rx.ValidUntil,
        }, Json));

        // Numbers run per clinic and year (SP-2026-0001); a clash with a simultaneous signing takes the next number.
        var year = now.UtcDateTime.Year;
        var prefix = contacts ? $"CL-{year}-" : $"SP-{year}-";
        for (var attempt = 0; ; attempt++)
        {
            var count = await db.Spectacles.CountAsync(s => s.Number.StartsWith(prefix), ct).ConfigureAwait(false);
            rx.Number = prefix + (count + 1 + attempt).ToString("0000", CultureInfo.InvariantCulture);
            rx.SignatureSha256 = Sha256(string.Join('|', rx.TenantId, rx.Id, rx.Number, me, now.ToString("O", CultureInfo.InvariantCulture), rx.SignatureMeaning, rx.ContentSha256));
            db.Spectacles.Add(rx);
            try
            {
                await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.vision.spectacles.signed", "patient", patientId.ToString(),
                    Details: new Dictionary<string, object?> { ["prescriptionId"] = rx.Id, ["number"] = rx.Number, ["kind"] = rx.Kind, ["examId"] = exam.Id, ["signatureSha256"] = rx.SignatureSha256 }), ct).ConfigureAwait(false);
                break;
            }
            catch (DbUpdateException ex) when (attempt < 3 && ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.ChangeTracker.Clear();
            }
        }

        return VisionResult<SpectaclePrescriptionDto>.Ok(Dto(rx, await NameAsync(me, ct).ConfigureAwait(false)));
    }

    public async Task<VisionResult<SpectaclePrescriptionDto>> VoidAsync(Guid patientId, Guid id, VoidSpectacleRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Length > 500)
        {
            return VisionResult<SpectaclePrescriptionDto>.Fail(VisionProblems.Validation, "Give the reason for voiding (up to 500 characters).");
        }

        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (await db.Spectacles.SingleOrDefaultAsync(s => s.Id == id && group.Contains(s.PatientId), ct).ConfigureAwait(false) is not { } rx)
        {
            return VisionResult<SpectaclePrescriptionDto>.Fail(VisionProblems.NotFound, "Spectacle prescription not found.");
        }

        if (rx.Status == "voided")
        {
            return VisionResult<SpectaclePrescriptionDto>.Fail(VisionProblems.Conflict, "This prescription is already void.");
        }

        rx.Status = "voided";
        rx.VoidReason = req.Reason.Trim();
        rx.VoidedAt = clock.GetUtcNow();
        rx.VoidedBy = ctx.UserId!.Value;
        await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.vision.spectacles.voided", "patient", rx.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["prescriptionId"] = rx.Id, ["number"] = rx.Number }), ct).ConfigureAwait(false);
        return VisionResult<SpectaclePrescriptionDto>.Ok(Dto(rx, await NameAsync(rx.SignedBy, ct).ConfigureAwait(false)));
    }

    /// <summary>The patient's spectacle prescriptions, newest first (records merged into the patient included).</summary>
    public async Task<IReadOnlyList<SpectaclePrescriptionDto>> ListAsync(IReadOnlyList<Guid> patientIds, CancellationToken ct)
    {
        var list = await db.Spectacles.AsNoTracking().Where(s => patientIds.Contains(s.PatientId)).OrderByDescending(s => s.SignedAt).ToListAsync(ct).ConfigureAwait(false);
        var result = new List<SpectaclePrescriptionDto>();
        foreach (var s in list)
        {
            result.Add(Dto(s, await NameAsync(s.SignedBy, ct).ConfigureAwait(false)));
        }

        return result;
    }

    public async Task<VisionResult<SpectaclePdf>> PdfAsync(Guid patientId, Guid id, CancellationToken ct)
    {
        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (await db.Spectacles.SingleOrDefaultAsync(s => s.Id == id && group.Contains(s.PatientId), ct).ConfigureAwait(false) is not { } rx
            || await clinic.OpenPatientAsync(rx.PatientId, "spectacle-prescription-print", ct).ConfigureAwait(false) is not { } patient)
        {
            return VisionResult<SpectaclePdf>.Fail(VisionProblems.NotFound, "Spectacle prescription not found.");
        }

        var (p, logo) = await brand.GetAsync(ct).ConfigureAwait(false);
        var cityLine = string.Join(" ", new[] { string.Join(", ", new[] { p.City, p.State }.Where(s => !string.IsNullOrWhiteSpace(s))), p.PostalCode }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        var address = new[] { p.AddressLine1, p.AddressLine2, cityLine }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList();
        var printBrand = new PrintBrand(p.DisplayName, address, p.Phone, p.Email, p.Website, p.TaxIdLabel, p.TaxId, p.RegistrationNumber, logo, p.BrandColor, p.DocumentFooter);

        var practitioner = await clinic.PractitionerForUserAsync(rx.SignedBy, ct).ConfigureAwait(false);
        var signer = practitioner?.DisplayName ?? await NameAsync(rx.SignedBy, ct).ConfigureAwait(false) ?? "Prescriber";
        var qualification = practitioner is null ? null
            : practitioner.RegistrationNumber is null ? practitioner.Specialty : $"{practitioner.Specialty}, reg. no. {practitioner.RegistrationNumber}";
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var age = today.Year - patient.DateOfBirth.Year - (today < patient.DateOfBirth.AddYears(today.Year - patient.DateOfBirth.Year) ? 1 : 0);

        var blocks = new List<PrintBlock>();
        if (rx.Status == "voided")
        {
            blocks.Add(new ParagraphBlock($"VOID — {rx.VoidReason}. Do not dispense."));
        }

        blocks.Add(new FactsBlock([("Patient", patient.DisplayName), ("Patient ID", patient.Mrn), ("Age / sex", $"{age} y / {patient.Sex}"),
            ("Date", PdfRenderer.Local(rx.SignedAt, p.TimeZone)), ("Valid until", rx.ValidUntil.ToString("d MMM yyyy", CultureInfo.InvariantCulture)),
            ("Lenses", rx.Kind == PrescriptionKinds.ContactLenses
                ? $"{Label(rx.LensType)}, {Label(rx.Usage)}, replaced {Label(rx.Replacement!)}{(rx.LensBrand is { } lensBrand ? $" · {lensBrand}" : "")}"
                : $"{Label(rx.LensType)}, {Label(rx.Usage)}")]));
        var title = rx.Kind == PrescriptionKinds.ContactLenses ? "Contact lens prescription" : "Spectacle prescription";
        blocks.Add(new HeadingBlock(title));
        if (rx.Kind == PrescriptionKinds.ContactLenses)
        {
            blocks.Add(new TableBlock(
                [new TableColumn("Eye", 1.4), new TableColumn("Sphere", 1.1, Align.Right), new TableColumn("Cylinder", 1.1, Align.Right), new TableColumn("Axis", 0.9, Align.Right),
                 new TableColumn("Add", 0.9, Align.Right), new TableColumn("Base curve", 1.1, Align.Right), new TableColumn("Diameter", 1.1, Align.Right)],
                [
                    ["Right (OD)", Power(rx.RightSphere), Power(rx.RightCylinder), Axis(rx.RightAxis), Power(rx.RightAdd), Mm(rx.RightBaseCurve), Mm(rx.RightDiameter)],
                    ["Left (OS)", Power(rx.LeftSphere), Power(rx.LeftCylinder), Axis(rx.LeftAxis), Power(rx.LeftAdd), Mm(rx.LeftBaseCurve), Mm(rx.LeftDiameter)],
                ]));
        }
        else
        {
        blocks.Add(new TableBlock(
            [new TableColumn("Eye", 1.6), new TableColumn("Sphere", 1.2, Align.Right), new TableColumn("Cylinder", 1.2, Align.Right), new TableColumn("Axis", 1, Align.Right),
             new TableColumn("Add", 1, Align.Right), new TableColumn("Visual acuity", 1.4, Align.Center)],
            [
                ["Right (OD)", Power(rx.RightSphere), Power(rx.RightCylinder), Axis(rx.RightAxis), Power(rx.RightAdd), rx.RightAcuity ?? "—"],
                ["Left (OS)", Power(rx.LeftSphere), Power(rx.LeftCylinder), Axis(rx.LeftAxis), Power(rx.LeftAdd), rx.LeftAcuity ?? "—"],
            ]));
        }

        if (rx.PdMm is { } pd)
        {
            blocks.Add(new ParagraphBlock($"Pupillary distance: {pd.ToString("0.0", CultureInfo.InvariantCulture)} mm"));
        }

        if (rx.Notes is { } notes)
        {
            blocks.Add(new HeadingBlock("Notes"));
            blocks.Add(new ParagraphBlock(notes));
        }

        blocks.Add(new ParagraphBlock(rx.Kind == PrescriptionKinds.ContactLenses
            ? "Powers in dioptres (D), base curve and diameter in mm, as written by the prescriber. Follow the wearing and replacement schedule and the lens care instructions; remove the lenses and seek care at once if an eye becomes red or painful or your vision changes."
            : "Powers in dioptres (D), minus-cylinder or plus-cylinder as written by the prescriber. Have your eyes checked again before the date above, or sooner if your vision changes.", Muted: true));
        var signatureImage = practitioner is null ? null : await clinic.PractitionerSignatureImageAsync(practitioner.Id, ct).ConfigureAwait(false);
        blocks.Add(new SignatureBlock(signer, qualification, rx.SignedAt, rx.SignatureMeaning, rx.SignatureSha256, signatureImage));

        var paper = (await settings.GetAsync("clinicos.documents.paperSize", null, ct).ConfigureAwait(false)).Value.GetString() == "A5" ? PaperSize.A5 : PaperSize.A4;
        var banner = options.Value.Banner;
        if (rx.CoreDocumentId is not null)
        {
            banner = string.IsNullOrWhiteSpace(banner) ? "DUPLICATE COPY" : banner + " · DUPLICATE COPY";
        }

        var doc = new PrintDocument(title, rx.Number, printBrand, blocks, paper, string.IsNullOrWhiteSpace(banner) ? null : banner, p.TimeZone);
        var rendered = renderer.Render(doc);
        if (rendered.Pdf is not { } pdf)
        {
            return VisionResult<SpectaclePdf>.Fail(VisionProblems.Validation, rendered.Problem ?? "The document could not be produced.");
        }

        var fileName = $"{rx.Number}.pdf";
        var details = new Dictionary<string, object?> { ["kind"] = "spectacle-prescription", ["subjectId"] = rx.Id };
        if (rx.CoreDocumentId is not null)
        {
            await db.AppendAuditAsync(new AuditRecord("specialty.vision.document.reprinted", "patient", rx.PatientId.ToString(), Details: details), ct).ConfigureAwait(false);
            return VisionResult<SpectaclePdf>.Ok(new SpectaclePdf(pdf, fileName, false));
        }

        UploadResult stored;
        await using (var content = new MemoryStream(pdf))
        {
            stored = await store.CreateAsync($"{title} {rx.Number}", DocumentClassification.Phi, fileName, content, ct).ConfigureAwait(false);
        }

        if (stored.Document is not { } coreDoc)
        {
            return VisionResult<SpectaclePdf>.Fail(VisionProblems.Conflict, stored.Problem ?? "The original could not be archived.");
        }

        rx.CoreDocumentId = coreDoc.Id;
        rx.DocumentSha256 = coreDoc.Versions[0].Sha256;
        details["coreDocumentId"] = coreDoc.Id;
        details["sha256"] = rx.DocumentSha256;
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.vision.document.issued", "patient", rx.PatientId.ToString(), Details: details), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.CheckViolation })
        {
            // Two first prints at the same moment: the other one is the original; this one is a copy.
            db.ChangeTracker.Clear();
            return await PdfAsync(patientId, id, ct).ConfigureAwait(false);
        }

        return VisionResult<SpectaclePdf>.Ok(new SpectaclePdf(pdf, fileName, true));
    }

    public const string ReauthenticationRequired = "REAUTH_REQUIRED";
    public const string SignatureMeaningRequired = "SIGNATURE_MEANING_REQUIRED";

    internal static SpectaclePrescriptionDto Dto(SpectaclePrescription s, string? signedByName) =>
        new(s.Id, s.Number, s.ExamId, s.LensType, s.Usage, s.PdMm, s.Notes,
            s.RightSphere is null && s.RightCylinder is null ? null : new LensDto(s.RightSphere, s.RightCylinder, s.RightAxis, s.RightAdd, s.RightAcuity, s.RightBaseCurve, s.RightDiameter),
            s.LeftSphere is null && s.LeftCylinder is null ? null : new LensDto(s.LeftSphere, s.LeftCylinder, s.LeftAxis, s.LeftAdd, s.LeftAcuity, s.LeftBaseCurve, s.LeftDiameter),
            s.ValidUntil, s.SignedAt, signedByName, s.SignatureMeaning, s.Status, s.VoidReason, s.VoidedAt, s.Kind, s.LensBrand, s.Replacement);

    private static decimal? NoZero(decimal? d) => d is 0 ? null : d;

    private static void ValidateContacts(SpectacleRequest req, Dictionary<string, string> errors)
    {
        if (req.LensType is null || !ContactLensTypes.All.Contains(req.LensType))
        {
            errors["lensType"] = "Choose soft, soft toric or rigid lenses.";
        }

        if (req.Usage is null || !ContactLensTypes.Wear.Contains(req.Usage))
        {
            errors["usage"] = "Choose daily wear or extended wear.";
        }

        if (req.Replacement is null || !ContactLensTypes.Replacements.Contains(req.Replacement))
        {
            errors["replacement"] = "Choose how often the lenses are replaced.";
        }

        if (req.LensBrand is { Length: > 100 })
        {
            errors["lensBrand"] = "At most 100 characters.";
        }

        if (req.PupillaryDistanceMm is not null)
        {
            errors["pupillaryDistanceMm"] = "Pupillary distance is for spectacles only.";
        }

        var any = false;
        foreach (var (side, eye) in new[] { ("right", req.Right), ("left", req.Left) })
        {
            if (eye is null || (eye.Sphere is null && eye.Cylinder is null))
            {
                continue;
            }

            any = true;
            foreach (var (field, message) in VisionService.Refraction(new EyeEntry(side, null, eye.Sphere, eye.Cylinder, eye.Axis, eye.Add)))
            {
                errors[$"{side}.{field}"] = message;
            }

            if (eye.BaseCurve is not { } bc || bc < 6.5m || bc > 10m || bc * 10 % 1 != 0)
            {
                errors[$"{side}.baseCurve"] = "Base curve 6.5–10.0 mm, in 0.1 mm steps.";
            }

            if (eye.Diameter is not { } dia || dia < 8m || dia > 16m || dia * 10 % 1 != 0)
            {
                errors[$"{side}.diameter"] = "Diameter 8.0–16.0 mm, in 0.1 mm steps.";
            }
        }

        if (!any)
        {
            errors["right"] = "Give the lens power for at least one eye.";
        }
    }

    private async Task<string?> NameAsync(Guid userId, CancellationToken ct) =>
        (await members.FindActiveMemberAsync(userId, ct).ConfigureAwait(false))?.DisplayName;

    private static string Power(decimal? d) => d is { } v ? (v > 0 ? "+" : "") + v.ToString("0.00", CultureInfo.InvariantCulture) : "—";

    private static string Mm(decimal? d) => d is { } v ? v.ToString("0.0", CultureInfo.InvariantCulture) : "—";

    private static string Axis(short? a) => a is { } v ? v.ToString(CultureInfo.InvariantCulture) + "°" : "—";

    private static string Label(string code) => code switch
    {
        LensTypes.SingleVision => "single vision",
        LensUsages.Constant => "constant wear",
        LensUsages.Distance => "for distance",
        LensUsages.Near => "for near",
        "soft-toric" => "soft toric",
        "rigid" => "rigid gas-permeable",
        "daily-wear" => "daily wear",
        "extended-wear" => "extended wear",
        "two-weekly" => "every two weeks",
        _ => code,
    };

    private static string Sha256(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
}
