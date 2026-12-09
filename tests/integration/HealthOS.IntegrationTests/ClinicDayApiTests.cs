using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HealthOS.ClinicOS.Core;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Configuration;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Specialty.Dental.Contracts;
using Microsoft.Extensions.DependencyInjection;

namespace HealthOS.IntegrationTests;

/// <summary>
/// P1 gate item 1 (automated part): a dental clinic's whole working day through the public API, in order, on synthetic data —
/// onboard → letterhead and GST → import the patient list → book → reminder → check-in → chart and note → estimate accepted →
/// treatment → prescription PDF → invoice with tax and discount → payment → receipt PDF → recall reminder → day close.
/// Each step uses only what the clinic's own screens use.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class ClinicDayApiTests(PostgresFixture db) : IAsyncLifetime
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

    private static async Task<T> Ok<T>(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == expected, $"{r.RequestMessage?.Method} {r.RequestMessage?.RequestUri?.AbsolutePath} → {(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    private static async Task Pdf(HttpClient h, string path)
    {
        var r = await h.GetAsync(path, Ct);
        Assert.True(r.StatusCode == HttpStatusCode.OK, $"{path} → {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal("application/pdf", r.Content.Headers.ContentType?.MediaType);
        var bytes = await r.Content.ReadAsByteArrayAsync(Ct);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(bytes, 0, 4));
    }

    private sealed record ImportView(bool Committed, int Total, int Ready, int Errors, int PossibleDuplicates, int Imported);

    [Fact]
    public async Task A_dental_clinic_runs_a_whole_day_from_patient_import_to_day_close()
    {
        PostgresFixture.SkipIfUnavailable();

        // 1. The operator onboards the clinic from the dental template; the dentist becomes its administrator.
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var tenant = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("day" + Guid.NewGuid().ToString("N")[..9], "Synthetic Day Dental"), Ct)).Read<TenantSummary>();
        Assert.True((await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{tenant.Id}/onboarding/apply", new OnboardingRequest("dental-clinic", "IN", 30), Ct)).IsSuccessStatusCode);
        var (dentistId, dentistEmail) = await NewUserAsync("dentist");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{tenant.Id}/admins", new { email = dentistEmail }, Ct)).StatusCode);
        var h = _api.As(dentistId, tenant.Id);
        var signer = _api.As(dentistId, tenant.Id, authenticatedAt: DateTimeOffset.UtcNow);

        // 2. Set-up: letterhead, GST, the dentist as practitioner, prices.
        Assert.True((await h.PutAsJsonAsync("/api/core/tenancy/profile", new
        {
            displayName = "Synthetic Day Dental", addressLine1 = "1 Example Street", city = "Pune", state = "Maharashtra", postalCode = "411001", countryCode = "IN",
            phone = "+91 20 0000 0000", taxId = "27aaapl1234c1z5", registrationNumber = "SYN-DAY-001",
        }, Ct)).IsSuccessStatusCode);
        var draft = JsonDocument.Parse(await (await h.PostAsJsonAsync("/api/core/configuration/drafts", new
        {
            summary = "Synthetic: GST-registered clinic",
            entries = new[] { new { key = "clinicos.billing.taxMode", scope = "Organization", scopeKey = "*", value = "gst" } },
        }, Ct)).Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await h.PostAsync($"/api/core/configuration/drafts/{draft}/approve", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.PostAsync($"/api/core/configuration/drafts/{draft}/publish", null, Ct)).StatusCode);
        var practitioner = await Ok<PractitionerDto>(await h.PostAsJsonAsync("/api/clinicos/practitioners",
            new { userId = dentistId, specialty = "Dentist", registrationNumber = "SYN-DCI-0001" }, Ct), HttpStatusCode.Created);
        async Task<PriceItemDto> Price(string code, string name, long minor, int taxBp) =>
            await Ok<PriceItemDto>(await h.PostAsJsonAsync("/api/clinicos/price-list", new { code, name, category = "Synthetic", priceMinor = minor, taxRateBp = taxBp, sacCode = "999312" }, Ct), HttpStatusCode.Created);
        var consult = await Price("DCONSULT", "Dental consultation", 50000, 0);
        var filling = await Price("FILLING", "Composite filling", 150000, 0);
        var whitening = await Price("WHITEN", "Teeth whitening", 800000, 1800);

        // 3. Bring in the patient list from the old system (CSV), preview first, then import.
        var surname = "Dayclinic" + Guid.NewGuid().ToString("N")[..6];
        var csv = $"First Name;Surname;DOB;Gender;Mobile\r\nPriya;{surname};14/02/1988;F;98000 11111\r\nArjun;{surname};1979-07-30;M;\r\n";
        async Task<ImportView> Import(bool commit)
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(Encoding.UTF8.GetBytes(csv));
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/csv");
            form.Add(file, "file", "patients.csv");
            form.Add(new StringContent(commit ? "true" : "false"), "commit");
            return await Ok<ImportView>(await h.PostAsync("/api/clinicos/patients/import", form, Ct));
        }

        var preview = await Import(false);
        Assert.Equal((false, 2, 0), (preview.Committed, preview.Ready, preview.Errors));
        Assert.Equal(2, (await Import(true)).Imported);
        var priya = (await Ok<List<PatientSummary>>(await h.GetAsync($"/api/clinicos/patients?q={surname}", Ct))).Single(p => p.GivenName == "Priya").Id;
        foreach (var kind in ConsentKinds.All)
        {
            await Ok<PatientDto>(await h.PostAsJsonAsync($"/api/clinicos/patients/{priya}/consents", new { kind, note = "Synthetic: signed paper form" }, Ct));
        }

        // 4. Book her for later today; the reminder is queued and "sent" through the development outbox.
        var appointment = await Ok<AppointmentDto>(await h.PostAsJsonAsync("/api/clinicos/appointments", new
        {
            patientId = priya, practitionerId = practitioner.Id, startsAt = DateTimeOffset.UtcNow.AddHours(2).ToOffset(TimeSpan.FromHours(5.5)), minutes = 30,
            reason = "Toothache", outsideHoursReason = "Synthetic test day",
        }, Ct), HttpStatusCode.Created);
        await h.PostAsync("/api/clinicos/messages/run", null, Ct);
        var reminder = (await Ok<List<PatientMessageDto>>(await h.GetAsync($"/api/clinicos/messages?patientId={priya}", Ct))).Single(m => m.Kind == MessageKinds.AppointmentReminder);
        Assert.Equal(("not-sent", appointment.Id), (reminder.Status, reminder.SubjectId));
        Assert.StartsWith("•", reminder.Recipient, StringComparison.Ordinal);

        // 5. Check-in, encounter, tooth finding, SOAP note signed with a fresh second factor.
        Assert.Equal("checked-in", (await Ok<AppointmentDto>(await h.PostAsJsonAsync($"/api/clinicos/appointments/{appointment.Id}/check-in", new { }, Ct))).Status);
        var encounter = await Ok<EncounterDto>(await h.PostAsJsonAsync("/api/clinicos/encounters", new { appointmentId = appointment.Id }, Ct), HttpStatusCode.Created);
        await Ok<DentalChartDto>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{priya}/findings",
            new { encounterId = encounter.Id, values = new Dictionary<string, object> { ["tooth"] = 36, ["finding"] = "caries", ["surface"] = new[] { "occlusal" } } }, Ct));
        await Ok<EncounterDto>(await h.PutAsJsonAsync($"/api/clinicos/encounters/{encounter.Id}/note", new
        {
            subjective = "Pain on cold, lower left.", objective = "Occlusal caries 36.", assessment = "Dentine caries 36 (synthetic).", plan = "Composite filling today.",
        }, Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.PostAsJsonAsync($"/api/clinicos/encounters/{encounter.Id}/note/sign", new { signatureMeaning = "Authored" }, Ct)).StatusCode);
        await Ok<EncounterDto>(await signer.PostAsJsonAsync($"/api/clinicos/encounters/{encounter.Id}/note/sign", new { signatureMeaning = "Authored" }, Ct));

        // 6. Treatment plan and estimate; the patient accepts; the estimate becomes the draft invoice.
        var chart = await Ok<DentalChartDto>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{priya}/plan", new { tooth = 36, surfaces = new[] { "occlusal" }, procedure = "Composite filling" }, Ct));
        var item = chart.Plan.Single();
        var estimate = await Ok<EstimateDto>(await h.PostAsJsonAsync("/api/clinicos/estimates", new
        {
            patientId = priya, encounterId = encounter.Id, lines = new object[] { new { priceItemId = filling.Id, tooth = 36, quantity = 1 }, new { priceItemId = whitening.Id, quantity = 1 } },
        }, Ct), HttpStatusCode.Created);
        await Ok<EstimateDto>(await h.PostAsync($"/api/clinicos/estimates/{estimate.Id}/issue", null, Ct));
        await Pdf(h, $"/api/clinicos/estimates/{estimate.Id}/pdf");
        await Ok<EstimateDto>(await h.PostAsJsonAsync($"/api/clinicos/estimates/{estimate.Id}/decision", new { accepted = true, method = "in-person", note = "Synthetic" }, Ct));
        var converted = await Ok<EstimateDto>(await h.PostAsync($"/api/clinicos/estimates/{estimate.Id}/invoice", null, Ct));
        var invoiceId = converted.InvoiceId!.Value;

        // 7. Treatment: the plan item moves through the clinic's stages; completing it is signed.
        foreach (var step in new[] { "accept", "start" })
        {
            await Ok<DentalChartDto>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{priya}/plan/{item.Id}/actions/{step}", new { }, Ct));
        }

        chart = await Ok<DentalChartDto>(await signer.PostAsJsonAsync($"/api/specialty/dental/patients/{priya}/plan/{item.Id}/actions/complete", new { signatureMeaning = "Treatment completed" }, Ct));
        Assert.True(chart.Plan.Single().Finished);

        // 8. Prescription written, signed and printed.
        await Ok<EncounterDto>(await h.PutAsJsonAsync($"/api/clinicos/encounters/{encounter.Id}/prescription", new
        {
            items = new[] { new { medicine = "Synthetic analgesic 400 mg", dose = "1 tablet", frequency = "Twice a day", timing = "After food", duration = "3 days", quantity = "6", instructions = (string?)null } },
            advice = "Avoid very cold drinks for a day.",
        }, Ct));
        var signed = await Ok<EncounterDto>(await signer.PostAsJsonAsync($"/api/clinicos/encounters/{encounter.Id}/prescription/sign", new { signatureMeaning = "Prescribed", allergiesReviewed = false }, Ct));
        var prescription = signed.Prescriptions.Single();
        Assert.Equal("signed", prescription.Status);
        await Pdf(h, $"/api/clinicos/encounters/{encounter.Id}/prescriptions/{prescription.Id}/pdf");

        // 9. Invoice: the accepted estimate's lines with GST, plus the consultation with a discount; issued, paid, receipt printed.
        await Ok<InvoiceDto>(await h.PostAsJsonAsync($"/api/clinicos/invoices/{invoiceId}/lines",
            new { priceItemId = consult.Id, quantity = 1, discountMinor = 10000L, discountReason = "Synthetic: first visit" }, Ct));
        var invoice = await Ok<InvoiceDto>(await h.PostAsync($"/api/clinicos/invoices/{invoiceId}/issue", null, Ct));
        // 1 500 filling + 8 000 whitening (18% GST = 1 440) + 500 consultation − 100 discount = 11 340.00
        Assert.Equal(("gst", 1000000L, 10000L, 990000L, 144000L, 1134000L), (invoice.TaxMode, invoice.GrossMinor, invoice.DiscountMinor, invoice.TaxableMinor, invoice.TaxMinor, invoice.TotalMinor));
        await Pdf(h, $"/api/clinicos/invoices/{invoiceId}/pdf");
        var receipt = await Ok<ReceiptDto>(await h.PostAsJsonAsync($"/api/clinicos/invoices/{invoiceId}/payments", new { amountMinor = invoice.TotalMinor, method = "upi", reference = "SYNTHETIC-UPI-1" }, Ct), HttpStatusCode.Created);
        Assert.Equal(0L, receipt.BalanceAfterMinor);
        await Pdf(h, $"/api/clinicos/invoices/{invoiceId}/payments/{receipt.PaymentId}/receipt.pdf");

        // 10. Recall in six months: queued as a reminder for the recall date.
        chart = await Ok<DentalChartDto>(await h.PostAsJsonAsync($"/api/specialty/dental/patients/{priya}/recalls", new { months = 6, reason = "Six-monthly check-up" }, Ct));
        var recall = chart.Recalls.Single();
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(6), recall.DueOn);
        var recallReminder = (await Ok<List<PatientMessageDto>>(await h.GetAsync($"/api/clinicos/messages?patientId={priya}", Ct))).Single(m => m.Kind == MessageKinds.RecallReminder);
        Assert.Equal(recall.Id, recallReminder.SubjectId);
        Assert.True(recallReminder.ScheduledFor > DateTimeOffset.UtcNow.AddMonths(5));

        // 11. Close the encounter and the day: the takings match the payment; the overview counts the visit.
        await Ok<EncounterDto>(await h.PostAsync($"/api/clinicos/encounters/{encounter.Id}/close", null, Ct));
        var cash = await Ok<CashDaySummary>(await h.GetAsync("/api/clinicos/reports/cash", Ct));
        Assert.Equal((1134000L, 1), (cash.ReceivedMinor, cash.Receipts));
        Assert.Equal(1134000L, cash.Methods.Single(m => m.Method == "upi").ReceivedMinor);
        var summary = await Ok<ClinicSummaryDto>(await h.GetAsync("/api/clinicos/reports/summary", Ct));
        Assert.Equal((2, 1, 0), (summary.NewPatients, summary.Encounters, summary.UnsignedNotesOlderThan24Hours));
        Assert.Equal((1134000L, 1134000L, 0L), (summary.InvoicedMinor, summary.CollectedMinor, summary.OutstandingMinor));

        // 12. The reports page counts the same day: invoiced, collected, top treatment, practitioner and payment method.
        // The appointment was booked two hours ahead, which may be tomorrow in India: include tomorrow.
        var india = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
        var localToday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTime.UtcNow, india));
        var report = await Ok<ClinicAnalytics>(await h.GetAsync($"/api/clinicos/reports/analytics?from={localToday.AddDays(-29):yyyy-MM-dd}&to={localToday.AddDays(1):yyyy-MM-dd}", Ct));
        Assert.Equal((1134000L, 1134000L, 0L, 10000L, 144000L), (report.InvoicedMinor, report.CollectedMinor, report.OutstandingMinor, report.DiscountMinor, report.TaxMinor));
        Assert.Equal((2, 1, 1), (report.NewPatients, report.Appointments, report.Visits));
        Assert.Equal("Teeth whitening", report.Treatments[0].Treatment);
        Assert.Equal(("upi", 1134000L), (report.Methods.Single().Method, report.Methods.Single().CollectedMinor));
        Assert.Equal((1, 1134000L), (report.Practitioners.Single().Visits, report.Practitioners.Single().InvoicedMinor));
        Assert.Equal(1134000L, report.Days.Sum(d => d.CollectedMinor));
        Assert.Equal(31, report.Days.Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.GetAsync("/api/clinicos/reports/analytics?from=2020-01-01&to=2026-01-01", Ct)).StatusCode);
    }
}
