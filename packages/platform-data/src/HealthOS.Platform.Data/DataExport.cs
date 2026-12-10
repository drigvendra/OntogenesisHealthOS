using System.Collections;
using System.Globalization;
using System.IO.Compression;
using System.Linq.Expressions;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace HealthOS.Platform.Data;

/// <summary>One module's share of an organization's "export all my data" archive.</summary>
public interface IModuleDataExport
{
    string ModuleId { get; }

    /// <summary>Writes one CSV per tenant-owned table (and any stored files) under <c>{folder}/</c>; returns tables written.</summary>
    Task<IReadOnlyList<ExportedTable>> WriteAsync(ZipArchive zip, Guid tenantId, CancellationToken ct);
}

public sealed record ExportedTable(string Path, int Rows, int Files);

/// <summary>
/// Exports every tenant-owned table of a module's DbContext: each entity with a <c>TenantId</c> becomes a CSV with one column
/// per stored property (named as in the database); binary columns (photos, signatures, logos) are written as separate files
/// and the CSV holds their path. Rows are read through the module's own role, filtered to the tenant and also limited by
/// row-level security. Secret columns (names ending in "Token" or "Secret") are left out: they unlock links, not data.
/// </summary>
public sealed class ModuleDataExport<TContext>(TContext db, string moduleId, string folder) : IModuleDataExport where TContext : ModuleDbContext
{
    public string ModuleId => moduleId;

    public async Task<IReadOnlyList<ExportedTable>> WriteAsync(ZipArchive zip, Guid tenantId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(zip);
        var tables = new List<ExportedTable>();
        foreach (var entity in db.Model.GetEntityTypes().Where(e => !e.IsOwned() && e.GetTableName() is not null && e.ClrType.GetProperty("TenantId")?.PropertyType == typeof(Guid))
                     .OrderBy(e => e.GetTableName(), StringComparer.Ordinal))
        {
            var method = typeof(ModuleDataExport<TContext>).GetMethod(nameof(WriteTableAsync), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .MakeGenericMethod(entity.ClrType);
            tables.Add(await ((Task<ExportedTable>)method.Invoke(this, [zip, entity, tenantId, ct])!).ConfigureAwait(false));
        }

        return tables;
    }

    private async Task<ExportedTable> WriteTableAsync<T>(ZipArchive zip, IEntityType entity, Guid tenantId, CancellationToken ct) where T : class
    {
        var table = entity.GetTableName()!;
        var store = StoreObjectIdentifier.Table(table, entity.GetSchema());
        var columns = entity.GetProperties()
            .Where(p => !p.IsShadowProperty() && !p.Name.EndsWith("Token", StringComparison.Ordinal) && !p.Name.EndsWith("Secret", StringComparison.Ordinal))
            .Select(p => (Property: p, Name: p.GetColumnName(store) ?? p.Name, Getter: p.GetGetter()))
            .ToList();
        var key = entity.FindPrimaryKey()?.Properties.Select(p => p.GetGetter()).ToList() ?? [];

        var row = Expression.Parameter(typeof(T), "x");
        var filter = Expression.Lambda<Func<T, bool>>(Expression.Equal(Expression.Property(row, "TenantId"), Expression.Constant(tenantId)), row);

        var path = $"{folder}/{table}.csv";
        int rows = 0, files = 0;
        // A zip being written can have only one entry open, so the CSV is built in memory while files are added.
        var csv = new StringBuilder();
        csv.AppendLine(string.Join(',', columns.Select(c => Csv(c.Name))));
        await foreach (var item in db.Set<T>().AsNoTracking().Where(filter).AsAsyncEnumerable().WithCancellation(ct).ConfigureAwait(false))
        {
            var id = string.Join('_', key.Select(k => Format(k.GetClrValue(item))));
            var cells = new List<string>(columns.Count);
            foreach (var (property, name, getter) in columns)
            {
                var value = getter.GetClrValue(item);
                if (value is byte[] bytes)
                {
                    var file = $"{folder}/files/{table}/{id}-{name}{Extension(bytes)}";
                    await using (var fs = zip.CreateEntry(file, CompressionLevel.NoCompression).Open())
                    {
                        await fs.WriteAsync(bytes, ct).ConfigureAwait(false);
                    }

                    files++;
                    cells.Add(Csv(file));
                    continue;
                }

                cells.Add(Csv(Format(value), property.ClrType == typeof(string)));
            }

            csv.AppendLine(string.Join(',', cells));
            rows++;
        }

        await using (var stream = zip.CreateEntry(path, CompressionLevel.Optimal).Open())
        await using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
        {
            await writer.WriteAsync(csv, ct).ConfigureAwait(false);
        }

        return new ExportedTable(path, rows, files);
    }

    private static string Format(object? value) => value switch
    {
        null => string.Empty,
        DateTimeOffset d => d.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        DateTime d => d.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm", CultureInfo.InvariantCulture),
        bool b => b ? "true" : "false",
        string s => s,
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        IEnumerable e => string.Join("; ", e.Cast<object?>().Select(Format)),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>RFC 4180 quoting; text that a spreadsheet would run as a formula is prefixed with an apostrophe.</summary>
    internal static string Csv(string value, bool text = true)
    {
        if (text && value.Length > 0 && "=+-@\t\r".Contains(value[0], StringComparison.Ordinal))
        {
            value = "'" + value;
        }

        return value.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
    }

    private static string Extension(byte[] b) =>
        b.Length > 3 && b[0] == 0x89 && b[1] == 0x50 ? ".png"
        : b.Length > 2 && b[0] == 0xFF && b[1] == 0xD8 ? ".jpg"
        : b.Length > 11 && b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P' ? ".webp"
        : b.Length > 3 && b[0] == (byte)'%' && b[1] == (byte)'P' ? ".pdf"
        : ".bin";
}

public static class DataExportServiceCollectionExtensions
{
    /// <summary>Includes this module's tenant-owned tables in the organization's data export, under <paramref name="folder"/>.</summary>
    public static IServiceCollection AddModuleDataExport<TContext>(this IServiceCollection services, string moduleId, string folder)
        where TContext : ModuleDbContext =>
        services.AddScoped<IModuleDataExport>(sp => new ModuleDataExport<TContext>(sp.GetRequiredService<TContext>(), moduleId, folder));
}
