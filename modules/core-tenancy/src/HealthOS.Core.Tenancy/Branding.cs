using System.Text.RegularExpressions;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Core.Tenancy.Data;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Core.Tenancy;

public sealed class BrandProfileRow
{
    public Guid TenantId { get; set; }
    public required string DisplayName { get; set; }
    public string? LegalName { get; set; }
    public string? AddressLine1 { get; set; }
    public string? AddressLine2 { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? PostalCode { get; set; }
    public required string CountryCode { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? Website { get; set; }
    public string? TaxId { get; set; }
    public string? RegistrationNumber { get; set; }
    public string? BrandColor { get; set; }
    public string? DocumentFooter { get; set; }
    public required string TimeZone { get; set; }
    public byte[]? Logo { get; set; }
    public string? LogoContentType { get; set; }
    public byte[]? Cover { get; set; }
    public string? CoverContentType { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedBy { get; set; }
}

/// <summary>What the application frame shows: name, brand colour and whether a logo exists (version for caching).</summary>
public sealed record AppBrand(string DisplayName, string? BrandColor, bool HasLogo, DateTimeOffset? UpdatedAt, bool HasCover = false);

public sealed record UpdateBrandProfileRequest(
    string DisplayName, string? LegalName, string? AddressLine1, string? AddressLine2, string? City, string? State, string? PostalCode,
    string CountryCode, string? Phone, string? Email, string? Website, string? TaxId, string? RegistrationNumber, string? BrandColor,
    string? DocumentFooter, string? TimeZone);

/// <summary>
/// Organization branding for documents: one profile per tenant. Validation follows the country (India: GSTIN, PIN code).
/// Values are printed as entered; HealthOS does not verify registrations with any authority.
/// </summary>
internal sealed partial class BrandProfileService(TenancyDbContext db, IRequestContext ctx, TimeProvider clock) : IBrandProfileProvider
{
    public const int MaxLogoBytes = 256 * 1024;
    public const int MaxCoverBytes = 1024 * 1024;

    [GeneratedRegex(@"^[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][1-9A-Z]Z[0-9A-Z]$")]
    private static partial Regex Gstin();

    [GeneratedRegex(@"^[1-9][0-9]{5}$")]
    private static partial Regex IndianPin();

    [GeneratedRegex(@"^\+?[0-9][0-9 \-]{5,30}$")]
    private static partial Regex Phone();

    [GeneratedRegex(@"^[^@\s]{1,64}@[^@\s]{1,190}\.[^@\s]{2,}$")]
    private static partial Regex Email();

    [GeneratedRegex(@"^#[0-9A-Fa-f]{6}$")]
    private static partial Regex Color();

    public static string TaxIdLabel(string country) => country == "IN" ? "GSTIN" : "VAT ID";

    public async Task<(BrandProfile Profile, byte[]? Logo)> GetAsync(CancellationToken cancellationToken)
    {
        // Everything except the cover photo, which only its own endpoint serves.
        var found = await db.Set<BrandProfileRow>().AsNoTracking()
            .Select(r => new
            {
                Row = new BrandProfileRow
                {
                    TenantId = r.TenantId, DisplayName = r.DisplayName, LegalName = r.LegalName, AddressLine1 = r.AddressLine1, AddressLine2 = r.AddressLine2,
                    City = r.City, State = r.State, PostalCode = r.PostalCode, CountryCode = r.CountryCode, Phone = r.Phone, Email = r.Email, Website = r.Website,
                    TaxId = r.TaxId, RegistrationNumber = r.RegistrationNumber, BrandColor = r.BrandColor, DocumentFooter = r.DocumentFooter, TimeZone = r.TimeZone,
                    Logo = r.Logo, LogoContentType = r.LogoContentType, UpdatedAt = r.UpdatedAt, UpdatedBy = r.UpdatedBy,
                },
                HasCover = r.Cover != null,
            })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (found is not null)
        {
            return (ToDto(found.Row) with { HasCover = found.HasCover }, found.Row.Logo);
        }

        var tenant = await db.Tenants.AsNoTracking().SingleAsync(t => t.Id == ctx.TenantId, cancellationToken).ConfigureAwait(false);
        return (new BrandProfile(tenant.Name, null, null, null, null, null, null, "IN", null, null, null, null, TaxIdLabel("IN"), null, null, null,
            "Asia/Kolkata", false, false, null), null);
    }

    public async Task<IResult> UpdateAsync(UpdateBrandProfileRequest req, CancellationToken ct)
    {
        var country = (req.CountryCode ?? "").Trim().ToUpperInvariant();
        var errors = new Dictionary<string, string[]>();
        void Check(string field, bool ok, string message) { if (!ok) { errors[field] = [message]; } }
        static bool Len(string? s, int max) => s is null || s.Trim().Length <= max;

        Check("displayName", !string.IsNullOrWhiteSpace(req.DisplayName) && req.DisplayName.Trim().Length is >= 2 and <= 200, "Give the name shown on documents (2-200 characters).");
        Check("countryCode", country.Length == 2 && country.All(char.IsAsciiLetterUpper), "Use a two-letter country code, e.g. IN.");
        Check("legalName", Len(req.LegalName, 200), "At most 200 characters.");
        Check("addressLine1", Len(req.AddressLine1, 200), "At most 200 characters.");
        Check("addressLine2", Len(req.AddressLine2, 200), "At most 200 characters.");
        Check("city", Len(req.City, 100), "At most 100 characters.");
        Check("state", Len(req.State, 100), "At most 100 characters.");
        Check("registrationNumber", Len(req.RegistrationNumber, 60), "At most 60 characters.");
        Check("documentFooter", Len(req.DocumentFooter, 300), "At most 300 characters.");
        if (!string.IsNullOrWhiteSpace(req.PostalCode))
        {
            Check("postalCode", country == "IN" ? IndianPin().IsMatch(req.PostalCode.Trim()) : Len(req.PostalCode, 20), country == "IN" ? "A PIN code has 6 digits." : "At most 20 characters.");
        }

        if (!string.IsNullOrWhiteSpace(req.TaxId))
        {
            var tax = req.TaxId.Trim().ToUpperInvariant();
            Check("taxId", country == "IN" ? Gstin().IsMatch(tax) : tax.Length <= 30, country == "IN" ? "A GSTIN has 15 characters, e.g. 27AAAAA0000A1Z5." : "At most 30 characters.");
        }

        if (!string.IsNullOrWhiteSpace(req.Phone)) { Check("phone", Phone().IsMatch(req.Phone.Trim()), "Use digits, spaces or dashes, optionally starting with +."); }
        if (!string.IsNullOrWhiteSpace(req.Email)) { Check("email", Email().IsMatch(req.Email.Trim()), "Email address is not valid."); }
        if (!string.IsNullOrWhiteSpace(req.Website))
        {
            Check("website", req.Website.Trim().Length <= 200 && Uri.TryCreate(req.Website.Trim(), UriKind.Absolute, out var u) && u.Scheme is "https" or "http", "Use a full address such as https://example.in.");
        }

        if (!string.IsNullOrWhiteSpace(req.BrandColor)) { Check("brandColor", Color().IsMatch(req.BrandColor.Trim()), "Use a colour such as #1D4ED8."); }
        var tz = string.IsNullOrWhiteSpace(req.TimeZone) ? (country == "IN" ? "Asia/Kolkata" : "UTC") : req.TimeZone.Trim();
        Check("timeZone", TimeZoneInfo.TryFindSystemTimeZoneById(tz, out _), "Use an IANA time zone such as Asia/Kolkata.");
        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var row = await db.Set<BrandProfileRow>().SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (row is null)
        {
            row = new BrandProfileRow { TenantId = ctx.TenantId!.Value, DisplayName = "", CountryCode = country, TimeZone = tz };
            db.Add(row);
        }

        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        row.DisplayName = req.DisplayName.Trim();
        row.LegalName = Clean(req.LegalName);
        row.AddressLine1 = Clean(req.AddressLine1);
        row.AddressLine2 = Clean(req.AddressLine2);
        row.City = Clean(req.City);
        row.State = Clean(req.State);
        row.PostalCode = Clean(req.PostalCode);
        row.CountryCode = country;
        row.Phone = Clean(req.Phone);
        row.Email = Clean(req.Email)?.ToLowerInvariant();
        row.Website = Clean(req.Website);
        row.TaxId = Clean(req.TaxId)?.ToUpperInvariant();
        row.RegistrationNumber = Clean(req.RegistrationNumber);
        row.BrandColor = Clean(req.BrandColor)?.ToUpperInvariant();
        row.DocumentFooter = Clean(req.DocumentFooter);
        row.TimeZone = tz;
        row.UpdatedAt = clock.GetUtcNow();
        row.UpdatedBy = ctx.UserId!.Value;
        await db.SaveChangesWithAuditAsync(new AuditRecord("core.tenancy.brand-profile.updated", "tenant", row.TenantId.ToString()), ct).ConfigureAwait(false);
        return Results.Ok(ToDto(row));
    }

    public Task<IResult> SetLogoAsync(IFormFile? file, CancellationToken ct) => SetImageAsync("logo", file, ct);

    public Task<IResult> RemoveLogoAsync(CancellationToken ct) => RemoveImageAsync("logo", ct);

    /// <summary>Sets the logo (PNG/JPEG, at most 256 KB) or the cover photo of the clinic (PNG/JPEG, at most 1 MB).</summary>
    public async Task<IResult> SetImageAsync(string kind, IFormFile? file, CancellationToken ct)
    {
        var max = kind == "cover" ? MaxCoverBytes : MaxLogoBytes;
        if (file is null || file.Length == 0 || file.Length > max)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = [$"Upload a PNG or JPEG of at most {(kind == "cover" ? "1 MB" : "256 KB")}."] });
        }

        using var ms = new MemoryStream();
        await file.CopyToAsync(ms, ct).ConfigureAwait(false);
        var bytes = ms.ToArray();
        var type = Sniff(bytes);
        if (type is null)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["file"] = ["The file is not a PNG or JPEG image."] });
        }

        var row = await db.Set<BrandProfileRow>().SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (row is null)
        {
            return Results.Conflict(new { title = $"Save the organization profile before adding a {(kind == "cover" ? "cover photo" : "logo")}." });
        }

        if (kind == "cover") { (row.Cover, row.CoverContentType) = (bytes, type); }
        else { (row.Logo, row.LogoContentType) = (bytes, type); }
        (row.UpdatedAt, row.UpdatedBy) = (clock.GetUtcNow(), ctx.UserId!.Value);
        await db.SaveChangesWithAuditAsync(new AuditRecord($"core.tenancy.brand-profile.{kind}-updated", "tenant", row.TenantId.ToString(),
            Details: new Dictionary<string, object?> { ["bytes"] = bytes.Length, ["type"] = type }), ct).ConfigureAwait(false);
        return Results.Ok(ToDto(row));
    }

    public async Task<IResult> RemoveImageAsync(string kind, CancellationToken ct)
    {
        var row = await db.Set<BrandProfileRow>().SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (row is null || (kind == "cover" ? row.Cover : row.Logo) is null)
        {
            return Results.NotFound();
        }

        if (kind == "cover") { (row.Cover, row.CoverContentType) = (null, null); }
        else { (row.Logo, row.LogoContentType) = (null, null); }
        (row.UpdatedAt, row.UpdatedBy) = (clock.GetUtcNow(), ctx.UserId!.Value);
        await db.SaveChangesWithAuditAsync(new AuditRecord($"core.tenancy.brand-profile.{kind}-removed", "tenant", row.TenantId.ToString()), ct).ConfigureAwait(false);
        return Results.Ok(ToDto(row));
    }

    public async Task<BrandImage?> ImageAsync(string kind, CancellationToken cancellationToken) =>
        kind == "cover"
            ? await db.Set<BrandProfileRow>().AsNoTracking().Where(r => r.Cover != null).Select(r => new BrandImage(r.Cover!, r.CoverContentType!)).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            : await db.Set<BrandProfileRow>().AsNoTracking().Where(r => r.Logo != null).Select(r => new BrandImage(r.Logo!, r.LogoContentType!)).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    public async Task<IResult> ImageResultAsync(string kind, CancellationToken ct) =>
        await ImageAsync(kind, ct).ConfigureAwait(false) is { } image ? Results.File(image.Content, image.ContentType) : Results.NotFound();

    public Task<IResult> LogoAsync(CancellationToken ct) => ImageResultAsync("logo", ct);

    internal static string? Sniff(byte[] b) =>
        b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A ? "image/png"
        : b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF ? "image/jpeg"
        : null;

    private static BrandProfile ToDto(BrandProfileRow r) =>
        new(r.DisplayName, r.LegalName, r.AddressLine1, r.AddressLine2, r.City, r.State, r.PostalCode, r.CountryCode, r.Phone, r.Email, r.Website,
            r.TaxId, TaxIdLabel(r.CountryCode), r.RegistrationNumber, r.BrandColor, r.DocumentFooter, r.TimeZone, r.Logo is not null, true, r.UpdatedAt, r.Cover is not null);

    public static void Map(RouteGroupBuilder g)
    {
        g.MapGet("/profile", async (BrandProfileService s, CancellationToken ct) => Results.Ok((await s.GetAsync(ct)).Profile))
            .RequirePermission("core.tenancy.structure.read");
        g.MapPut("/profile", (UpdateBrandProfileRequest req, BrandProfileService s, CancellationToken ct) => s.UpdateAsync(req, ct))
            .RequirePermission("core.tenancy.structure.manage");
        g.MapGet("/profile/logo", (BrandProfileService s, CancellationToken ct) => s.LogoAsync(ct))
            .RequirePermission("core.tenancy.structure.read");

        // The clinic's name, colour and logo for the application frame: every member sees their own organization's identity.
        g.MapGet("/brand", async (BrandProfileService s, IRequestContext ctx, CancellationToken ct) =>
            {
                if (ctx.TenantId is null)
                {
                    return Results.NotFound();
                }

                var (p, _) = await s.GetAsync(ct);
                return Results.Ok(new AppBrand(p.DisplayName, p.BrandColor, p.HasLogo, p.UpdatedAt, p.HasCover));
            })
            .RequireAuthenticatedUser("Members see their own organization's name, colour and logo in the application frame.");
        g.MapGet("/brand/logo", async (BrandProfileService s, IRequestContext ctx, CancellationToken ct) => ctx.TenantId is null ? Results.NotFound() : await s.LogoAsync(ct))
            .RequireAuthenticatedUser("Members see their own organization's logo in the application frame.");
        g.MapPut("/profile/logo", (IFormFile? file, BrandProfileService s, CancellationToken ct) => s.SetLogoAsync(file, ct))
            .RequirePermission("core.tenancy.structure.manage")
            .DisableAntiforgery();
        g.MapDelete("/profile/logo", (BrandProfileService s, CancellationToken ct) => s.RemoveLogoAsync(ct))
            .RequirePermission("core.tenancy.structure.manage");

        // The clinic's cover photo (reception, building, team): home page banner and the public booking page.
        g.MapGet("/brand/cover", async (BrandProfileService s, IRequestContext ctx, CancellationToken ct) => ctx.TenantId is null ? Results.NotFound() : await s.ImageResultAsync("cover", ct))
            .RequireAuthenticatedUser("Members see their own organization's cover photo on the home page.");
        g.MapPut("/profile/cover", (IFormFile? file, BrandProfileService s, CancellationToken ct) => s.SetImageAsync("cover", file, ct))
            .RequirePermission("core.tenancy.structure.manage")
            .DisableAntiforgery();
        g.MapDelete("/profile/cover", (BrandProfileService s, CancellationToken ct) => s.RemoveImageAsync("cover", ct))
            .RequirePermission("core.tenancy.structure.manage");
    }
}
