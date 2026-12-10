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
using HealthOS.Platform.Documents;
using Microsoft.AspNetCore.TestHost;
using HealthOS.Modules.Sdk.Context;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace HealthOS.IntegrationTests;

/// <summary>
/// M6 gate evidence: ClinicOS end to end on Core + ClinicOS only (general-clinic template, synthetic patients) —
/// registration with duplicate detection and consent → appointment (no double booking) → encounter → note signed by the
/// encounter's practitioner → follow-up → invoice, payments and receipt; reports; clinical audit; isolation; database rules.
/// </summary>
[Collection(nameof(DatabaseCollection))]
public sealed class ClinicOsApiTests(PostgresFixture db) : IAsyncLifetime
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

    private sealed record Clinic(Guid Tenant, Guid DoctorA, Guid DoctorB, Guid FrontDesk, Guid PractitionerA, Guid PractitionerB, Guid Op);

    private async Task<(Guid Id, string Email)> NewUserAsync(string label)
    {
        await using var sp = db.BuildServices();
        await using var scope = sp.CreateAsyncScope();
        var email = $"{label}-{Guid.NewGuid():N}@example.invalid";
        var id = await scope.ServiceProvider.GetRequiredService<IUserDirectory>()
            .EnsureUserAsync(new ExternalIdentity("https://idp.test", label + "-" + Guid.NewGuid(), "Synthetic " + label, email), Ct);
        return (id, email);
    }

    /// <summary>A clinic from the general-clinic template: two doctors (administrators, both practitioners) and a front-desk member.</summary>
    private async Task<Clinic> SetupAsync(bool template = true)
    {
        var (op, opEmail) = await NewUserAsync("operator");
        await using (var sp = db.BuildServices())
        await using (var scope = sp.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<RequestContext>().EnterPlatformScope();
            await scope.ServiceProvider.GetRequiredService<IOperatorAdministration>().GrantOperatorByEmailAsync(opEmail, Ct);
        }

        var t = await (await _api.As(op).PostAsJsonAsync("/api/platform/tenants",
            new CreateTenantRequest("c" + Guid.NewGuid().ToString("N")[..10], "Synthetic clinic"), Ct)).Read<TenantSummary>();
        if (template)
        {
            var applied = await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/onboarding/apply", new OnboardingRequest("general-clinic", "IN", 30), Ct);
            Assert.True(applied.IsSuccessStatusCode, await applied.Content.ReadAsStringAsync(Ct));
        }

        var (a, aEmail) = await NewUserAsync("doctor-a");
        var (b, bEmail) = await NewUserAsync("doctor-b");
        foreach (var email in new[] { aEmail, bEmail })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await _api.As(op).PostAsJsonAsync($"/api/platform/tenants/{t.Id}/admins", new { email }, Ct)).StatusCode);
        }

        var (desk, deskEmail) = await NewUserAsync("front-desk");
        if (!template)
        {
            return new Clinic(t.Id, a, b, desk, Guid.Empty, Guid.Empty, op);
        }

        var admin = _api.As(a, t.Id);
        Assert.True((await admin.PostAsJsonAsync("/api/core/identity/members", new { email = deskEmail }, Ct)).IsSuccessStatusCode);
        var roles = await (await admin.GetAsync("/api/core/identity/roles", Ct)).Read<List<RoleDto>>();
        var assigned = await admin.PostAsJsonAsync($"/api/core/identity/members/{desk}/roles", new { roleId = roles.Single(r => r.Code == "front-desk").Id }, Ct);
        Assert.True(assigned.IsSuccessStatusCode, await assigned.Content.ReadAsStringAsync(Ct));

        var pa = await Ok<PractitionerDto>(await admin.PostAsJsonAsync("/api/clinicos/practitioners", new { userId = a, specialty = "General practice" }, Ct), HttpStatusCode.Created);
        var pb = await Ok<PractitionerDto>(await admin.PostAsJsonAsync("/api/clinicos/practitioners", new { userId = b, specialty = "General practice" }, Ct), HttpStatusCode.Created);
        return new Clinic(t.Id, a, b, desk, pa.Id, pb.Id, op);
    }

    private HttpClient Doctor(Clinic c, bool b = false, bool fresh = false) =>
        _api.As(b ? c.DoctorB : c.DoctorA, c.Tenant, authenticatedAt: fresh ? DateTimeOffset.UtcNow : null);

    private HttpClient Desk(Clinic c) => _api.As(c.FrontDesk, c.Tenant, mfa: false);

    private static async Task<T> Ok<T>(HttpResponseMessage r, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await r.Content.ReadAsStringAsync(Ct);
        Assert.True(r.StatusCode == expected, $"{(int)r.StatusCode}: {body}");
        return JsonSerializer.Deserialize<T>(body, Json)!;
    }

    private static async Task<string?> Code(HttpResponseMessage r) =>
        JsonDocument.Parse(await r.Content.ReadAsStringAsync(Ct)).RootElement.TryGetProperty("code", out var c) ? c.GetString() : null;

    private static object NewPatient(string given = "Asha", string family = "Synthetic", string dob = "1985-04-12", string? reason = null) =>
        new { givenName = given, familyName = family, dateOfBirth = dob, sex = "female", phone = "+91 90000 00001", email = (string?)null, duplicateOverrideReason = reason };

    /// <summary>A registered patient with treatment consent, checked in for an appointment with doctor A, with an open encounter.</summary>
    private async Task<(PatientDto Patient, AppointmentDto Appointment, EncounterDto Encounter)> ReadyEncounterAsync(Clinic c, string family = "Synthetic")
    {
        var patient = await Ok<PatientDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/patients",
            NewPatient(family: family, dob: "1990-01-0" + Random.Shared.Next(1, 9), reason: "Synthetic test patient"), Ct), HttpStatusCode.Created);
        await Ok<PatientDto>(await Desk(c).PostAsJsonAsync($"/api/clinicos/patients/{patient.Id}/consents", new { kind = "treatment" }, Ct));
        var appt = await Ok<AppointmentDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/appointments",
            new { patientId = patient.Id, practitionerId = c.PractitionerA, startsAt = DateTimeOffset.UtcNow.AddMinutes(Random.Shared.Next(60, 60000)), minutes = 15 }, Ct), HttpStatusCode.Created);
        await Ok<AppointmentDto>(await Desk(c).PostAsync($"/api/clinicos/appointments/{appt.Id}/check-in", null, Ct));
        var enc = await Ok<EncounterDto>(await Doctor(c).PostAsJsonAsync("/api/clinicos/encounters", new { appointmentId = appt.Id }, Ct), HttpStatusCode.Created);
        return (patient, appt, enc);
    }

    private static object Soap(string plan = "Rest and fluids; review in one week.") =>
        new { subjective = "Synthetic: sore throat for 2 days.", objective = "Synthetic: temperature 37.8 C.", assessment = "Synthetic: viral pharyngitis.", plan };

    [Fact]
    public async Task Registration_to_receipt_with_signed_note_follow_up_and_reports()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await SetupAsync();

        // Registration: the second, similar record is flagged as a possible duplicate until a reason is given.
        var patient = await Ok<PatientDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/patients", NewPatient(), Ct), HttpStatusCode.Created);
        Assert.Equal("P-000001", patient.Mrn);
        var dup = await Desk(c).PostAsJsonAsync("/api/clinicos/patients", NewPatient(given: "ASHA", family: "Synthetic"), Ct);
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        Assert.Equal(ClinicProblems.PossibleDuplicate, await Code(dup));
        var candidates = JsonDocument.Parse(await dup.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("candidates");
        Assert.Equal(patient.Id, candidates[0].GetProperty("id").GetGuid());
        var check = await Ok<List<DuplicateCandidate>>(await Desk(c).PostAsJsonAsync("/api/clinicos/patients/duplicates", NewPatient(given: "Ashaa"), Ct));
        Assert.Contains("similar name and same date of birth", Assert.Single(check).Reasons);
        var twin = await Ok<PatientDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/patients", NewPatient(given: "Asha", reason: "Synthetic twin sister, verified by ID"), Ct), HttpStatusCode.Created);
        Assert.Equal("P-000002", twin.Mrn);

        // Search finds by name, MRN or date of birth.
        Assert.Equal(2, (await Desk(c).GetFromJsonAsync<List<PatientSummary>>("/api/clinicos/patients?q=synth", Json, Ct))!.Count);
        Assert.Single((await Desk(c).GetFromJsonAsync<List<PatientSummary>>("/api/clinicos/patients?q=P-000002", Json, Ct))!);

        // Consent, appointment (no double booking), check-in.
        await Ok<PatientDto>(await Desk(c).PostAsJsonAsync($"/api/clinicos/patients/{patient.Id}/consents", new { kind = "treatment" }, Ct));
        var start = DateTimeOffset.UtcNow.AddHours(2);
        var appt = await Ok<AppointmentDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/appointments",
            new { patientId = patient.Id, practitionerId = c.PractitionerA, startsAt = start, minutes = 20, reason = "Synthetic sore throat" }, Ct), HttpStatusCode.Created);
        var clash = await Desk(c).PostAsJsonAsync("/api/clinicos/appointments", new { patientId = twin.Id, practitionerId = c.PractitionerA, startsAt = start.AddMinutes(10), minutes = 15 }, Ct);
        Assert.Equal(ClinicProblems.DoubleBooked, await Code(clash));
        await Ok<AppointmentDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/appointments", new { patientId = twin.Id, practitionerId = c.PractitionerB, startsAt = start.AddMinutes(10), minutes = 15 }, Ct), HttpStatusCode.Created);
        await Ok<AppointmentDto>(await Desk(c).PostAsync($"/api/clinicos/appointments/{appt.Id}/check-in", null, Ct));

        // Encounter and note: front desk cannot start or sign; only the encounter's practitioner signs, with a fresh MFA sign-in.
        Assert.Equal(HttpStatusCode.Forbidden, (await Desk(c).PostAsJsonAsync("/api/clinicos/encounters", new { appointmentId = appt.Id }, Ct)).StatusCode);
        var enc = await Ok<EncounterDto>(await Doctor(c).PostAsJsonAsync("/api/clinicos/encounters", new { appointmentId = appt.Id }, Ct), HttpStatusCode.Created);
        await Ok<EncounterDto>(await Doctor(c).PutAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note", Soap(), Ct));
        Assert.Equal(HttpStatusCode.Conflict, (await Doctor(c).PostAsync($"/api/clinicos/encounters/{enc.Id}/close", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Desk(c).PostAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note/sign", new { signatureMeaning = "x" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Doctor(c, b: true, fresh: true).PostAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note/sign", new { signatureMeaning = "Reviewed" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Doctor(c).PostAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note/sign", new { signatureMeaning = "Reviewed" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Doctor(c, fresh: true).PostAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note/sign", new { signatureMeaning = "" }, Ct)).StatusCode);
        var signed = await Ok<EncounterDto>(await Doctor(c, fresh: true).PostAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note/sign", new { signatureMeaning = "Reviewed and approved" }, Ct));
        var note = Assert.Single(signed.Notes);
        Assert.Equal("signed", note.Status);
        Assert.Equal(c.DoctorA, note.SignedBy);
        Assert.Matches("^[0-9a-f]{64}$", note.SignatureSha256!);
        var closed = await Ok<EncounterDto>(await Doctor(c).PostAsync($"/api/clinicos/encounters/{enc.Id}/close", null, Ct));
        Assert.Equal("closed", closed.Status);

        // Follow-up assigned to the front desk (notified without patient details).
        var followUp = await Ok<FollowUpDto>(await Doctor(c).PostAsJsonAsync("/api/clinicos/follow-ups", new
        {
            patientId = patient.Id, encounterId = enc.Id, description = "Synthetic: call to check recovery", dueOn = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)), assignedTo = c.FrontDesk,
        }, Ct), HttpStatusCode.Created);
        var inbox = await Desk(c).GetStringAsync("/api/core/notifications/", Ct);
        Assert.Contains("A patient follow-up task is assigned to you", inbox);
        Assert.DoesNotContain("Asha", inbox);
        await Ok<FollowUpDto>(await Desk(c).PostAsJsonAsync($"/api/clinicos/follow-ups/{followUp.Id}/complete", new { outcome = "Synthetic: recovering well", cancelled = false }, Ct));

        // Billing: draft → issue (frozen total) → part payment → overpayment refused → final payment and receipt.
        var invoice = await Ok<InvoiceDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/invoices", new
        {
            patientId = patient.Id, encounterId = enc.Id,
            lines = new[] { new { description = "Consultation", quantity = 1, unitPriceMinor = 50000L }, new { description = "Throat swab", quantity = 2, unitPriceMinor = 12500L } },
        }, Ct), HttpStatusCode.Created);
        Assert.Equal("INV-000001", invoice.Number);
        Assert.Equal("INR", invoice.Currency);
        Assert.Equal(75000, invoice.TotalMinor);
        Assert.Equal(HttpStatusCode.Conflict, (await Desk(c).PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/payments", new { amountMinor = 1000, method = "cash" }, Ct)).StatusCode);
        var issued = await Ok<InvoiceDto>(await Desk(c).PostAsync($"/api/clinicos/invoices/{invoice.Id}/issue", null, Ct));
        Assert.Equal("issued", issued.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Desk(c).PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/lines", new { description = "Late add", quantity = 1, unitPriceMinor = 100 }, Ct)).StatusCode);
        var r1 = await Ok<ReceiptDto>(await Desk(c).PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/payments", new { amountMinor = 50000, method = "upi", reference = "SYN-UPI-1" }, Ct), HttpStatusCode.Created);
        Assert.Equal("RCT-000001", r1.ReceiptNumber);
        Assert.Equal(25000, r1.BalanceAfterMinor);
        Assert.Equal(HttpStatusCode.Conflict, (await Desk(c).PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/payments", new { amountMinor = 30000, method = "cash" }, Ct)).StatusCode);
        var r2 = await Ok<ReceiptDto>(await Desk(c).PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/payments", new { amountMinor = 25000, method = "cash" }, Ct), HttpStatusCode.Created);
        Assert.Equal(0, r2.BalanceAfterMinor);
        Assert.Equal(2, r2.Lines.Count);
        Assert.Equal(HttpStatusCode.Conflict, (await Desk(c).PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/void", new { reason = "Synthetic" }, Ct)).StatusCode);

        // Patient chart brings it together; opening it is audited (identifiers only).
        var chart = await Ok<PatientChartDto>(await Doctor(c).GetAsync($"/api/clinicos/patients/{patient.Id}", Ct));
        Assert.Equal("completed", Assert.Single(chart.Appointments).Status);
        Assert.Equal("signed", Assert.Single(chart.Encounters).NoteStatus);
        Assert.Equal(0, Assert.Single(chart.Invoices).BalanceMinor);

        var report = await Ok<ClinicSummaryDto>(await Doctor(c).GetAsync($"/api/clinicos/reports/summary?to={DateTime.UtcNow.AddDays(1):yyyy-MM-dd}", Ct));
        Assert.Equal(2, report.NewPatients);
        Assert.Equal(1, report.Completed);
        Assert.Equal(1, report.Encounters);
        Assert.Equal(75000, report.InvoicedMinor);
        Assert.Equal(75000, report.CollectedMinor);
        Assert.Equal(0, report.OutstandingMinor);
        Assert.Equal(HttpStatusCode.Forbidden, (await Desk(c).GetAsync("/api/clinicos/reports/summary", Ct)).StatusCode);

        var audit = await AuditAsync(c.Tenant);
        foreach (var action in new[] { "clinicos.patient.registered", "clinicos.patient.viewed", "clinicos.patients.searched", "clinicos.consent.granted",
                     "clinicos.appointment.booked", "clinicos.encounter.started", "clinicos.note.signed", "clinicos.invoice.issued", "clinicos.payment.received" })
        {
            Assert.Contains(audit, a => a.Action == action);
        }

        // The audit trail never holds names or clinical text.
        Assert.DoesNotContain(audit, a => a.Details.Contains("Asha", StringComparison.Ordinal) || a.Details.Contains("pharyngitis", StringComparison.Ordinal) || a.Details.Contains("synth", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Consent_is_required_and_withdrawal_stops_new_encounters()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await SetupAsync();
        var patient = await Ok<PatientDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/patients", NewPatient(family: "Consentless"), Ct), HttpStatusCode.Created);
        var noConsent = await Doctor(c).PostAsJsonAsync("/api/clinicos/encounters", new { patientId = patient.Id, practitionerId = c.PractitionerA }, Ct);
        Assert.Equal(ClinicProblems.ConsentRequired, await Code(noConsent));

        var granted = await Ok<PatientDto>(await Desk(c).PostAsJsonAsync($"/api/clinicos/patients/{patient.Id}/consents", new { kind = "treatment", note = "Synthetic verbal consent" }, Ct));
        Assert.Equal(HttpStatusCode.Conflict, (await Desk(c).PostAsJsonAsync($"/api/clinicos/patients/{patient.Id}/consents", new { kind = "treatment" }, Ct)).StatusCode);
        await Ok<EncounterDto>(await Doctor(c).PostAsJsonAsync("/api/clinicos/encounters", new { patientId = patient.Id, practitionerId = c.PractitionerA }, Ct), HttpStatusCode.Created);

        var consentId = granted.Consents.Single(x => x.Kind == "treatment").Id;
        var withdrawn = await Ok<PatientDto>(await Desk(c).PostAsync($"/api/clinicos/patients/{patient.Id}/consents/{consentId}/withdraw", null, Ct));
        Assert.Equal("withdrawn", withdrawn.Consents.Single().Status);
        Assert.Equal(ClinicProblems.ConsentRequired, await Code(await Doctor(c).PostAsJsonAsync("/api/clinicos/encounters", new { patientId = patient.Id, practitionerId = c.PractitionerA }, Ct)));
    }

    [Fact]
    public async Task Signed_notes_are_final_and_corrections_are_signed_amendments()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await SetupAsync();
        var (_, _, enc) = await ReadyEncounterAsync(c);
        await Ok<EncounterDto>(await Doctor(c).PutAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note", Soap(), Ct));
        Assert.Equal(HttpStatusCode.NotFound, (await Doctor(c, fresh: true).PostAsJsonAsync($"/api/clinicos/encounters/{Guid.NewGuid()}/note/sign", new { signatureMeaning = "x" }, Ct)).StatusCode);
        await Ok<EncounterDto>(await Doctor(c, fresh: true).PostAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note/sign", new { signatureMeaning = "Reviewed" }, Ct));

        Assert.Equal(HttpStatusCode.Conflict, (await Doctor(c).PutAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note", Soap("Changed after signing"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Doctor(c).PostAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note/amend", new { reason = "" }, Ct)).StatusCode);
        var amending = await Ok<EncounterDto>(await Doctor(c).PostAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note/amend", new { reason = "Synthetic: corrected review interval" }, Ct));
        Assert.Equal(2, amending.Notes[0].Version);
        Assert.Equal("draft", amending.Notes[0].Status);
        await Ok<EncounterDto>(await Doctor(c).PutAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note", Soap("Rest and fluids; review in three days."), Ct));
        var amended = await Ok<EncounterDto>(await Doctor(c, fresh: true).PostAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note/sign", new { signatureMeaning = "Amendment approved" }, Ct));
        Assert.Equal(2, amended.Notes.Count);
        Assert.True(amended.Notes.Single(n => n.Version == 1).Superseded);
        Assert.False(amended.Notes.Single(n => n.Version == 2).Superseded);
        Assert.Equal(amended.Notes.Single(n => n.Version == 1).Id, amended.Notes.Single(n => n.Version == 2).AmendsNoteId);
        Assert.Equal("Rest and fluids; review in one week.", amended.Notes.Single(n => n.Version == 1).Plan);
    }

    [Fact]
    public async Task Database_enforces_clinical_and_billing_integrity()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await SetupAsync();
        var (patient, appt, enc) = await ReadyEncounterAsync(c);
        await Ok<EncounterDto>(await Doctor(c).PutAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note", Soap(), Ct));
        var signed = await Ok<EncounterDto>(await Doctor(c, fresh: true).PostAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note/sign", new { signatureMeaning = "Reviewed" }, Ct));
        var invoice = await Ok<InvoiceDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/invoices",
            new { patientId = patient.Id, lines = new[] { new { description = "Consultation", quantity = 1, unitPriceMinor = 1000L } } }, Ct), HttpStatusCode.Created);
        await Ok<InvoiceDto>(await Desk(c).PostAsync($"/api/clinicos/invoices/{invoice.Id}/issue", null, Ct));
        var receipt = await Ok<ReceiptDto>(await Desk(c).PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/payments", new { amountMinor = 400, method = "cash" }, Ct), HttpStatusCode.Created);

        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(ClinicDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
        async Task<string> Fails(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, sql))).SqlState;

        var noteId = signed.Notes.Single().Id;
        Assert.Equal("23514", await Fails($"UPDATE clinicos.clinical_note SET plan = 'tampered' WHERE id = '{noteId}'"));
        Assert.Equal("23P01", await Fails($"""
            INSERT INTO clinicos.appointment (id, tenant_id, patient_id, practitioner_id, starts_at, ends_at, status, created_at, created_by, updated_at)
            VALUES ('{Guid.NewGuid()}', '{c.Tenant}', '{patient.Id}', '{c.PractitionerA}', '{appt.StartsAt:O}', '{appt.EndsAt:O}', 'booked', now(), '{c.DoctorA}', now())
            """));
        Assert.Equal("23514", await Fails($"INSERT INTO clinicos.invoice_line (id, tenant_id, invoice_id, description, quantity, unit_price_minor, amount_minor) VALUES ('{Guid.NewGuid()}', '{c.Tenant}', '{invoice.Id}', 'late', 1, 5, 5)"));
        Assert.Equal("23514", await Fails($"UPDATE clinicos.invoice SET total_minor = 1 WHERE id = '{invoice.Id}'"));
        Assert.Equal("23514", await Fails($"INSERT INTO clinicos.payment (id, tenant_id, invoice_id, receipt_number, amount_minor, method, received_at, received_by) VALUES ('{Guid.NewGuid()}', '{c.Tenant}', '{invoice.Id}', 'RCT-X', 601, 'cash', now(), '{c.DoctorA}')"));
        Assert.Equal("42501", await Fails($"UPDATE clinicos.payment SET amount_minor = 1 WHERE receipt_number = '{receipt.ReceiptNumber}'"));
        Assert.Equal("42501", await Fails("DELETE FROM clinicos.patient"));
        Assert.Equal("42501", await Fails("DELETE FROM clinicos.clinical_note"));

        // Row-level security: another tenant's context sees none of these rows.
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{Guid.NewGuid()}'");
        Assert.Equal(0L, await PostgresFixture.Scalar(conn, $"SELECT count(*) FROM clinicos.patient WHERE id = '{patient.Id}'"));
    }

    [Fact]
    public async Task Other_clinics_and_unlicensed_tenants_have_no_access()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await SetupAsync();
        var other = await SetupAsync();
        var (patient, _, enc) = await ReadyEncounterAsync(c);

        Assert.Equal(HttpStatusCode.NotFound, (await Doctor(other).GetAsync($"/api/clinicos/patients/{patient.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Doctor(other).GetAsync($"/api/clinicos/encounters/{enc.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Doctor(other).PutAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note", Soap(), Ct)).StatusCode);
        Assert.Empty((await Doctor(other).GetFromJsonAsync<List<PatientSummary>>("/api/clinicos/patients?q=Synthetic", Json, Ct))!);
        // Practitioners of another clinic cannot be booked.
        Assert.Equal(HttpStatusCode.BadRequest, (await Desk(c).PostAsJsonAsync("/api/clinicos/appointments",
            new { patientId = patient.Id, practitionerId = other.PractitionerA, startsAt = DateTimeOffset.UtcNow.AddDays(3) }, Ct)).StatusCode);

        var bare = await SetupAsync(template: false);
        Assert.Equal(HttpStatusCode.NotFound, (await _api.As(bare.DoctorA, bare.Tenant).GetAsync("/api/clinicos/patients?q=ab", Ct)).StatusCode);
    }

    [Fact]
    public async Task Organization_profile_validates_indian_details_and_brands_archived_pdf_documents()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await SetupAsync();
        var admin = Doctor(c);

        // Branding: defaults until saved; Indian GSTIN and PIN code are checked; PNG/JPEG logo only.
        var initial = await Ok<BrandProfile>(await admin.GetAsync("/api/core/tenancy/profile", Ct));
        Assert.False(initial.Saved);
        Assert.Equal(("IN", "GSTIN", "Asia/Kolkata"), (initial.CountryCode, initial.TaxIdLabel, initial.TimeZone));
        var bad = await admin.PutAsJsonAsync("/api/core/tenancy/profile", new { displayName = "Synthetic Smile Dental", countryCode = "IN", taxId = "12345", postalCode = "40001", brandColor = "blue" }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var problems = await bad.Content.ReadAsStringAsync(Ct);
        foreach (var field in new[] { "taxId", "postalCode", "brandColor" })
        {
            Assert.Contains(field, problems, StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.Conflict, (await UploadLogo(admin, Png)).StatusCode);
        var saved = await Ok<BrandProfile>(await admin.PutAsJsonAsync("/api/core/tenancy/profile", new
        {
            displayName = "Synthetic Smile Dental", addressLine1 = "12 Example Road", city = "Mumbai", state = "Maharashtra", postalCode = "400001", countryCode = "IN",
            phone = "+91 22 0000 0000", taxId = "27aaapl1234c1z5", registrationNumber = "SYN-CLINIC-001", brandColor = "#0f766e", documentFooter = "Synthetic clinic for testing",
        }, Ct));
        Assert.Equal(("27AAAPL1234C1Z5", "#0F766E", true), (saved.TaxId, saved.BrandColor, saved.Saved));
        Assert.Equal(HttpStatusCode.BadRequest, (await UploadLogo(admin, "not an image"u8.ToArray())).StatusCode);
        Assert.True((await Ok<BrandProfile>(await UploadLogo(admin, Png))).HasLogo);
        Assert.Equal(Png, await admin.GetByteArrayAsync("/api/core/tenancy/profile/logo", Ct));
        Assert.Equal(HttpStatusCode.Forbidden, (await Desk(c).PutAsJsonAsync("/api/core/tenancy/profile", new { displayName = "x", countryCode = "IN" }, Ct)).StatusCode);

        // Invoice: only final invoices print; the first print is the archived original, later prints are copies.
        var (patient, _, enc) = await ReadyEncounterAsync(c);
        var invoice = await Ok<InvoiceDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/invoices",
            new { patientId = patient.Id, lines = new[] { new { description = "Consultation", quantity = 1, unitPriceMinor = 50000L } } }, Ct), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Conflict, (await Desk(c).GetAsync($"/api/clinicos/invoices/{invoice.Id}/pdf", Ct)).StatusCode);
        await Ok<InvoiceDto>(await Desk(c).PostAsync($"/api/clinicos/invoices/{invoice.Id}/issue", null, Ct));
        var original = await Desk(c).GetAsync($"/api/clinicos/invoices/{invoice.Id}/pdf", Ct);
        Assert.Equal(HttpStatusCode.OK, original.StatusCode);
        Assert.Equal("application/pdf", original.Content.Headers.ContentType!.MediaType);
        Assert.Equal("original", original.Headers.GetValues("X-Document-Copy").Single());
        var bytes = await original.Content.ReadAsByteArrayAsync(Ct);
        Assert.Equal("%PDF-"u8.ToArray(), bytes[..5]);
        var copy = await Desk(c).GetAsync($"/api/clinicos/invoices/{invoice.Id}/pdf", Ct);
        Assert.Equal("duplicate", copy.Headers.GetValues("X-Document-Copy").Single());

        // The original is in the document store (classified PHI) with its fingerprint.
        var library = await (await admin.GetAsync("/api/core/documents/", Ct)).Content.ReadAsStringAsync(Ct);
        Assert.Contains($"Invoice {invoice.Number}", library, StringComparison.Ordinal);
        Assert.Contains("phi", library, StringComparison.Ordinal);

        // Receipt and visit summary (only once the note is signed).
        var receipt = await Ok<ReceiptDto>(await Desk(c).PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/payments", new { amountMinor = 50000, method = "upi" }, Ct), HttpStatusCode.Created);
        var rpdf = await Desk(c).GetAsync($"/api/clinicos/invoices/{invoice.Id}/payments/{receipt.PaymentId}/receipt.pdf", Ct);
        Assert.Equal(HttpStatusCode.OK, rpdf.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Doctor(c).GetAsync($"/api/clinicos/encounters/{enc.Id}/summary.pdf", Ct)).StatusCode);
        await Ok<EncounterDto>(await Doctor(c).PutAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note", Soap(), Ct));
        await Ok<EncounterDto>(await Doctor(c, fresh: true).PostAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/note/sign", new { signatureMeaning = "Reviewed" }, Ct));
        var summary = await Doctor(c).GetAsync($"/api/clinicos/encounters/{enc.Id}/summary.pdf", Ct);
        Assert.Equal(HttpStatusCode.OK, summary.StatusCode);
        Assert.Equal("original", summary.Headers.GetValues("X-Document-Copy").Single());

        // The PDF engine cannot print Devanagari: it refuses clearly instead of printing broken text (ADR-0008).
        var hindi = await Ok<PatientDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/patients",
            new { givenName = "राम", familyName = "Synthetic", dateOfBirth = "1970-02-02", sex = "male" }, Ct), HttpStatusCode.Created);
        var hindiInvoice = await Ok<InvoiceDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/invoices",
            new { patientId = hindi.Id, lines = new[] { new { description = "Consultation", quantity = 1, unitPriceMinor = 100L } } }, Ct), HttpStatusCode.Created);
        await Ok<InvoiceDto>(await Desk(c).PostAsync($"/api/clinicos/invoices/{hindiInvoice.Id}/issue", null, Ct));
        var refused = await Desk(c).GetAsync($"/api/clinicos/invoices/{hindiInvoice.Id}/pdf", Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("print view", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        var audit = await AuditAsync(c.Tenant);
        Assert.Contains(audit, a => a.Action == "clinicos.document.issued");
        Assert.Contains(audit, a => a.Action == "clinicos.document.reprinted");
        Assert.Contains(audit, a => a.Action == "core.tenancy.brand-profile.updated");
    }

    [Fact]
    public async Task Prescriptions_are_signed_by_the_practitioner_after_allergy_review_and_stay_final()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await SetupAsync();
        var (patient, _, enc) = await ReadyEncounterAsync(c);
        var rxPath = $"/api/clinicos/encounters/{enc.Id}/prescription";
        object Items(string medicine = "Amoxicillin 500 mg capsule") => new
        {
            items = new[]
            {
                new { medicine, dose = "1 capsule", frequency = "1-1-1", timing = (string?)"After food", duration = "5 days", quantity = "15", instructions = (string?)null },
                new { medicine = "Paracetamol 650 mg tablet", dose = "1 tablet", frequency = "SOS", timing = (string?)null, duration = "3 days", quantity = "6", instructions = (string?)"Max 3 per day" },
            },
            advice = "Synthetic: warm saline rinses after 24 hours.",
        };

        // Allergies are recorded on the patient and shown with the encounter.
        Assert.Equal(HttpStatusCode.BadRequest, (await Doctor(c).PostAsJsonAsync($"/api/clinicos/patients/{patient.Id}/allergies", new { substance = "", severity = "bad" }, Ct)).StatusCode);
        var allergies = await Ok<List<AllergyDto>>(await Doctor(c).PostAsJsonAsync($"/api/clinicos/patients/{patient.Id}/allergies", new { substance = "Penicillin", reaction = "Rash", severity = "moderate" }, Ct));
        Assert.Equal("active", Assert.Single(allergies).Status);

        // Front desk cannot prescribe; validation names the incomplete medicine.
        Assert.Equal(HttpStatusCode.Forbidden, (await Desk(c).PutAsJsonAsync(rxPath, Items(), Ct)).StatusCode);
        var incomplete = await Doctor(c).PutAsJsonAsync(rxPath, new { items = new[] { new { medicine = "Ibuprofen 400 mg", dose = "", frequency = "1-0-1", duration = "3 days" } } }, Ct);
        Assert.Contains("Medicine 1", await incomplete.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        var saved = await Ok<EncounterDto>(await Doctor(c).PutAsJsonAsync(rxPath, Items(), Ct));
        var draft = Assert.Single(saved.Prescriptions);
        Assert.Equal(("RX-000001", "draft", 2), (draft.Number, draft.Status, draft.Items.Count));
        Assert.Single(saved.Allergies);
        Assert.Equal(HttpStatusCode.Conflict, (await Doctor(c).GetAsync($"/api/clinicos/encounters/{enc.Id}/prescriptions/{draft.Id}/pdf", Ct)).StatusCode);

        // Signing: only the encounter's practitioner, allergies reviewed, fresh MFA, stated meaning.
        Assert.Equal(HttpStatusCode.Forbidden, (await Doctor(c, b: true, fresh: true).PostAsJsonAsync($"{rxPath}/sign", new { signatureMeaning = "Prescribed", allergiesReviewed = true }, Ct)).StatusCode);
        var notReviewed = await Doctor(c, fresh: true).PostAsJsonAsync($"{rxPath}/sign", new { signatureMeaning = "Prescribed", allergiesReviewed = false }, Ct);
        Assert.Equal(ClinicProblems.AllergiesNotReviewed, await Code(notReviewed));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Doctor(c).PostAsJsonAsync($"{rxPath}/sign", new { signatureMeaning = "Prescribed", allergiesReviewed = true }, Ct)).StatusCode);
        var signed = Assert.Single((await Ok<EncounterDto>(await Doctor(c, fresh: true).PostAsJsonAsync($"{rxPath}/sign", new { signatureMeaning = "Prescribed", allergiesReviewed = true }, Ct))).Prescriptions);
        Assert.Equal(("signed", true), (signed.Status, signed.AllergiesReviewed));
        Assert.Matches("^[0-9a-f]{64}$", signed.SignatureSha256!);

        var pdf = await Doctor(c).GetAsync($"/api/clinicos/encounters/{enc.Id}/prescriptions/{signed.Id}/pdf", Ct);
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);
        Assert.Equal("original", pdf.Headers.GetValues("X-Document-Copy").Single());

        // A signed prescription cannot change; a new save starts a second prescription. Only the prescriber can void.
        var second = await Ok<EncounterDto>(await Doctor(c).PutAsJsonAsync(rxPath, Items("Metronidazole 400 mg tablet"), Ct));
        Assert.Equal(2, second.Prescriptions.Count);
        Assert.Equal(HttpStatusCode.Forbidden, (await Doctor(c, b: true).PostAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/prescriptions/{signed.Id}/void", new { reason = "x" }, Ct)).StatusCode);
        var voided = await Ok<EncounterDto>(await Doctor(c).PostAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/prescriptions/{signed.Id}/void", new { reason = "Synthetic: wrong patient weight" }, Ct));
        Assert.Equal("voided", voided.Prescriptions.Single(p => p.Id == signed.Id).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await Doctor(c).PostAsJsonAsync($"/api/clinicos/encounters/{enc.Id}/prescriptions/{signed.Id}/void", new { reason = "again" }, Ct)).StatusCode);

        // Templates: clinic-defined starting points with unique names.
        var template = new
        {
            name = "Post-extraction care",
            items = new[]
            {
                new { medicine = "Amoxicillin 500 mg capsule", dose = "1 capsule", frequency = "1-1-1", duration = "5 days" },
                new { medicine = "Paracetamol 650 mg tablet", dose = "1 tablet", frequency = "SOS", duration = "3 days" },
            },
            advice = "Synthetic advice",
        };
        Assert.Equal(HttpStatusCode.Created, (await Doctor(c).PostAsJsonAsync("/api/clinicos/prescription-templates", template, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Doctor(c).PostAsJsonAsync("/api/clinicos/prescription-templates", template, Ct)).StatusCode);
        var templates = await Ok<List<PrescriptionTemplateDto>>(await Doctor(c).GetAsync("/api/clinicos/prescription-templates", Ct));
        Assert.Equal(2, Assert.Single(templates).Items.Count);

        // The database keeps signed prescriptions final.
        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(ClinicDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
        async Task<string> Fails(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, sql))).SqlState;
        Assert.Equal("23514", await Fails($"UPDATE clinicos.prescription SET advice = 'tampered' WHERE id = '{signed.Id}'"));
        Assert.Equal("23514", await Fails($"UPDATE clinicos.prescription_item SET dose = '10 capsules' WHERE prescription_id = '{signed.Id}'"));
        Assert.Equal("23514", await Fails($"DELETE FROM clinicos.prescription_item WHERE prescription_id = '{signed.Id}'"));
        Assert.Equal("42501", await Fails("DELETE FROM clinicos.allergy"));
    }

    [Fact]
    public async Task Estimates_use_the_price_list_are_fixed_when_issued_and_become_one_invoice()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await SetupAsync();
        var desk = Desk(c);
        var (patient, _, _) = await ReadyEncounterAsync(c);

        // Price list (front desk manages billing); codes are normalised and unique.
        var filling = await Ok<PriceItemDto>(await desk.PostAsJsonAsync("/api/clinicos/price-list", new { code = "rest-comp", name = "Composite filling", category = "Restorative", priceMinor = 150000L }, Ct), HttpStatusCode.Created);
        Assert.Equal("REST-COMP", filling.Code);
        Assert.Equal(HttpStatusCode.Conflict, (await desk.PostAsJsonAsync("/api/clinicos/price-list", new { code = "REST-COMP", name = "Dup", priceMinor = 1L }, Ct)).StatusCode);
        var rct = await Ok<PriceItemDto>(await desk.PostAsJsonAsync("/api/clinicos/price-list", new { code = "ENDO-RCT", name = "Root canal treatment (molar)", category = "Endodontics", priceMinor = 650000L }, Ct), HttpStatusCode.Created);

        // Draft estimate: price-list lines take the current price; free lines need a price; teeth use FDI numbers.
        Assert.Equal(HttpStatusCode.BadRequest, (await desk.PostAsJsonAsync("/api/clinicos/estimates",
            new { patientId = patient.Id, lines = new object[] { new { priceItemId = filling.Id, tooth = 19, quantity = 1 } } }, Ct)).StatusCode);
        var est = await Ok<EstimateDto>(await desk.PostAsJsonAsync("/api/clinicos/estimates", new
        {
            patientId = patient.Id, validDays = 30, notes = "Synthetic: two visits needed.",
            lines = new object[]
            {
                new { priceItemId = filling.Id, tooth = 46, quantity = 2 },
                new { priceItemId = rct.Id, tooth = 36, quantity = 1, unitPriceMinor = 600000L },
                new { description = "Intra-oral X-ray", quantity = 1, unitPriceMinor = 30000L },
            },
        }, Ct), HttpStatusCode.Created);
        Assert.Equal(("EST-000001", "draft", 930000L), (est.Number, est.Status, est.TotalMinor));
        Assert.Equal(("Composite filling", 46, 300000L), (est.Lines[0].Description, est.Lines[0].Tooth, est.Lines[0].AmountMinor));
        Assert.Equal(HttpStatusCode.Conflict, (await desk.GetAsync($"/api/clinicos/estimates/{est.Id}/pdf", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await desk.PostAsJsonAsync($"/api/clinicos/estimates/{est.Id}/decision", new { accepted = true, method = "in-person" }, Ct)).StatusCode);

        // Issue: lines and total are fixed even if the price list changes afterwards.
        var issued = await Ok<EstimateDto>(await desk.PostAsync($"/api/clinicos/estimates/{est.Id}/issue", null, Ct));
        Assert.Equal("issued", issued.Status);
        await Ok<PriceItemDto>(await desk.PutAsJsonAsync($"/api/clinicos/price-list/{filling.Id}", new { code = "REST-COMP", name = "Composite filling", category = "Restorative", priceMinor = 175000L }, Ct));
        Assert.Equal(930000L, (await Ok<EstimateDto>(await desk.GetAsync($"/api/clinicos/estimates/{est.Id}", Ct))).TotalMinor);
        Assert.Equal(HttpStatusCode.Conflict, (await desk.PutAsJsonAsync($"/api/clinicos/estimates/{est.Id}", new { lines = Array.Empty<object>() }, Ct)).StatusCode);
        var pdf = await desk.GetAsync($"/api/clinicos/estimates/{est.Id}/pdf", Ct);
        Assert.Equal(HttpStatusCode.OK, pdf.StatusCode);

        // Acceptance is recorded with how it was given; then one invoice with the accepted prices.
        Assert.Equal(HttpStatusCode.BadRequest, (await desk.PostAsJsonAsync($"/api/clinicos/estimates/{est.Id}/decision", new { accepted = true, method = "telepathy" }, Ct)).StatusCode);
        var accepted = await Ok<EstimateDto>(await desk.PostAsJsonAsync($"/api/clinicos/estimates/{est.Id}/decision", new { accepted = true, method = "in-person", note = "Synthetic: agreed at front desk" }, Ct));
        Assert.Equal(("accepted", "in-person"), (accepted.Status, accepted.DecisionMethod));
        Assert.Equal(HttpStatusCode.Conflict, (await desk.PostAsJsonAsync($"/api/clinicos/estimates/{est.Id}/decision", new { accepted = false, method = "phone" }, Ct)).StatusCode);
        var invoiced = await Ok<EstimateDto>(await desk.PostAsync($"/api/clinicos/estimates/{est.Id}/invoice", null, Ct));
        Assert.NotNull(invoiced.InvoiceNumber);
        Assert.Equal(HttpStatusCode.Conflict, (await desk.PostAsync($"/api/clinicos/estimates/{est.Id}/invoice", null, Ct)).StatusCode);
        var invoice = await Ok<InvoiceDto>(await desk.GetAsync($"/api/clinicos/invoices/{invoiced.InvoiceId}", Ct));
        Assert.Equal(("draft", 930000L, 3), (invoice.Status, invoice.TotalMinor, invoice.Lines.Count));
        Assert.Equal("Composite filling (tooth 46)", invoice.Lines[0].Description);

        // A declined estimate cannot be invoiced; the patient chart lists estimates.
        var other = await Ok<EstimateDto>(await desk.PostAsJsonAsync("/api/clinicos/estimates", new { patientId = patient.Id, lines = new object[] { new { priceItemId = rct.Id, quantity = 1 } } }, Ct), HttpStatusCode.Created);
        await Ok<EstimateDto>(await desk.PostAsync($"/api/clinicos/estimates/{other.Id}/issue", null, Ct));
        await Ok<EstimateDto>(await desk.PostAsJsonAsync($"/api/clinicos/estimates/{other.Id}/decision", new { accepted = false, method = "phone" }, Ct));
        Assert.Equal(HttpStatusCode.Conflict, (await desk.PostAsync($"/api/clinicos/estimates/{other.Id}/invoice", null, Ct)).StatusCode);
        var chart = await Ok<PatientChartDto>(await Doctor(c).GetAsync($"/api/clinicos/patients/{patient.Id}", Ct));
        Assert.Equal(2, chart.Estimates.Count);

        // The database keeps issued estimates fixed.
        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(ClinicDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
        async Task<string> Fails(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, sql))).SqlState;
        Assert.Equal("23514", await Fails($"UPDATE clinicos.estimate SET total_minor = 1 WHERE id = '{est.Id}'"));
        Assert.Equal("23514", await Fails($"UPDATE clinicos.estimate_line SET unit_price_minor = 1, amount_minor = 1 WHERE estimate_id = '{est.Id}' AND position = 3"));
        Assert.Equal("23514", await Fails($"UPDATE clinicos.estimate SET invoice_id = NULL WHERE id = '{est.Id}'"));
        Assert.Equal("42501", await Fails("DELETE FROM clinicos.price_item"));
    }

    [Fact]
    public async Task Gst_invoices_discounts_credit_notes_and_day_close_add_up()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await SetupAsync();
        var admin = Doctor(c);
        var desk = Desk(c);

        // The clinic switches to GST through Configuration Studio (whole organization), as an administrator would.
        var draft = await admin.PostAsJsonAsync("/api/core/configuration/drafts", new
        {
            summary = "Synthetic: clinic is GST-registered",
            entries = new[] { new { key = "clinicos.billing.taxMode", scope = "Organization", scopeKey = "*", value = "gst" } },
        }, Ct);
        Assert.True(draft.IsSuccessStatusCode, await draft.Content.ReadAsStringAsync(Ct));
        var draftId = JsonDocument.Parse(await draft.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/core/configuration/drafts/{draftId}/approve", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsync($"/api/core/configuration/drafts/{draftId}/publish", null, Ct)).StatusCode);
        Assert.Equal("gst", (await Ok<ClinicPreferences>(await desk.GetAsync("/api/clinicos/preferences", Ct))).TaxMode);

        var (patient, _, _) = await ReadyEncounterAsync(c);
        var crown = await Ok<PriceItemDto>(await desk.PostAsJsonAsync("/api/clinicos/price-list",
            new { code = "CROWN-ZR", name = "Zirconia crown", category = "Prosthodontics", priceMinor = 150000L, taxRateBp = 1800, sacCode = "999312" }, Ct), HttpStatusCode.Created);
        Assert.Equal((1800, "999312"), (crown.TaxRateBp, crown.SacCode));

        // Discounts need their own permission and a reason.
        var noDiscountRight = await desk.PostAsJsonAsync("/api/clinicos/invoices", new
        {
            patientId = patient.Id, lines = new object[] { new { priceItemId = crown.Id, quantity = 1, discountMinor = 10000L, discountReason = "Synthetic: loyalty" } },
        }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, noDiscountRight.StatusCode);
        Assert.Contains("permission", await noDiscountRight.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/clinicos/invoices",
            new { patientId = patient.Id, lines = new object[] { new { priceItemId = crown.Id, quantity = 1, discountMinor = 10000L } } }, Ct)).StatusCode);

        // 1 500.00 − 100.00 discount = 1 400.00 taxable + 18% = 252.00 GST; plus an untaxed 300.00 X-ray line.
        var invoice = await Ok<InvoiceDto>(await admin.PostAsJsonAsync("/api/clinicos/invoices", new
        {
            patientId = patient.Id,
            lines = new object[]
            {
                new { priceItemId = crown.Id, quantity = 1, discountMinor = 10000L, discountReason = "Synthetic: loyalty" },
                new { description = "Intra-oral X-ray", quantity = 1, unitPriceMinor = 30000L, taxRateBp = 0 },
            },
        }, Ct), HttpStatusCode.Created);
        Assert.Equal(("gst", 180000L, 10000L, 170000L, 25200L, 195200L), (invoice.TaxMode, invoice.GrossMinor, invoice.DiscountMinor, invoice.TaxableMinor, invoice.TaxMinor, invoice.TotalMinor));
        Assert.Equal(("999312", 1800, 25200L), (invoice.Lines[0].SacCode, invoice.Lines[0].TaxRateBp, invoice.Lines[0].TaxMinor));

        // A line can be removed while the invoice is still a draft.
        var withExtra = await Ok<InvoiceDto>(await desk.PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/lines", new { description = "Synthetic extra", quantity = 1, unitPriceMinor = 5000L }, Ct));
        var extra = withExtra.Lines.Single(l => l.Description == "Synthetic extra");
        Assert.Equal(2, (await Ok<InvoiceDto>(await desk.DeleteAsync($"/api/clinicos/invoices/{invoice.Id}/lines/{extra.Id}", Ct))).Lines.Count);
        await Ok<InvoiceDto>(await desk.PostAsync($"/api/clinicos/invoices/{invoice.Id}/issue", null, Ct));
        Assert.Equal(HttpStatusCode.OK, (await desk.GetAsync($"/api/clinicos/invoices/{invoice.Id}/pdf", Ct)).StatusCode);

        // Payment, then a credit note with a partial refund; issued invoices are never edited.
        await Ok<ReceiptDto>(await desk.PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/payments", new { amountMinor = 100000, method = "cash" }, Ct), HttpStatusCode.Created);
        var line = invoice.Lines[0].Id;
        Assert.Equal(HttpStatusCode.BadRequest, (await desk.PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/credit-notes",
            new { reason = "Synthetic: crown remade", lines = new[] { new { invoiceLineId = line, taxableMinor = 140001L } } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await desk.PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/credit-notes",
            new { reason = "Synthetic", lines = new[] { new { invoiceLineId = line, taxableMinor = 40000L } }, refundMinor = 20000L }, Ct)).StatusCode);
        var credited = await Ok<InvoiceDto>(await desk.PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/credit-notes",
            new { reason = "Synthetic: crown shade not as agreed", lines = new[] { new { invoiceLineId = line, taxableMinor = 40000L } }, refundMinor = 20000L, refundMethod = "upi" }, Ct));
        var note = Assert.Single(credited.CreditNotes!);
        Assert.Equal(("CN-000001", 40000L, 7200L, 47200L, 20000L), (note.Number, note.TaxableMinor, note.TaxMinor, note.TotalMinor, note.RefundMinor));
        // Balance: 1 952.00 − 472.00 credited − 1 000.00 paid + 200.00 refunded = 680.00
        Assert.Equal((47200L, 20000L, 68000L), (credited.CreditedMinor, credited.RefundedMinor, credited.BalanceMinor));
        Assert.Equal(100000L, credited.Lines[0].TaxableMinor - credited.Lines[0].CreditedTaxableMinor);
        Assert.Equal(HttpStatusCode.OK, (await desk.GetAsync($"/api/clinicos/invoices/{invoice.Id}/credit-notes/{note.Id}/pdf", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await desk.PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/void", new { reason = "Synthetic" }, Ct)).StatusCode);

        await Ok<ReceiptDto>(await desk.PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/payments", new { amountMinor = 68000, method = "card" }, Ct), HttpStatusCode.Created);
        Assert.Equal(HttpStatusCode.Conflict, (await desk.PostAsJsonAsync($"/api/clinicos/invoices/{invoice.Id}/payments", new { amountMinor = 1, method = "cash" }, Ct)).StatusCode);

        // Day close: received 1 680.00 (cash 1 000 + card 680), refunded 200.00 by UPI.
        var cash = await Ok<CashDaySummary>(await desk.GetAsync("/api/clinicos/reports/cash", Ct));
        Assert.Equal((168000L, 20000L, 148000L, 2, 1), (cash.ReceivedMinor, cash.RefundedMinor, cash.NetMinor, cash.Receipts, cash.CreditNotes));
        Assert.Equal(("Asia/Kolkata", 100000L), (cash.TimeZone, cash.Methods.Single(m => m.Method == "cash").ReceivedMinor));

        // Accountant export: CGST and SGST halves for a same-state supply; the credit note as negative values.
        var csv = await admin.GetStringAsync("/api/clinicos/reports/accounts.csv", Ct);
        Assert.Contains($"invoice,{invoice.Number},", csv, StringComparison.Ordinal);
        Assert.Contains(",1700.00,126.00,126.00,0.00,1952.00,0.00", csv, StringComparison.Ordinal);
        Assert.Contains("credit-note,CN-000001,", csv, StringComparison.Ordinal);
        Assert.Contains(",-400.00,-36.00,-36.00,0.00,-472.00,200.00", csv, StringComparison.Ordinal);

        // The database holds the line: credits never exceed the total and never shrink.
        await using var conn = new NpgsqlConnection(db.AppConnectionString);
        await conn.OpenAsync(Ct);
        await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(ClinicDbContext.SchemaName)}\"");
        await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
        async Task<string> Fails(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, sql))).SqlState;
        Assert.Equal("23514", await Fails($"UPDATE clinicos.invoice SET credited_minor = 0 WHERE id = '{invoice.Id}'"));
        Assert.Equal("23514", await Fails($"""
            INSERT INTO clinicos.credit_note (id, tenant_id, number, invoice_id, reason, taxable_minor, tax_minor, total_minor, created_at, created_by)
            VALUES ('{Guid.NewGuid()}', '{c.Tenant}', 'CN-X', '{invoice.Id}', 'x', 160000, 0, 160000, now(), '{c.DoctorA}')
            """));
        Assert.Equal("42501", await Fails($"UPDATE clinicos.invoice_line SET tax_minor = 1 WHERE invoice_id = '{invoice.Id}' AND position = 2"));
        Assert.Equal("23514", await Fails($"DELETE FROM clinicos.invoice_line WHERE invoice_id = '{invoice.Id}'"));
        Assert.Equal("42501", await Fails("DELETE FROM clinicos.credit_note"));
    }

    [Fact]
    public async Task Reminders_need_consent_use_clinic_templates_and_are_not_sent_without_a_provider()
    {
        PostgresFixture.SkipIfUnavailable();
        var c = await SetupAsync();
        var admin = Doctor(c);
        await Ok<BrandProfile>(await admin.PutAsJsonAsync("/api/core/tenancy/profile", new { displayName = "Synthetic Smile Dental", countryCode = "IN", phone = "+91 22 0000 0000" }, Ct));

        async Task<PatientDto> Patient(string given, string dob, bool communication)
        {
            var p = await Ok<PatientDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/patients",
                new { givenName = given, familyName = "Synthetic", dateOfBirth = dob, sex = "female", phone = "+91 90000 1" + dob[^4..].Replace("-", "", StringComparison.Ordinal), duplicateOverrideReason = "Synthetic test patient" }, Ct), HttpStatusCode.Created);
            await Ok<PatientDto>(await Desk(c).PostAsJsonAsync($"/api/clinicos/patients/{p.Id}/consents", new { kind = "treatment" }, Ct));
            if (communication)
            {
                await Ok<PatientDto>(await Desk(c).PostAsJsonAsync($"/api/clinicos/patients/{p.Id}/consents", new { kind = "communication" }, Ct));
            }

            return p;
        }

        // Times are sent with the Indian offset (+05:30), as a client in India would; they are stored in UTC.
        async Task<AppointmentDto> Book(PatientDto p, double hours) => await Ok<AppointmentDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/appointments",
            new { patientId = p.Id, practitionerId = c.PractitionerA, startsAt = DateTimeOffset.UtcNow.AddHours(hours).ToOffset(TimeSpan.FromHours(5.5)), minutes = 15 }, Ct), HttpStatusCode.Created);

        var consenting = await Patient("Meera", "1980-03-11", true);
        var silent = await Patient("Kavya", "1981-04-12", false);
        var later = await Patient("Nisha", "1982-05-13", true);
        var a1 = await Book(consenting, 10);
        await Book(silent, 12);
        await Book(later, 60);

        var status = await Ok<MessagingStatusDto>(await Desk(c).GetAsync("/api/clinicos/messages/status", Ct));
        Assert.Equal(("development-outbox", false, true, 24), (status.Provider, status.ProviderConfigured, status.Enabled, status.AppointmentHoursBefore));
        Assert.Equal(HttpStatusCode.Forbidden, (await Desk(c).PostAsync("/api/clinicos/messages/run", null, Ct)).StatusCode);
        await admin.PostAsync("/api/clinicos/messages/run", null, Ct);

        var messages = await Ok<List<PatientMessageDto>>(await Desk(c).GetAsync("/api/clinicos/messages", Ct));
        Assert.Equal(2, messages.Count);
        var sent = messages.Single(m => m.PatientId == consenting.Id);
        Assert.Equal(("not-sent", MessageKinds.AppointmentReminder, a1.Id, "development-outbox"), (sent.Status, sent.Kind, sent.SubjectId, sent.Provider));
        Assert.StartsWith("Hello Meera, this is a reminder of your appointment at Synthetic Smile Dental on ", sent.Body, StringComparison.Ordinal);
        Assert.Contains("+91 22 0000 0000", sent.Body, StringComparison.Ordinal);
        Assert.StartsWith("•", sent.Recipient, StringComparison.Ordinal);
        var skipped = messages.Single(m => m.PatientId == silent.Id);
        Assert.Equal("skipped", skipped.Status);
        Assert.Contains("consent", skipped.StatusReason, StringComparison.Ordinal);
        Assert.Null(skipped.Body);
        // Running again does not send twice.
        await admin.PostAsync("/api/clinicos/messages/run", null, Ct);
        Assert.Equal(2, (await Ok<List<PatientMessageDto>>(await Desk(c).GetAsync("/api/clinicos/messages", Ct))).Count);

        // Templates: only known placeholders; previews use sample values; Hindi is supported.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/clinicos/message-templates", new { kind = "appointment-reminder", language = "en", body = "Hi {patientDob}" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Desk(c).PutAsJsonAsync("/api/clinicos/message-templates", new { kind = "appointment-reminder", language = "en", body = "Hi {firstName}" }, Ct)).StatusCode);
        await Ok<MessageTemplateDto>(await admin.PutAsJsonAsync("/api/clinicos/message-templates", new { kind = "appointment-reminder", language = "en", body = "{clinicName}: see you {date} at {time}, {firstName}." }, Ct));
        var templates = await Ok<List<MessageTemplateDto>>(await Desk(c).GetAsync("/api/clinicos/message-templates", Ct));
        Assert.True(templates.Single(t => t.Kind == "appointment-reminder" && t.Language == "en").Custom);
        Assert.Contains("नमस्ते", templates.Single(t => t.Kind == "appointment-reminder" && t.Language == "hi").Body, StringComparison.Ordinal);
        var preview = await Desk(c).PostAsJsonAsync("/api/clinicos/message-templates/preview", new { kind = "recall-reminder", language = "hi", body = "नमस्ते {firstName}, {clinicName}" }, Ct);
        Assert.Contains("नमस्ते Asha, Synthetic Smile Dental", await preview.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        // A configured provider sends (stand-in for a real SMS adapter, which needs the owner's provider choice).
        var outbox = new CapturingSender();
        await using var withProvider = new ApiHost(db) { Customize = b => b.ConfigureTestServices(s => s.AddSingleton<IPatientMessageSender>(outbox)) };
        var fresh = await Patient("Ritu", "1983-06-14", true);
        var a2 = await Book(fresh, 5);
        await withProvider.As(c.DoctorA, c.Tenant).PostAsync("/api/clinicos/messages/run", null, Ct);
        var delivered = (await Ok<List<PatientMessageDto>>(await Desk(c).GetAsync($"/api/clinicos/messages?patientId={fresh.Id}", Ct))).Single();
        Assert.Equal(("sent", "synthetic-provider"), (delivered.Status, delivered.Provider));
        var (channel, phone, body) = Assert.Single(outbox.Messages);
        Assert.Equal("sms", channel);
        Assert.Equal(fresh.Phone, phone);
        Assert.StartsWith("Synthetic Smile Dental: see you ", body, StringComparison.Ordinal);
        Assert.EndsWith(", Ritu.", body, StringComparison.Ordinal);
        Assert.Equal(a2.Id, delivered.SubjectId);
    }

    private sealed class CapturingSender : IPatientMessageSender
    {
        public List<(string Channel, string Phone, string Body)> Messages { get; } = [];

        public string Name => "synthetic-provider";

        public bool Configured => true;

        public Task<SendOutcome> SendAsync(string channel, string phone, string body, CancellationToken cancellationToken)
        {
            Messages.Add((channel, phone, body));
            return Task.FromResult(new SendOutcome(true, "syn-" + Messages.Count, null));
        }
    }

    [Fact]
    public void Pdf_renderer_produces_documents_and_detects_unsupported_scripts()
    {
        var brand = new PrintBrand("Synthetic Smile Dental", ["12 Example Road", "Mumbai, Maharashtra 400001"], TaxIdLabel: "GSTIN", TaxId: "27AAAPL1234C1Z5", Logo: Png, BrandColor: "#0F766E");
        var doc = new PrintDocument("Invoice", "INV-000001", brand,
        [
            new FactsBlock([("Patient", "Asha Synthetic"), ("Date", "7 Dec 2026")]),
            new TableBlock([new TableColumn("Item", 4), new TableColumn("Amount", 2, Align.Right)], [["Consultation", Money.Format(50000, "INR")]], [("Total", Money.Format(50000, "INR"), true)]),
            new SignatureBlock("Dr Synthetic", "BDS", DateTimeOffset.UtcNow, "Reviewed", new string('a', 64)),
        ], PaperSize.A5, DocumentOptions.SyntheticBanner, "Asia/Kolkata");
        var result = new PdfRenderer().Render(doc);
        Assert.Null(result.Problem);
        Assert.Equal("%PDF-"u8.ToArray(), result.Pdf![..5]);
        Assert.Equal("₹500.00", Money.Format(50000, "INR"));
        Assert.Equal("₹1,00,000.00", Money.Format(10000000, "INR"));
        Assert.NotNull(PdfRenderer.UnsupportedText(doc with { Title = "बिल" }));
        Assert.Null(PdfRenderer.UnsupportedText(doc with { Title = "Facture – José Müller" }));

        // A handwritten signature image and a light brand colour (header darkened for white text) render too.
        var signed = doc with
        {
            Brand = brand with { BrandColor = "#FDE68A" },
            Blocks = [.. doc.Blocks.Where(b => b is not SignatureBlock), new SignatureBlock("Dr Synthetic", "BDS", DateTimeOffset.UtcNow, "Reviewed", null, Png)],
        };
        var withImage = new PdfRenderer().Render(signed);
        Assert.Null(withImage.Problem);
        Assert.True(withImage.Pdf!.Length > result.Pdf.Length / 2);
    }

    /// <summary>A valid 1×1 PNG.</summary>
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static Task<HttpResponseMessage> UploadLogo(HttpClient c, byte[] bytes)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "logo.png");
        return c.PutAsync("/api/core/tenancy/profile/logo", form, Ct);
    }

    private sealed record ImportRowView(int Line, string Status, List<string> Problems, List<string> Duplicates, string? Mrn);
    private sealed record ImportView(bool Committed, int Total, int Ready, int Errors, int PossibleDuplicates, int Imported, List<ImportRowView> Rows, List<string> UnrecognisedColumns);

    [Fact]
    public async Task Patient_import_previews_without_saving_then_imports_only_clean_rows()
    {
        var c = await SetupAsync();
        await Ok<PatientDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/patients", NewPatient("Meera", "Existing", "1970-02-03"), Ct), HttpStatusCode.Created);
        var csv = "﻿First Name;Surname;DOB;Gender;Mobile;Blood group\r\n"
            + "Ravi;Imported;03/11/1990;M;98000 00002;O+\r\n"
            + "\"Anil, Jr\";Imported;1991-05-06;male;;\r\n"
            + "Bad;Date;31/02/1990;F;;\r\n"
            + "Meera;Existing;1970-02-03;F;;\r\n"
            + "Ravi;Imported;1990-11-03;M;;\r\n"
            + "No;Sex;1980-01-01;X;;\r\n"
            + ";;;;;\r\n";

        Task<HttpResponseMessage> Send(HttpClient client, bool commit, bool includeDuplicates = false, string? reason = null)
        {
            var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(csv));
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/csv");
            form.Add(file, "file", "patients.csv");
            form.Add(new StringContent(commit ? "true" : "false"), "commit");
            if (includeDuplicates) { form.Add(new StringContent("true"), "includeDuplicates"); }
            if (reason is not null) { form.Add(new StringContent(reason), "duplicateReason"); }
            return client.PostAsync("/api/clinicos/patients/import", form, Ct);
        }

        // Front desk can register patients one by one but bulk import is a separate permission.
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(Desk(c), commit: false)).StatusCode);

        var preview = await Ok<ImportView>(await Send(Doctor(c), commit: false));
        Assert.False(preview.Committed);
        Assert.Equal(6, preview.Total);
        Assert.Equal(["Blood group"], preview.UnrecognisedColumns);
        Assert.Equal("ready", preview.Rows.Single(r => r.Line == 2).Status);
        Assert.Equal("ready", preview.Rows.Single(r => r.Line == 3).Status);
        Assert.Equal("error", preview.Rows.Single(r => r.Line == 4).Status);
        Assert.Contains(preview.Rows.Single(r => r.Line == 5).Duplicates, d => d.Contains("Meera", StringComparison.Ordinal));
        Assert.Contains("line 2", preview.Rows.Single(r => r.Line == 6).Duplicates.Single(), StringComparison.Ordinal);
        Assert.Equal("error", preview.Rows.Single(r => r.Line == 7).Status);
        Assert.Equal((2, 2, 2), (preview.Ready, preview.Errors, preview.PossibleDuplicates));
        var registered = await Ok<List<PatientSummary>>(await Doctor(c).GetAsync("/api/clinicos/patients?q=Imported", Ct));
        Assert.Empty(registered);

        // Including duplicates needs a reason.
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(Doctor(c), commit: true, includeDuplicates: true)).StatusCode);

        var done = await Ok<ImportView>(await Send(Doctor(c), commit: true));
        Assert.True(done.Committed);
        Assert.Equal(2, done.Imported);
        Assert.All(done.Rows.Where(r => r.Line is 2 or 3), r => { Assert.Equal("imported", r.Status); Assert.StartsWith("P", r.Mrn, StringComparison.Ordinal); });
        registered = await Ok<List<PatientSummary>>(await Doctor(c).GetAsync("/api/clinicos/patients?q=Imported", Ct));
        Assert.Equal(["Anil, Jr", "Ravi"], registered.Select(p => p.GivenName).Order().ToList());
        Assert.Equal(new DateOnly(1990, 11, 3), registered.Single(p => p.GivenName == "Ravi").DateOfBirth);

        var audit = await AuditAsync(c.Tenant);
        var imported = Assert.Single(audit, a => a.Action == "clinicos.patients.imported");
        Assert.DoesNotContain("Ravi", imported.Details, StringComparison.Ordinal);
        Assert.Equal(3, audit.Count(a => a.Action == "clinicos.patient.registered"));
    }

    private sealed record WorkingHoursView(Guid PractitionerId, List<SessionView> Sessions, List<TimeOffView> TimeOff);
    private sealed record SessionView(int Weekday, TimeOnly Starts, TimeOnly Ends);
    private sealed record TimeOffView(Guid Id, DateOnly StartsOn, DateOnly EndsOn, string? Reason);
    private sealed record CalendarPractitionerView(Guid Id, string DisplayName, List<SessionView> Sessions, List<TimeOffView> TimeOff);
    private sealed record CalendarView(DateOnly WeekStart, string TimeZone, List<DateOnly> Days, List<CalendarPractitionerView> Practitioners, List<AppointmentDto> Appointments);

    [Fact]
    public async Task Working_hours_and_time_off_guard_booking_and_shape_the_week_calendar()
    {
        var c = await SetupAsync();
        var ist = TimeSpan.FromHours(5.5);
        var todayIst = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(ist).DateTime);
        var monday = todayIst.AddDays(7);
        while (monday.DayOfWeek != DayOfWeek.Monday) { monday = monday.AddDays(1); }
        DateTimeOffset At(DateOnly d, int h, int m = 0) => new(d.ToDateTime(new TimeOnly(h, m)), ist);
        var hoursUrl = $"/api/clinicos/practitioners/{c.PractitionerA}/hours";
        var sessions = new { sessions = new[] {
            new { weekday = 1, starts = "09:00", ends = "13:00" }, new { weekday = 1, starts = "14:00", ends = "18:00" },
            new { weekday = 2, starts = "09:00", ends = "13:00" } } };

        Assert.Equal(HttpStatusCode.Forbidden, (await Desk(c).PutAsJsonAsync(hoursUrl, sessions, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Doctor(c).PutAsJsonAsync(hoursUrl,
            new { sessions = new[] { new { weekday = 1, starts = "09:00", ends = "13:00" }, new { weekday = 1, starts = "12:00", ends = "15:00" } } }, Ct)).StatusCode);
        var set = await Ok<WorkingHoursView>(await Doctor(c).PutAsJsonAsync(hoursUrl, sessions, Ct));
        Assert.Equal(3, set.Sessions.Count);

        var patient = await Ok<PatientDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/patients", NewPatient(family: "Hours", reason: "Synthetic test patient"), Ct), HttpStatusCode.Created);
        object Book(DateTimeOffset at, string? reason = null) => new { patientId = patient.Id, practitionerId = c.PractitionerA, startsAt = at, minutes = 30, outsideHoursReason = reason };

        await Ok<AppointmentDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/appointments", Book(At(monday, 10)), Ct), HttpStatusCode.Created);
        var lunch = await Desk(c).PostAsJsonAsync("/api/clinicos/appointments", Book(At(monday, 12, 45)), Ct);
        Assert.Equal(HttpStatusCode.Conflict, lunch.StatusCode);
        Assert.Equal("OUTSIDE_HOURS", await Code(lunch));
        var sunday = await Desk(c).PostAsJsonAsync("/api/clinicos/appointments", Book(At(monday.AddDays(6), 10)), Ct);
        Assert.Equal("OUTSIDE_HOURS", await Code(sunday));
        var urgent = await Ok<AppointmentDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/appointments", Book(At(monday, 13, 15), "Synthetic: severe pain, seen in lunch break"), Ct), HttpStatusCode.Created);

        var off = await Ok<WorkingHoursView>(await Doctor(c).PostAsJsonAsync($"/api/clinicos/practitioners/{c.PractitionerA}/time-off",
            new { startsOn = monday.AddDays(1), endsOn = monday.AddDays(1), reason = "Conference" }, Ct));
        Assert.Equal("OUTSIDE_HOURS", await Code(await Desk(c).PostAsJsonAsync("/api/clinicos/appointments", Book(At(monday.AddDays(1), 10)), Ct)));

        // Practitioner B has no hours set: no restriction.
        await Ok<AppointmentDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/appointments",
            new { patientId = patient.Id, practitionerId = c.PractitionerB, startsAt = At(monday.AddDays(6), 10), minutes = 15 }, Ct), HttpStatusCode.Created);

        var week = await Ok<CalendarView>(await Desk(c).GetAsync($"/api/clinicos/calendar?week={monday.AddDays(3):yyyy-MM-dd}", Ct));
        Assert.Equal(monday, week.WeekStart);
        Assert.Equal(7, week.Days.Count);
        Assert.Equal("Asia/Kolkata", week.TimeZone);
        var a = week.Practitioners.Single(p => p.Id == c.PractitionerA);
        Assert.Equal(3, a.Sessions.Count);
        Assert.Single(a.TimeOff);
        Assert.Equal(3, week.Appointments.Count);
        Assert.Contains(week.Appointments, x => x.Id == urgent.Id);
        var onlyA = await Ok<CalendarView>(await Desk(c).GetAsync($"/api/clinicos/calendar?week={monday:yyyy-MM-dd}&practitionerId={c.PractitionerA}", Ct));
        Assert.Equal(2, onlyA.Appointments.Count);

        Assert.Equal(HttpStatusCode.OK, (await Doctor(c).DeleteAsync($"/api/clinicos/practitioners/{c.PractitionerA}/time-off/{off.TimeOff.Single().Id}", Ct)).StatusCode);
        await Ok<AppointmentDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/appointments", Book(At(monday.AddDays(1), 10)), Ct), HttpStatusCode.Created);

        // Another clinic cannot see or change these hours.
        var other = await SetupAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await Doctor(other).GetAsync(hoursUrl, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Doctor(other).PutAsJsonAsync(hoursUrl, new { sessions = Array.Empty<object>() }, Ct)).StatusCode);
        Assert.Empty((await Ok<CalendarView>(await Doctor(other).GetAsync($"/api/clinicos/calendar?week={monday:yyyy-MM-dd}", Ct))).Appointments);
    }

    private sealed record MergePreviewView(PatientSummary Survivor, PatientSummary Merged, List<string> Differences, Dictionary<string, int> MergedRecordCounts, List<string> Problems);
    private sealed record PatientMergeView(Guid Id, Guid SurvivorId, Guid MergedId, string Reason, DateTimeOffset? UndoneAt, string? UndoReason);

    [Fact]
    public async Task Merging_duplicates_links_records_without_moving_them_and_can_be_undone()
    {
        var c = await SetupAsync();
        var keep = await Ok<PatientDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/patients", NewPatient("Kavya", "Mergetest", "1979-09-09"), Ct), HttpStatusCode.Created);
        var dup = await Ok<PatientDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/patients",
            new { givenName = "Kavya", familyName = "Mergetest", dateOfBirth = "1979-09-09", sex = "female", phone = "+91 90000 00077", email = (string?)null, duplicateOverrideReason = "Synthetic: front desk missed the match" }, Ct), HttpStatusCode.Created);
        await Ok<PatientDto>(await Desk(c).PostAsJsonAsync($"/api/clinicos/patients/{dup.Id}/consents", new { kind = "treatment" }, Ct));
        await Ok<List<AllergyDto>>(await Doctor(c).PostAsJsonAsync($"/api/clinicos/patients/{dup.Id}/allergies", new { substance = "Latex", reaction = "Hives", severity = "moderate" }, Ct));
        var dupAppt = await Ok<AppointmentDto>(await Desk(c).PostAsJsonAsync("/api/clinicos/appointments",
            new { patientId = dup.Id, practitionerId = c.PractitionerA, startsAt = DateTimeOffset.UtcNow.AddMinutes(Random.Shared.Next(60, 60000)), minutes = 15 }, Ct), HttpStatusCode.Created);

        var merge = $"/api/clinicos/patients/{keep.Id}/merge";
        Assert.Equal(HttpStatusCode.Forbidden, (await Desk(c).PostAsJsonAsync(merge, new { mergedId = dup.Id, reason = "x" }, Ct)).StatusCode);
        var preview = await Ok<MergePreviewView>(await Doctor(c).GetAsync($"/api/clinicos/patients/{keep.Id}/merge-preview?mergedId={dup.Id}", Ct));
        Assert.Equal(["phone"], preview.Differences);
        Assert.Equal(1, preview.MergedRecordCounts["appointments"]);
        Assert.Equal(1, preview.MergedRecordCounts["allergies"]);
        Assert.Empty(preview.Problems);
        Assert.Equal(HttpStatusCode.BadRequest, (await Doctor(c).PostAsJsonAsync(merge, new { mergedId = dup.Id, reason = " " }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Doctor(c).PostAsJsonAsync(merge, new { mergedId = keep.Id, reason = "self" }, Ct)).StatusCode);

        var done = await Ok<PatientMergeView>(await Doctor(c).PostAsJsonAsync(merge, new { mergedId = dup.Id, reason = "Synthetic: same person registered twice" }, Ct));
        Assert.Equal((keep.Id, dup.Id), (done.SurvivorId, done.MergedId));

        // The surviving record shows the duplicate's history, consent and allergy; the duplicate points to it and takes nothing new.
        var chart = await Ok<PatientChartDto>(await Doctor(c).GetAsync($"/api/clinicos/patients/{keep.Id}", Ct));
        Assert.Contains(chart.Appointments, a => a.Id == dupAppt.Id);
        Assert.Contains(chart.Patient.Allergies, a => a.Substance == "Latex");
        Assert.Contains(chart.Patient.Consents, x => x.Kind == "treatment");
        Assert.Equal(dup.Id, Assert.Single(chart.Patient.MergedRecords!).PatientId);
        var old = await Ok<PatientChartDto>(await Doctor(c).GetAsync($"/api/clinicos/patients/{dup.Id}", Ct));
        Assert.Equal(keep.Id, old.Patient.MergedIntoId);
        Assert.Equal(keep.Mrn, old.Patient.MergedIntoMrn);
        var found = await Ok<List<PatientSummary>>(await Doctor(c).GetAsync("/api/clinicos/patients?q=Mergetest", Ct));
        Assert.Equal([keep.Id], found.Select(p => p.Id).ToList());

        var book = await Desk(c).PostAsJsonAsync("/api/clinicos/appointments",
            new { patientId = dup.Id, practitionerId = c.PractitionerA, startsAt = DateTimeOffset.UtcNow.AddDays(3), minutes = 15 }, Ct);
        Assert.Equal(HttpStatusCode.Conflict, book.StatusCode);
        Assert.Equal("PATIENT_MERGED", await Code(book));
        Assert.Equal("PATIENT_MERGED", await Code(await Desk(c).PutAsJsonAsync($"/api/clinicos/patients/{dup.Id}",
            new { givenName = "Kavya", familyName = "Mergetest", dateOfBirth = "1979-09-09", sex = "female", phone = (string?)null, email = (string?)null }, Ct)));
        Assert.Equal(HttpStatusCode.Conflict, (await Doctor(c).PostAsJsonAsync(merge, new { mergedId = dup.Id, reason = "again" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Doctor(c).PostAsJsonAsync($"/api/clinicos/patients/{dup.Id}/merge", new { mergedId = keep.Id, reason = "reverse" }, Ct)).StatusCode);

        // The duplicate's booked appointment still happens: its encounter is recorded on the surviving record (consent from either record counts).
        await Ok<AppointmentDto>(await Desk(c).PostAsync($"/api/clinicos/appointments/{dupAppt.Id}/check-in", null, Ct));
        var enc = await Ok<EncounterDto>(await Doctor(c).PostAsJsonAsync("/api/clinicos/encounters", new { appointmentId = dupAppt.Id }, Ct), HttpStatusCode.Created);
        Assert.Equal(keep.Id, enc.PatientId);

        // The database refuses new entries on the merged record and edits to merge history.
        await using (var conn = new NpgsqlConnection(db.AppConnectionString))
        {
            await conn.OpenAsync(Ct);
            await PostgresFixture.Exec(conn, $"SET ROLE \"{db.Roles.ForModuleSchema(ClinicDbContext.SchemaName)}\"");
            await PostgresFixture.Exec(conn, $"SET app.tenant_id = '{c.Tenant}'");
            async Task<string> Fails(string sql) => (await Assert.ThrowsAsync<PostgresException>(() => PostgresFixture.Exec(conn, sql))).SqlState;
            Assert.Equal("23514", await Fails($"INSERT INTO clinicos.consent (id, tenant_id, patient_id, kind, status, granted_at, granted_by) VALUES ('{Guid.NewGuid()}', '{c.Tenant}', '{dup.Id}', 'communication', 'granted', now(), '{c.DoctorA}')"));
            Assert.Equal("42501", await Fails($"UPDATE clinicos.patient_merge SET reason = 'tampered' WHERE id = '{done.Id}'"));
            Assert.Equal("42501", await Fails($"DELETE FROM clinicos.patient_merge WHERE id = '{done.Id}'"));
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await Doctor(c).PostAsJsonAsync($"/api/clinicos/patient-merges/{done.Id}/undo", new { reason = "" }, Ct)).StatusCode);
        var undone = await Ok<PatientMergeView>(await Doctor(c).PostAsJsonAsync($"/api/clinicos/patient-merges/{done.Id}/undo", new { reason = "Synthetic: they are twins" }, Ct));
        Assert.NotNull(undone.UndoneAt);
        Assert.Equal(HttpStatusCode.Conflict, (await Doctor(c).PostAsJsonAsync($"/api/clinicos/patient-merges/{done.Id}/undo", new { reason = "again" }, Ct)).StatusCode);
        chart = await Ok<PatientChartDto>(await Doctor(c).GetAsync($"/api/clinicos/patients/{keep.Id}", Ct));
        Assert.DoesNotContain(chart.Appointments, a => a.Id == dupAppt.Id);
        Assert.Contains(chart.Encounters, e => e.Id == enc.Id);
        Assert.Null((await Ok<PatientChartDto>(await Doctor(c).GetAsync($"/api/clinicos/patients/{dup.Id}", Ct))).Patient.MergedIntoId);
        var history = await Ok<List<PatientMergeView>>(await Doctor(c).GetAsync($"/api/clinicos/patients/{dup.Id}/merges", Ct));
        Assert.Equal("Synthetic: they are twins", Assert.Single(history).UndoReason);

        var audit = await AuditAsync(c.Tenant);
        Assert.Contains(audit, a => a.Action == "clinicos.patient.merged");
        Assert.Contains(audit, a => a.Action == "clinicos.patient.merge-undone");
        Assert.DoesNotContain(audit, a => a.Details.Contains("twins", StringComparison.Ordinal) || a.Details.Contains("Kavya", StringComparison.Ordinal));
    }

    private sealed record AuditRow(string Action, string Details);

    private async Task<List<AuditRow>> AuditAsync(Guid tenantId)
    {
        await using var conn = new NpgsqlConnection(db.AdminDatabaseConnectionString);
        await conn.OpenAsync(Ct);
        await using var cmd = new NpgsqlCommand("SELECT action, details::text FROM core_audit.audit_event WHERE tenant_id = @t", conn);
        cmd.Parameters.AddWithValue("t", tenantId);
        var rows = new List<AuditRow>();
        await using var reader = await cmd.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new AuditRow(reader.GetString(0), reader.GetString(1)));
        }

        return rows;
    }
}
