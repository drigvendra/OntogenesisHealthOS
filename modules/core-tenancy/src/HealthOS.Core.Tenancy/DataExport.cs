using System.Globalization;
using System.IO.Compression;
using System.Text;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Core.Tenancy.Data;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.AspNetCore.Http;

namespace HealthOS.Core.Tenancy;

/// <summary>
/// "Export all my data": one ZIP with a CSV per table from every module that takes part (clinic records, specialty packs,
/// quality, organization), stored files such as photos and logos, and a README. Built in a temporary file that is deleted
/// once sent. Every export is audited.
/// </summary>
public sealed class OrganizationDataExport(IEnumerable<IModuleDataExport> modules, IRequestContext context, ITenantDirectory tenants, TenancyDbContext db, TimeProvider clock)
{
    public const string Permission = "core.tenancy.data.export";

    public async Task<IResult> ExportAsync(CancellationToken ct)
    {
        if (context.TenantId is not { } tenantId || await tenants.FindAsync(tenantId, ct).ConfigureAwait(false) is not { } tenant)
        {
            return Results.Problem(title: "Choose an organization first.", statusCode: StatusCodes.Status400BadRequest);
        }

        var now = clock.GetUtcNow();
        var file = new FileStream(Path.Combine(Path.GetTempPath(), $"healthos-export-{Guid.NewGuid():N}.zip"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
        try
        {
            var tables = new List<(string Module, ExportedTable Table)>();
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var module in modules.OrderBy(m => m.ModuleId, StringComparer.Ordinal))
                {
                    foreach (var t in await module.WriteAsync(zip, tenantId, ct).ConfigureAwait(false))
                    {
                        tables.Add((module.ModuleId, t));
                    }
                }

                await using var readme = new StreamWriter(zip.CreateEntry("README.txt").Open(), new UTF8Encoding(false));
                await readme.WriteAsync(Readme(tenant, now, tables)).ConfigureAwait(false);
            }

            await db.AppendAuditAsync(new AuditRecord("core.tenancy.data.exported", "tenant", tenantId.ToString(), Details: new Dictionary<string, object?>
            {
                ["tables"] = tables.Count,
                ["rows"] = tables.Sum(t => t.Table.Rows),
                ["files"] = tables.Sum(t => t.Table.Files),
            }), ct).ConfigureAwait(false);

            file.Position = 0;
            return Results.File(file, "application/zip", $"healthos-{tenant.Code}-{now:yyyy-MM-dd}.zip");
        }
        catch
        {
            await file.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static string Readme(TenantSummary tenant, DateTimeOffset at, List<(string Module, ExportedTable Table)> tables)
    {
        var s = new StringBuilder();
        s.AppendLine(CultureInfo.InvariantCulture, $"HealthOS data export for {tenant.Name} ({tenant.Code})");
        s.AppendLine(CultureInfo.InvariantCulture, $"Created {at:yyyy-MM-dd HH:mm} UTC");
        s.AppendLine();
        s.AppendLine("Each folder is one part of HealthOS; each .csv file is one table (UTF-8, comma-separated, first row = column names).");
        s.AppendLine("Dates and times are in UTC (ISO 8601). Amounts ending in _minor are in paise (divide by 100 for rupees).");
        s.AppendLine("Photos, signatures and logos are in the files/ folders; the CSV cell holds the file's path.");
        s.AppendLine("Text starting with = + - or @ is prefixed with an apostrophe so spreadsheets do not run it as a formula.");
        s.AppendLine("Left out: link secrets (columns ending in token/secret), the audit log and uploaded documents (download those from their pages).");
        s.AppendLine();
        s.AppendLine("This file contains personal and health information. Store it securely and delete copies you no longer need.");
        s.AppendLine();
        foreach (var (module, t) in tables)
        {
            s.AppendLine(CultureInfo.InvariantCulture, $"{t.Path}\t{t.Rows} rows{(t.Files > 0 ? $", {t.Files} files" : string.Empty)}\t({module})");
        }

        return s.ToString();
    }
}
