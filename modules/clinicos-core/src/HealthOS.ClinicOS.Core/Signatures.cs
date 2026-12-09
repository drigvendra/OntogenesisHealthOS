using System.Security.Cryptography;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed class PatientSignature
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public required string SubjectKind { get; set; }
    public Guid SubjectId { get; set; }
    public required string SignerName { get; set; }
    public required string SignerRelation { get; set; }
    public required string Statement { get; set; }
    public required byte[] Image { get; set; }
    public required string ImageSha256 { get; set; }
    public DateTimeOffset SignedAt { get; set; }
    public Guid CapturedBy { get; set; }
}

public sealed record CaptureSignatureRequest(string? SubjectKind, Guid SubjectId, string? SignerName, string? SignerRelation, string? Statement, string? PngBase64);

public sealed record SignatureDto(
    Guid Id, string SubjectKind, Guid SubjectId, string SignerName, string SignerRelation, string Statement, string ImageSha256, DateTimeOffset SignedAt, string? CapturedByName);

/// <summary>
/// Signatures written by the patient (or a parent or guardian) on a tablet or phone, for a consent the clinic recorded or an
/// estimate the patient accepted or declined. The statement the person saw is kept with the image; the image is a PNG of at most
/// 200 KB and is fingerprinted. Signatures are permanent; capturing and viewing them is audited.
/// </summary>
public sealed class SignatureService(ClinicDbContext db, ClinicNames names, IRequestContext ctx, TimeProvider clock)
{
    private static readonly string[] Relations = ["patient", "parent", "guardian", "other"];

    public async Task<ClinicResult<SignatureDto>> CaptureAsync(Guid patientId, CaptureSignatureRequest req, CancellationToken ct)
    {
        var kind = req.SubjectKind;
        var signer = req.SignerName?.Trim() ?? "";
        var statement = req.Statement?.Trim() ?? "";
        if (kind is not ("consent" or "estimate") || signer.Length is < 2 or > 100 || !Relations.Contains(req.SignerRelation) || statement.Length is < 10 or > 1000)
        {
            return ClinicResult<SignatureDto>.Invalid("Give what is being signed, the signer's name (2–100 characters), who they are to the patient and the statement shown.");
        }

        byte[] image;
        try
        {
            image = Convert.FromBase64String(req.PngBase64 ?? "");
        }
        catch (FormatException)
        {
            return ClinicResult<SignatureDto>.Invalid("The signature image could not be read.");
        }

        if (image.Length is < 100 or > 200 * 1024 || !(image[0] == 0x89 && image[1] == 0x50 && image[2] == 0x4E && image[3] == 0x47))
        {
            return ClinicResult<SignatureDto>.Invalid("The signature must be a PNG image of at most 200 KB. Ask the person to sign again.");
        }

        var records = await PatientGroups.IdsAsync(db, patientId, ct).ConfigureAwait(false);
        var exists = kind == "consent"
            ? await db.Consents.AnyAsync(c => c.Id == req.SubjectId && records.Contains(c.PatientId) && c.Status == "granted", ct).ConfigureAwait(false)
            : await db.Estimates.AnyAsync(e => e.Id == req.SubjectId && records.Contains(e.PatientId) && e.Status != "draft", ct).ConfigureAwait(false);
        if (!exists)
        {
            return ClinicResult<SignatureDto>.NotFound(kind == "consent" ? "Recorded consent" : "Issued estimate");
        }

        var now = clock.GetUtcNow();
        var sig = new PatientSignature
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PatientId = patientId, SubjectKind = kind, SubjectId = req.SubjectId, SignerName = signer,
            SignerRelation = req.SignerRelation!, Statement = statement, Image = image, ImageSha256 = Convert.ToHexStringLower(SHA256.HashData(image)), SignedAt = now,
            CapturedBy = ctx.UserId!.Value,
        };
        db.Set<PatientSignature>().Add(sig);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.signature.captured", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["signatureId"] = sig.Id, ["subjectKind"] = kind, ["subjectId"] = req.SubjectId, ["sha256"] = sig.ImageSha256 }), ct).ConfigureAwait(false);
        return ClinicResult<SignatureDto>.Ok(await DtoAsync(sig, ct).ConfigureAwait(false));
    }

    public async Task<IReadOnlyList<SignatureDto>> ListAsync(Guid patientId, CancellationToken ct)
    {
        var records = await PatientGroups.IdsAsync(db, patientId, ct).ConfigureAwait(false);
        var rows = await db.Set<PatientSignature>().AsNoTracking().Where(s => records.Contains(s.PatientId)).OrderByDescending(s => s.SignedAt)
            .Select(s => new PatientSignature
            {
                Id = s.Id, TenantId = s.TenantId, PatientId = s.PatientId, SubjectKind = s.SubjectKind, SubjectId = s.SubjectId, SignerName = s.SignerName,
                SignerRelation = s.SignerRelation, Statement = s.Statement, Image = Array.Empty<byte>(), ImageSha256 = s.ImageSha256, SignedAt = s.SignedAt, CapturedBy = s.CapturedBy,
            }).ToListAsync(ct).ConfigureAwait(false);
        var result = new List<SignatureDto>();
        foreach (var s in rows)
        {
            result.Add(await DtoAsync(s, ct).ConfigureAwait(false));
        }

        return result;
    }

    public async Task<IResult> ImageAsync(Guid patientId, Guid id, CancellationToken ct)
    {
        var records = await PatientGroups.IdsAsync(db, patientId, ct).ConfigureAwait(false);
        if (await db.Set<PatientSignature>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == id && records.Contains(s.PatientId), ct).ConfigureAwait(false) is not { } sig)
        {
            return Results.NotFound();
        }

        await db.AppendAuditAsync(new AuditRecord("clinicos.signature.viewed", "patient", sig.PatientId.ToString(),
            Details: new Dictionary<string, object?> { ["signatureId"] = sig.Id }), ct).ConfigureAwait(false);
        return Results.File(sig.Image, "image/png");
    }

    private async Task<SignatureDto> DtoAsync(PatientSignature s, CancellationToken ct) =>
        new(s.Id, s.SubjectKind, s.SubjectId, s.SignerName, s.SignerRelation, s.Statement, s.ImageSha256, s.SignedAt, await names.NameAsync(s.CapturedBy, ct).ConfigureAwait(false));
}
