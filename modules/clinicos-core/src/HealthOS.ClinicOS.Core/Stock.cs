using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed class StockItem
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Name { get; set; }
    public required string Category { get; set; }
    public required string Unit { get; set; }
    public string? Sku { get; set; }
    public int Quantity { get; set; }
    public int ReorderLevel { get; set; }
    public long? CostMinor { get; set; }
    public bool Active { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class StockMovement
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ItemId { get; set; }
    public required string Kind { get; set; }
    public int Quantity { get; set; }
    public int QuantityAfter { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
}

public sealed record StockItemRequest(string Name, string? Category, string? Unit, string? Sku, int ReorderLevel, long? CostMinor, bool? Active, int? OpeningQuantity = null);

public sealed record StockItemDto(Guid Id, string Name, string Category, string Unit, string? Sku, int Quantity, int ReorderLevel, long? CostMinor, bool Active, bool Low, DateTimeOffset UpdatedAt);

/// <summary>Received (adds), used (takes away) or counted (sets the quantity to what is on the shelf).</summary>
public sealed record StockMovementRequest(string Kind, int Quantity, string? Note);

public sealed record StockMovementDto(Guid Id, string Kind, int Quantity, int QuantityAfter, string? Note, DateTimeOffset CreatedAt, string? CreatedByName);

/// <summary>
/// Simple stock keeping for consumables, medicines, frames and lenses: items with a reorder level, and every change as a
/// movement (received, used, counted) so the history explains the quantity. Quantities never go below zero.
/// </summary>
public sealed class StockService(ClinicDbContext db, ClinicNames names, IRequestContext ctx, TimeProvider clock)
{
    public const string Permission = "clinicos.stock.manage";
    public static readonly string[] Categories = ["consumable", "medicine", "frame", "lens", "equipment", "other"];
    public static readonly string[] Kinds = ["received", "used", "counted"];

    public async Task<IReadOnlyList<StockItemDto>> ListAsync(bool includeInactive, CancellationToken ct) =>
        (await db.Set<StockItem>().AsNoTracking().Where(i => includeInactive || i.Active).OrderBy(i => i.Category).ThenBy(i => i.Name).ToListAsync(ct).ConfigureAwait(false))
            .Select(Dto).ToList();

    public async Task<ClinicResult<StockItemDto>> SaveAsync(Guid? id, StockItemRequest req, CancellationToken ct)
    {
        var name = req.Name?.Trim() ?? "";
        var category = string.IsNullOrWhiteSpace(req.Category) ? "consumable" : req.Category.Trim();
        var unit = string.IsNullOrWhiteSpace(req.Unit) ? "piece" : req.Unit.Trim();
        if (name.Length is < 2 or > 120 || !Categories.Contains(category) || unit.Length > 20 || req.Sku is { Length: > 40 }
            || req.ReorderLevel is < 0 or > 100000 || req.CostMinor is < 0 || req.OpeningQuantity is < 0 or > 1000000)
        {
            return ClinicResult<StockItemDto>.Invalid($"Give a name (2-120 characters), a category ({string.Join(", ", Categories)}), a unit up to 20 characters and a reorder level of 0 or more.");
        }

        var now = clock.GetUtcNow();
        StockItem item;
        if (id is { } existing)
        {
            if (await db.Set<StockItem>().SingleOrDefaultAsync(i => i.Id == existing, ct).ConfigureAwait(false) is not { } found)
            {
                return ClinicResult<StockItemDto>.NotFound("Stock item");
            }

            item = found;
        }
        else
        {
            item = new StockItem { Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, Name = name, Category = category, Unit = unit, CreatedAt = now, Active = true };
            db.Set<StockItem>().Add(item);
            if (req.OpeningQuantity is > 0 and var opening)
            {
                item.Quantity = opening;
                db.Set<StockMovement>().Add(new StockMovement
                {
                    Id = Guid.CreateVersion7(now), TenantId = item.TenantId, ItemId = item.Id, Kind = "counted", Quantity = opening, QuantityAfter = opening,
                    Note = "Opening stock", CreatedAt = now, CreatedBy = ctx.UserId!.Value,
                });
            }
        }

        (item.Name, item.Category, item.Unit, item.Sku, item.ReorderLevel, item.CostMinor, item.UpdatedAt) =
            (name, category, unit, string.IsNullOrWhiteSpace(req.Sku) ? null : req.Sku.Trim(), req.ReorderLevel, req.CostMinor, now);
        item.Active = req.Active ?? item.Active;
        await db.SaveChangesWithAuditAsync(new AuditRecord(id is null ? "clinicos.stock.item.added" : "clinicos.stock.item.updated", "stock-item", item.Id.ToString()), ct).ConfigureAwait(false);
        return ClinicResult<StockItemDto>.Ok(Dto(item));
    }

    public async Task<ClinicResult<StockItemDto>> MoveAsync(Guid id, StockMovementRequest req, CancellationToken ct)
    {
        if (!Kinds.Contains(req.Kind) || req.Quantity < 0 || req.Quantity > 1000000 || (req.Kind != "counted" && req.Quantity == 0) || req.Note is { Length: > 200 })
        {
            return ClinicResult<StockItemDto>.Invalid("Choose received, used or counted, a quantity above zero (or the counted quantity) and a note of up to 200 characters.");
        }

        if (await db.Set<StockItem>().SingleOrDefaultAsync(i => i.Id == id, ct).ConfigureAwait(false) is not { } item)
        {
            return ClinicResult<StockItemDto>.NotFound("Stock item");
        }

        var after = req.Kind switch { "received" => item.Quantity + req.Quantity, "used" => item.Quantity - req.Quantity, _ => req.Quantity };
        if (after < 0)
        {
            return ClinicResult<StockItemDto>.Fail(ClinicProblems.Conflict, $"Only {item.Quantity} {item.Unit} in stock. Count the shelf if the number is wrong.");
        }

        var now = clock.GetUtcNow();
        db.Set<StockMovement>().Add(new StockMovement
        {
            Id = Guid.CreateVersion7(now), TenantId = item.TenantId, ItemId = item.Id, Kind = req.Kind, Quantity = after - item.Quantity, QuantityAfter = after,
            Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(), CreatedAt = now, CreatedBy = ctx.UserId!.Value,
        });
        (item.Quantity, item.UpdatedAt) = (after, now);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.stock.moved", "stock-item", item.Id.ToString(),
            Details: new Dictionary<string, object?> { ["kind"] = req.Kind, ["quantityAfter"] = after }), ct).ConfigureAwait(false);
        return ClinicResult<StockItemDto>.Ok(Dto(item));
    }

    public async Task<ClinicResult<IReadOnlyList<StockMovementDto>>> HistoryAsync(Guid id, CancellationToken ct)
    {
        if (!await db.Set<StockItem>().AnyAsync(i => i.Id == id, ct).ConfigureAwait(false))
        {
            return ClinicResult<IReadOnlyList<StockMovementDto>>.NotFound("Stock item");
        }

        var rows = await db.Set<StockMovement>().AsNoTracking().Where(m => m.ItemId == id).OrderByDescending(m => m.CreatedAt).Take(200).ToListAsync(ct).ConfigureAwait(false);
        var list = new List<StockMovementDto>(rows.Count);
        foreach (var m in rows)
        {
            list.Add(new StockMovementDto(m.Id, m.Kind, m.Quantity, m.QuantityAfter, m.Note, m.CreatedAt, await names.NameAsync(m.CreatedBy, ct).ConfigureAwait(false)));
        }

        return ClinicResult<IReadOnlyList<StockMovementDto>>.Ok(list);
    }

    private static StockItemDto Dto(StockItem i) =>
        new(i.Id, i.Name, i.Category, i.Unit, i.Sku, i.Quantity, i.ReorderLevel, i.CostMinor, i.Active, i.Active && i.Quantity <= i.ReorderLevel, i.UpdatedAt);
}
