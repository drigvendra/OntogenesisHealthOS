using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed class Expense
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public DateOnly SpentOn { get; set; }
    public required string Category { get; set; }
    public required string Description { get; set; }
    public long AmountMinor { get; set; }
    public required string Currency { get; set; }
    public required string Method { get; set; }
    public string? PaidTo { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    public Guid? VoidedBy { get; set; }
    public string? VoidReason { get; set; }
}

public sealed class DayClosing
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public DateOnly Day { get; set; }
    public required string Currency { get; set; }
    public long CollectedMinor { get; set; }
    public long CashCollectedMinor { get; set; }
    public long CashExpensesMinor { get; set; }
    public long ExpectedCashMinor { get; set; }
    public long CountedCashMinor { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset ClosedAt { get; set; }
    public Guid ClosedBy { get; set; }
}

public sealed record ExpenseRequest(DateOnly SpentOn, string? Category, string? Description, long AmountMinor, string? Method, string? PaidTo);

public sealed record VoidExpenseRequest(string? Reason);

public sealed record ExpenseDto(Guid Id, DateOnly SpentOn, string Category, string Description, long AmountMinor, string Currency, string Method, string? PaidTo,
    DateTimeOffset CreatedAt, string? CreatedByName, bool Voided, string? VoidReason);

public sealed record CloseDayRequest(DateOnly Day, long CountedCashMinor, string? Note);

/// <summary>The day's money in one place: collections by method, expenses, cash expected in the drawer and, once closed, what was counted.</summary>
public sealed record DayCloseSheet(DateOnly Day, string Currency, CashDaySummary Collections, IReadOnlyList<ExpenseDto> Expenses, long ExpensesMinor, long CashExpensesMinor,
    long ExpectedCashMinor, DayClosingDto? Closing);

public sealed record DayClosingDto(DateTimeOffset ClosedAt, string? ClosedByName, long ExpectedCashMinor, long CountedCashMinor, long DifferenceMinor, string? Note);

/// <summary>
/// Clinic expenses (rent, salaries, lab bills, supplies, petty cash) and the daily closing: at the end of the day the front desk
/// counts the cash, HealthOS compares it with cash received less cash refunds and cash expenses, and the closing is kept as a
/// record (one per day; it is not changed afterwards). Expenses are voided with a reason, never deleted.
/// </summary>
public sealed class ExpenseService(ClinicDbContext db, ClinicReports reports, ClinicNames names, ISettingsReader settings, IRequestContext ctx, TimeProvider clock)
{
    public static readonly string[] Categories = ["supplies", "lab", "rent", "salaries", "utilities", "equipment", "marketing", "petty-cash", "other"];

    public async Task<ClinicResult<IReadOnlyList<ExpenseDto>>> ListAsync(DateOnly? from, DateOnly? to, CancellationToken ct)
    {
        var end = to ?? DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var start = from ?? end.AddDays(-30);
        if (start > end || end.DayNumber - start.DayNumber > 366)
        {
            return ClinicResult<IReadOnlyList<ExpenseDto>>.Invalid("Choose a period of at most one year.");
        }

        var rows = await db.Set<Expense>().AsNoTracking().Where(e => e.SpentOn >= start && e.SpentOn <= end).OrderByDescending(e => e.SpentOn).ThenByDescending(e => e.CreatedAt)
            .Take(1000).ToListAsync(ct).ConfigureAwait(false);
        return ClinicResult<IReadOnlyList<ExpenseDto>>.Ok(await DtosAsync(rows, ct).ConfigureAwait(false));
    }

