using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Documents.Contracts;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using HealthOS.Specialty.Dental.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Specialty.Dental;

/// <summary>
/// Dental images: X-rays (IOPA, bitewing, OPG, CBCT), intra-/extra-oral photos and DICOM files, linked to a patient and
/// optionally a tooth. The file is stored immutably in core.documents (classified PHI, type confirmed from its content);
/// JPEG and PNG are shown in the browser, DICOM is kept and downloadable for imaging software. Mistakes are marked as
/// entered in error, never deleted. Every opening of an image is audited.
/// </summary>
public sealed class DentalImageService(DentalDbContext db, IClinicRecords clinic, IDocumentStore store, IMemberDirectory members, IRequestContext ctx, TimeProvider clock)
{
    public static readonly string[] Kinds = ["xray-iopa", "xray-bitewing", "xray-opg", "xray-cbct", "photo-intraoral", "photo-extraoral", "other"];
    private static readonly string[] Extensions = [".jpg", ".jpeg", ".png", ".dcm"];

    public async Task<DentalResult<DentalImageDto>> UploadAsync(Guid patientId, IFormFile? file, string? kind, int? tooth, DateOnly? takenOn, string? note, Guid? encounterId, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (file is null || file.Length == 0 || !Extensions.Contains(Path.GetExtension(file.FileName).ToLowerInvariant()))
        {
            return DentalResult<DentalImageDto>.Fail(DentalProblems.Validation, "Upload a JPEG or PNG image, or a DICOM (.dcm) file.");
        }

        if (!Kinds.Contains(kind) || (tooth is { } t && !DentalService.IsFdiTooth(t)) || note?.Length > 300 || (takenOn is { } d && (d > today || d < today.AddYears(-30))))
        {
            return DentalResult<DentalImageDto>.Fail(DentalProblems.Validation, $"Choose the kind ({string.Join(", ", Kinds)}), a valid FDI tooth if any, a date not in the future and a note of up to 300 characters.");
        }

        if (await clinic.OpenPatientAsync(patientId, "dental-image-upload", ct).ConfigureAwait(false) is not { } patient)
        {
            return DentalResult<DentalImageDto>.Fail(DentalProblems.NotFound, "Patient not found.");
        }

        if (patient.MergedIntoId is not null)
        {
            return DentalResult<DentalImageDto>.Fail(ClinicProblems.PatientMerged, "This record was merged into another patient record. Open that record to add anything new.");
        }

        if (encounterId is { } eid && (await clinic.GetEncounterAsync(eid, ct).ConfigureAwait(false))?.PatientId != patientId)
        {
            return DentalResult<DentalImageDto>.Fail(DentalProblems.Validation, "The encounter does not belong to this patient.");
        }

        if (!await clinic.HasTreatmentConsentAsync(patientId, ct).ConfigureAwait(false))
        {
            return DentalResult<DentalImageDto>.Fail(DentalProblems.ConsentRequired, "The patient's consent to treatment is not recorded.");
        }

        UploadResult stored;
        await using (var content = file.OpenReadStream())
        {
            var title = $"{patient.Mrn} dental {kind}{(tooth is { } tt ? $" tooth {tt}" : "")}";
            stored = await store.CreateAsync(title, DocumentClassification.Phi, Path.GetFileName(file.FileName), content, ct).ConfigureAwait(false);
        }

        if (stored.Document is not { } doc)
        {
            return DentalResult<DentalImageDto>.Fail(DentalProblems.Validation, stored.Problem ?? "The file could not be stored.");
        }

        var v = doc.Versions[0];
        var image = new DentalImage
        {
            Id = Guid.CreateVersion7(clock.GetUtcNow()), TenantId = ctx.TenantId!.Value, PatientId = patientId, EncounterId = encounterId, CoreDocumentId = doc.Id,
            Kind = kind!, Tooth = tooth is { } x ? (short)x : null, TakenOn = takenOn ?? today, Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
            FileName = v.FileName, ContentType = v.ContentType, SizeBytes = v.SizeBytes, UploadedAt = clock.GetUtcNow(), UploadedBy = ctx.UserId!.Value,
        };
        db.Images.Add(image);
        await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.dental.image.added", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["imageId"] = image.Id, ["kind"] = image.Kind, ["tooth"] = tooth, ["sha256"] = v.Sha256 }), ct).ConfigureAwait(false);
        return DentalResult<DentalImageDto>.Ok((await ListAsync(patientId, ct).ConfigureAwait(false)).Single(i => i.Id == image.Id));
    }

