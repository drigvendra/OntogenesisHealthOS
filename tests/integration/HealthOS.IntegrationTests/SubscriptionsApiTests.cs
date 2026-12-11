using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthOS.Core.Configuration;
using HealthOS.Core.Identity;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Subscriptions;
using HealthOS.Core.Subscriptions.Contracts;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Context;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>Price arithmetic of subscriptions (no database).</summary>
public sealed class SubscriptionPricingTests
{
    private static readonly Catalog Catalog = Catalog.LoadEmbedded();

    [Fact]
    public void A_period_is_priced_per_location_with_extra_users_add_ons_tax_and_two_free_months_a_year()
    {
        var starter = Catalog.Plan("clinic-starter")!;
        var month = Pricing.Period(Catalog, starter, BillingPeriods.Monthly, [], locations: 1, users: 2);
        Assert.Equal(99_900, month.SubtotalMinor);
        Assert.Equal(17_982, month.TaxMinor); // 18 % GST
        Assert.Equal(117_882, month.TotalMinor);

        // Two locations include six users; the seventh and eighth are charged; an add-on is per location; a year charges ten months.
        var year = Pricing.Period(Catalog, starter, BillingPeriods.Yearly, ["DENTAL:pack"], locations: 2, users: 8);
        Assert.Equal(["plan", "add-on", "users"], year.Lines.Select(l => l.Kind));
        Assert.Equal(99_900L * 10 * 2, year.Lines[0].AmountMinor);
        Assert.Equal(79_900L * 10 * 2, year.Lines[1].AmountMinor);
        Assert.Equal((2, 19_900L * 10 * 2), (year.Lines[2].Quantity, year.Lines[2].AmountMinor));
        Assert.Equal(year.SubtotalMinor + year.TaxMinor, year.TotalMinor);

        // A feature the plan already includes is not charged again.
        var pro = Pricing.Period(Catalog, Catalog.Plan("clinic-professional")!, BillingPeriods.Monthly, ["AI:assistant"], 1, 1);
        Assert.Single(pro.Lines);
    }

    [Fact]
    public void What_is_left_of_a_period_is_charged_by_whole_days()
    {
        var start = new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero);
        var end = start.AddDays(30);
        Assert.Equal(50_000, Pricing.Remaining(100_000, start, end, start.AddDays(15)));
        Assert.Equal(3_333, Pricing.Remaining(100_000, start, end, start.AddDays(29)));      // one day left
        Assert.Equal(3_333, Pricing.Remaining(100_000, start, end, start.AddDays(29.5)));    // part of a day counts as a day
        Assert.Equal(0, Pricing.Remaining(100_000, start, end, end.AddDays(2)));
        Assert.Equal(100_000, Pricing.Remaining(100_000, start, end, start));
    }
}

