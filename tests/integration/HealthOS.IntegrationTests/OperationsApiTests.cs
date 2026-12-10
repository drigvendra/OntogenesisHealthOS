using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HealthOS.ClinicOS.Core;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Configuration;
using HealthOS.Core.Identity;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Identity.Data;
using HealthOS.Core.Tenancy;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Context;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>
/// Clinic operations: recalls (follow-ups due, patients not seen for months) with WhatsApp messages that carry no clinical
/// details, instalment plans on invoices, stock keeping, expenses and the daily cash closing; each clinic sees only its own.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class OperationsApiTests(PostgresFixture db) : IAsyncLifetime
{
    private ApiHost _api = null!;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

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

    private async Task<(TenantSummary Tenant, Guid Admin)> ClinicAsync()
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("op" + Guid.NewGuid().ToString("N")[..9], "Synthetic Operations Dental"), Ct)).Read<TenantSummary>();
        Assert.True((await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest("dental-clinic", "IN", 30), Ct)).IsSuccessStatusCode);
        var (admin, email) = await NewUserAsync("owner");
        Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        return (t, admin);
    }

    private static async Task<T> Ok<T>(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == expected, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    private static MultipartFormDataContent Upload(byte[] bytes)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "image.png");
        return form;
    }

    private HttpClient Anonymous()
    {
        var c = _api.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        c.DefaultRequestHeaders.Add("X-CSRF", "1");
        return c;
    }

    private static async Task<HttpStatusCode> Status(Task<HttpResponseMessage> r) => (await r).StatusCode;

    [Fact]
    public async Task Recalls_list_lapsed_patients_and_share_messages_without_clinical_details()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, admin) = await ClinicAsync();
        var h = _api.As(admin, t.Id);
        var doctor = await Ok<PractitionerDto>(await h.PostAsJsonAsync("/api/clinicos/practitioners", new { userId = admin, specialty = "Dentist" }, Ct), HttpStatusCode.Created);
        var patient = await Ok<PatientDto>(await h.PostAsJsonAsync("/api/clinicos/patients", new
        {
            givenName = "Meera", familyName = "Synthetic" + Guid.NewGuid().ToString("N")[..6], dateOfBirth = "1985-03-03", sex = "female", phone = "98765 43210",
            duplicateOverrideReason = "Synthetic test patient",
        }, Ct), HttpStatusCode.Created);
        foreach (var kind in new[] { "treatment", "communication" })
        {
            await Ok<PatientDto>(await h.PostAsJsonAsync($"/api/clinicos/patients/{patient.Id}/consents", new { kind }, Ct));
        }

        var enc = await Ok<EncounterDto>(await h.PostAsJsonAsync("/api/clinicos/encounters", new { patientId = patient.Id, practitionerId = doctor.Id }, Ct), HttpStatusCode.Created);
        Assert.DoesNotContain(await Ok<List<LapsedPatient>>(await h.GetAsync("/api/clinicos/recalls/lapsed?months=6", Ct)), p => p.PatientId == patient.Id);

        // Eight months later (moved back in time at the database).
        await using (var conn = new NpgsqlConnection(db.AdminDatabaseConnectionString))
        {
            await conn.OpenAsync(Ct);
            await PostgresFixture.Exec(conn, $"UPDATE clinicos.encounter SET started_at = now() - interval '8 months' WHERE id = '{enc.Id}'");
        }

        var lapsed = Assert.Single(await Ok<List<LapsedPatient>>(await h.GetAsync("/api/clinicos/recalls/lapsed?months=6", Ct)), p => p.PatientId == patient.Id);
        Assert.True(lapsed.HasMobile);
        Assert.True(lapsed.MayContact);
        Assert.Empty(await Ok<List<LapsedPatient>>(await h.GetAsync("/api/clinicos/recalls/lapsed?months=12", Ct)));
        Assert.Equal(HttpStatusCode.BadRequest, await Status(h.GetAsync("/api/clinicos/recalls/lapsed?months=0", Ct)));

        var recall = await Ok<ShareLink>(await h.PostAsJsonAsync($"/api/clinicos/patients/{patient.Id}/share/whatsapp", new { kind = "recall", id = patient.Id }, Ct));
        Assert.StartsWith("https://wa.me/919876543210?text=", recall.Url, StringComparison.Ordinal);
        Assert.Contains("since your last visit", recall.Text, StringComparison.Ordinal);

        var followUp = await Ok<FollowUpDto>(await h.PostAsJsonAsync("/api/clinicos/follow-ups", new
        {
            patientId = patient.Id, description = "Synthetic: review root canal on tooth 36", dueOn = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)),
        }, Ct), HttpStatusCode.Created);
        var reminder = await Ok<ShareLink>(await h.PostAsJsonAsync($"/api/clinicos/patients/{patient.Id}/share/whatsapp", new { kind = "followup", id = followUp.Id }, Ct));
        Assert.Contains("follow-up visit is due", reminder.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("root canal", reminder.Text, StringComparison.Ordinal);

        // Feedback: a personal link, answered once; four or five stars are offered the clinic's review page.
        var draft = JsonDocument.Parse(await (await h.PostAsJsonAsync("/api/core/configuration/drafts", new
        {
            summary = "Synthetic: review page", entries = new[] { new { key = FeedbackService.ReviewUrlSetting, scope = "Organization", scopeKey = "*", value = (object)"https://reviews.example/synthetic-clinic" } },
        }, Ct)).Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, await Status(h.PostAsync($"/api/core/configuration/drafts/{draft}/approve", null, Ct)));
        Assert.Equal(HttpStatusCode.OK, await Status(h.PostAsync($"/api/core/configuration/drafts/{draft}/publish", null, Ct)));
        Assert.Equal(HttpStatusCode.BadRequest, await Status(h.PostAsJsonAsync($"/api/clinicos/patients/{patient.Id}/share/whatsapp", new { kind = "feedback", id = patient.Id }, Ct)));
        var ask = await Ok<ShareLink>(await h.PostAsJsonAsync($"/api/clinicos/patients/{patient.Id}/share/whatsapp",
            new { kind = "feedback", id = patient.Id, linkBase = $"https://clinic.example/feedback/{t.Code}" }, Ct));
        var token = ask.Text[(ask.Text.LastIndexOf('/') + 1)..];
        Assert.Contains("How was your visit?", ask.Text, StringComparison.Ordinal);
        var anon = Anonymous();
        var page = $"/api/public/clinics/{t.Code}/feedback/{token}";
        var shown = await Ok<PublicFeedbackPage>(await anon.GetAsync(page, Ct));
        Assert.Equal("Synthetic Operations Dental", shown.ClinicName);
        Assert.False(shown.Answered);
        Assert.Equal(HttpStatusCode.NotFound, await Status(anon.GetAsync($"/api/public/clinics/{t.Code}/feedback/{new string('x', 24)}", Ct)));
        Assert.Equal(HttpStatusCode.BadRequest, await Status(anon.PostAsJsonAsync(page, new PublicFeedbackSubmission(6, null), Ct)));
        var thanks = await Ok<PublicFeedbackThanks>(await anon.PostAsJsonAsync(page, new PublicFeedbackSubmission(5, "Very gentle, no waiting."), Ct));
        Assert.Equal("https://reviews.example/synthetic-clinic", thanks.ReviewUrl);
        Assert.Equal(HttpStatusCode.Conflict, await Status(anon.PostAsJsonAsync(page, new PublicFeedbackSubmission(1, null), Ct)));
        var summary = await Ok<FeedbackSummary>(await h.GetAsync("/api/clinicos/feedback", Ct));
        Assert.Equal(5m, summary.Average);
        Assert.Equal("Very gentle, no waiting.", Assert.Single(summary.Recent).Comment);

        // Another clinic sees neither the patient, the follow-up nor the feedback; the token does not work under its code.
        var (t2, admin2) = await ClinicAsync();
        Assert.Empty(await Ok<List<LapsedPatient>>(await _api.As(admin2, t2.Id).GetAsync("/api/clinicos/recalls/lapsed?months=1", Ct)));
        Assert.Equal(0, (await Ok<FeedbackSummary>(await _api.As(admin2, t2.Id).GetAsync("/api/clinicos/feedback", Ct))).Answered);
        Assert.Equal(HttpStatusCode.NotFound, await Status(anon.GetAsync($"/api/public/clinics/{t2.Code}/feedback/{token}", Ct)));
        await AssertHiddenAsync(t2.Id, $"SELECT count(*) FROM clinicos.feedback_request WHERE patient_id = '{patient.Id}'");
    }

    [Fact]
    public async Task Instalments_follow_the_payments_received()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, admin) = await ClinicAsync();
        var h = _api.As(admin, t.Id);
        var patient = await Ok<PatientDto>(await h.PostAsJsonAsync("/api/clinicos/patients", new
        {
            givenName = "Arjun", familyName = "Synthetic" + Guid.NewGuid().ToString("N")[..6], dateOfBirth = "1979-04-04", sex = "male", duplicateOverrideReason = "Synthetic test patient",
        }, Ct), HttpStatusCode.Created);
        var invoice = await Ok<InvoiceDto>(await h.PostAsJsonAsync("/api/clinicos/invoices", new
        {
            patientId = patient.Id, lines = new[] { new { description = "Implant (synthetic)", quantity = 1, unitPriceMinor = 3000000L } },
        }, Ct), HttpStatusCode.Created);
        var path = $"/api/clinicos/invoices/{invoice.Id}/instalments";
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        object Plan(long a, long b, long c) => new { items = new[] { new { dueOn = today.AddDays(-10), amountMinor = a, label = "At booking" }, new { dueOn = today.AddDays(3), amountMinor = b, label = "Surgery" }, new { dueOn = today.AddDays(60), amountMinor = c, label = "Crown" } } };

        Assert.Equal(HttpStatusCode.Conflict, await Status(h.PutAsJsonAsync(path, Plan(1000000, 1000000, 1000000), Ct)));
        await Ok<InvoiceDto>(await h.PostAsync($"/api/clinicos/invoices/{invoice.Id}/issue", null, Ct));
        Assert.Equal(HttpStatusCode.BadRequest, await Status(h.PutAsJsonAsync(path, Plan(1000000, 1000000, 999999), Ct)));
        var plan = await Ok<InstalmentPlanDto>(await h.PutAsJsonAsync(path, Plan(1000000, 1000000, 1000000), Ct));
        Assert.Equal(["overdue", "due", "due"], plan.Instalments.Select(i => i.Status));

        // A part payment settles the first instalment and part of the second.
        await Ok<ReceiptDto>(await h.PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/payments", new { amountMinor = 1500000L, method = "upi", reference = "SYN-1" }, Ct), HttpStatusCode.Created);
        plan = await Ok<InstalmentPlanDto>(await h.GetAsync(path, Ct));
        Assert.Equal(["paid", "part-paid", "due"], plan.Instalments.Select(i => i.Status));
        Assert.Equal(500000, plan.Instalments[1].PaidMinor);

        var due = await Ok<List<DueInstalment>>(await h.GetAsync("/api/clinicos/instalments/due?days=7", Ct));
        var surgery = Assert.Single(due, d => d.InvoiceId == invoice.Id);
        Assert.Equal(500000, surgery.RemainingMinor);
        Assert.False(surgery.Overdue);

        var (t2, admin2) = await ClinicAsync();
        Assert.Equal(HttpStatusCode.NotFound, await Status(_api.As(admin2, t2.Id).GetAsync(path, Ct)));
        Assert.Empty(await Ok<List<DueInstalment>>(await _api.As(admin2, t2.Id).GetAsync("/api/clinicos/instalments/due?days=90", Ct)));
        await AssertHiddenAsync(t2.Id, $"SELECT count(*) FROM clinicos.invoice_instalment WHERE invoice_id = '{invoice.Id}'");
    }

    [Fact]
    public async Task Stock_never_goes_below_zero_and_keeps_its_history()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, admin) = await ClinicAsync();
        var h = _api.As(admin, t.Id);
        Assert.Equal(HttpStatusCode.BadRequest, await Status(h.PostAsJsonAsync("/api/clinicos/stock/items", new StockItemRequest("X", "unknown", null, null, 0, null, null), Ct)));
        var gloves = await Ok<StockItemDto>(await h.PostAsJsonAsync("/api/clinicos/stock/items", new StockItemRequest("Nitrile gloves (M)", "consumable", "box", "GLV-M", 5, 45000, null, 8), Ct));
        Assert.Equal(8, gloves.Quantity);
        Assert.False(gloves.Low);

        var moves = $"/api/clinicos/stock/items/{gloves.Id}/movements";
        Assert.Equal(4, (await Ok<StockItemDto>(await h.PostAsJsonAsync(moves, new StockMovementRequest("used", 4, "Synthetic: week 1"), Ct))).Quantity);
        Assert.Equal(HttpStatusCode.Conflict, await Status(h.PostAsJsonAsync(moves, new StockMovementRequest("used", 5, null), Ct)));
        var low = await Ok<List<StockItemDto>>(await h.GetAsync("/api/clinicos/stock/items", Ct));
        Assert.True(Assert.Single(low, i => i.Id == gloves.Id).Low);
        Assert.Equal(24, (await Ok<StockItemDto>(await h.PostAsJsonAsync(moves, new StockMovementRequest("received", 20, "Synthetic supplier"), Ct))).Quantity);
        Assert.Equal(22, (await Ok<StockItemDto>(await h.PostAsJsonAsync(moves, new StockMovementRequest("counted", 22, "Shelf count"), Ct))).Quantity);
        var history = await Ok<List<StockMovementDto>>(await h.GetAsync(moves, Ct));
        Assert.Equal(["counted", "received", "used", "counted"], history.Select(m => m.Kind));
        Assert.Equal(-2, history[0].Quantity);

        var (t2, admin2) = await ClinicAsync();
        Assert.Empty(await Ok<List<StockItemDto>>(await _api.As(admin2, t2.Id).GetAsync("/api/clinicos/stock/items", Ct)));
        Assert.Equal(HttpStatusCode.NotFound, await Status(_api.As(admin2, t2.Id).PostAsJsonAsync(moves, new StockMovementRequest("used", 1, null), Ct)));
        await AssertHiddenAsync(t2.Id, $"SELECT count(*) FROM clinicos.stock_movement WHERE item_id = '{gloves.Id}'");
    }

    [Fact]
    public async Task The_day_is_closed_once_with_cash_counted_against_cash_expected()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, admin) = await ClinicAsync();
        var h = _api.As(admin, t.Id);
        var patient = await Ok<PatientDto>(await h.PostAsJsonAsync("/api/clinicos/patients", new
        {
            givenName = "Kavya", familyName = "Synthetic" + Guid.NewGuid().ToString("N")[..6], dateOfBirth = "1991-05-05", sex = "female", duplicateOverrideReason = "Synthetic test patient",
        }, Ct), HttpStatusCode.Created);
        var invoice = await Ok<InvoiceDto>(await h.PostAsJsonAsync("/api/clinicos/invoices", new
        {
            patientId = patient.Id, lines = new[] { new { description = "Scaling", quantity = 1, unitPriceMinor = 150000L } },
        }, Ct), HttpStatusCode.Created);
        await Ok<InvoiceDto>(await h.PostAsync($"/api/clinicos/invoices/{invoice.Id}/issue", null, Ct));
        await Ok<ReceiptDto>(await h.PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/payments", new { amountMinor = 100000L, method = "cash" }, Ct), HttpStatusCode.Created);
        await Ok<ReceiptDto>(await h.PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/payments", new { amountMinor = 50000L, method = "upi", reference = "SYN-2" }, Ct), HttpStatusCode.Created);

        var sheet = await Ok<DayCloseSheet>(await h.GetAsync("/api/clinicos/day-close", Ct));
        var day = sheet.Day;
        Assert.Equal(HttpStatusCode.BadRequest, await Status(h.PostAsJsonAsync("/api/clinicos/expenses", new ExpenseRequest(day.AddDays(5), "supplies", "Future", 100, "cash", null), Ct)));
        var tea = await Ok<ExpenseDto>(await h.PostAsJsonAsync("/api/clinicos/expenses", new ExpenseRequest(day, "petty-cash", "Tea and snacks", 20000, "cash", "Synthetic tea stall"), Ct));
        await Ok<ExpenseDto>(await h.PostAsJsonAsync("/api/clinicos/expenses", new ExpenseRequest(day, "lab", "Synthetic lab bill", 300000, "bank-transfer", "Synthetic Dental Lab"), Ct));
        var wrong = await Ok<ExpenseDto>(await h.PostAsJsonAsync("/api/clinicos/expenses", new ExpenseRequest(day, "other", "Entered twice", 5000, "cash", null), Ct));
        Assert.True((await Ok<ExpenseDto>(await h.PostAsJsonAsync($"/api/clinicos/expenses/{wrong.Id}/void", new VoidExpenseRequest("Entered twice"), Ct))).Voided);

        sheet = await Ok<DayCloseSheet>(await h.GetAsync($"/api/clinicos/day-close?day={day:yyyy-MM-dd}", Ct));
        Assert.Equal(320000, sheet.ExpensesMinor);
        Assert.Equal(20000, sheet.CashExpensesMinor);
        Assert.Equal(80000, sheet.ExpectedCashMinor);
        Assert.Null(sheet.Closing);

        // A difference needs a note; then the closing is final.
        Assert.Equal(HttpStatusCode.BadRequest, await Status(h.PostAsJsonAsync("/api/clinicos/day-close", new CloseDayRequest(day, 79000, null), Ct)));
        var closed = await Ok<DayCloseSheet>(await h.PostAsJsonAsync("/api/clinicos/day-close", new CloseDayRequest(day, 79000, "Synthetic: change given short"), Ct));
        Assert.Equal(-1000, closed.Closing!.DifferenceMinor);
        Assert.Equal(HttpStatusCode.Conflict, await Status(h.PostAsJsonAsync("/api/clinicos/day-close", new CloseDayRequest(day, 80000, null), Ct)));
        Assert.Equal(HttpStatusCode.Conflict, await Status(h.PostAsJsonAsync($"/api/clinicos/expenses/{tea.Id}/void", new VoidExpenseRequest("Too late"), Ct)));
        Assert.Equal(HttpStatusCode.Conflict, await Status(h.PostAsJsonAsync("/api/clinicos/expenses", new ExpenseRequest(day, "petty-cash", "After closing", 100, "cash", null), Ct)));
        await using (var conn = new NpgsqlConnection(db.AdminDatabaseConnectionString))
        {
            await conn.OpenAsync(Ct);
            await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, $"UPDATE clinicos.day_closing SET counted_cash_minor = 80000 WHERE tenant_id = '{t.Id}'"));
        }

        var (t2, admin2) = await ClinicAsync();
        Assert.Empty(await Ok<List<ExpenseDto>>(await _api.As(admin2, t2.Id).GetAsync("/api/clinicos/expenses", Ct)));
        Assert.Null((await Ok<DayCloseSheet>(await _api.As(admin2, t2.Id).GetAsync($"/api/clinicos/day-close?day={day:yyyy-MM-dd}", Ct))).Closing);
        await AssertHiddenAsync(t2.Id, $"SELECT count(*) FROM clinicos.expense WHERE id = '{tea.Id}'");
        await AssertHiddenAsync(t2.Id, $"SELECT count(*) FROM clinicos.day_closing WHERE tenant_id = '{t.Id}'");
    }

    /// <summary>Row-level security: in the other clinic's database session the rows do not exist.</summary>
    [Fact]
    public async Task The_patient_register_lists_every_patient_with_filters_paging_and_nothing_of_another_clinic()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, admin) = await ClinicAsync();
        var (t2, admin2) = await ClinicAsync();
        var h = _api.As(admin, t.Id);
        var family = "Reg" + Guid.NewGuid().ToString("N")[..8];
        var ids = new List<Guid>();
        foreach (var given in new[] { "Asha", "Bina", "Chitra" })
        {
            ids.Add((await Ok<PatientDto>(await h.PostAsJsonAsync("/api/clinicos/patients", new
            {
                givenName = given, familyName = family, dateOfBirth = "1980-02-02", sex = "female", phone = "9876500001", duplicateOverrideReason = "Synthetic test patient",
            }, Ct), HttpStatusCode.Created)).Id);
        }

        await Ok<PatientDto>(await _api.As(admin2, t2.Id).PostAsJsonAsync("/api/clinicos/patients", new
        {
            givenName = "Other", familyName = family, dateOfBirth = "1980-02-02", sex = "male", duplicateOverrideReason = "Synthetic test patient",
        }, Ct), HttpStatusCode.Created);
        await Ok<JsonElement>(await h.PostAsJsonAsync("/api/clinicos/follow-ups",
            new CreateFollowUpRequest(ids[1], null, "Synthetic review", DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1), null), Ct), HttpStatusCode.Created);

        var all = await Ok<PatientRegisterPage>(await h.GetAsync("/api/clinicos/patient-register?pageSize=10", Ct));
        Assert.Equal(3, all.Total);
        Assert.Equal(["Asha", "Bina", "Chitra"], all.Items.Select(i => i.GivenName));
        Assert.DoesNotContain(all.Items, i => i.GivenName == "Other");
        Assert.Equal(3, all.Counts["new"]);
        Assert.Equal(1, all.Counts["follow-ups"]);
        var bina = all.Items.Single(i => i.GivenName == "Bina");
        Assert.Equal((1, 1), (bina.OpenFollowUps, bina.OverdueFollowUps));

        var followUps = await Ok<PatientRegisterPage>(await h.GetAsync("/api/clinicos/patient-register?filter=follow-ups", Ct));
        Assert.Equal(ids[1], Assert.Single(followUps.Items).Id);
        var searched = await Ok<PatientRegisterPage>(await h.GetAsync("/api/clinicos/patient-register?q=chitra", Ct));
        Assert.Equal(ids[2], Assert.Single(searched.Items).Id);
        var second = await Ok<PatientRegisterPage>(await h.GetAsync("/api/clinicos/patient-register?sort=mrn&page=2&pageSize=10", Ct));
        Assert.Empty(second.Items);
        Assert.Equal(3, second.Total);
        Assert.Equal(HttpStatusCode.BadRequest, await Status(h.GetAsync("/api/clinicos/patient-register?filter=everything", Ct)));
    }

    [Fact]
    public async Task The_owner_exports_all_of_the_clinics_data_and_nothing_of_another_clinic()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, admin) = await ClinicAsync();
        var (t2, admin2) = await ClinicAsync();
        var mine = "Export" + Guid.NewGuid().ToString("N")[..8];
        var theirs = "Other" + Guid.NewGuid().ToString("N")[..8];
        await Ok<PatientDto>(await _api.As(admin, t.Id).PostAsJsonAsync("/api/clinicos/patients", new
        {
            givenName = "=Meera", familyName = mine, dateOfBirth = "1990-01-01", sex = "female", duplicateOverrideReason = "Synthetic test patient",
        }, Ct), HttpStatusCode.Created);
        await Ok<PatientDto>(await _api.As(admin2, t2.Id).PostAsJsonAsync("/api/clinicos/patients", new
        {
            givenName = "Ravi", familyName = theirs, dateOfBirth = "1990-01-01", sex = "male", duplicateOverrideReason = "Synthetic test patient",
        }, Ct), HttpStatusCode.Created);

        // A bulk export of health records needs a multi-factor sign-in.
        Assert.Equal(HttpStatusCode.Forbidden, (await _api.As(admin, t.Id, mfa: false).GetAsync("/api/core/tenancy/export", Ct)).StatusCode);

        var res = await _api.As(admin, t.Id).GetAsync("/api/core/tenancy/export", Ct);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.Equal("application/zip", res.Content.Headers.ContentType?.MediaType);
        await using var body = await res.Content.ReadAsStreamAsync(Ct);
        using var zip = new System.IO.Compression.ZipArchive(body, System.IO.Compression.ZipArchiveMode.Read);
        string Read(string name)
        {
            using var r = new StreamReader(zip.GetEntry(name)!.Open());
            return r.ReadToEnd();
        }

        Assert.Contains("clinic/patient.csv", Read("README.txt"), StringComparison.Ordinal);
        var patients = Read("clinic/patient.csv");
        Assert.Contains(mine, patients, StringComparison.Ordinal);
        Assert.Contains("'=Meera", patients, StringComparison.Ordinal);
        Assert.DoesNotContain(theirs, patients, StringComparison.Ordinal);
        Assert.Contains(zip.Entries, e => e.FullName.StartsWith("organization/", StringComparison.Ordinal));
        Assert.Contains(zip.Entries, e => e.FullName.StartsWith("dental/", StringComparison.Ordinal));
        Assert.DoesNotContain(zip.Entries.Where(e => e.FullName.EndsWith(".csv", StringComparison.Ordinal)), e => ReadEntry(e).Contains(theirs, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Existing_administrators_receive_permissions_that_new_versions_add()
    {
        PostgresFixture.SkipIfUnavailable();
        var (t, admin) = await ClinicAsync();
        await using (var conn = new NpgsqlConnection(db.AdminDatabaseConnectionString))
        {
            await conn.OpenAsync(Ct);
            // As if the export permission had shipped after this clinic's administrator was appointed.
            await PostgresFixture.Exec(conn, $"DELETE FROM core_identity.role_permission WHERE tenant_id = '{t.Id}' AND permission = 'core.tenancy.data.export'");
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await _api.As(admin, t.Id).GetAsync("/api/core/tenancy/export", Ct)).StatusCode);
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            Assert.True(await scope.ServiceProvider.GetRequiredService<AccessControl>().SyncTenantAdminRolesAsync(Ct) >= 1);
        }

        Assert.Equal(HttpStatusCode.OK, (await _api.As(admin, t.Id).GetAsync("/api/core/tenancy/export", Ct)).StatusCode);
    }

    private static string ReadEntry(System.IO.Compression.ZipArchiveEntry e)
    {
        using var r = new StreamReader(e.Open());
        return r.ReadToEnd();
    }

    private async Task AssertHiddenAsync(Guid otherTenant, string countSql)
    {
        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema("clinicos")}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{otherTenant}'");
        Assert.Equal(0L, await PostgresFixture.Scalar(conn, countSql));
    }
}
