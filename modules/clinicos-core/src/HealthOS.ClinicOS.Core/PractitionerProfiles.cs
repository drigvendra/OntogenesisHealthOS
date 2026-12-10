using System.Security.Claims;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed class PractitionerProfile
{
    public Guid PractitionerId { get; set; }
    public Guid TenantId { get; set; }
    public string? Bio { get; set; }
    public string? Qualification { get; set; }
    public byte[]? Photo { get; set; }
    public string? PhotoContentType { get; set; }
    public byte[]? Signature { get; set; }
    public string? SignatureContentType { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedBy { get; set; }
}

public sealed record PractitionerProfileDto(Guid PractitionerId, string? Bio, string? Qualification, bool HasPhoto, bool HasSignature, DateTimeOffset? UpdatedAt);

public sealed record UpdatePractitionerProfileRequest(string? Bio, string? Qualification);

/// <summary>
/// What patients and colleagues see about a doctor: a photo, a short introduction and qualifications (shown on the online
/// booking page and in the calendar), and the doctor's own handwritten signature image, printed above the electronic
/// signature statement on documents they sign. Photo, introduction and qualifications are maintained by the doctor or by
/// whoever manages practitioners; the signature image only by the doctor themself (someone else may remove it, never add it).
/// </summary>
public sealed class PractitionerProfileService(ClinicDbContext db, IPermissionEvaluator permissions, IRequestContext ctx, TimeProvider clock)
{
    public const int MaxPhotoBytes = 512 * 1024;
    public const int MaxSignatureBytes = 128 * 1024;

    public async Task<IReadOnlyList<PractitionerProfileDto>> ListAsync(CancellationToken ct) =>
        await db.Set<PractitionerProfile>().AsNoTracking()
            .Select(p => new PractitionerProfileDto(p.PractitionerId, p.Bio, p.Qualification, p.Photo != null, p.Signature != null, p.UpdatedAt))
            .ToListAsync(ct).ConfigureAwait(false);

    public async Task<PractitionerProfile?> FindAsync(Guid practitionerId, CancellationToken ct) =>
        await db.Set<PractitionerProfile>().AsNoTracking().SingleOrDefaultAsync(p => p.PractitionerId == practitionerId, ct).ConfigureAwait(false);

    public async Task<IResult> UpdateAsync(Guid id, UpdatePractitionerProfileRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, user, selfOnly: false, ct).ConfigureAwait(false) is { } denied)
        {
            return denied;
        }

        var bio = string.IsNullOrWhiteSpace(req.Bio) ? null : req.Bio.Trim();
        var qualification = string.IsNullOrWhiteSpace(req.Qualification) ? null : req.Qualification.Trim();
        if (bio is { Length: > 600 } || qualification is { Length: > 200 })
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["bio"] = ["The introduction is limited to 600 characters and qualifications to 200."] });
        }

        var row = await RowAsync(id, ct).ConfigureAwait(false);
        (row.Bio, row.Qualification) = (bio, qualification);
        await SaveAsync(row, "clinicos.practitioner.profile.updated", null, ct).ConfigureAwait(false);
        return Results.Ok(ToDto(row));
    }

    public async Task<IResult> SetImageAsync(Guid id, string kind, IFormFile? file, ClaimsPrincipal user, CancellationToken ct)
    {
        var signature = kind == "signature";
        if (await AuthorizeAsync(id, user, selfOnly: signature, ct).ConfigureAwait(false) is { } denied)
        {
            return denied;
        }

        var max = signature ? MaxSignatureBytes : MaxPhotoBytes;
        if (file is null || file.Length == 0 || file.Length > max)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [$"Use a PNG or JPEG of at most {max / 1024} KB."] });
        }

        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct).ConfigureAwait(false);
        var bytes = ms.ToArray();
        if (Sniff(bytes) is not { } type)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["The file is not a PNG or JPEG image."] });
        }

        var row = await RowAsync(id, ct).ConfigureAwait(false);
        if (signature) { (row.Signature, row.SignatureContentType) = (bytes, type); }
        else { (row.Photo, row.PhotoContentType) = (bytes, type); }
        await SaveAsync(row, $"clinicos.practitioner.{kind}.updated", new Dictionary<string, object?> { ["bytes"] = bytes.Length, ["type"] = type }, ct).ConfigureAwait(false);
        return Results.Ok(ToDto(row));
    }

    public async Task<IResult> RemoveImageAsync(Guid id, string kind, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, user, selfOnly: false, ct).ConfigureAwait(false) is { } denied)
        {
            return denied;
        }

        if (await db.Set<PractitionerProfile>().SingleOrDefaultAsync(p => p.PractitionerId == id, ct).ConfigureAwait(false) is not { } row)
        {
            return Results.NotFound();
        }

        if (kind == "signature") { (row.Signature, row.SignatureContentType) = (null, null); }
        else { (row.Photo, row.PhotoContentType) = (null, null); }
        await SaveAsync(row, $"clinicos.practitioner.{kind}.removed", null, ct).ConfigureAwait(false);
        return Results.Ok(ToDto(row));
    }

    /// <summary>The photo, for staff screens and the public booking page.</summary>
    public async Task<IResult> PhotoAsync(Guid id, CancellationToken ct) =>
        await db.Set<PractitionerProfile>().AsNoTracking().Where(p => p.PractitionerId == id && p.Photo != null)
            .Select(p => new { p.Photo, p.PhotoContentType }).SingleOrDefaultAsync(ct).ConfigureAwait(false) is { } x
            ? Results.File(x.Photo!, x.PhotoContentType!)
            : Results.NotFound();

    /// <summary>The signature image, for the doctor themself and practitioner managers to check what will be printed.</summary>
    public async Task<IResult> SignatureAsync(Guid id, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await AuthorizeAsync(id, user, selfOnly: false, ct).ConfigureAwait(false) is { } denied)
        {
            return denied;
        }

        return await db.Set<PractitionerProfile>().AsNoTracking().Where(p => p.PractitionerId == id && p.Signature != null)
            .Select(p => new { p.Signature, p.SignatureContentType }).SingleOrDefaultAsync(ct).ConfigureAwait(false) is { } x
            ? Results.File(x.Signature!, x.SignatureContentType!)
            : Results.NotFound();
    }

    /// <summary>The signature image to print on a document the practitioner signed, or null.</summary>
    public async Task<byte[]?> SignatureImageAsync(Guid practitionerId, CancellationToken ct) =>
        await db.Set<PractitionerProfile>().AsNoTracking().Where(p => p.PractitionerId == practitionerId).Select(p => p.Signature).SingleOrDefaultAsync(ct).ConfigureAwait(false);

    private async Task<IResult?> AuthorizeAsync(Guid id, ClaimsPrincipal user, bool selfOnly, CancellationToken ct)
    {
        if (await db.Practitioners.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct).ConfigureAwait(false) is not { } practitioner)
        {
            return Results.NotFound();
        }

        if (practitioner.UserId == ctx.UserId)
        {
            return null;
        }

        if (selfOnly)
        {
            return Results.Problem(title: "Only the doctor can add their own signature.", statusCode: StatusCodes.Status403Forbidden);
        }

        return (await permissions.EvaluateAsync(user, SchedulingService.PractitionersPermission, ct).ConfigureAwait(false)).Granted
            ? null
            : Results.Problem(title: "You can change only your own profile.", statusCode: StatusCodes.Status403Forbidden);
    }

    private async Task<PractitionerProfile> RowAsync(Guid id, CancellationToken ct)
    {
        var row = await db.Set<PractitionerProfile>().SingleOrDefaultAsync(p => p.PractitionerId == id, ct).ConfigureAwait(false);
        if (row is null)
        {
            row = new PractitionerProfile { PractitionerId = id, TenantId = ctx.TenantId!.Value };
            db.Set<PractitionerProfile>().Add(row);
        }

        return row;
    }

    private async Task SaveAsync(PractitionerProfile row, string action, Dictionary<string, object?>? details, CancellationToken ct)
    {
        (row.UpdatedAt, row.UpdatedBy) = (clock.GetUtcNow(), ctx.UserId!.Value);
        await db.SaveChangesWithAuditAsync(new AuditRecord(action, "practitioner", row.PractitionerId.ToString(), Details: details), ct).ConfigureAwait(false);
    }

    private static PractitionerProfileDto ToDto(PractitionerProfile p) =>
        new(p.PractitionerId, p.Bio, p.Qualification, p.Photo is not null, p.Signature is not null, p.UpdatedAt);

    internal static string? Sniff(byte[] b) =>
        b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A ? "image/png"
        : b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? "image/jpeg"
        : null;
}
