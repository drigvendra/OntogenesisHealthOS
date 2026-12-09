using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed class PatientPhoto
{
    public Guid PatientId { get; set; }
    public Guid TenantId { get; set; }
    public required byte[] Content { get; set; }
    public required string ContentType { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedBy { get; set; }
}

/// <summary>
/// One photo per patient for identification (taken with the camera at the front desk or uploaded). JPEG or PNG checked by
/// content, at most 512 KB (the browser shrinks camera pictures before upload). Viewing, replacing and removing are audited.
/// </summary>
public sealed class PatientPhotoService(ClinicDbContext db, PatientService patients, IRequestContext ctx, TimeProvider clock)
{
    public const int MaxBytes = 512 * 1024;

    public async Task<IResult> GetAsync(Guid patientId, CancellationToken ct)
    {
        if (await db.Set<PatientPhoto>().AsNoTracking().SingleOrDefaultAsync(p => p.PatientId == patientId, ct).ConfigureAwait(false) is not { } photo)
        {
            return Results.NotFound();
        }

        await db.AppendAuditAsync(new AuditRecord("clinicos.patient.photo.viewed", "patient", patientId.ToString()), ct).ConfigureAwait(false);
        return Results.File(photo.Content, photo.ContentType);
    }

    public async Task<IResult> SetAsync(Guid patientId, IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0 || file.Length > MaxBytes)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["Use a JPEG or PNG photo of at most 512 KB."] });
        }

        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct).ConfigureAwait(false);
        var bytes = ms.ToArray();
        var type = Sniff(bytes);
        if (type is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["The file is not a JPEG or PNG image."] });
        }

        if (await patients.OpenAsync(patientId, "patient-photo", ct).ConfigureAwait(false) is not { } patient)
        {
            return Results.NotFound();
        }

        if (patient.MergedIntoId is not null)
        {
            return Results.Problem(title: "This record was merged into another patient record. Add the photo there.", statusCode: StatusCodes.Status409Conflict);
        }

        var now = clock.GetUtcNow();
        var row = await db.Set<PatientPhoto>().SingleOrDefaultAsync(p => p.PatientId == patientId, ct).ConfigureAwait(false);
        if (row is null)
        {
            db.Set<PatientPhoto>().Add(new PatientPhoto { PatientId = patientId, TenantId = ctx.TenantId!.Value, Content = bytes, ContentType = type, UpdatedAt = now, UpdatedBy = ctx.UserId!.Value });
        }
        else
        {
            (row.Content, row.ContentType, row.UpdatedAt, row.UpdatedBy) = (bytes, type, now, ctx.UserId!.Value);
        }

        await db.SaveChangesWithAuditAsync(new AuditRecord(row is null ? "clinicos.patient.photo.added" : "clinicos.patient.photo.replaced", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["bytes"] = bytes.Length, ["type"] = type }), ct).ConfigureAwait(false);
        return Results.Ok(new { updatedAt = now });
    }

    public async Task<IResult> RemoveAsync(Guid patientId, CancellationToken ct)
    {
        if (await db.Set<PatientPhoto>().SingleOrDefaultAsync(p => p.PatientId == patientId, ct).ConfigureAwait(false) is not { } row)
        {
            return Results.NotFound();
        }

        db.Set<PatientPhoto>().Remove(row);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.patient.photo.removed", "patient", patientId.ToString()), ct).ConfigureAwait(false);
        return Results.NoContent();
    }

    /// <summary>When the photo was last changed (null when there is none), so screens can show it and refresh it.</summary>
    public async Task<DateTimeOffset?> VersionAsync(Guid patientId, CancellationToken ct) =>
        await db.Set<PatientPhoto>().AsNoTracking().Where(p => p.PatientId == patientId).Select(p => (DateTimeOffset?)p.UpdatedAt).SingleOrDefaultAsync(ct).ConfigureAwait(false);

    private static string? Sniff(byte[] b) =>
        b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A ? "image/png"
        : b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? "image/jpeg"
        : null;
}
