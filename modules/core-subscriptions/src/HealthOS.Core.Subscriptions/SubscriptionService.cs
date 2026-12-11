using System.Security.Cryptography;
using System.Text.Json;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Subscriptions.Contracts;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace HealthOS.Core.Subscriptions;

public sealed record SubscriptionRequest(string? Plan, string? Period, IReadOnlyList<string>? AddOns);

/// <summary>Outcome of a request: a value, or field problems (400), a conflict (409) or not found (404).</summary>
public sealed record SubscriptionResult<T>(T? Value, IReadOnlyDictionary<string, string[]>? Problems = null, string? Conflict = null, bool NotFound = false)
{
    public static SubscriptionResult<T> Ok(T value) => new(value);

    public static SubscriptionResult<T> Invalid(Dictionary<string, string[]> problems) => new(default, problems);

    public static SubscriptionResult<T> Refused(string conflict) => new(default, Conflict: conflict);

    public static SubscriptionResult<T> Missing() => new(default, NotFound: true);
}

/// <summary>
/// The active organization's subscription: choosing a plan and add-ons (with a price preview), cancelling at the period end,
/// paying invoices (simulated until a payment gateway is connected) and renewing each period. Paying extends the licences of
/// what the invoice covers to the period end plus the catalog's grace days; nothing here ever shortens a licence.
/// </summary>
public sealed class SubscriptionService(
    SubscriptionsDbContext db,
    Catalog catalog,
    IRequestContext ctx,
    TimeProvider clock,
    IConfiguration configuration,
    IReadOnlyList<IHealthOsModule> modules,
    ILicenseAdministration licences,
    IModuleAdministration moduleAdmin,
    ISiteCounter sites,
    IMemberDirectory members)
{
    public const string SimulatedPaymentsSetting = "Subscriptions:SimulatedPayments";
    public const string SimulatedMethod = "simulated";
    private const int EntitlementReadOnlyDays = 30;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public bool SimulatedPayments => configuration.GetValue(SimulatedPaymentsSetting, false);

    private Guid Tenant => ctx.TenantId ?? throw new InvalidOperationException("No active organization.");

    public CatalogDto CatalogView()
    {
        var requires = Pricing.Requirements(catalog, modules);
        return new CatalogDto(catalog.Currency, catalog.TaxName, catalog.TaxPercent, catalog.YearlyMonthsCharged, catalog.GraceDays,
            catalog.Plans.Select(p => new PlanDto(p.Code, p.Name, p.Description, p.MonthlyPerLocationMinor, p.IncludedUsersPerLocation, p.ExtraUserMonthlyMinor, p.Features)).ToList(),
            catalog.AddOns.Where(a => requires.ContainsKey(a.Feature))
                .Select(a => new AddOnDto(a.Feature, a.Name, a.Description, a.MonthlyPerLocationMinor, requires[a.Feature])).ToList(),
            catalog.Note);
    }

    public async Task<BillingViewDto> ViewAsync(bool canManage, CancellationToken ct)
    {
        await RenewDueAsync(clock.GetUtcNow(), ct).ConfigureAwait(false);
        var usage = await UsageAsync(ct).ConfigureAwait(false);
        var sub = await db.Subscriptions.AsNoTracking().SingleOrDefaultAsync(ct).ConfigureAwait(false);
        var invoices = await db.Invoices.AsNoTracking().OrderByDescending(i => i.IssuedAt).ThenByDescending(i => i.Number).Take(50).ToListAsync(ct).ConfigureAwait(false);
        return new BillingViewDto(CatalogView(), sub is null ? null : await ToDtoAsync(sub, usage, ct).ConfigureAwait(false), usage,
            invoices.Select(ToDto).ToList(), SimulatedPayments, canManage);
    }

    /// <summary>What choosing <paramref name="req"/> would cost now and at the next renewal, without changing anything.</summary>
    public async Task<SubscriptionResult<ChangeQuoteDto>> QuoteAsync(SubscriptionRequest req, CancellationToken ct)
    {
        var (plan, period, addOns, problems) = Validate(req);
        if (problems.Count > 0)
        {
            return SubscriptionResult<ChangeQuoteDto>.Invalid(problems);
        }

        var usage = await UsageAsync(ct).ConfigureAwait(false);
        var sub = await CurrentAsync(ct).ConfigureAwait(false);
        var items = sub is null ? [] : await ActiveItemsAsync(sub.Id, ct).ConfigureAwait(false);
        return SubscriptionResult<ChangeQuoteDto>.Ok(Plan(sub, items, plan!, period!, addOns, usage, clock.GetUtcNow()).Quote);
    }

    /// <summary>Starts a subscription (first invoice for the whole period) or changes the current one (an invoice for what is added now).</summary>
    public async Task<SubscriptionResult<ChangeQuoteDto>> ApplyAsync(SubscriptionRequest req, CancellationToken ct)
    {
        var (plan, period, addOns, problems) = Validate(req);
        if (problems.Count > 0)
        {
            return SubscriptionResult<ChangeQuoteDto>.Invalid(problems);
        }

        var now = clock.GetUtcNow();
        await RenewDueAsync(now, ct).ConfigureAwait(false);
        var usage = await UsageAsync(ct).ConfigureAwait(false);
        var sub = await db.Subscriptions.SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (sub is not null && sub.Status == "ended")
        {
            foreach (var old in await db.Items.Where(i => i.SubscriptionId == sub.Id && i.EndedAt == null).ToListAsync(ct).ConfigureAwait(false))
            {
                old.EndedAt = now;
            }

            sub.Status = "active";
            sub.PlanCode = plan!.Code;
            sub.Period = period!;
            sub.CurrentPeriodStart = now;
            sub.CurrentPeriodEnd = Pricing.PeriodEnd(now, period!);
            sub.CancelAtPeriodEnd = false;
            sub.NextPlanCode = null;
            sub.NextPeriod = null;
            sub.UpdatedAt = now;
            sub.UpdatedBy = ctx.UserId;
            return await StartAsync(sub, plan, period!, addOns, usage, now, ct).ConfigureAwait(false);
        }

        if (sub is null)
        {
            sub = new Subscription
            {
                Id = Guid.NewGuid(), TenantId = Tenant, PlanCode = plan!.Code, Period = period!, CurrentPeriodStart = now,
                CurrentPeriodEnd = Pricing.PeriodEnd(now, period!), CreatedAt = now, CreatedBy = ctx.UserId, UpdatedAt = now, UpdatedBy = ctx.UserId,
            };
            db.Subscriptions.Add(sub);
            return await StartAsync(sub, plan, period!, addOns, usage, now, ct).ConfigureAwait(false);
        }

        var items = await db.Items.Where(i => i.SubscriptionId == sub.Id && i.EndedAt == null).ToListAsync(ct).ConfigureAwait(false);
        var change = Plan(sub, items, plan!, period!, addOns, usage, now);
        if (change.UpgradeNow)
        {
            sub.PlanCode = plan!.Code;
            sub.NextPlanCode = null;
        }
        else
        {
            sub.NextPlanCode = plan!.Code == sub.PlanCode ? null : plan.Code;
        }

        sub.NextPeriod = period == sub.Period ? null : period;
        sub.CancelAtPeriodEnd = false;
        sub.UpdatedAt = now;
        sub.UpdatedBy = ctx.UserId;
        foreach (var item in items)
        {
            item.RemoveAtRenewal = !addOns.Contains(item.Feature) || plan.Features.Contains(item.Feature);
        }

        foreach (var feature in addOns.Where(f => items.All(i => i.Feature != f)))
        {
            db.Items.Add(new SubscriptionItem { Id = Guid.NewGuid(), TenantId = Tenant, SubscriptionId = sub.Id, Feature = feature, AddedAt = now, AddedBy = ctx.UserId });
        }

        if (change.Quote.DueNow is { TotalMinor: > 0 } due)
        {
            await IssueAsync(sub, InvoiceKinds.Change, now, sub.CurrentPeriodEnd, due, change.Quote.Added, now, ct).ConfigureAwait(false);
        }

        await db.SaveChangesWithAuditAsync(new AuditRecord("core.subscriptions.changed", "subscription", sub.Id.ToString(), Details: new Dictionary<string, object?>
        {
            ["plan"] = sub.PlanCode, ["planAtRenewal"] = sub.NextPlanCode, ["periodAtRenewal"] = sub.NextPeriod,
            ["added"] = change.Quote.Added, ["removedAtRenewal"] = change.Quote.RemovedAtRenewal, ["dueNowMinor"] = change.Quote.DueNow?.TotalMinor ?? 0,
        }), ct).ConfigureAwait(false);
        return SubscriptionResult<ChangeQuoteDto>.Ok(change.Quote);
    }

    private async Task<SubscriptionResult<ChangeQuoteDto>> StartAsync(Subscription sub, CatalogPlan plan, string period, IReadOnlyList<string> addOns, UsageDto usage,
        DateTimeOffset now, CancellationToken ct)
    {
        foreach (var feature in addOns)
        {
            db.Items.Add(new SubscriptionItem { Id = Guid.NewGuid(), TenantId = Tenant, SubscriptionId = sub.Id, Feature = feature, AddedAt = now, AddedBy = ctx.UserId });
        }

        var quote = Pricing.Period(catalog, plan, period, addOns, usage.Locations, usage.Users);
        var features = plan.Features.Concat(addOns).Distinct(StringComparer.Ordinal).ToList();
        await IssueAsync(sub, InvoiceKinds.New, sub.CurrentPeriodStart, sub.CurrentPeriodEnd, quote, features, now, ct).ConfigureAwait(false);
        await db.SaveChangesWithAuditAsync(new AuditRecord("core.subscriptions.started", "subscription", sub.Id.ToString(), Details: new Dictionary<string, object?>
        {
            ["plan"] = plan.Code, ["period"] = period, ["addOns"] = addOns, ["totalMinor"] = quote.TotalMinor,
        }), ct).ConfigureAwait(false);
        return SubscriptionResult<ChangeQuoteDto>.Ok(new ChangeQuoteDto(quote, quote, features, [], null, null));
    }

    public async Task<SubscriptionResult<bool>> SetCancelAsync(bool cancel, CancellationToken ct)
    {
        var sub = await db.Subscriptions.SingleOrDefaultAsync(ct).ConfigureAwait(false);
        if (sub is null || sub.Status != "active")
        {
            return SubscriptionResult<bool>.Refused("There is no active subscription.");
        }

        sub.CancelAtPeriodEnd = cancel;
        sub.UpdatedAt = clock.GetUtcNow();
        sub.UpdatedBy = ctx.UserId;
        await db.SaveChangesWithAuditAsync(new AuditRecord(cancel ? "core.subscriptions.cancelled" : "core.subscriptions.resumed", "subscription", sub.Id.ToString(),
            Details: new Dictionary<string, object?> { ["endsAt"] = cancel ? sub.CurrentPeriodEnd : null }), ct).ConfigureAwait(false);
        return SubscriptionResult<bool>.Ok(true);
    }

    /// <summary>
    /// Pays an open invoice with the simulated method (no money moves; only where <see cref="SimulatedPaymentsSetting"/> is on),
    /// then extends the licences it covers and switches on modules it adds.
    /// </summary>
    public async Task<SubscriptionResult<InvoiceDto>> PaySimulatedAsync(Guid invoiceId, CancellationToken ct)
    {
        if (!SimulatedPayments)
        {
            return SubscriptionResult<InvoiceDto>.Refused("Online payment is not connected yet; this installation does not take simulated payments.");
        }

        var invoice = await db.Invoices.SingleOrDefaultAsync(i => i.Id == invoiceId, ct).ConfigureAwait(false);
        if (invoice is null)
        {
            return SubscriptionResult<InvoiceDto>.Missing();
        }

        if (invoice.Status != InvoiceStatuses.Open)
        {
            return SubscriptionResult<InvoiceDto>.Refused($"Invoice {invoice.Number} is already {invoice.Status}.");
        }

        var now = clock.GetUtcNow();
        invoice.Status = InvoiceStatuses.Paid;
        invoice.PaidAt = now;
        invoice.PaidBy = ctx.UserId;
        invoice.PaymentMethod = SimulatedMethod;
        invoice.PaymentReference = "SIM-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
        await db.SaveChangesWithAuditAsync(new AuditRecord("core.subscriptions.invoice.paid", "subscription-invoice", invoice.Id.ToString(), Details: new Dictionary<string, object?>
        {
            ["number"] = invoice.Number, ["totalMinor"] = invoice.TotalMinor, ["method"] = SimulatedMethod, ["reference"] = invoice.PaymentReference,
        }), ct).ConfigureAwait(false);

        var until = invoice.PeriodEnd.AddDays(catalog.GraceDays);
        foreach (var feature in invoice.Features)
        {
            await licences.ExtendAsync(invoice.TenantId, feature, until, EntitlementReadOnlyDays, ct).ConfigureAwait(false);
        }

        if (invoice.Kind != InvoiceKinds.Renewal)
        {
            foreach (var module in modules.Where(m => m.Manifest.License is { } l && invoice.Features.Contains($"{l.ProductCode}:{l.Feature}")))
            {
                // Best effort: a module that cannot be switched on yet (e.g. a missing dependency) stays licensed and can be enabled later.
                await moduleAdmin.EnableAsync(invoice.TenantId, module.Manifest.Id, includeDependencies: true, ct).ConfigureAwait(false);
            }
        }

        return SubscriptionResult<InvoiceDto>.Ok(ToDto(invoice));
    }

    /// <summary>
    /// Rolls the active organization's subscription into each period that has started by <paramref name="now"/>: applies changes
    /// scheduled for the renewal and issues the renewal invoice, or ends a cancelled subscription. Idempotent.
    /// </summary>
    public async Task<int> RenewDueAsync(DateTimeOffset now, CancellationToken ct)
    {
        var sub = await db.Subscriptions.SingleOrDefaultAsync(s => s.Status == "active", ct).ConfigureAwait(false);
        if (sub is null || now < sub.CurrentPeriodEnd)
        {
            return 0;
        }

        var usage = await UsageAsync(ct).ConfigureAwait(false);
        var renewed = 0;
        for (var guard = 0; guard < 36 && now >= sub.CurrentPeriodEnd && sub.Status == "active"; guard++)
        {
            var items = await db.Items.Where(i => i.SubscriptionId == sub.Id && i.EndedAt == null).ToListAsync(ct).ConfigureAwait(false);
            if (sub.CancelAtPeriodEnd)
            {
                sub.Status = "ended";
                foreach (var item in items)
                {
                    item.EndedAt = sub.CurrentPeriodEnd;
                }

                await db.SaveChangesWithAuditAsync(new AuditRecord("core.subscriptions.ended", "subscription", sub.Id.ToString(),
                    Details: new Dictionary<string, object?> { ["endedAt"] = sub.CurrentPeriodEnd }), ct).ConfigureAwait(false);
                break;
            }

            foreach (var item in items.Where(i => i.RemoveAtRenewal))
            {
                item.EndedAt = sub.CurrentPeriodEnd;
            }

            sub.PlanCode = sub.NextPlanCode ?? sub.PlanCode;
            sub.Period = sub.NextPeriod ?? sub.Period;
            sub.NextPlanCode = null;
            sub.NextPeriod = null;
            var plan = catalog.Plan(sub.PlanCode) ?? catalog.Plans[0];
            var start = sub.CurrentPeriodEnd;
            sub.CurrentPeriodStart = start;
            sub.CurrentPeriodEnd = Pricing.PeriodEnd(start, sub.Period);
            sub.UpdatedAt = now;
            var addOns = items.Where(i => !i.RemoveAtRenewal && catalog.AddOn(i.Feature) is not null).Select(i => i.Feature).ToList();
            var quote = Pricing.Period(catalog, plan, sub.Period, addOns, usage.Locations, usage.Users);
            await IssueAsync(sub, InvoiceKinds.Renewal, start, sub.CurrentPeriodEnd, quote, plan.Features.Concat(addOns).Distinct(StringComparer.Ordinal).ToList(),
                now, ct).ConfigureAwait(false);
            await db.SaveChangesWithAuditAsync(new AuditRecord("core.subscriptions.renewed", "subscription", sub.Id.ToString(), Details: new Dictionary<string, object?>
            {
                ["plan"] = plan.Code, ["period"] = sub.Period, ["periodStart"] = start, ["totalMinor"] = quote.TotalMinor,
            }), ct).ConfigureAwait(false);
            renewed++;
        }

        return renewed;
    }

    /// <summary>Every organization's subscription for the platform operator (platform scope: row-level security allows reading across organizations).</summary>
    public async Task<PlatformOverviewDto> OverviewAsync(ITenantDirectory tenants, CancellationToken ct)
    {
        var subs = await db.Subscriptions.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var invoices = await db.Invoices.AsNoTracking().Where(i => i.Status != InvoiceStatuses.Void).ToListAsync(ct).ConfigureAwait(false);
        var names = (await tenants.GetManyAsync(subs.Select(s => s.TenantId).ToList(), ct).ConfigureAwait(false)).ToDictionary(t => t.Id);
        var rows = subs.Select(s =>
        {
            var mine = invoices.Where(i => i.SubscriptionId == s.Id).ToList();
            var open = mine.Where(i => i.Status == InvoiceStatuses.Open).ToList();
            var lastFull = mine.Where(i => i.Kind != InvoiceKinds.Change).OrderByDescending(i => i.PeriodStart).FirstOrDefault();
            var monthly = s.Status == "ended" || lastFull is null ? 0
                : lastFull.SubtotalMinor / ((lastFull.PeriodEnd - lastFull.PeriodStart).TotalDays > 40 ? 12 : 1);
            var status = StatusOf(s, open.Count > 0);
            var t = names.GetValueOrDefault(s.TenantId);
            return new SubscriptionOverviewDto(s.TenantId, t?.Name ?? "(unknown)", t?.Code ?? "", catalog.Plan(s.PlanCode)?.Name ?? s.PlanCode, s.Period, status,
                s.CurrentPeriodEnd, monthly, open.Sum(i => i.TotalMinor), open.Count);
        }).OrderBy(r => r.TenantName, StringComparer.OrdinalIgnoreCase).ToList();
        return new PlatformOverviewDto(catalog.Currency, rows.Sum(r => r.MonthlyValueMinor), rows.Sum(r => r.OpenMinor),
            rows.Count(r => r.Status == "active"), rows.Count(r => r.Status == "payment-due"), rows.Count(r => r.Status == "cancelling"), rows.Count(r => r.Status == "ended"), rows);
    }

    // ---------- planning a change ----------

    private sealed record Change(ChangeQuoteDto Quote, bool UpgradeNow);

    /// <summary>
    /// What choosing <paramref name="plan"/>, <paramref name="period"/> and <paramref name="addOns"/> means for the current subscription:
    /// a higher (or equal) plan and new add-ons start now and are charged for the rest of the period; a lower plan, a different
    /// billing period and removals take effect at the renewal. Without a subscription: the first full period.
    /// </summary>
    private Change Plan(Subscription? sub, IReadOnlyList<SubscriptionItem> items, CatalogPlan plan, string period, IReadOnlyList<string> addOns, UsageDto usage,
        DateTimeOffset now)
    {
        var renewal = Pricing.Period(catalog, plan, period, addOns, usage.Locations, usage.Users);
        if (sub is null || sub.Status == "ended")
        {
            return new Change(new ChangeQuoteDto(renewal, renewal, plan.Features.Concat(addOns).Distinct(StringComparer.Ordinal).ToList(), [], null, null), false);
        }

        var current = catalog.Plan(sub.PlanCode) ?? plan;
        var upgradeNow = plan.Code != current.Code && plan.MonthlyPerLocationMinor >= current.MonthlyPerLocationMinor;
        var planNow = upgradeNow ? plan : current;
        var have = current.Features.Concat(items.Select(i => i.Feature)).ToHashSet(StringComparer.Ordinal);
        var months = Pricing.MonthsCharged(catalog, sub.Period);
        var locations = Math.Max(1, usage.Locations);
        var lines = new List<PriceLineDto>();
        if (upgradeNow)
        {
            var diff = (plan.MonthlyPerLocationMinor - current.MonthlyPerLocationMinor) * months * locations;
            lines.Add(new("plan", plan.Code, $"{current.Name} → {plan.Name}, rest of this period", locations, 0,
                Pricing.Remaining(diff, sub.CurrentPeriodStart, sub.CurrentPeriodEnd, now)));
        }

        var added = new List<string>();
        foreach (var feature in planNow.Features.Concat(addOns).Distinct(StringComparer.Ordinal).Where(f => !have.Contains(f)).Order(StringComparer.Ordinal))
        {
            added.Add(feature);
            if (planNow.Features.Contains(feature))
            {
                continue; // comes with the higher plan: its price is in the plan line
            }

            var addOn = catalog.AddOn(feature)!;
            lines.Add(new("add-on", feature, $"{addOn.Name}, rest of this period", locations, 0,
                Pricing.Remaining(addOn.MonthlyPerLocationMinor * months * locations, sub.CurrentPeriodStart, sub.CurrentPeriodEnd, now)));
        }

        var removed = items.Where(i => !addOns.Contains(i.Feature) || plan.Features.Contains(i.Feature)).Select(i => i.Feature)
            .Where(f => !plan.Features.Contains(f)).Order(StringComparer.Ordinal).ToList();
        var dueNow = lines.Count == 0 ? null : Pricing.WithTax(catalog, sub.Period, lines);
        return new Change(new ChangeQuoteDto(dueNow is { TotalMinor: > 0 } ? dueNow : null, renewal, added, removed,
            plan.Code == sub.PlanCode || upgradeNow ? null : plan.Code, period == sub.Period ? null : period), upgradeNow);
    }

    private (CatalogPlan? Plan, string? Period, IReadOnlyList<string> AddOns, Dictionary<string, string[]> Problems) Validate(SubscriptionRequest req)
    {
        var problems = new Dictionary<string, string[]>();
        var plan = catalog.Plan(req.Plan);
        if (plan is null)
        {
            problems["plan"] = [$"Choose a plan: {string.Join(", ", catalog.Plans.Select(p => p.Code))}."];
        }

        if (!BillingPeriods.IsKnown(req.Period))
        {
            problems["period"] = ["monthly or yearly."];
        }

        var requires = Pricing.Requirements(catalog, modules);
        var addOns = (req.AddOns ?? []).Select(a => a?.Trim() ?? "").Distinct(StringComparer.Ordinal).ToList();
        var unknown = addOns.Where(a => !requires.ContainsKey(a)).ToList();
        if (unknown.Count > 0)
        {
            problems["addOns"] = [$"Not offered here: {string.Join(", ", unknown)}."];
        }
        else if (addOns.Count > 20)
        {
            problems["addOns"] = ["At most 20 add-ons."];
        }

        if (plan is null || problems.Count > 0)
        {
            return (plan, req.Period, addOns, problems);
        }

        addOns = addOns.Where(a => !plan.Features.Contains(a)).Order(StringComparer.Ordinal).ToList();
        var have = plan.Features.Concat(addOns).ToHashSet(StringComparer.Ordinal);
        var missing = addOns.SelectMany(a => requires[a].Where(r => !have.Contains(r)).Select(r => $"{catalog.NameOf(a)} needs {catalog.NameOf(r)}")).ToList();
        if (missing.Count > 0)
        {
            problems["addOns"] = [string.Join("; ", missing) + "."];
        }

        return (plan, req.Period, addOns, problems);
    }

    // ---------- helpers ----------

    private async Task<UsageDto> UsageAsync(CancellationToken ct) =>
        new(await sites.CountSitesAsync(ct).ConfigureAwait(false), Math.Max(1, await members.CountActiveMembersAsync(ct).ConfigureAwait(false)));

    private Task<Subscription?> CurrentAsync(CancellationToken ct) => db.Subscriptions.AsNoTracking().SingleOrDefaultAsync(ct);

    private async Task<IReadOnlyList<SubscriptionItem>> ActiveItemsAsync(Guid subscriptionId, CancellationToken ct) =>
        await db.Items.AsNoTracking().Where(i => i.SubscriptionId == subscriptionId && i.EndedAt == null).ToListAsync(ct).ConfigureAwait(false);

    private async Task IssueAsync(Subscription sub, string kind, DateTimeOffset start, DateTimeOffset end, QuoteDto quote, IReadOnlyList<string> features,
        DateTimeOffset now, CancellationToken ct)
    {
        var year = start.UtcDateTime.Year;
        var prefix = $"SUB-{year}-";
        var taken = await db.Invoices.CountAsync(i => i.Number.StartsWith(prefix), ct).ConfigureAwait(false)
                    + db.Invoices.Local.Count(i => i.Number.StartsWith(prefix, StringComparison.Ordinal) && db.Entry(i).State == EntityState.Added);
        db.Invoices.Add(new SubscriptionInvoice
        {
            Id = Guid.NewGuid(), TenantId = sub.TenantId, SubscriptionId = sub.Id, Number = $"{prefix}{taken + 1:0000}", Kind = kind, PeriodStart = start, PeriodEnd = end,
            IssuedAt = now, DueAt = (kind == InvoiceKinds.Renewal ? start : now).AddDays(catalog.GraceDays), Currency = quote.Currency,
            Quote = JsonSerializer.Serialize(quote, Json), SubtotalMinor = quote.SubtotalMinor, TaxMinor = quote.TaxMinor, TotalMinor = quote.TotalMinor,
            Features = features.ToArray(),
        });
    }

    private static string StatusOf(Subscription s, bool hasOpenInvoice) =>
        s.Status == "ended" ? "ended" : hasOpenInvoice ? "payment-due" : s.CancelAtPeriodEnd ? "cancelling" : "active";

    private async Task<SubscriptionDto> ToDtoAsync(Subscription s, UsageDto usage, CancellationToken ct)
    {
        var items = await ActiveItemsAsync(s.Id, ct).ConfigureAwait(false);
        var open = await db.Invoices.AnyAsync(i => i.Status == InvoiceStatuses.Open, ct).ConfigureAwait(false);
        var plan = catalog.Plan(s.PlanCode) ?? catalog.Plans[0];
        var renewalPlan = catalog.Plan(s.NextPlanCode) ?? plan;
        var keep = items.Where(i => !i.RemoveAtRenewal).Select(i => i.Feature).Where(f => catalog.AddOn(f) is not null).ToList();
        return new SubscriptionDto(s.Id, s.PlanCode, plan.Name, s.Period, StatusOf(s, open), s.CurrentPeriodStart, s.CurrentPeriodEnd, s.CancelAtPeriodEnd,
            s.NextPlanCode, s.NextPeriod,
            items.OrderBy(i => i.Feature, StringComparer.Ordinal).Select(i => new SubscriptionItemDto(i.Feature, catalog.NameOf(i.Feature), i.AddedAt, i.RemoveAtRenewal)).ToList(),
            Pricing.Period(catalog, renewalPlan, s.NextPeriod ?? s.Period, keep, usage.Locations, usage.Users));
    }

    private static InvoiceDto ToDto(SubscriptionInvoice i) =>
        new(i.Id, i.Number, i.Kind, i.PeriodStart, i.PeriodEnd, i.IssuedAt, i.DueAt, JsonSerializer.Deserialize<QuoteDto>(i.Quote, Json)!, i.Status, i.PaidAt,
            i.PaymentMethod, i.PaymentReference);
}
