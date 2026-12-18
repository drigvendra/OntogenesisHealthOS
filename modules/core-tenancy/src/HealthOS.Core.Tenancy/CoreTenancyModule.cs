using System.Text.RegularExpressions;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Core.Tenancy.Data;
using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.Core.Tenancy;

public sealed record CreateTenantRequest(string Code, string Name);

public sealed record CreateOrganizationRequest(string Name);

public sealed record CreateSiteRequest(Guid OrganizationId, string Code, string Name, string TimeZone);

public sealed record CreateDepartmentRequest(string Name);

public sealed record OrganizationDto(Guid Id, string Name);

public sealed record SiteDto(Guid Id, Guid OrganizationId, string Code, string Name, string TimeZone);

public sealed record DepartmentDto(Guid Id, Guid SiteId, string Name);

public sealed record UpdateOrganizationRequest(string Name);

/// <summary>Renames a site, changes its time zone, or moves it to another organization (the code is permanent).</summary>
public sealed record UpdateSiteRequest(Guid OrganizationId, string Name, string TimeZone);

/// <summary>Renames a department or moves it to another site.</summary>
public sealed record UpdateDepartmentRequest(Guid SiteId, string Name);

/// <summary>The whole structure in one read, for the visual editor.</summary>
public sealed record StructureDto(IReadOnlyList<OrganizationDto> Organizations, IReadOnlyList<SiteDto> Sites, IReadOnlyList<DepartmentDto> Departments);

public sealed class TenancyOptions
{
    /// <summary>Deployment cell (data-residency region) of this installation, e.g. "IN-1" or "EU-1".</summary>
    public string Cell { get; set; } = "LOCAL-1";
}

public sealed partial class CoreTenancyModule : HealthOsModule
{
    [GeneratedRegex("^[a-z][a-z0-9-]{1,31}$")]
    private static partial Regex TenantCode();