    public async Task<ClinicResult<ExpenseDto>> AddAsync(ExpenseRequest req, CancellationToken ct)
    {
        var category = string.IsNullOrWhiteSpace(req.Category) ? "other" : req.Category.Trim();
        var method = string.IsNullOrWhiteSpace(req.Method) ? "cash" : req.Method.Trim();
        var description = req.Description?.Trim() ?? "";
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(1);
        if (!Categories.Contains(category) || !BillingService.Methods.Contains(method) || description.Length is < 2 or > 200 || req.AmountMinor is <= 0 or > 100_000_000_00
            || req.PaidTo is { Length: > 100 } || req.SpentOn > today || req.SpentOn < today.AddDays(-400))
        {
            return ClinicResult<ExpenseDto>.Invalid("Give the date (not in the future), a category, a description (2-200 characters), an amount above zero and how it was paid.");
        }

        if (await db.Set<DayClosing>().AnyAsync(c => c.Day == req.SpentOn, ct).ConfigureAwait(false) && method == "cash")
        {
            return ClinicResult<ExpenseDto>.Fail(ClinicProblems.Conflict, "That day's cash is already closed. Record the cash expense on today's date.");
        }

        var now = clock.GetUtcNow();
        var currency = (await settings.GetAsync(BillingService.CurrencySetting, null, ct).ConfigureAwait(false)).Value.GetString() ?? "INR";
        var e = new Expense
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, SpentOn = req.SpentOn, Category = category, Description = description, AmountMinor = req.AmountMinor,
            Currency = currency, Method = method, PaidTo = string.IsNullOrWhiteSpace(req.PaidTo) ? null : req.PaidTo.Trim(), CreatedAt = now, CreatedBy = ctx.UserId!.Value,
        };
        db.Set<Expense>().Add(e);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.expense.recorded", "expense", e.Id.ToString(),
            Details: new Dictionary<string, object?> { ["amountMinor"] = e.AmountMinor, ["category"] = category }), ct).ConfigureAwait(false);
        return ClinicResult<ExpenseDto>.Ok((await DtosAsync([e], ct).ConfigureAwait(false))[0]);
    }

    public async Task<ClinicResult<ExpenseDto>> VoidAsync(Guid id, VoidExpenseRequest req, CancellationToken ct)
    {
        var reason = req.Reason?.Trim() ?? "";
        if (reason.Length is < 3 or > 200)
        {
            return ClinicResult<ExpenseDto>.Invalid("Give a reason (3-200 characters).");
        }

        if (await db.Set<Expense>().SingleOrDefaultAsync(e => e.Id == id, ct).ConfigureAwait(false) is not { } e)
        {
            return ClinicResult<ExpenseDto>.NotFound("Expense");
        }

        if (e.VoidedAt is not null)
        {
            return ClinicResult<ExpenseDto>.Fail(ClinicProblems.Conflict, "This expense is already void.");
        }

        if (e.Method == "cash" && await db.Set<DayClosing>().AnyAsync(c => c.Day == e.SpentOn, ct).ConfigureAwait(false))
        {
            return ClinicResult<ExpenseDto>.Fail(ClinicProblems.Conflict, "That day's cash is already closed; the expense stays on the closing sheet.");
        }

        (e.VoidedAt, e.VoidedBy, e.VoidReason) = (clock.GetUtcNow(), ctx.UserId!.Value, reason);
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.expense.voided", "expense", e.Id.ToString()), ct).ConfigureAwait(false);
        return ClinicResult<ExpenseDto>.Ok((await DtosAsync([e], ct).ConfigureAwait(false))[0]);
    }

    public async Task<DayCloseSheet> SheetAsync(DateOnly? day, CancellationToken ct)
    {
        var collections = await reports.CashDayAsync(day, ct).ConfigureAwait(false);
        var d = collections.Day;
        var expenses = await DtosAsync(await db.Set<Expense>().AsNoTracking().Where(e => e.SpentOn == d).OrderBy(e => e.CreatedAt).ToListAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        var live = expenses.Where(e => !e.Voided).ToList();
        var cashExpenses = live.Where(e => e.Method == "cash").Sum(e => e.AmountMinor);
        var cash = collections.Methods.FirstOrDefault(m => m.Method == "cash");
        var expected = (cash?.ReceivedMinor ?? 0) - (cash?.RefundedMinor ?? 0) - cashExpenses;
        var closing = await db.Set<DayClosing>().AsNoTracking().SingleOrDefaultAsync(c => c.Day == d, ct).ConfigureAwait(false);
        return new DayCloseSheet(d, collections.Currency, collections, expenses, live.Sum(e => e.AmountMinor), cashExpenses, expected,
            closing is null ? null : new DayClosingDto(closing.ClosedAt, await names.NameAsync(closing.ClosedBy, ct).ConfigureAwait(false), closing.ExpectedCashMinor,
                closing.CountedCashMinor, closing.CountedCashMinor - closing.ExpectedCashMinor, closing.Note));
    }

    public async Task<ClinicResult<DayCloseSheet>> CloseAsync(CloseDayRequest req, CancellationToken ct)
    {
        if (req.CountedCashMinor < 0 || req.Note is { Length: > 300 })
        {
            return ClinicResult<DayCloseSheet>.Invalid("Give the cash counted (0 or more) and a note of up to 300 characters.");
        }

        var sheet = await SheetAsync(req.Day, ct).ConfigureAwait(false);
        if (sheet.Day > (await reports.CashDayAsync(null, ct).ConfigureAwait(false)).Day)
        {
            return ClinicResult<DayCloseSheet>.Invalid("A day can be closed once it has started.");
        }

        if (sheet.Closing is not null)
        {
            return ClinicResult<DayCloseSheet>.Fail(ClinicProblems.Conflict, "This day is already closed.");
        }

        if (req.CountedCashMinor != sheet.ExpectedCashMinor && string.IsNullOrWhiteSpace(req.Note))
        {
            return ClinicResult<DayCloseSheet>.Invalid("The counted cash differs from what was expected. Add a note explaining the difference.");
        }

        var cash = sheet.Collections.Methods.FirstOrDefault(m => m.Method == "cash");
        db.Set<DayClosing>().Add(new DayClosing
        {
            Id = Guid.CreateVersion7(clock.GetUtcNow()), TenantId = ctx.TenantId!.Value, Day = sheet.Day, Currency = sheet.Currency, CollectedMinor = sheet.Collections.NetMinor,
            CashCollectedMinor = (cash?.ReceivedMinor ?? 0) - (cash?.RefundedMinor ?? 0), CashExpensesMinor = sheet.CashExpensesMinor, ExpectedCashMinor = sheet.ExpectedCashMinor,
            CountedCashMinor = req.CountedCashMinor, Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(), ClosedAt = clock.GetUtcNow(), ClosedBy = ctx.UserId!.Value,
        });
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.day.closed", "day", sheet.Day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                Details: new Dictionary<string, object?> { ["expectedMinor"] = sheet.ExpectedCashMinor, ["countedMinor"] = req.CountedCashMinor }), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            return ClinicResult<DayCloseSheet>.Fail(ClinicProblems.Conflict, "This day is already closed.");
        }

        return ClinicResult<DayCloseSheet>.Ok(await SheetAsync(req.Day, ct).ConfigureAwait(false));
    }

    private async Task<List<ExpenseDto>> DtosAsync(IEnumerable<Expense> rows, CancellationToken ct)
    {
        var list = new List<ExpenseDto>();
        foreach (var e in rows)
        {
            list.Add(new ExpenseDto(e.Id, e.SpentOn, e.Category, e.Description, e.AmountMinor, e.Currency, e.Method, e.PaidTo, e.CreatedAt,
                await names.NameAsync(e.CreatedBy, ct).ConfigureAwait(false), e.VoidedAt is not null, e.VoidReason));
        }

        return list;
    }
}
