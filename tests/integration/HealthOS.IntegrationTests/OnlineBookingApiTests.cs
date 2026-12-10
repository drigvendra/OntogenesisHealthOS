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
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace HealthOS.IntegrationTests;

/// <summary>
/// Online booking: a clinic's public page exists only when the clinic switched it on, shows free times from working hours,
/// takes requests (honeypot and per-number limits), and books nothing until the front desk confirms for a registered patient.
/// Each clinic's requests stay with that clinic.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class OnlineBookingApiTests(PostgresFixture db) : IAsyncLifetime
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

    private sealed record Clinic(TenantSummary Tenant, Guid Admin, Guid PractitionerId);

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
            new CreateTenantRequest("bk" + Guid.NewGuid().ToString("N")[..9], "Synthetic Booking Dental"), Ct)).Read<TenantSummary>();
        Assert.True((await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest("dental-clinic", "IN", 30), Ct)).IsSuccessStatusCode);
        var (admin, email) = await NewUserAsync("dentist");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        var h = _api.As(admin, t.Id);
        var practitioner = await Ok<PractitionerDto>(await h.PostAsJsonAsync("/api/clinicos/practitioners", new { userId = admin, specialty = "Dentist" }, Ct), HttpStatusCode.Created);
        // Open every day, all day, so free times exist whenever the test runs.
        Assert.True((await h.PutAsJsonAsync($"/api/clinicos/practitioners/{practitioner.Id}/hours",
            new { sessions = Enumerable.Range(1, 7).Select(d => new { weekday = d, starts = "00:00:00", ends = "23:30:00" }) }, Ct)).IsSuccessStatusCode);
        return new Clinic(t, admin, practitioner.Id);
    }

    private static async Task<T> Ok<T>(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == expected, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    private HttpClient Anonymous()
    {
        var c = _api.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        c.DefaultRequestHeaders.Add("X-CSRF", "1");
        return c;
    }

    private static async Task EnableAsync(HttpClient h)
    {
        var draft = JsonDocument.Parse(await (await h.PostAsJsonAsync("/api/core/configuration/drafts", new
        {
            summary = "Synthetic: online booking on", entries = new[] { new { key = BookingService.EnabledSetting, scope = "Organization", scopeKey = "*", value = true } },
        }, Ct)).Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await h.PostAsync($"/api/core/configuration/drafts/{draft}/approve", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.PostAsync($"/api/core/configuration/drafts/{draft}/publish", null, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_clinic_takes_online_requests_only_when_switched_on_and_books_only_when_staff_confirm()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await ClinicAsync();
        var h = _api.As(c.Admin, c.Tenant.Id);
        var anon = Anonymous();
        var page = $"/api/public/clinics/{c.Tenant.Code}/booking";

        // Off by default; unknown clinics answer the same way.
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync(page, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anon.GetAsync("/api/public/clinics/no-such-clinic/booking", Ct)).StatusCode);

        await EnableAsync(h);
        var p = await Ok<PublicBookingPage>(await anon.GetAsync(page, Ct));
        Assert.Equal("Synthetic Booking Dental", p.ClinicName);
        var offered = p.Days.Where(d => d.PractitionerId == c.PractitionerId).SelectMany(d => d.Slots).ToList();
        Assert.All(offered, s => Assert.True(s > DateTimeOffset.UtcNow.AddMinutes(59)));
        // Not the earliest slot: it sits on the one-hour edge and can expire while the test runs.
        var slot = offered.First(s => s > DateTimeOffset.UtcNow.AddMinutes(75));

        Task<HttpResponseMessage> Ask(object body) => anon.PostAsJsonAsync($"{page}/requests", body, Ct);
        object Body(string phone, bool consent = true, string? website = null, DateTimeOffset? at = null) =>
            new { practitionerId = c.PractitionerId, startsAt = at ?? slot, name = "Ravi Synthetic", phone, reason = "Toothache", consent, website };

        // Honeypot: looks accepted, stores nothing. Missing consent or a non-mobile number: refused.
        Assert.Equal("--------", (await Ok<PublicBookingReceipt>(await Ask(Body("98765 11111", website: "spam.example")))).Reference);
        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(Body("98765 11111", consent: false))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(Body("12345"))).StatusCode);

        var receipt = await Ok<PublicBookingReceipt>(await Ask(Body("98765 11111")));
        Assert.StartsWith("B-", receipt.Reference, StringComparison.Ordinal);
        // The slot is now held by the request and no longer offered.
        Assert.Equal(HttpStatusCode.Conflict, (await Ask(Body("98765 22222"))).StatusCode);
        Assert.DoesNotContain(slot, (await Ok<PublicBookingPage>(await anon.GetAsync(page, Ct))).Days.SelectMany(d => d.Slots));

        // At most three open requests per mobile number.
        // Across days: late in the day the first day may have fewer than three slots left.
        var later = (await Ok<PublicBookingPage>(await anon.GetAsync(page, Ct))).Days.Where(d => d.PractitionerId == c.PractitionerId).SelectMany(d => d.Slots).ToList();
        Assert.True(later.Count >= 3, "Expected at least three bookable slots.");
        Assert.Equal(HttpStatusCode.OK, (await Ask(Body("98765 11111", at: later[0]))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Ask(Body("98765 11111", at: later[1]))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Ask(Body("98765 11111", at: later[2]))).StatusCode);

        // The front desk sees the request with the registered patient who has that number, and confirms it.
        var patient = await Ok<PatientDto>(await h.PostAsJsonAsync("/api/clinicos/patients", new
        {
            givenName = "Ravi", familyName = "Synthetic" + Guid.NewGuid().ToString("N")[..6], dateOfBirth = "1980-08-08", sex = "male", phone = "+91 98765 11111",
            duplicateOverrideReason = "Synthetic test patient",
        }, Ct), HttpStatusCode.Created);
        var pending = await Ok<List<BookingRequestDto>>(await h.GetAsync("/api/clinicos/booking-requests?status=pending", Ct));
        Assert.Equal(3, pending.Count);
        var request = pending.Single(r => r.Reference == receipt.Reference);
        Assert.Equal(patient.Id, Assert.Single(request.PossiblePatients).Id);
        var appointment = await Ok<AppointmentDto>(await h.PostAsJsonAsync($"/api/clinicos/booking-requests/{request.Id}/confirm", new { patientId = patient.Id }, Ct));
        Assert.Equal((slot, "booked"), (appointment.StartsAt, appointment.Status));
        Assert.Contains(receipt.Reference, appointment.Reason, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, (await h.PostAsJsonAsync($"/api/clinicos/booking-requests/{request.Id}/confirm", new { patientId = patient.Id }, Ct)).StatusCode);

        // Declining needs a reason.
        var other = pending.First(r => r.Id != request.Id);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.PostAsJsonAsync($"/api/clinicos/booking-requests/{other.Id}/decline", new { reason = "" }, Ct)).StatusCode);
        var declined = await Ok<BookingRequestDto>(await h.PostAsJsonAsync($"/api/clinicos/booking-requests/{other.Id}/decline", new { reason = "Dentist away; offered another day by phone" }, Ct));
        Assert.Equal("declined", declined.Status);

        // Another clinic's staff see none of these requests and cannot act on them.
        var o = await ClinicAsync();
        var outsider = _api.As(o.Admin, o.Tenant.Id);
        Assert.Empty(await Ok<List<BookingRequestDto>>(await outsider.GetAsync("/api/clinicos/booking-requests", Ct)));
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.PostAsJsonAsync($"/api/clinicos/booking-requests/{pending[^1].Id}/decline", new { reason = "x" }, Ct)).StatusCode);
    }
}
