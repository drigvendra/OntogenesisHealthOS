using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthOS.ClinicOS.Core;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Configuration;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Documents;
using Microsoft.Extensions.DependencyInjection;

namespace HealthOS.IntegrationTests;

/// <summary>
/// WhatsApp sharing (link to the clinic's own WhatsApp; consent and a mobile number required; no clinical details in the text;
/// audited) and UPI payment requests (exact balance and invoice number; only when the clinic has a valid UPI ID).
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class SharingApiTests(PostgresFixture db) : IAsyncLifetime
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

    private async Task<(Guid Id, string Email)> NewUserAsync(string label)
    {
        await using var sp = db.BuildServices();
        await using var scope = sp.CreateAsyncScope();
        var email = $"{label}-{Guid.NewGuid():N}@example.invalid";
        var id = await scope.ServiceProvider.GetRequiredService<IUserDirectory>()
            .EnsureUserAsync(new ExternalIdentity("https://idp.test", label + "-" + Guid.NewGuid(), "Synthetic " + label, email), Ct);
        return (id, email);
    }

    private async Task<(Guid Tenant, Guid Admin)> ClinicAsync()
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("sh" + Guid.NewGuid().ToString("N")[..9], "Synthetic Share Dental"), Ct)).Read<TenantSummary>();
        Assert.True((await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest("dental-clinic", "IN", 30), Ct)).IsSuccessStatusCode);
        var (admin, email) = await NewUserAsync("admin");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        return (t.Id, admin);
    }

    private static async Task<T> Ok<T>(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == expected, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    private async Task<PatientDto> PatientAsync(HttpClient h, string? phone, bool communication)
    {
        var p = await Ok<PatientDto>(await h.PostAsJsonAsync("/api/clinicos/patients", new
        {
            givenName = "Sunita", familyName = "Synthetic" + Guid.NewGuid().ToString("N")[..6], dateOfBirth = "1985-05-05", sex = "female", phone,
            duplicateOverrideReason = "Synthetic test patient",
        }, Ct), HttpStatusCode.Created);
        if (communication)
        {
            await Ok<PatientDto>(await h.PostAsJsonAsync($"/api/clinicos/patients/{p.Id}/consents", new { kind = ConsentKinds.Communication }, Ct));
        }

        return p;
    }

    private static async Task SetAsync(HttpClient h, string key, string value)
    {
        var draft = JsonDocument.Parse(await (await h.PostAsJsonAsync("/api/core/configuration/drafts", new
        {
            summary = "Synthetic: " + key, entries = new[] { new { key, scope = "Organization", scopeKey = "*", value } },
        }, Ct)).Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await h.PostAsync($"/api/core/configuration/drafts/{draft}/approve", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.PostAsync($"/api/core/configuration/drafts/{draft}/publish", null, Ct)).StatusCode);
    }

    [Fact]
    public void Indian_mobile_numbers_become_WhatsApp_numbers_and_UPI_links_carry_the_amount()
    {
        Assert.Equal("919876543210", ShareService.WhatsAppNumber("98765 43210"));
        Assert.Equal("919876543210", ShareService.WhatsAppNumber("+91-98765-43210"));
        Assert.Equal("919876543210", ShareService.WhatsAppNumber("09876543210"));
        Assert.Null(ShareService.WhatsAppNumber("022 2345 6789 0"));   // not a mobile number
        Assert.Null(ShareService.WhatsAppNumber("12345"));
        Assert.True(PaymentQr.IsValidUpiId("sunrise.dental@okaxis"));
        Assert.False(PaymentQr.IsValidUpiId("not an id"));
        Assert.Equal("upi://pay?pa=sunrise.dental%40okaxis&pn=Sunrise%20Dental&am=1250.50&cu=INR&tn=INV-000007",
            PaymentQr.UpiLink("sunrise.dental@okaxis", "Sunrise Dental", 125050, "INV-000007"));
        Assert.True(PaymentQr.Png("upi://pay?pa=a@b").AsSpan(0, 4).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47 }));
    }

    [Fact]
    public async Task Sharing_needs_a_mobile_number_and_consent_and_UPI_requests_follow_the_balance()
    {
        PostgresFixture.SkipIfUnavailable();
        var (tenant, admin) = await ClinicAsync();
        var h = _api.As(admin, tenant);
        var ok = await PatientAsync(h, "98765 43210", communication: true);
        var silent = await PatientAsync(h, "98765 00000", communication: false);
        var noPhone = await PatientAsync(h, null, communication: true);

        async Task<InvoiceDto> InvoiceAsync(Guid patient)
        {
            var inv = await Ok<InvoiceDto>(await h.PostAsJsonAsync("/api/clinicos/invoices",
                new { patientId = patient, lines = new[] { new { description = "Consultation", quantity = 1, unitPriceMinor = 125050L } } }, Ct), HttpStatusCode.Created);
            return await Ok<InvoiceDto>(await h.PostAsync($"/api/clinicos/invoices/{inv.Id}/issue", null, Ct));
        }

        var invoice = await InvoiceAsync(ok.Id);
        Task<HttpResponseMessage> Share(Guid patient, string kind, Guid id) => h.PostAsJsonAsync($"/api/clinicos/patients/{patient}/share/whatsapp", new { kind, id }, Ct);

        // Without a UPI ID the invoice can be shared, but no UPI request is offered.
        Assert.Equal(HttpStatusCode.Conflict, (await h.GetAsync($"/api/clinicos/invoices/{invoice.Id}/upi", Ct)).StatusCode);
        var plain = await Ok<ShareLink>(await Share(ok.Id, "invoice", invoice.Id));
        Assert.StartsWith("https://wa.me/919876543210?text=", plain.Url, StringComparison.Ordinal);
        Assert.DoesNotContain("upi://", plain.Text, StringComparison.Ordinal);
        Assert.Equal("••••••••3210", plain.PhoneMasked);

        await SetAsync(h, ShareService.UpiIdSetting, "synthetic.dental@okaxis");
        var upi = await Ok<UpiRequest>(await h.GetAsync($"/api/clinicos/invoices/{invoice.Id}/upi", Ct));
        Assert.Equal((125050L, "synthetic.dental@okaxis", invoice.Number), (upi.AmountMinor, upi.PayeeUpiId, upi.Note));
        Assert.Contains("am=1250.50", upi.Link, StringComparison.Ordinal);
        Assert.Contains($"tn={invoice.Number}", upi.Link, StringComparison.Ordinal);
        var withUpi = await Ok<ShareLink>(await Share(ok.Id, "invoice", invoice.Id));
        Assert.Contains("Balance due: ₹1,250.50", withUpi.Text, StringComparison.Ordinal);
        Assert.Contains(upi.Link, withUpi.Text, StringComparison.Ordinal);

        // Part payment lowers the requested amount; paid in full, nothing is requested.
        await Ok<ReceiptDto>(await h.PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/payments", new { amountMinor = 25050, method = "cash" }, Ct), HttpStatusCode.Created);
        Assert.Equal(100000L, (await Ok<UpiRequest>(await h.GetAsync($"/api/clinicos/invoices/{invoice.Id}/upi", Ct))).AmountMinor);
        await Ok<ReceiptDto>(await h.PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/payments", new { amountMinor = 100000, method = "upi" }, Ct), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Conflict, (await h.GetAsync($"/api/clinicos/invoices/{invoice.Id}/upi", Ct)).StatusCode);

        // No consent, no mobile number, unknown kind, someone else's invoice: refused.
        var silentInvoice = await InvoiceAsync(silent.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await Share(silent.Id, "invoice", silentInvoice.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Share(noPhone.Id, "invoice", (await InvoiceAsync(noPhone.Id)).Id)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Share(ok.Id, "lab-report", invoice.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Share(ok.Id, "invoice", silentInvoice.Id)).StatusCode);

        // Another clinic can neither share nor request payment for this clinic's records.
        var (otherTenant, otherAdmin) = await ClinicAsync();
        var outsider = _api.As(otherAdmin, otherTenant);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsJsonAsync($"/api/clinicos/patients/{ok.Id}/share/whatsapp", new { kind = "invoice", id = invoice.Id }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync($"/api/clinicos/invoices/{invoice.Id}/upi", Ct)).StatusCode);

        // Shares are audited by kind and record, never with the message text.
        var audit = await h.GetStringAsync("/api/core/audit/events?limit=200", Ct);
        Assert.Contains("clinicos.share.whatsapp", audit, StringComparison.Ordinal);
        Assert.DoesNotContain("Balance due", audit, StringComparison.Ordinal);
    }
}
