namespace HealthOS.Core.Subscriptions.Contracts;

public static class BillingPeriods
{
    public const string Monthly = "monthly";
    public const string Yearly = "yearly";

    public static bool IsKnown(string? period) => period is Monthly or Yearly;
}

public static class InvoiceStatuses
{
    public const string Open = "open";
    public const string Paid = "paid";
    public const string Void = "void";
}

public static class InvoiceKinds
{
    /// <summary>The first period of a new subscription.</summary>
    public const string New = "new";

    /// <summary>Part of the current period for what was added mid-period (add-ons, a higher plan).</summary>
    public const string Change = "change";

    /// <summary>The next full period.</summary>
    public const string Renewal = "renewal";
}

/// <summary>A plan as offered: base price per location and month, users included per location, licensed features included.</summary>
public sealed record PlanDto(string Code, string Name, string Description, long MonthlyPerLocationMinor, int IncludedUsersPerLocation, long ExtraUserMonthlyMinor,
    IReadOnlyList<string> Features);

/// <summary>A module that can be added to a plan, priced per location and month. <paramref name="Requires"/>: licensed features it needs.</summary>
public sealed record AddOnDto(string Feature, string Name, string Description, long MonthlyPerLocationMinor, IReadOnlyList<string> Requires);

public sealed record CatalogDto(string Currency, string TaxName, decimal TaxPercent, int YearlyMonthsCharged, int GraceDays, IReadOnlyList<PlanDto> Plans,
    IReadOnlyList<AddOnDto> AddOns, string Note);

/// <summary>One priced line: <paramref name="Quantity"/> × <paramref name="UnitMinor"/> = <paramref name="AmountMinor"/>.</summary>
public sealed record PriceLineDto(string Kind, string Code, string Description, int Quantity, long UnitMinor, long AmountMinor);

public sealed record QuoteDto(string Currency, string Period, IReadOnlyList<PriceLineDto> Lines, long SubtotalMinor, string TaxName, decimal TaxPercent,
    long TaxMinor, long TotalMinor);

/// <summary>
/// What a change would cost: <paramref name="DueNow"/> for the rest of the current period (null when nothing is added),
/// <paramref name="NextRenewal"/> for the next full period; removals and a lower plan take effect at renewal.
/// </summary>
public sealed record ChangeQuoteDto(QuoteDto? DueNow, QuoteDto NextRenewal, IReadOnlyList<string> Added, IReadOnlyList<string> RemovedAtRenewal,
    string? PlanAtRenewal, string? PeriodAtRenewal);

public sealed record InvoiceDto(Guid Id, string Number, string Kind, DateTimeOffset PeriodStart, DateTimeOffset PeriodEnd, DateTimeOffset IssuedAt,
    DateTimeOffset DueAt, QuoteDto Quote, string Status, DateTimeOffset? PaidAt, string? PaymentMethod, string? PaymentReference);

public sealed record SubscriptionItemDto(string Feature, string Name, DateTimeOffset AddedAt, bool RemovedAtRenewal);

/// <summary>
/// The organization's subscription. Status: "active", "payment-due" (an invoice is open), "cancelling" (ends at the period end)
/// or "ended".
/// </summary>
public sealed record SubscriptionDto(Guid Id, string PlanCode, string PlanName, string Period, string Status, DateTimeOffset CurrentPeriodStart,
    DateTimeOffset CurrentPeriodEnd, bool CancelAtPeriodEnd, string? PlanAtRenewal, string? PeriodAtRenewal, IReadOnlyList<SubscriptionItemDto> AddOns,
    QuoteDto NextRenewal);

public sealed record UsageDto(int Locations, int Users);

public sealed record BillingViewDto(CatalogDto Catalog, SubscriptionDto? Subscription, UsageDto Usage, IReadOnlyList<InvoiceDto> Invoices,
    bool SimulatedPayments, bool CanManage);

/// <summary>A row of the platform overview: one organization's subscription and what it owes.</summary>
public sealed record SubscriptionOverviewDto(Guid TenantId, string TenantName, string TenantCode, string PlanName, string Period, string Status,
    DateTimeOffset CurrentPeriodEnd, long MonthlyValueMinor, long OpenMinor, int OpenInvoices);

public sealed record PlatformOverviewDto(string Currency, long MonthlyRecurringMinor, long OpenMinor, int Active, int PaymentDue, int Cancelling, int Ended,
    IReadOnlyList<SubscriptionOverviewDto> Subscriptions);