    [GeneratedRegex("^[A-Z0-9][A-Z0-9-]{0,31}$")]
    private static partial Regex SiteCode();

    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<TenancyDbContext>(Manifest.Id, TenancyDbContext.SchemaName);
        services.AddScoped<ITenantDirectory, TenantDirectory>();
        services.AddScoped<ISiteCounter, SiteCounter>();
        services.AddScoped<BrandProfileService>();
        services.AddScoped<OrganizationDataExport>();
        services.AddModuleDataExport<TenancyDbContext>(Manifest.Id, "organization");
        services.AddScoped<IBrandProfileProvider>(sp => sp.GetRequiredService<BrandProfileService>());
        services.AddScoped<ISetupContributor, TenancySetup>();
        services.AddOptions<TenancyOptions>().Bind(configuration.GetSection("Platform"));
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        MapPlatformEndpoints(endpoints.MapGroup("/api/platform/tenants").WithTags("platform.tenants"));
        var tenant = endpoints.MapGroup("/api/core/tenancy").WithTags("core.tenancy");
        MapTenantEndpoints(tenant);
        tenant.MapGet("/export", (OrganizationDataExport export, CancellationToken ct) => export.ExportAsync(ct))
            .RequirePermission(OrganizationDataExport.Permission);
        BrandProfileService.Map(tenant);
    }

    private static void MapPlatformEndpoints(RouteGroupBuilder g)
    {
        g.MapGet("/", async (TenancyDbContext db, CancellationToken ct) =>
                TypedResults.Ok((await db.Tenants.AsNoTracking().OrderBy(t => t.Name).ToListAsync(ct)).Select(t => t.ToSummary())))
            .RequirePermission("core.tenancy.tenants.read");

        g.MapPost("/", async (CreateTenantRequest req, TenancyDbContext db, IRequestContext ctx,
                Microsoft.Extensions.Options.IOptions<TenancyOptions> options, TimeProvider clock, CancellationToken ct) =>
            {
                var errors = new Dictionary<string, string[]>();
                if (string.IsNullOrWhiteSpace(req.Code) || !TenantCode().IsMatch(req.Code))
                {
                    errors["code"] = ["Use 2-32 lowercase letters, digits or hyphens, starting with a letter."];
                }

                if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Length > 200)
                {
                    errors["name"] = ["Name is required (max 200 characters)."];
                }

                if (errors.Count > 0)
                {
                    return Results.ValidationProblem(errors);
                }

                var tenant = new Tenant
                {
                    Id = Guid.CreateVersion7(),
                    Code = req.Code,
                    Name = req.Name.Trim(),
                    RegionCell = options.Value.Cell,
                    CreatedAt = clock.GetUtcNow(),
                    CreatedBy = ctx.UserId,
                };
                db.Tenants.Add(tenant);
                try
                {
                    await db.SaveChangesWithAuditAsync(new AuditRecord("core.tenancy.tenant.created", "tenant", tenant.Id.ToString(),
                        Details: new Dictionary<string, object?> { ["code"] = tenant.Code, ["cell"] = tenant.RegionCell }), ct);
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    return Results.Conflict(new { title = $"Tenant code '{req.Code}' is already in use." });
                }

                return Results.Created($"/api/platform/tenants/{tenant.Id}", tenant.ToSummary());
            })
            .RequirePermission("core.tenancy.tenants.manage");

        g.MapPost("/{tenantId:guid}/suspend", (Guid tenantId, TenancyDbContext db, CancellationToken ct) =>
                SetStatus(db, tenantId, TenantStatus.Suspended, ct))
            .RequirePermission("core.tenancy.tenants.manage");

        g.MapPost("/{tenantId:guid}/activate", (Guid tenantId, TenancyDbContext db, CancellationToken ct) =>
                SetStatus(db, tenantId, TenantStatus.Active, ct))
            .RequirePermission("core.tenancy.tenants.manage");
    }

    private static async Task<IResult> SetStatus(TenancyDbContext db, Guid tenantId, string status, CancellationToken ct)
    {
        var tenant = await db.Tenants.SingleOrDefaultAsync(t => t.Id == tenantId, ct);
        if (tenant is null)
        {
            return Results.NotFound();
        }

        tenant.Status = status;
        var action = status == TenantStatus.Active ? "core.tenancy.tenant.activated" : "core.tenancy.tenant.suspended";
        await db.SaveChangesWithAuditAsync(new AuditRecord(action, "tenant", tenant.Id.ToString()), ct);
        return Results.Ok(tenant.ToSummary());
    }

    private static void MapTenantEndpoints(RouteGroupBuilder g)
    {
        g.MapGet("/tenant", async (IRequestContext ctx, ITenantDirectory directory, CancellationToken ct) =>
                await directory.FindAsync(ctx.TenantId!.Value, ct) is { } t ? Results.Ok(t) : Results.NotFound())
            .RequirePermission("core.tenancy.structure.read");

        g.MapGet("/structure", async (TenancyDbContext db, CancellationToken ct) =>
                TypedResults.Ok(new StructureDto(
                    await db.Organizations.AsNoTracking().OrderBy(o => o.Name).Select(o => new OrganizationDto(o.Id, o.Name)).ToListAsync(ct),
                    await db.Sites.AsNoTracking().OrderBy(s => s.Code).Select(s => new SiteDto(s.Id, s.OrganizationId, s.Code, s.Name, s.TimeZone)).ToListAsync(ct),
                    await db.Departments.AsNoTracking().OrderBy(d => d.Name).Select(d => new DepartmentDto(d.Id, d.SiteId, d.Name)).ToListAsync(ct))))
            .RequirePermission("core.tenancy.structure.read");

        g.MapGet("/organizations", async (TenancyDbContext db, CancellationToken ct) =>
                TypedResults.Ok(await db.Organizations.AsNoTracking().OrderBy(o => o.Name)
                    .Select(o => new OrganizationDto(o.Id, o.Name)).ToListAsync(ct)))
            .RequirePermission("core.tenancy.structure.read");

        g.MapPost("/organizations", async (CreateOrganizationRequest req, TenancyDbContext db, IRequestContext ctx, TimeProvider clock, CancellationToken ct) =>
            {
                if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Length > 200)
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required (max 200 characters)."] });
                }

                var org = new Organization { Id = Guid.CreateVersion7(), TenantId = ctx.TenantId!.Value, Name = req.Name.Trim(), CreatedAt = clock.GetUtcNow() };
                db.Organizations.Add(org);
                await db.SaveChangesWithAuditAsync(new AuditRecord("core.tenancy.organization.created", "organization", org.Id.ToString()), ct);
                return Results.Created($"/api/core/tenancy/organizations/{org.Id}", new OrganizationDto(org.Id, org.Name));
            })
            .RequirePermission("core.tenancy.structure.manage");

        g.MapGet("/sites", async (TenancyDbContext db, CancellationToken ct) =>
                TypedResults.Ok(await db.Sites.AsNoTracking().OrderBy(s => s.Code)
                    .Select(s => new SiteDto(s.Id, s.OrganizationId, s.Code, s.Name, s.TimeZone)).ToListAsync(ct)))
            .RequirePermission("core.tenancy.structure.read");

        g.MapPost("/sites", async (CreateSiteRequest req, TenancyDbContext db, IRequestContext ctx, TimeProvider clock, CancellationToken ct) =>
            {
                var errors = new Dictionary<string, string[]>();
                if (string.IsNullOrWhiteSpace(req.Code) || !SiteCode().IsMatch(req.Code))
                {
                    errors["code"] = ["Use 1-32 uppercase letters, digits or hyphens."];
                }

                if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Length > 200)
                {
                    errors["name"] = ["Name is required (max 200 characters)."];
                }

                if (string.IsNullOrWhiteSpace(req.TimeZone) || !TimeZoneInfo.TryFindSystemTimeZoneById(req.TimeZone, out _))
                {
                    errors["timeZone"] = ["Use an IANA time zone such as 'Asia/Kolkata' or 'Europe/Berlin'."];
                }

                // Row-level security hides other tenants' organizations, so this also rejects cross-tenant ids.
                if (!await db.Organizations.AnyAsync(o => o.Id == req.OrganizationId, ct))
                {
                    errors["organizationId"] = ["Organization not found."];
                }

                if (errors.Count > 0)
                {
                    return Results.ValidationProblem(errors);
                }

                var site = new Site
                {
                    Id = Guid.CreateVersion7(),
                    TenantId = ctx.TenantId!.Value,
                    OrganizationId = req.OrganizationId,
                    Code = req.Code,
                    Name = req.Name.Trim(),
                    TimeZone = req.TimeZone,
                    CreatedAt = clock.GetUtcNow(),
                };
                db.Sites.Add(site);
                try
                {
                    await db.SaveChangesWithAuditAsync(new AuditRecord("core.tenancy.site.created", "site", site.Id.ToString(),
                        Details: new Dictionary<string, object?> { ["code"] = site.Code }), ct);
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    return Results.Conflict(new { title = $"Site code '{req.Code}' is already in use." });
                }

                return Results.Created($"/api/core/tenancy/sites/{site.Id}", new SiteDto(site.Id, site.OrganizationId, site.Code, site.Name, site.TimeZone));
            })
            .RequirePermission("core.tenancy.structure.manage");

        g.MapGet("/sites/{siteId:guid}/departments", async (Guid siteId, TenancyDbContext db, CancellationToken ct) =>
                TypedResults.Ok(await db.Departments.AsNoTracking().Where(d => d.SiteId == siteId).OrderBy(d => d.Name)
                    .Select(d => new DepartmentDto(d.Id, d.SiteId, d.Name)).ToListAsync(ct)))
            .RequirePermission("core.tenancy.structure.read");

        g.MapPost("/sites/{siteId:guid}/departments", async (Guid siteId, CreateDepartmentRequest req, TenancyDbContext db, IRequestContext ctx, TimeProvider clock, CancellationToken ct) =>
            {
                if (string.IsNullOrWhiteSpace(req.Name) || req.Name.Length > 200)
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["name"] = ["Name is required (max 200 characters)."] });
                }

                if (!await db.Sites.AnyAsync(s => s.Id == siteId, ct))
                {
                    return Results.NotFound();
                }

                var dept = new Department { Id = Guid.CreateVersion7(), TenantId = ctx.TenantId!.Value, SiteId = siteId, Name = req.Name.Trim(), CreatedAt = clock.GetUtcNow() };
                db.Departments.Add(dept);
                try
                {
                    await db.SaveChangesWithAuditAsync(new AuditRecord("core.tenancy.department.created", "department", dept.Id.ToString()), ct);
                }
                catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
                {
                    return Results.Conflict(new { title = $"Department '{req.Name}' already exists at this site." });
                }

                return Results.Created($"/api/core/tenancy/sites/{siteId}/departments/{dept.Id}", new DepartmentDto(dept.Id, dept.SiteId, dept.Name));
            })
            .RequirePermission("core.tenancy.structure.manage");

        MapStructureChanges(g);
    }

    private static Dictionary<string, string[]>? NameErrors(string? name) =>
        string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200
            ? new Dictionary<string, string[]> { ["name"] = ["Name is required (max 200 characters)."] }
            : null;

    private static bool IsUniqueViolation(DbUpdateException ex) => ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    /// <summary>Rename, move and delete. Deletes refuse anything still in use, so nothing is left dangling.</summary>
    private static void MapStructureChanges(RouteGroupBuilder g)
    {
        g.MapPut("/organizations/{id:guid}", async (Guid id, UpdateOrganizationRequest req, TenancyDbContext db, CancellationToken ct) =>
            {
                if (NameErrors(req.Name) is { } errors)
                {
                    return Results.ValidationProblem(errors);
                }

                if (await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct) is not { } org)
                {
                    return Results.NotFound();
                }

                var before = org.Name;
                org.Name = req.Name.Trim();
                await db.SaveChangesWithAuditAsync(new AuditRecord("core.tenancy.organization.updated", "organization", org.Id.ToString(),
                    Details: new Dictionary<string, object?> { ["from"] = before, ["to"] = org.Name }), ct);
                return Results.Ok(new OrganizationDto(org.Id, org.Name));
            })
            .RequirePermission("core.tenancy.structure.manage");

        g.MapDelete("/organizations/{id:guid}", async (Guid id, TenancyDbContext db, CancellationToken ct) =>
            {
                if (await db.Organizations.FirstOrDefaultAsync(o => o.Id == id, ct) is not { } org)
                {
                    return Results.NotFound();
                }

                var sites = await db.Sites.CountAsync(s => s.OrganizationId == id, ct);
                if (sites > 0)
                {
                    return Results.Conflict(new { title = $"Move or delete its {sites} site(s) first." });
                }

                if (await db.Organizations.CountAsync(ct) == 1)
                {
                    return Results.Conflict(new { title = "The last organization cannot be deleted." });
                }

                db.Organizations.Remove(org);
                await db.SaveChangesWithAuditAsync(new AuditRecord("core.tenancy.organization.deleted", "organization", id.ToString(),
                    Details: new Dictionary<string, object?> { ["name"] = org.Name }), ct);
                return Results.NoContent();
            })
            .RequirePermission("core.tenancy.structure.manage");

        g.MapPut("/sites/{id:guid}", async (Guid id, UpdateSiteRequest req, TenancyDbContext db, CancellationToken ct) =>
            {
                var errors = NameErrors(req.Name) ?? [];
                if (string.IsNullOrWhiteSpace(req.TimeZone) || !TimeZoneInfo.TryFindSystemTimeZoneById(req.TimeZone, out _))
                {
                    errors["timeZone"] = ["Use an IANA time zone such as 'Asia/Kolkata' or 'Europe/Berlin'."];
                }

                if (!await db.Organizations.AnyAsync(o => o.Id == req.OrganizationId, ct))
                {
                    errors["organizationId"] = ["Organization not found."];
                }

                if (errors.Count > 0)
                {
                    return Results.ValidationProblem(errors);
                }

                if (await db.Sites.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } site)
                {
                    return Results.NotFound();
                }

                var moved = site.OrganizationId != req.OrganizationId;
                site.Name = req.Name.Trim();
                site.TimeZone = req.TimeZone;
                site.OrganizationId = req.OrganizationId;
                await db.SaveChangesWithAuditAsync(new AuditRecord(moved ? "core.tenancy.site.moved" : "core.tenancy.site.updated", "site", site.Id.ToString(),
                    Details: new Dictionary<string, object?> { ["code"] = site.Code, ["organizationId"] = site.OrganizationId }), ct);
                return Results.Ok(new SiteDto(site.Id, site.OrganizationId, site.Code, site.Name, site.TimeZone));
            })
            .RequirePermission("core.tenancy.structure.manage");

        g.MapDelete("/sites/{id:guid}", async (Guid id, TenancyDbContext db, IEnumerable<ISiteUsage> usages, CancellationToken ct) =>
            {
                if (await db.Sites.FirstOrDefaultAsync(s => s.Id == id, ct) is not { } site)
                {
                    return Results.NotFound();
                }

                var departments = await db.Departments.CountAsync(d => d.SiteId == id, ct);
                if (departments > 0)
                {
                    return Results.Conflict(new { title = $"Move or delete its {departments} department(s) first." });
                }

                if (await db.Sites.CountAsync(ct) == 1)
                {
                    return Results.Conflict(new { title = "The last site cannot be deleted." });
                }

                foreach (var usage in usages)
                {
                    if (await usage.DescribeUseAsync(id, ct) is { } reason)
                    {
                        return Results.Conflict(new { title = reason });
                    }
                }

                db.Sites.Remove(site);
                await db.SaveChangesWithAuditAsync(new AuditRecord("core.tenancy.site.deleted", "site", id.ToString(),
                    Details: new Dictionary<string, object?> { ["code"] = site.Code, ["name"] = site.Name }), ct);
                return Results.NoContent();
            })
            .RequirePermission("core.tenancy.structure.manage");

        g.MapPut("/departments/{id:guid}", async (Guid id, UpdateDepartmentRequest req, TenancyDbContext db, CancellationToken ct) =>
            {
                if (NameErrors(req.Name) is { } errors)
                {
                    return Results.ValidationProblem(errors);
                }

                if (!await db.Sites.AnyAsync(s => s.Id == req.SiteId, ct))
                {
                    return Results.ValidationProblem(new Dictionary<string, string[]> { ["siteId"] = ["Site not found."] });
                }

                if (await db.Departments.FirstOrDefaultAsync(d => d.Id == id, ct) is not { } dept)
                {
                    return Results.NotFound();
                }

                var moved = dept.SiteId != req.SiteId;
                dept.Name = req.Name.Trim();
                dept.SiteId = req.SiteId;
                try
                {
                    await db.SaveChangesWithAuditAsync(new AuditRecord(moved ? "core.tenancy.department.moved" : "core.tenancy.department.updated", "department",
                        dept.Id.ToString(), Details: new Dictionary<string, object?> { ["siteId"] = dept.SiteId, ["name"] = dept.Name }), ct);
                }
                catch (DbUpdateException ex) when (IsUniqueViolation(ex))
                {
                    return Results.Conflict(new { title = $"Department '{dept.Name}' already exists at that site." });
                }

                return Results.Ok(new DepartmentDto(dept.Id, dept.SiteId, dept.Name));
            })
            .RequirePermission("core.tenancy.structure.manage");

        g.MapDelete("/departments/{id:guid}", async (Guid id, TenancyDbContext db, CancellationToken ct) =>
            {
                if (await db.Departments.FirstOrDefaultAsync(d => d.Id == id, ct) is not { } dept)
                {
                    return Results.NotFound();
                }

                db.Departments.Remove(dept);
                await db.SaveChangesWithAuditAsync(new AuditRecord("core.tenancy.department.deleted", "department", id.ToString(),
                    Details: new Dictionary<string, object?> { ["name"] = dept.Name }), ct);
                return Results.NoContent();
            })
            .RequirePermission("core.tenancy.structure.manage");
    }
}
