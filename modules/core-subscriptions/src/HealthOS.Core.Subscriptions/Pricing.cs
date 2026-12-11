using System.Text.Json;
using HealthOS.Core.Subscriptions.Contracts;
using HealthOS.Modules.Sdk.Composition;

namespace HealthOS.Core.Subscriptions;

public sealed record CatalogPlan(string Code, string Name, string Description, long MonthlyPerLocationMinor, int IncludedUsersPerLocation,
    long ExtraUserMonthlyMinor, IReadOnlyList<string> Features);

public sealed record CatalogAddOn(string Feature, string Name, string Description, long MonthlyPerLocationMinor);

/// <summary>The price list (embedded <c>catalog.json</c>): draft prices until the owner sets real ones.</summary>
public sealed record Catalog(string Note, string Currency, string TaxName, decimal TaxPercent, int YearlyMonthsCharged, int GraceDays,
    IReadOnlyList<CatalogPlan> Plans, IReadOnlyList<CatalogAddOn> AddOns)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static Catalog LoadEmbedded()
    {
        using var stream = typeof(Catalog).Assembly.GetManifestResourceStream("catalog.json")
            ?? throw new InvalidOperationException("catalog.json is not embedded in HealthOS.Core.Subscriptions.");
        var catalog = JsonSerializer.Deserialize<Catalog>(stream, Json) ?? throw new InvalidOperationException("catalog.json is empty.");
        catalog.Validate();
        return catalog;
    }

    public CatalogPlan? Plan(string? code) => Plans.FirstOrDefault(p => p.Code == code);

    public CatalogAddOn? AddOn(string? feature) => AddOns.FirstOrDefault(a => a.Feature == feature);

    public string NameOf(string feature) => AddOn(feature)?.Name ?? feature;

    private void Validate()
    {
        if (Plans.Count == 0 || TaxPercent is < 0 or > 100 || YearlyMonthsCharged is < 1 or > 12 || GraceDays is < 0 or > 60
            || Plans.Any(p => p.MonthlyPerLocationMinor < 0 || p.ExtraUserMonthlyMinor < 0 || p.IncludedUsersPerLocation < 0 || p.Features.Count == 0)
            || AddOns.Any(a => a.MonthlyPerLocationMinor < 0)
            || Plans.Select(p => p.Code).Distinct().Count() != Plans.Count || AddOns.Select(a => a.Feature).Distinct().Count() != AddOns.Count)
        {
            throw new InvalidOperationException("catalog.json is invalid: check plans, add-ons, tax, yearly months and grace days.");
        }
    }
}

/// <summary>
/// Price arithmetic (no database): a period's price, the part of a period that is left, and tax. All amounts are whole minor
/// units (paise); rounding is half away from zero, once per line and once for tax.
/// </summary>
public static class Pricing
{
    public static int MonthsCharged(Catalog catalog, string period) => period == BillingPeriods.Yearly ? catalog.YearlyMonthsCharged : 1;

    public static DateTimeOffset PeriodEnd(DateTimeOffset start, string period) => period == BillingPeriods.Yearly ? start.AddYears(1) : start.AddMonths(1);

    /// <summary>A full period: the plan and each add-on per location, plus users beyond those included.</summary>
    public static QuoteDto Period(Catalog catalog, CatalogPlan plan, string period, IEnumerable<string> addOns, int locations, int users)
    {
        var months = MonthsCharged(catalog, period);
        locations = Math.Max(1, locations);
        var lines = new List<PriceLineDto>
        {
            new("plan", plan.Code, $"{plan.Name} ({Per(period, months)}, per location)", locations, plan.MonthlyPerLocationMinor * months,
                plan.MonthlyPerLocationMinor * months * locations),
        };
        foreach (var feature in addOns.Where(f => !plan.Features.Contains(f)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var addOn = catalog.AddOn(feature) ?? throw new ArgumentException($"Unknown add-on {feature}.", nameof(addOns));
            lines.Add(new("add-on", feature, $"{addOn.Name} ({Per(period, months)}, per location)", locations, addOn.MonthlyPerLocationMinor * months,
                addOn.MonthlyPerLocationMinor * months * locations));
        }

        var extraUsers = Math.Max(0, users - (plan.IncludedUsersPerLocation * locations));
        if (extraUsers > 0)
        {
            lines.Add(new("users", "extra-users", $"Users beyond the {plan.IncludedUsersPerLocation * locations} included ({Per(period, months)})", extraUsers,
                plan.ExtraUserMonthlyMinor * months, plan.ExtraUserMonthlyMinor * months * extraUsers));
        }

        return WithTax(catalog, period, lines);
    }

    /// <summary>The share of a full-period amount for what is left of the period (whole days, at least one), rounded.</summary>
    public static long Remaining(long fullPeriodMinor, DateTimeOffset periodStart, DateTimeOffset periodEnd, DateTimeOffset now)
    {
        var totalDays = Math.Max(1, (int)Math.Round((periodEnd - periodStart).TotalDays));
        var leftDays = Math.Clamp((int)Math.Ceiling((periodEnd - now).TotalDays), 0, totalDays);
        return (long)Math.Round(fullPeriodMinor * (decimal)leftDays / totalDays, MidpointRounding.AwayFromZero);
    }

    public static QuoteDto WithTax(Catalog catalog, string period, IReadOnlyList<PriceLineDto> lines)
    {
        var subtotal = lines.Sum(l => l.AmountMinor);
        var tax = (long)Math.Round(subtotal * catalog.TaxPercent / 100m, MidpointRounding.AwayFromZero);
        return new QuoteDto(catalog.Currency, period, lines, subtotal, catalog.TaxName, catalog.TaxPercent, tax, subtotal + tax);
    }

    /// <summary>
    /// Licensed features each add-on needs, from the installed modules: the licences of the modules its module depends on.
    /// Add-ons whose module is not installed in this deployment are left out.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Requirements(Catalog catalog, IReadOnlyList<IHealthOsModule> modules)
    {
        static string? Feature(IHealthOsModule m) => m.Manifest.License is { } l ? $"{l.ProductCode}:{l.Feature}" : null;
        var byId = modules.ToDictionary(m => m.Manifest.Id, StringComparer.Ordinal);
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var addOn in catalog.AddOns)
        {
            var module = modules.FirstOrDefault(m => Feature(m) == addOn.Feature);
            if (module is null)
            {
                continue;
            }

            var needs = new SortedSet<string>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<string>(module.Manifest.Dependencies.Select(d => d.Id));
            while (stack.Count > 0)
            {
                var id = stack.Pop();
                if (!seen.Add(id) || !byId.TryGetValue(id, out var dep))
                {
                    continue;
                }

                if (Feature(dep) is { } f && f != addOn.Feature)
                {
                    needs.Add(f);
                }

                foreach (var d in dep.Manifest.Dependencies)
                {
                    stack.Push(d.Id);
                }
            }

            result[addOn.Feature] = needs.ToList();
        }

        return result;
    }

    private static string Per(string period, int months) => period == BillingPeriods.Yearly ? $"1 year, {months} months charged" : "1 month";
}
