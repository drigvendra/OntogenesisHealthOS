namespace HealthOS.Core.Tenancy.Contracts;

public sealed record TenantSummary(Guid Id, string Code, string Name, string RegionCell, string Status)
{
    public bool IsActive => Status == TenantStatus.Active;
}

public static class TenantStatus
{
    public const string Active = "active";
    public const string Suspended = "suspended";
}

/// <summary>Read access to the tenant directory for other platform modules.</summary>
public interface ITenantDirectory
{
    Task<TenantSummary?> FindAsync(Guid tenantId, CancellationToken cancellationToken);

    Task<IReadOnlyList<TenantSummary>> GetManyAsync(IReadOnlyCollection<Guid> tenantIds, CancellationToken cancellationToken);

    /// <summary>Ids of active tenants, for background jobs that then work inside each tenant's own context.</summary>
    Task<IReadOnlyList<Guid>> GetActiveIdsAsync(CancellationToken cancellationToken);

    /// <summary>A tenant by its short code (e.g. for a public page addressed by code), or null.</summary>
    Task<TenantSummary?> FindByCodeAsync(string code, CancellationToken cancellationToken) => Task.FromResult<TenantSummary?>(null);
}

/// <summary>The active tenant's sites (locations), e.g. for per-location pricing.</summary>
public interface ISiteCounter
{
    Task<int> CountSitesAsync(CancellationToken cancellationToken);
}

/// <summary>The organization's identity on printed documents. Defaults (from the tenant name, India) apply until saved.</summary>
public sealed record BrandProfile(
    string DisplayName, string? LegalName, string? AddressLine1, string? AddressLine2, string? City, string? State, string? PostalCode,
    string CountryCode, string? Phone, string? Email, string? Website, string? TaxId, string TaxIdLabel, string? RegistrationNumber,
    string? BrandColor, string? DocumentFooter, string TimeZone, bool HasLogo, bool Saved, DateTimeOffset? UpdatedAt, bool HasCover = false);

/// <summary>An image of the organization (logo or cover photo) with its content type.</summary>
public sealed record BrandImage(byte[] Content, string ContentType);

/// <summary>Branding for document generation in other modules (active tenant).</summary>
public interface IBrandProfileProvider
{
    Task<(BrandProfile Profile, byte[]? Logo)> GetAsync(CancellationToken cancellationToken);

    /// <summary>The logo (<c>logo</c>) or cover photo (<c>cover</c>) of the active tenant, or null.</summary>
    Task<BrandImage?> ImageAsync(string kind, CancellationToken cancellationToken) => Task.FromResult<BrandImage?>(null);
}
