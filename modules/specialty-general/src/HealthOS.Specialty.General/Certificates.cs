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
using HealthOS.Specialty.General.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace HealthOS.Specialty.General;

/// <summary>
/// A medical certificate as the doctor writes it. Sick leave: unfit from–to (at most 90 days). Fitness: fit from a date, for
/// resuming duties or a stated purpose. General: the doctor's own words. The condition is optional (patients may not want it shown).
/// </summary>
public sealed record CertificateRequest(
    string? Kind, Guid? EncounterId, DateOnly? ExaminedOn, DateOnly? FromDate, DateOnly? ToDate, string? Condition, string? Purpose, string? Body, string? Remarks,
    string? SignatureMeaning);

public sealed record VoidCertificateRequest(string? Reason);

public sealed record CertificatePdf(byte[] Bytes, string FileName, bool Original);

/// <summary>
/// Medical certificates (sick leave, fitness, or in the doctor's own words), signed by a member allowed to sign them with a
/// fresh multi-factor sign-in and a stated meaning. A signed certificate is final (the database refuses changes); a mistake
/// is voided with a reason and a new one issued. The first PDF is the original, archived in core.documents as PHI; later
/// prints say "DUPLICATE COPY". Numbers run per clinic and year (MC-2026-0001).
/// </summary>
public sealed class CertificateService(
    GeneralDbContext db, IClinicRecords clinic, IMemberDirectory members, IBrandProfileProvider brand, IDocumentStore store, IPdfRenderer renderer,
    ISettingsReader settings, IOptions<DocumentOptions> options, IRequestContext ctx, TimeProvider clock)
{
    public const string SignPermission = "specialty.general.certificates.sign";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<GeneralResult<CertificateDto>> SignAsync(Guid patientId, CertificateRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var errors = Validate(req, today);
        if (errors.Count > 0)
        {
            return GeneralResult<CertificateDto>.Fail(GeneralProblems.Validation, "Check the highlighted fields.", errors);
        }

        if (await clinic.OpenPatientAsync(patientId, "medical-certificate", ct).ConfigureAwait(false) is not { } patient)
        {
            return GeneralResult<CertificateDto>.Fail(GeneralProblems.NotFound, "Patient not found.");
        }

        if (patient.MergedIntoId is not null)
        {
            return GeneralResult<CertificateDto>.Fail(ClinicProblems.PatientMerged, "This record was merged into another patient record. Open that record to add anything new.");
        }

        if (req.EncounterId is { } eid && (await clinic.GetEncounterAsync(eid, ct).ConfigureAwait(false))?.PatientId != patientId)
        {
            return GeneralResult<CertificateDto>.Fail(GeneralProblems.Validation, "The visit does not belong to this patient.");
        }

        if (!HealthOsClaims.CanSignElectronically(user, now))
        {
            return GeneralResult<CertificateDto>.Fail(GeneralProblems.ReauthenticationRequired, "Signing requires you to sign in again with multi-factor authentication (within the last 5 minutes).");
        }

        if (string.IsNullOrWhiteSpace(req.SignatureMeaning) || req.SignatureMeaning.Length > 200)
        {
            return GeneralResult<CertificateDto>.Fail(GeneralProblems.SignatureMeaningRequired, "State what your signature means, e.g. \"Certified\".");
        }

        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        var me = ctx.UserId!.Value;
        var kind = req.Kind!;
        var c = new MedicalCertificate
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PatientId = patientId, EncounterId = req.EncounterId, Number = "", Kind = kind,
            ExaminedOn = req.ExaminedOn ?? today, FromDate = kind == CertificateKinds.General ? null : req.FromDate,
            ToDate = kind == CertificateKinds.SickLeave ? req.ToDate : null, Condition = kind == CertificateKinds.General ? null : Clean(req.Condition),
            Purpose = kind == CertificateKinds.Fitness ? Clean(req.Purpose) : null, Body = kind == CertificateKinds.General ? Clean(req.Body) : null,
            Remarks = Clean(req.Remarks), SignedAt = now, SignedBy = me, SignatureMeaning = req.SignatureMeaning.Trim(), ContentSha256 = "", SignatureSha256 = "",
        };
        c.ContentSha256 = Sha256(JsonSerializer.Serialize(new { c.PatientId, c.Kind, c.ExaminedOn, c.FromDate, c.ToDate, c.Condition, c.Purpose, c.Body, c.Remarks }, Json));

        var prefix = $"MC-{now.UtcDateTime.Year}-";
        for (var attempt = 0; ; attempt++)
        {
            var count = await db.Certificates.CountAsync(x => x.Number.StartsWith(prefix), ct).ConfigureAwait(false);
            c.Number = prefix + (count + 1 + attempt).ToString("0000", CultureInfo.InvariantCulture);
            c.SignatureSha256 = Sha256(string.Join('|', c.TenantId, c.Id, c.Number, me, now.ToString("O", CultureInfo.InvariantCulture), c.SignatureMeaning, c.ContentSha256));
            db.Certificates.Add(c);
            try
            {
                await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.general.certificate.signed", "patient", patientId.ToString(),
                    Details: new Dictionary<string, object?> { ["certificateId"] = c.Id, ["number"] = c.Number, ["kind"] = c.Kind, ["signatureSha256"] = c.SignatureSha256 }), ct).ConfigureAwait(false);
                break;
            }
            catch (DbUpdateException ex) when (attempt < 3 && ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.ChangeTracker.Clear();
            }
        }

        return GeneralResult<CertificateDto>.Ok(Dto(c, await NameAsync(me, ct).ConfigureAwait(false)));
    }

    internal static Dictionary<string, string> Validate(CertificateRequest req, DateOnly today)
    {
        var e = new Dictionary<string, string>(StringComparer.Ordinal);
        if (req.Kind is null || !CertificateKinds.All.Contains(req.Kind))
        {
            e["kind"] = "Choose sick leave, fitness or a certificate in your own words.";
            return e;
        }

        if (req.ExaminedOn is { } examined && (examined > today || examined < today.AddDays(-30)))
        {
            e["examinedOn"] = "The examination date: today or up to 30 days ago.";
        }

        var examinedOn = req.ExaminedOn ?? today;
        switch (req.Kind)
        {
            case CertificateKinds.SickLeave:
                if (req.FromDate is not { } from)
                {
                    e["fromDate"] = "The first day the patient is unfit.";
                }
                else if (from < examinedOn.AddDays(-30) || from > examinedOn.AddDays(30))
                {
                    e["fromDate"] = "Within 30 days of the examination.";
                }

                if (req.ToDate is not { } to)
                {
                    e["toDate"] = "The last day the patient is unfit.";
                }
                else if (req.FromDate is { } f && (to < f || to.DayNumber - f.DayNumber >= 90))
                {
                    e["toDate"] = "On or after the first day, and at most 90 days in all.";
                }

                break;
            case CertificateKinds.Fitness:
                if (req.FromDate is not { } fitFrom)
                {
                    e["fromDate"] = "The date from which the patient is fit.";
                }
                else if (fitFrom < examinedOn.AddDays(-30) || fitFrom > examinedOn.AddDays(30))
                {
                    e["fromDate"] = "Within 30 days of the examination.";
                }

                if (req.Purpose is { Length: > 200 })
                {
                    e["purpose"] = "At most 200 characters.";
                }

                break;
            default:
                if (string.IsNullOrWhiteSpace(req.Body) || req.Body.Length > 2000)
                {
                    e["body"] = "Write the certificate (up to 2,000 characters).";
                }

                break;
        }

        if (req.Condition is { Length: > 300 })
        {
            e["condition"] = "At most 300 characters.";
        }

        if (req.Remarks is { Length: > 500 })
        {
            e["remarks"] = "At most 500 characters.";
        }

        return e;
    }

    public async Task<GeneralResult<CertificateDto>> VoidAsync(Guid patientId, Guid id, VoidCertificateRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Length > 500)
        {
            return GeneralResult<CertificateDto>.Fail(GeneralProblems.Validation, "Give the reason for voiding (up to 500 characters).");
        }

        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (await db.Certificates.SingleOrDefaultAsync(x => x.Id == id && group.Contains(x.PatientId), ct).ConfigureAwait(false) is not { } c)
        {
            return GeneralResult<CertificateDto>.Fail(GeneralProblems.NotFound, "Certificate not found.");
        }

        if (c.Status == "voided")
        {
            return GeneralResult<CertificateDto>.Fail(GeneralProblems.Conflict, "This certificate is already void.");
        }

        c.Status = "voided";
        c.VoidReason = req.Reason.Trim();
        c.VoidedAt = clock.GetUtcNow();
        c.VoidedBy = ctx.UserId!.Value;
        await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.general.certificate.voided", "patient", c.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["certificateId"] = c.Id, ["number"] = c.Number }), ct).ConfigureAwait(false);
        return GeneralResult<CertificateDto>.Ok(Dto(c, await NameAsync(c.SignedBy, ct).ConfigureAwait(false)));
    }

    /// <summary>The patient's certificates, newest first (records merged into the patient included).</summary>
    public async Task<IReadOnlyList<CertificateDto>> ListAsync(IReadOnlyList<Guid> patientIds, CancellationToken ct)
    {
        var list = await db.Certificates.AsNoTracking().Where(x => patientIds.Contains(x.PatientId)).OrderByDescending(x => x.SignedAt).ToListAsync(ct).ConfigureAwait(false);
        var result = new List<CertificateDto>();
        foreach (var c in list)
        {
            result.Add(Dto(c, await NameAsync(c.SignedBy, ct).ConfigureAwait(false)));
        }

        return result;
    }

    /// <summary>The clinic's certificate register: certificates signed in the last <paramref name="days"/> days, newest first, with patient names.</summary>
    public async Task<IReadOnlyList<CertificateDto>> RecentAsync(int days, CancellationToken ct)
    {
        var since = clock.GetUtcNow().AddDays(-Math.Clamp(days, 1, 366));
        var list = await db.Certificates.AsNoTracking().Where(x => x.SignedAt >= since).OrderByDescending(x => x.SignedAt).Take(500).ToListAsync(ct).ConfigureAwait(false);
        var patients = await clinic.DescribePatientsAsync(list.Select(x => x.PatientId).Distinct().ToList(), ct).ConfigureAwait(false);
        var result = new List<CertificateDto>();
        foreach (var c in list)
        {
            var p = patients.GetValueOrDefault(c.PatientId);
            result.Add(Dto(c, await NameAsync(c.SignedBy, ct).ConfigureAwait(false)) with { PatientName = p?.DisplayName, Mrn = p?.Mrn });
        }

        return result;
    }

    public async Task<GeneralResult<CertificatePdf>> PdfAsync(Guid patientId, Guid id, CancellationToken ct)
    {
        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (await db.Certificates.SingleOrDefaultAsync(x => x.Id == id && group.Contains(x.PatientId), ct).ConfigureAwait(false) is not { } c
            || await clinic.OpenPatientAsync(c.PatientId, "medical-certificate-print", ct).ConfigureAwait(false) is not { } patient)
        {
            return GeneralResult<CertificatePdf>.Fail(GeneralProblems.NotFound, "Certificate not found.");
        }

        var (p, logo) = await brand.GetAsync(ct).ConfigureAwait(false);
        var cityLine = string.Join(" ", new[] { string.Join(", ", new[] { p.City, p.State }.Where(s => !string.IsNullOrWhiteSpace(s))), p.PostalCode }
            .Where(s => !string.IsNullOrWhiteSpace(s)));
        var address = new[] { p.AddressLine1, p.AddressLine2, cityLine }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!).ToList();
        var printBrand = new PrintBrand(p.DisplayName, address, p.Phone, p.Email, p.Website, p.TaxIdLabel, p.TaxId, p.RegistrationNumber, logo, p.BrandColor, p.DocumentFooter);

        var practitioner = await clinic.PractitionerForUserAsync(c.SignedBy, ct).ConfigureAwait(false);
        var signer = practitioner?.DisplayName ?? await NameAsync(c.SignedBy, ct).ConfigureAwait(false) ?? "Doctor";
        var qualification = practitioner is null ? null
            : practitioner.RegistrationNumber is null ? practitioner.Specialty : $"{practitioner.Specialty}, reg. no. {practitioner.RegistrationNumber}";
        var age = VitalsService.AgeOn(patient.DateOfBirth, c.ExaminedOn);

        var blocks = new List<PrintBlock>();
        if (c.Status == "voided")
        {
            blocks.Add(new ParagraphBlock($"VOID — {c.VoidReason}. This certificate is not valid."));
        }

        blocks.Add(new FactsBlock([("Patient", patient.DisplayName), ("Patient ID", patient.Mrn), ("Age / sex", $"{age} y / {patient.Sex}"),
            ("Examined on", Day(c.ExaminedOn)), ("Issued", PdfRenderer.Local(c.SignedAt, p.TimeZone))]));
        var title = c.Kind switch { CertificateKinds.SickLeave => "Medical certificate (sick leave)", CertificateKinds.Fitness => "Medical fitness certificate", _ => "Medical certificate" };
        blocks.Add(new HeadingBlock(title));
        foreach (var paragraph in Wording(c, patient.DisplayName))
        {
            blocks.Add(new ParagraphBlock(paragraph));
        }

        if (c.Remarks is { } remarks)
        {
            blocks.Add(new HeadingBlock("Remarks"));
            blocks.Add(new ParagraphBlock(remarks));
        }

        var signatureImage = practitioner is null ? null : await clinic.PractitionerSignatureImageAsync(practitioner.Id, ct).ConfigureAwait(false);
        blocks.Add(new SignatureBlock(signer, qualification, c.SignedAt, c.SignatureMeaning, c.SignatureSha256, signatureImage));
        blocks.Add(new ParagraphBlock($"Certificate number {c.Number}. The clinic can confirm whether this certificate is valid.", Muted: true));

        var paper = (await settings.GetAsync("clinicos.documents.paperSize", null, ct).ConfigureAwait(false)).Value.GetString() == "A5" ? PaperSize.A5 : PaperSize.A4;
        var banner = options.Value.Banner;
        if (c.CoreDocumentId is not null)
        {
            banner = string.IsNullOrWhiteSpace(banner) ? "DUPLICATE COPY" : banner + " · DUPLICATE COPY";
        }

        var rendered = renderer.Render(new PrintDocument(title, c.Number, printBrand, blocks, paper, string.IsNullOrWhiteSpace(banner) ? null : banner, p.TimeZone));
        if (rendered.Pdf is not { } pdf)
        {
            return GeneralResult<CertificatePdf>.Fail(GeneralProblems.Validation, rendered.Problem ?? "The document could not be produced.");
        }

        var fileName = $"{c.Number}.pdf";
        var details = new Dictionary<string, object?> { ["kind"] = "medical-certificate", ["subjectId"] = c.Id };
        if (c.CoreDocumentId is not null)
        {
            await db.AppendAuditAsync(new AuditRecord("specialty.general.document.reprinted", "patient", c.PatientId.ToString(), Details: details), ct).ConfigureAwait(false);
            return GeneralResult<CertificatePdf>.Ok(new CertificatePdf(pdf, fileName, false));
        }

        UploadResult stored;
        await using (var content = new MemoryStream(pdf))
        {
            stored = await store.CreateAsync($"{title} {c.Number}", DocumentClassification.Phi, fileName, content, ct).ConfigureAwait(false);
        }

        if (stored.Document is not { } coreDoc)
        {
            return GeneralResult<CertificatePdf>.Fail(GeneralProblems.Conflict, stored.Problem ?? "The original could not be archived.");
        }

        c.CoreDocumentId = coreDoc.Id;
        c.DocumentSha256 = coreDoc.Versions[0].Sha256;
        details["coreDocumentId"] = coreDoc.Id;
        details["sha256"] = c.DocumentSha256;
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.general.document.issued", "patient", c.PatientId.ToString(), Details: details), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.CheckViolation })
        {
            // Two first prints at the same moment: the other one is the original; this one is a copy.
            db.ChangeTracker.Clear();
            return await PdfAsync(patientId, id, ct).ConfigureAwait(false);
        }

        return GeneralResult<CertificatePdf>.Ok(new CertificatePdf(pdf, fileName, true));
    }

    /// <summary>The certificate's statement, in the doctor's voice.</summary>
    internal static IReadOnlyList<string> Wording(MedicalCertificate c, string patientName)
    {
        var lines = new List<string> { $"This is to certify that I examined {patientName} on {Day(c.ExaminedOn)}." };
        var because = c.Condition is { } condition ? $", on account of {condition}" : "";
        switch (c.Kind)
        {
            case CertificateKinds.SickLeave:
                var days = c.ToDate!.Value.DayNumber - c.FromDate!.Value.DayNumber + 1;
                lines.Add(c.FromDate == c.ToDate
                    ? $"In my opinion, {patientName} was unfit to attend work or studies on {Day(c.FromDate.Value)}{because}."
                    : $"In my opinion, {patientName} is unfit to attend work or studies from {Day(c.FromDate.Value)} to {Day(c.ToDate.Value)}, both days included ({days} days){because}.");
                break;
            case CertificateKinds.Fitness:
                lines.Add(c.Purpose is { } purpose
                    ? $"In my opinion, {patientName} is medically fit for {purpose} from {Day(c.FromDate!.Value)}."
                    : $"In my opinion, {patientName} is fit to resume normal duties from {Day(c.FromDate!.Value)}{(c.Condition is null ? "" : $", having recovered from {c.Condition}")}.");
                break;
            default:
                lines.Add(c.Body!);
                break;
        }

        return lines;
    }

    internal static CertificateDto Dto(MedicalCertificate c, string? signedByName) =>
        new(c.Id, c.PatientId, c.Number, c.Kind, c.ExaminedOn, c.FromDate, c.ToDate,
            c.FromDate is { } f && c.ToDate is { } t ? t.DayNumber - f.DayNumber + 1 : null, c.Condition, c.Purpose, c.Body, c.Remarks, c.SignedAt, signedByName,
            c.SignatureMeaning, c.Status, c.VoidReason, c.VoidedAt);

    private async Task<string?> NameAsync(Guid userId, CancellationToken ct) =>
        (await members.FindActiveMemberAsync(userId, ct).ConfigureAwait(false))?.DisplayName;

    private static string Day(DateOnly d) => d.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    private static string Sha256(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
}