/// <summary>
/// Subscriptions end to end: price preview, start, simulated payment that extends licences and switches modules on, add-ons
/// mid-period (charged for the rest of the period), removals and lower plans at renewal, renewal invoices, cancellation, and
/// each organization seeing only its own subscription.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class SubscriptionsApiTests(PostgresFixture db) : IAsyncLifetime
{
    private ApiHost _api = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public ValueTask InitializeAsync()
    {
        _api = new ApiHost(db);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    private sealed record Clinic(Guid Tenant, Guid Admin, Guid Operator);

    private sealed record Entitlement(string Feature, string State, DateTimeOffset? ValidTo, string Source);

    private sealed record ModuleStatus(string Id, bool Enabled);

    private async Task<(Guid Id, string Email)> NewUserAsync(string label)
    {
        await using var sp = db.BuildServices();
        await using var scope = sp.CreateAsyncScope();
        var email = $"{label}-{Guid.NewGuid():N}@example.invalid";
        var id = await scope.ServiceProvider.GetRequiredService<IUserDirectory>()
            .EnsureUserAsync(new ExternalIdentity("https://idp.test", label + "-" + Guid.NewGuid(), "Synthetic " + label, email), Ct);
        return (id, email);
    }

    private async Task<Clinic> ClinicAsync()
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("s" + Guid.NewGuid().ToString("N")[..10], "Synthetic subscriber clinic"), Ct)).Read<TenantSummary>();
        var applied = await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest("general-clinic", "IN", 30), Ct);
        Assert.True(applied.IsSuccessStatusCode, await applied.Content.ReadAsStringAsync(Ct));
        var (admin, email) = await NewUserAsync("owner");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        return new Clinic(t.Id, admin, op);
    }

    private static async Task<T> Ok<T>(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == expected, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    private async Task<int> RenewAsync(Guid tenant, DateTimeOffset at)
    {
        await using var scope = _api.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<RequestContext>().SetTenant(tenant);
        return await scope.ServiceProvider.GetRequiredService<SubscriptionService>().RenewDueAsync(at, Ct);
    }

    [Fact]
    public async Task A_clinic_subscribes_pays_adds_and_removes_modules_renews_and_cancels()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await ClinicAsync();
        var h = _api.As(c.Admin, c.Tenant);
        Task<HttpResponseMessage> Put(object body) => h.PutAsJsonAsync("/api/core/subscriptions", body, Ct);

        var view = await Ok<BillingViewDto>(await h.GetAsync("/api/core/subscriptions", Ct));
        Assert.Null(view.Subscription);
        Assert.True(view.CanManage);
        Assert.True(view.SimulatedPayments);
        Assert.Equal(["CLINICOS:core"], view.Catalog.AddOns.Single(a => a.Feature == "DENTAL:pack").Requires);
        var (loc, users) = (view.Usage.Locations, view.Usage.Users);
        Assert.True(loc >= 1 && users >= 1);

        // Unknown plan, unknown period, and an add-on without what it needs are refused, each named.
        var bad = await Put(new { plan = "gold", period = "weekly", addOns = Array.Empty<string>() });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var problems = await bad.Content.ReadAsStringAsync(Ct);
        Assert.Contains("plan", problems, StringComparison.Ordinal);
        Assert.Contains("period", problems, StringComparison.Ordinal);
        var needs = await Put(new { plan = "quality", period = "monthly", addOns = new[] { "DENTAL:pack" } });
        Assert.Equal(HttpStatusCode.BadRequest, needs.StatusCode);
        Assert.Contains("needs ClinicOS", await needs.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        // A preview changes nothing; starting issues the first invoice for the whole month.
        var expected = Pricing.Period(Catalog.LoadEmbedded(), Catalog.LoadEmbedded().Plan("clinic-starter")!, BillingPeriods.Monthly, ["GENERAL:pack"], loc, users);
        var preview = await Ok<ChangeQuoteDto>(await h.PostAsJsonAsync("/api/core/subscriptions/quote", new { plan = "clinic-starter", period = "monthly", addOns = new[] { "GENERAL:pack" } }, Ct));
        Assert.Equal(expected.TotalMinor, preview.NextRenewal.TotalMinor);
        Assert.Null((await Ok<BillingViewDto>(await h.GetAsync("/api/core/subscriptions", Ct))).Subscription);
        var started = await Ok<ChangeQuoteDto>(await Put(new { plan = "clinic-starter", period = "monthly", addOns = new[] { "GENERAL:pack" } }));
        Assert.Equal(expected.TotalMinor, started.DueNow!.TotalMinor);
        view = await Ok<BillingViewDto>(await h.GetAsync("/api/core/subscriptions", Ct));
        Assert.Equal("payment-due", view.Subscription!.Status);
        var first = Assert.Single(view.Invoices);
        Assert.Equal((InvoiceKinds.New, InvoiceStatuses.Open, expected.TotalMinor), (first.Kind, first.Status, first.Quote.TotalMinor));
        Assert.StartsWith($"SUB-{DateTime.UtcNow.Year}-", first.Number, StringComparison.Ordinal);

        // Paying (simulated) extends the licences to the period end plus the grace days; paying twice is refused.
        var paid = await Ok<InvoiceDto>(await h.PostAsync($"/api/core/subscriptions/invoices/{first.Id}/pay", null, Ct));
        Assert.Equal((InvoiceStatuses.Paid, SubscriptionService.SimulatedMethod), (paid.Status, paid.PaymentMethod));
        Assert.StartsWith("SIM-", paid.PaymentReference, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, (await h.PostAsync($"/api/core/subscriptions/invoices/{first.Id}/pay", null, Ct)).StatusCode);
        var ents = await Ok<List<Entitlement>>(await h.GetAsync("/api/core/licensing/entitlements", Ct));
        var periodEnd = first.PeriodEnd;
        foreach (var f in new[] { "CLINICOS:core", "GENERAL:pack" })
        {
            var e = ents.Single(x => x.Feature == f);
            Assert.Equal(("subscription", "Active"), (e.Source, e.State));
            Assert.Equal(periodEnd.AddDays(7), e.ValidTo);
        }

        view = await Ok<BillingViewDto>(await h.GetAsync("/api/core/subscriptions", Ct));
        Assert.Equal("active", view.Subscription!.Status);

        // Adding the dental pack mid-period charges only the rest of the period; paying switches the module on.
        var addDental = await Ok<ChangeQuoteDto>(await Put(new { plan = "clinic-starter", period = "monthly", addOns = new[] { "GENERAL:pack", "DENTAL:pack" } }));
        Assert.Equal(["DENTAL:pack"], addDental.Added);
        var fullDental = 79_900L * loc;
        Assert.InRange(addDental.DueNow!.SubtotalMinor, 1, fullDental);
        var change = (await Ok<BillingViewDto>(await h.GetAsync("/api/core/subscriptions", Ct))).Invoices.Single(i => i.Kind == InvoiceKinds.Change);
        Assert.Equal(["DENTAL:pack"], change.Quote.Lines.Select(l => l.Code));
        await Ok<InvoiceDto>(await h.PostAsync($"/api/core/subscriptions/invoices/{change.Id}/pay", null, Ct));
        Assert.Equal("Active", (await Ok<List<Entitlement>>(await h.GetAsync("/api/core/licensing/entitlements", Ct))).Single(x => x.Feature == "DENTAL:pack").State);
        Assert.True((await Ok<List<ModuleStatus>>(await h.GetAsync("/api/core/modules", Ct))).Single(m => m.Id == "specialty.dental").Enabled);

        // Removing the general pack and choosing yearly billing take effect at the renewal: nothing to pay now, licences unchanged.
        var later = await Ok<ChangeQuoteDto>(await Put(new { plan = "clinic-starter", period = "yearly", addOns = new[] { "DENTAL:pack" } }));
        Assert.Null(later.DueNow);
        Assert.Equal(["GENERAL:pack"], later.RemovedAtRenewal);
        Assert.Equal("yearly", later.PeriodAtRenewal);
        view = await Ok<BillingViewDto>(await h.GetAsync("/api/core/subscriptions", Ct));
        Assert.True(view.Subscription!.AddOns.Single(a => a.Feature == "GENERAL:pack").RemovedAtRenewal);
        Assert.Equal(BillingPeriods.Yearly, view.Subscription.NextRenewal.Period);
        Assert.Equal(periodEnd.AddDays(7), (await Ok<List<Entitlement>>(await h.GetAsync("/api/core/licensing/entitlements", Ct))).Single(x => x.Feature == "GENERAL:pack").ValidTo);

        // The renewal applies the changes and issues a yearly invoice; running it again does nothing.
        Assert.Equal(1, await RenewAsync(c.Tenant, periodEnd.AddHours(1)));
        Assert.Equal(0, await RenewAsync(c.Tenant, periodEnd.AddHours(2)));
        view = await Ok<BillingViewDto>(await h.GetAsync("/api/core/subscriptions", Ct));
        Assert.Equal((BillingPeriods.Yearly, periodEnd), (view.Subscription!.Period, view.Subscription.CurrentPeriodStart));
        Assert.Equal(["DENTAL:pack"], view.Subscription.AddOns.Select(a => a.Feature));
        var renewal = view.Invoices.Single(i => i.Kind == InvoiceKinds.Renewal);
        Assert.Equal(Pricing.Period(Catalog.LoadEmbedded(), Catalog.LoadEmbedded().Plan("clinic-starter")!, BillingPeriods.Yearly, ["DENTAL:pack"], loc, users).TotalMinor,
            renewal.Quote.TotalMinor);
        await Ok<InvoiceDto>(await h.PostAsync($"/api/core/subscriptions/invoices/{renewal.Id}/pay", null, Ct));
        ents = await Ok<List<Entitlement>>(await h.GetAsync("/api/core/licensing/entitlements", Ct));
        Assert.Equal(renewal.PeriodEnd.AddDays(7), ents.Single(x => x.Feature == "DENTAL:pack").ValidTo);
        Assert.Equal(periodEnd.AddDays(7), ents.Single(x => x.Feature == "GENERAL:pack").ValidTo); // removed: not renewed, data kept

        // A higher plan starts now (the difference for the rest of the period); cancelling ends it at the period end.
        var up = await Ok<ChangeQuoteDto>(await Put(new { plan = "clinic-professional", period = "yearly", addOns = new[] { "DENTAL:pack" } }));
        Assert.Contains("AI:assistant", up.Added);
        Assert.Equal("plan", Assert.Single(up.DueNow!.Lines).Kind);
        Assert.Equal(HttpStatusCode.OK, (await h.PostAsync("/api/core/subscriptions/cancel", null, Ct)).StatusCode);
        var upInvoice = (await Ok<BillingViewDto>(await h.GetAsync("/api/core/subscriptions", Ct))).Invoices.First(i => i.Status == InvoiceStatuses.Open);
        await Ok<InvoiceDto>(await h.PostAsync($"/api/core/subscriptions/invoices/{upInvoice.Id}/pay", null, Ct));
        view = await Ok<BillingViewDto>(await h.GetAsync("/api/core/subscriptions", Ct));
        Assert.Equal(("cancelling", "clinic-professional"), (view.Subscription!.Status, view.Subscription.PlanCode));
        Assert.Equal(0, await RenewAsync(c.Tenant, renewal.PeriodEnd.AddDays(1)));
        Assert.Equal("ended", (await Ok<BillingViewDto>(await h.GetAsync("/api/core/subscriptions", Ct))).Subscription!.Status);

        // The platform overview lists it; the invoices and payments are audited.
        var overview = await Ok<PlatformOverviewDto>(await _api.As(c.Operator).GetAsync("/api/platform/subscriptions", Ct));
        Assert.Equal("ended", overview.Subscriptions.Single(s => s.TenantId == c.Tenant).Status);
    }

    [Fact]
    public async Task Only_the_organizations_administrators_manage_billing_and_each_sees_only_its_own()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await ClinicAsync();
        var h = _api.As(c.Admin, c.Tenant);
        await Ok<ChangeQuoteDto>(await h.PutAsJsonAsync("/api/core/subscriptions", new { plan = "clinic-starter", period = "monthly", addOns = Array.Empty<string>() }, Ct));
        var invoice = (await Ok<BillingViewDto>(await h.GetAsync("/api/core/subscriptions", Ct))).Invoices.Single();

        // A doctor cannot see or change the plan.
        var (doc, docEmail) = await NewUserAsync("doctor");
        Assert.Equal(HttpStatusCode.Created, (await h.PostAsJsonAsync("/api/core/identity/members", new { email = docEmail }, Ct)).StatusCode);
        var roles = await Ok<List<RoleDto>>(await h.GetAsync("/api/core/identity/roles", Ct));
        Assert.True((await h.PostAsJsonAsync($"/api/core/identity/members/{doc}/roles", new AssignRoleRequest(roles.Single(r => r.Code == "doctor").Id, null), Ct)).IsSuccessStatusCode);
        var doctor = _api.As(doc, c.Tenant);
        Assert.Equal(HttpStatusCode.Forbidden, (await doctor.GetAsync("/api/core/subscriptions", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await doctor.PostAsync($"/api/core/subscriptions/invoices/{invoice.Id}/pay", null, Ct)).StatusCode);

        // Another organization cannot pay or see this invoice; a clinic user cannot read the platform overview.
        var other = await ClinicAsync();
        var outsider = _api.As(other.Admin, other.Tenant);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsync($"/api/core/subscriptions/invoices/{invoice.Id}/pay", null, Ct)).StatusCode);
        Assert.Empty((await Ok<BillingViewDto>(await outsider.GetAsync("/api/core/subscriptions", Ct))).Invoices);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync("/api/platform/subscriptions", Ct)).StatusCode);

        // The database: rows stay inside their organization, a paid invoice never changes, nothing is deleted.
        await Ok<InvoiceDto>(await h.PostAsync($"/api/core/subscriptions/invoices/{invoice.Id}/pay", null, Ct));
        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(SubscriptionsDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{other.Tenant}'");
        Assert.Equal(0L, await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM core_subscriptions.subscription_invoice WHERE id = '{invoice.Id}'"));
        Assert.Equal(0L, await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM core_subscriptions.subscription WHERE tenant_id = '{c.Tenant}'"));
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
        Assert.Equal(1L, await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM core_subscriptions.subscription_invoice WHERE id = '{invoice.Id}'"));
        async Task<string> Fails(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, sql))).SqlState;
        Assert.Equal("23514", await Fails($"UPDATE core_subscriptions.subscription_invoice SET total_minor = 1, subtotal_minor = 1, tax_minor = 0 WHERE id = '{invoice.Id}'"));
        Assert.Equal("23514", await Fails($"UPDATE core_subscriptions.subscription_invoice SET status = 'void' WHERE id = '{invoice.Id}'"));
        Assert.Equal("42501", await Fails("DELETE FROM core_subscriptions.subscription_invoice"));
    }
}