    public async Task<IReadOnlyList<DentalImageDto>> ListAsync(Guid patientId, CancellationToken ct)
    {
        var names = new Dictionary<Guid, string?>();
        var result = new List<DentalImageDto>();
        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        foreach (var i in await db.Images.AsNoTracking().Where(i => group.Contains(i.PatientId)).OrderByDescending(i => i.TakenOn).ThenByDescending(i => i.UploadedAt).ToListAsync(ct).ConfigureAwait(false))
        {
            if (!names.TryGetValue(i.UploadedBy, out var name))
            {
                names[i.UploadedBy] = name = (await members.FindActiveMemberAsync(i.UploadedBy, ct).ConfigureAwait(false))?.DisplayName;
            }

            result.Add(new DentalImageDto(i.Id, i.Kind, i.Tooth, i.TakenOn, i.Note, i.FileName, i.ContentType, i.SizeBytes, i.ContentType.StartsWith("image/", StringComparison.Ordinal),
                i.UploadedAt, name, i.EnteredInErrorAt is not null, i.ErrorReason));
        }

        return result;
    }

    /// <summary>Opens an image's file (audited). Null when not found.</summary>
    public async Task<(Stream Content, string ContentType, string FileName)?> OpenAsync(Guid patientId, Guid imageId, CancellationToken ct)
    {
        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (await db.Images.AsNoTracking().SingleOrDefaultAsync(i => i.Id == imageId && group.Contains(i.PatientId), ct).ConfigureAwait(false) is not { } image ||
            await store.OpenAsync(image.CoreDocumentId, null, ct).ConfigureAwait(false) is not { } opened)
        {
            return null;
        }

        await db.AppendAuditAsync(new AuditRecord("specialty.dental.image.viewed", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["imageId"] = imageId }), ct).ConfigureAwait(false);
        return (opened.Content, opened.Version.ContentType, opened.Version.FileName);
    }

    public async Task<DentalResult<IReadOnlyList<DentalImageDto>>> MarkInErrorAsync(Guid patientId, Guid imageId, EnteredInErrorRequest req, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Length > 300)
        {
            return DentalResult<IReadOnlyList<DentalImageDto>>.Fail(DentalProblems.Validation, "Give the reason (up to 300 characters).");
        }

        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (await db.Images.SingleOrDefaultAsync(i => i.Id == imageId && group.Contains(i.PatientId), ct).ConfigureAwait(false) is not { } image)
        {
            return DentalResult<IReadOnlyList<DentalImageDto>>.Fail(DentalProblems.NotFound, "Image not found.");
        }

        if (image.EnteredInErrorAt is not null)
        {
            return DentalResult<IReadOnlyList<DentalImageDto>>.Fail(DentalProblems.Conflict, "This image is already marked as entered in error.");
        }

        (image.EnteredInErrorAt, image.EnteredInErrorBy, image.ErrorReason) = (clock.GetUtcNow(), ctx.UserId!.Value, req.Reason.Trim());
        await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.dental.image.entered-in-error", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["imageId"] = imageId }), ct).ConfigureAwait(false);
        return DentalResult<IReadOnlyList<DentalImageDto>>.Ok(await ListAsync(patientId, ct).ConfigureAwait(false));
    }
}
