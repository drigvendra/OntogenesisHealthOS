using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Core.Tenancy.Data;

public sealed class Tenant
{
    public Guid Id { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    public required string RegionCell { get; set; }
    public string Status { get; set; } = TenantStatus.Active;
    public DateTimeOffset CreatedAt { get; set; }
    public Guid? CreatedBy { get; set; }

    public TenantSummary ToSummary() => new(Id, Code, Name, RegionCell, Status);
}

public sealed class Organization
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Name { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Site
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid OrganizationId { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    public required string TimeZone { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class Department
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid SiteId { get; set; }
    public required string Name { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class TenancyDbContext(DbContextOptions<TenancyDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "core_tenancy";

    protected override string Schema => SchemaName;

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<Department> Departments => Set<Department>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Tenant>(e =>
        {
            e.ToTable("tenant");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Code).HasColumnName("code");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.RegionCell).HasColumnName("region_cell");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
        });

        modelBuilder.Entity<Organization>(e =>
        {
            e.ToTable("organization");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
        });

        modelBuilder.Entity<Site>(e =>
        {
            e.ToTable("site");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.OrganizationId).HasColumnName("organization_id");
            e.Property(x => x.Code).HasColumnName("code");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.TimeZone).HasColumnName("time_zone");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
        });

        // Relationships mirror the database foreign keys (tenant-scoped composite keys) so EF orders inserts.
        modelBuilder.Entity<Organization>().HasOne<Tenant>().WithMany().HasForeignKey(o => o.TenantId);
        modelBuilder.Entity<Organization>().HasAlternateKey(o => new { o.TenantId, o.Id });
        modelBuilder.Entity<Site>().HasAlternateKey(s => new { s.TenantId, s.Id });
        modelBuilder.Entity<Site>().HasOne<Organization>().WithMany()
            .HasForeignKey(s => new { s.TenantId, s.OrganizationId }).HasPrincipalKey(o => new { o.TenantId, o.Id });
        modelBuilder.Entity<Department>().HasOne<Site>().WithMany()
            .HasForeignKey(d => new { d.TenantId, d.SiteId }).HasPrincipalKey(s => new { s.TenantId, s.Id });

        modelBuilder.Entity<BrandProfileRow>(e =>
        {
            e.ToTable("brand_profile");
            e.HasKey(x => x.TenantId);
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.DisplayName).HasColumnName("display_name");
            e.Property(x => x.LegalName).HasColumnName("legal_name");
            e.Property(x => x.AddressLine1).HasColumnName("address_line1");
            e.Property(x => x.AddressLine2).HasColumnName("address_line2");
            e.Property(x => x.City).HasColumnName("city");
            e.Property(x => x.State).HasColumnName("state");
            e.Property(x => x.PostalCode).HasColumnName("postal_code");
            e.Property(x => x.CountryCode).HasColumnName("country_code");
            e.Property(x => x.Phone).HasColumnName("phone");
            e.Property(x => x.Email).HasColumnName("email");
            e.Property(x => x.Website).HasColumnName("website");
            e.Property(x => x.TaxId).HasColumnName("tax_id");
            e.Property(x => x.RegistrationNumber).HasColumnName("registration_number");
            e.Property(x => x.BrandColor).HasColumnName("brand_color");
            e.Property(x => x.DocumentFooter).HasColumnName("document_footer");
            e.Property(x => x.TimeZone).HasColumnName("time_zone");
            e.Property(x => x.Logo).HasColumnName("logo");
            e.Property(x => x.LogoContentType).HasColumnName("logo_content_type");
            e.Property(x => x.Cover).HasColumnName("cover");
            e.Property(x => x.CoverContentType).HasColumnName("cover_content_type");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.UpdatedBy).HasColumnName("updated_by");
        });

        modelBuilder.Entity<Department>(e =>
        {
            e.ToTable("department");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.SiteId).HasColumnName("site_id");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
        });
    }
}

/// <summary>Counts the active tenant's sites (row-level security limits the query to it); at least 1, the organization itself.</summary>
internal sealed class SiteCounter(TenancyDbContext db) : ISiteCounter
{
    public async Task<int> CountSitesAsync(CancellationToken cancellationToken) =>
        Math.Max(1, await db.Sites.AsNoTracking().CountAsync(cancellationToken).ConfigureAwait(false));
}

internal sealed class TenantDirectory(TenancyDbContext db) : ITenantDirectory
{
    public async Task<TenantSummary?> FindAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var t = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(x => x.Id == tenantId, cancellationToken).ConfigureAwait(false);
        return t?.ToSummary();
    }

    public async Task<IReadOnlyList<TenantSummary>> GetManyAsync(IReadOnlyCollection<Guid> tenantIds, CancellationToken cancellationToken)
    {
        var list = await db.Tenants.AsNoTracking().Where(x => tenantIds.Contains(x.Id)).OrderBy(x => x.Name)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return list.Select(t => t.ToSummary()).ToList();
    }

    public async Task<TenantSummary?> FindByCodeAsync(string code, CancellationToken cancellationToken)
    {
        var normalized = code.Trim().ToLowerInvariant();
        var t = await db.Tenants.AsNoTracking().SingleOrDefaultAsync(x => x.Code == normalized, cancellationToken).ConfigureAwait(false);
        return t?.ToSummary();
    }

    public async Task<IReadOnlyList<Guid>> GetActiveIdsAsync(CancellationToken cancellationToken) =>
        await db.Tenants.AsNoTracking().Where(x => x.Status == TenantStatus.Active).Select(x => x.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
}
