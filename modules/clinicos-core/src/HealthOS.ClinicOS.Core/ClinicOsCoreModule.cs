using System.Security.Claims;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using HealthOS.Platform.Documents;

namespace HealthOS.ClinicOS.Core;

public sealed record QrRequest(string? Text);

/// <summary>
/// ClinicOS (outpatient): registration with duplicate detection and consent → appointments → encounter → clinician-signed
/// note (amendments, never edits) → follow-up → invoice, payment and receipt; clinic reports. Runs on Core alone (no
/// CareOps). Synthetic data only until production use is authorised. No AI writes or signs anything here.
/// </summary>
public sealed class ClinicOsCoreModule : HealthOsModule
{
    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<ClinicDbContext>(Manifest.Id, ClinicDbContext.SchemaName);
        services.AddModuleDataExport<ClinicDbContext>(Manifest.Id, "clinic");
        services.AddScoped<ClinicNames>();
        services.AddScoped<PatientService>();
        services.AddScoped<PatientImportService>();
        services.AddScoped<PatientMergeService>();
        services.AddScoped<DemoDataService>();
        services.AddScoped<HealthOS.Modules.Sdk.Composition.ISetupContributor, ClinicSetup>();
        services.AddScoped<SchedulingService>();
        services.AddScoped<WorkingHoursService>();
        services.AddScoped<ClinicalService>();
        services.AddScoped<BillingService>();
        services.AddScoped<ClinicReports>();
        services.AddScoped<ClinicAnalyticsService>();
        services.AddScoped<PatientPhotoService>();
        services.AddScoped<PractitionerProfileService>();
        services.AddScoped<RecallService>();
        services.AddScoped<InstalmentService>();
        services.AddScoped<StockService>();
        services.AddScoped<ExpenseService>();
        services.AddScoped<FeedbackService>();
        services.AddScoped<PatientRegisterService>();
        services.AddScoped<ShareService>();
        services.AddScoped<BookingService>();
        services.AddScoped<SignatureService>();
        services.AddScoped<IClinicRecords, ClinicRecords>();
        services.AddScoped<ClinicDocuments>();
        services.AddScoped<PrescriptionService>();
        services.AddScoped<EstimateService>();
        services.AddScoped<MessagingService>();
        services.AddScoped<IPatientMessaging>(sp => sp.GetRequiredService<MessagingService>());
        services.TryAddSingleton<IPatientMessageSender, DevelopmentOutboxSender>();
        services.AddSingleton<ReminderWorker>();
        services.AddHostedService(sp => sp.GetRequiredService<ReminderWorker>());
        services.TryAddSingleton<IPdfRenderer, PdfRenderer>();
        services.Configure<DocumentOptions>(configuration.GetSection("Documents"));
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var g = endpoints.MapGroup("/api/clinicos").WithTags("clinicos.core");

        g.MapGet("/me", async (ClaimsPrincipal user, IPermissionEvaluator permissions, DemoDataService demo, CancellationToken ct) =>
            {
                async Task<bool> Has(string p) => (await permissions.EvaluateAsync(user, p, ct)).Granted;
                return TypedResults.Ok(new ClinicCapabilities(
                    await Has(PatientService.ReadPermission), await Has(PatientService.RegisterPermission), await Has(PatientService.ConsentPermission),
                    await Has(SchedulingService.PractitionersPermission), await Has(SchedulingService.AppointmentsPermission),
                    await Has(ClinicalService.WritePermission), await Has(ClinicalService.SignPermission), await Has(ClinicalService.FollowUpPermission),
                    await Has(BillingService.Permission), await Has(ClinicReports.Permission), await Has(PrescriptionService.WritePermission),
                    await Has(BillingService.DiscountPermission), await Has(MessagingService.ManagePermission),
                    await Has(PatientService.ImportPermission), await Has(PatientService.MergePermission),
                    await Has(DemoDataService.Permission) && await demo.AvailableAsync(ct)));
            })
            .RequireAuthenticatedUser("Tells the signed-in member which ClinicOS actions they may take; every action is still checked on its own endpoint.");

        g.MapGet("/preferences", async (HealthOS.Modules.Sdk.Configuration.ISettingsReader settings, CancellationToken ct) =>
            {
                async Task<System.Text.Json.JsonElement> Get(string key) => (await settings.GetAsync(key, null, ct)).Value;
                return TypedResults.Ok(new ClinicPreferences((await Get(BillingService.CurrencySetting)).GetString() ?? "INR", (await Get(ClinicDocuments.PaperSetting)).GetString() ?? "A4",
                    (int)(await Get(EstimateService.ValiditySetting)).GetInt64(), (int)(await Get(SchedulingService.DefaultMinutesSetting)).GetInt64(),
                    (await Get(BillingService.TaxModeSetting)).GetString() ?? "none"));
            })
            .RequirePermission(PatientService.ReadPermission);

        // Patients
        g.MapGet("/patients", async (string? q, PatientService patients, CancellationToken ct) => TypedResults.Ok(await patients.SearchAsync(q, ct)))
            .RequirePermission(PatientService.ReadPermission);
        g.MapGet("/patient-register", async (string? q, string? filter, string? sort, int? page, int? pageSize, PatientRegisterService register, CancellationToken ct) =>
                ToResult(await register.PageAsync(q, filter, sort, page, pageSize, ct)))
            .RequirePermission(PatientService.ReadPermission);

        g.MapPost("/patients/duplicates", async (RegisterPatientRequest req, PatientService patients, CancellationToken ct) =>
                req.DateOfBirth is { } dob && !string.IsNullOrWhiteSpace(req.FamilyName)
                    ? Results.Ok(await patients.FindDuplicatesAsync(req.GivenName ?? "", req.FamilyName, dob, req.Phone, req.Email, null, ct))
                    : Results.Ok(Array.Empty<DuplicateCandidate>()))
            .RequirePermission(PatientService.RegisterPermission);

        // Spreadsheet import: commit=false previews (nothing is saved); commit=true imports the rows without problems.
        g.MapPost("/patients/import", async (HttpRequest request, PatientImportService import, CancellationToken ct) =>
            {
                var form = await request.ReadFormAsync(ct);
                if (form.Files["file"] is not { } file)
                {
                    return Results.Problem(title: "Choose a CSV file.", statusCode: StatusCodes.Status400BadRequest);
                }

                await using var stream = file.OpenReadStream();
                return ToResult(await import.RunAsync(stream, file.Length, form["commit"] == "true", form["includeDuplicates"] == "true", form["duplicateReason"].ToString(), ct));
            })
            .RequirePermission(PatientService.ImportPermission)
            .DisableAntiforgery();

        // Demo data: invented patients and a realistic week for trying the system; only on an empty clinic, and only where the deployment allows it.
        g.MapPost("/demo-data", async (DemoSeedRequest req, ClaimsPrincipal user, DemoDataService demo, CancellationToken ct) => ToResult(await demo.SeedAsync(req, user, ct)))
            .RequirePermission(DemoDataService.Permission);

        // Merging duplicates: preview, merge (the duplicate is linked, nothing is moved), undo; history is visible to readers.
        g.MapGet("/patients/{id:guid}/merge-preview", async (Guid id, Guid mergedId, PatientMergeService s, CancellationToken ct) => ToResult(await s.PreviewAsync(id, mergedId, ct)))
            .RequirePermission(PatientService.MergePermission);

        g.MapPost("/patients/{id:guid}/merge", async (Guid id, MergePatientsRequest req, PatientMergeService s, CancellationToken ct) => ToResult(await s.MergeAsync(id, req, ct)))
            .RequirePermission(PatientService.MergePermission);

        g.MapPost("/patient-merges/{mergeId:guid}/undo", async (Guid mergeId, UndoMergeRequest req, PatientMergeService s, CancellationToken ct) => ToResult(await s.UndoAsync(mergeId, req, ct)))
            .RequirePermission(PatientService.MergePermission);

        g.MapGet("/patients/{id:guid}/merges", async (Guid id, PatientMergeService s, CancellationToken ct) => TypedResults.Ok(await s.HistoryAsync(id, ct)))
            .RequirePermission(PatientService.ReadPermission);

        g.MapPost("/patients", async (RegisterPatientRequest req, PatientService patients, CancellationToken ct) =>
                ToResult(await patients.RegisterAsync(req, ct), p => $"/api/clinicos/patients/{p.Id}"))
            .RequirePermission(PatientService.RegisterPermission);

        g.MapGet("/patients/{id:guid}", async (Guid id, PatientService patients, SchedulingService scheduling, ClinicalService clinical, BillingService billing, EstimateService estimates, CancellationToken ct) =>
            {
                if (await patients.OpenAsync(id, "chart", ct) is not { } p)
                {
                    return Results.NotFound();
                }

                return Results.Ok(new PatientChartDto(await patients.ToDtoAsync(p, ct), await scheduling.ListAsync(null, null, null, id, ct),
                    await clinical.PatientEncountersAsync(id, ct), await clinical.ListFollowUpsAsync(null, false, id, ct), await billing.ListAsync(null, id, ct),
                    await estimates.ListAsync(null, id, ct)));
            })
            .RequirePermission(PatientService.ReadPermission);

        g.MapPut("/patients/{id:guid}", async (Guid id, UpdatePatientRequest req, PatientService patients, CancellationToken ct) =>
                ToResult(await patients.UpdateAsync(id, req, ct)))
            .RequirePermission(PatientService.RegisterPermission);

        // Online booking: the public page (no sign-in) and the front desk's review of requests.
        var publicBooking = endpoints.MapGroup("/api/public/clinics/{clinic}/booking").WithTags("clinicos.public");
        publicBooking.MapGet("/", async (BookingService b, CancellationToken ct) => ToResult(await b.PageAsync(ct)))
            .ResolvesTenantFromRoute("clinic")
            .AllowPublic("A clinic's own online booking page, only when the clinic switched it on: its name and contact details, practitioners and free times; no patient data.");
        publicBooking.MapGet("/{kind:regex(^(logo|cover)$)}", (string kind, BookingService b, PractitionerProfileService profiles, CancellationToken ct) => b.PublicImageAsync(kind, null, profiles, ct))
            .ResolvesTenantFromRoute("clinic")
            .AllowPublic("The clinic's own logo and cover photo on its online booking page, only while online booking is on.");
        publicBooking.MapGet("/practitioners/{id:guid}/photo", (Guid id, BookingService b, PractitionerProfileService profiles, CancellationToken ct) => b.PublicImageAsync("photo", id, profiles, ct))
            .ResolvesTenantFromRoute("clinic")
            .AllowPublic("Photos of the clinic's active doctors on its online booking page, only while online booking is on.");
        var publicFeedback = endpoints.MapGroup("/api/public/clinics/{clinic}/feedback").WithTags("clinicos.public");
        publicFeedback.MapGet("/{token}", async (string token, FeedbackService f, CancellationToken ct) => ToResult(await f.PageAsync(token, ct)))
            .ResolvesTenantFromRoute("clinic")
            .AllowPublic("A patient opens their personal feedback link (random token): the clinic's name and doctor only, nothing about the patient.");
        publicFeedback.MapPost("/{token}", async (string token, PublicFeedbackSubmission req, FeedbackService f, CancellationToken ct) => ToResult(await f.SubmitAsync(token, req, ct)))
            .ResolvesTenantFromRoute("clinic")
            .AllowPublic("A patient answers their personal feedback link once, within 30 days: one to five stars and an optional comment.");
        g.MapGet("/feedback", async (DateOnly? from, DateOnly? to, FeedbackService f, CancellationToken ct) => ToResult(await f.SummaryAsync(from, to, ct)))
            .RequirePermission(ClinicReports.Permission);
        publicBooking.MapPost("/requests", async (PublicBookingSubmission req, BookingService b, CancellationToken ct) => ToResult(await b.RequestAsync(req, ct)))
            .ResolvesTenantFromRoute("clinic")
            .AllowPublic("Visitors ask the clinic for a free slot (when online booking is on); limited per mobile number and per hour, honeypot-protected, nothing is booked until staff confirm.");
        g.MapGet("/booking-requests", async (string? status, BookingService b, CancellationToken ct) => TypedResults.Ok(await b.ListAsync(status, ct)))
            .RequirePermission(SchedulingService.AppointmentsPermission);
        g.MapPost("/booking-requests/{id:guid}/confirm", async (Guid id, ConfirmBookingRequest req, BookingService b, CancellationToken ct) => ToResult(await b.ConfirmAsync(id, req, ct)))
            .RequirePermission(SchedulingService.AppointmentsPermission);
        g.MapPost("/booking-requests/{id:guid}/decline", async (Guid id, DeclineBookingRequest req, BookingService b, CancellationToken ct) => ToResult(await b.DeclineAsync(id, req, ct)))
            .RequirePermission(SchedulingService.AppointmentsPermission);
        g.MapGet("/booking/settings", async (BookingService b, CancellationToken ct) => TypedResults.Ok(new { enabled = await b.EnabledAsync(ct) }))
            .RequirePermission(SchedulingService.AppointmentsPermission);
        g.MapPost("/qr", (QrRequest req) => req.Text is { Length: > 0 and <= 500 } text && text.StartsWith("http", StringComparison.Ordinal)
                ? Results.Ok(new { pngBase64 = Convert.ToBase64String(HealthOS.Platform.Documents.PaymentQr.Png(text)) })
                : Results.Problem(title: "Give a web address of up to 500 characters.", statusCode: StatusCodes.Status400BadRequest))
            .RequirePermission(SchedulingService.AppointmentsPermission);

        g.MapGet("/patients/{id:guid}/signatures", async (Guid id, SignatureService s, CancellationToken ct) => TypedResults.Ok(await s.ListAsync(id, ct)))
            .RequirePermission(PatientService.ReadPermission);
        g.MapPost("/patients/{id:guid}/signatures", async (Guid id, CaptureSignatureRequest req, SignatureService s, CancellationToken ct) => ToResult(await s.CaptureAsync(id, req, ct)))
            .RequirePermission(PatientService.ReadPermission);
        g.MapGet("/patients/{id:guid}/signatures/{signatureId:guid}/image", (Guid id, Guid signatureId, SignatureService s, CancellationToken ct) => s.ImageAsync(id, signatureId, ct))
            .RequirePermission(PatientService.ReadPermission);

        g.MapPost("/patients/{id:guid}/share/whatsapp", async (Guid id, ShareRequest req, ClaimsPrincipal user, ShareService share, CancellationToken ct) =>
                ToResult(await share.WhatsAppAsync(id, req, user, ct)))
            .RequirePermission(PatientService.ReadPermission);
        g.MapGet("/invoices/{id:guid}/upi", async (Guid id, ShareService share, CancellationToken ct) => ToResult(await share.UpiAsync(id, ct)))
            .RequirePermission(BillingService.Permission);

        g.MapGet("/patients/{id:guid}/photo", (Guid id, PatientPhotoService photos, CancellationToken ct) => photos.GetAsync(id, ct))
            .RequirePermission(PatientService.ReadPermission);
        g.MapPut("/patients/{id:guid}/photo", (Guid id, IFormFile? file, PatientPhotoService photos, CancellationToken ct) => photos.SetAsync(id, file, ct))
            .RequirePermission(PatientService.RegisterPermission)
            .DisableAntiforgery();
        g.MapDelete("/patients/{id:guid}/photo", (Guid id, PatientPhotoService photos, CancellationToken ct) => photos.RemoveAsync(id, ct))
            .RequirePermission(PatientService.RegisterPermission);

        g.MapPost("/patients/{id:guid}/consents", async (Guid id, GrantConsentRequest req, PatientService patients, CancellationToken ct) =>
                ToResult(await patients.GrantConsentAsync(id, req, ct)))
            .RequirePermission(PatientService.ConsentPermission);

        g.MapPost("/patients/{id:guid}/consents/{consentId:guid}/withdraw", async (Guid id, Guid consentId, PatientService patients, CancellationToken ct) =>
                ToResult(await patients.WithdrawConsentAsync(id, consentId, ct)))
            .RequirePermission(PatientService.ConsentPermission);

        // Practitioners and appointments
        g.MapGet("/practitioners", async (bool? all, SchedulingService s, CancellationToken ct) => TypedResults.Ok(await s.PractitionersAsync(all != true, ct)))
            .RequirePermission(PatientService.ReadPermission);

        // Doctor profiles: photo, introduction, qualifications and their own signature image.
        g.MapGet("/practitioner-profiles", async (PractitionerProfileService s, CancellationToken ct) => TypedResults.Ok(await s.ListAsync(ct)))
            .RequirePermission(PatientService.ReadPermission);
        g.MapGet("/practitioners/{id:guid}/photo", (Guid id, PractitionerProfileService s, CancellationToken ct) => s.PhotoAsync(id, ct))
            .RequirePermission(PatientService.ReadPermission);
        g.MapPut("/practitioners/{id:guid}/profile", (Guid id, UpdatePractitionerProfileRequest req, ClaimsPrincipal user, PractitionerProfileService s, CancellationToken ct) => s.UpdateAsync(id, req, user, ct))
            .RequireAuthenticatedUser("A doctor edits their own profile; others need clinicos.practitioners.manage (checked by the service).");
        g.MapPut("/practitioners/{id:guid}/{kind:regex(^(photo|signature)$)}", (Guid id, string kind, IFormFile? file, ClaimsPrincipal user, PractitionerProfileService s, CancellationToken ct) => s.SetImageAsync(id, kind, file, user, ct))
            .RequireAuthenticatedUser("A doctor uploads their own photo and signature; managers may upload photos only (checked by the service).")
            .DisableAntiforgery();
        g.MapDelete("/practitioners/{id:guid}/{kind:regex(^(photo|signature)$)}", (Guid id, string kind, ClaimsPrincipal user, PractitionerProfileService s, CancellationToken ct) => s.RemoveImageAsync(id, kind, user, ct))
            .RequireAuthenticatedUser("A doctor or a practitioner manager removes a photo or signature (checked by the service).");
        g.MapGet("/practitioners/{id:guid}/signature", (Guid id, ClaimsPrincipal user, PractitionerProfileService s, CancellationToken ct) => s.SignatureAsync(id, user, ct))
            .RequireAuthenticatedUser("The doctor and practitioner managers see the signature image that will be printed (checked by the service).");

        g.MapGet("/practitioners/candidates", async (SchedulingService s, CancellationToken ct) => TypedResults.Ok(await s.CandidatesAsync(ct)))
            .RequirePermission(SchedulingService.PractitionersPermission);

        g.MapPost("/practitioners", async (AddPractitionerRequest req, SchedulingService s, CancellationToken ct) =>
                ToResult(await s.AddPractitionerAsync(req, ct), p => $"/api/clinicos/practitioners/{p.Id}"))
            .RequirePermission(SchedulingService.PractitionersPermission);

        g.MapPut("/practitioners/{id:guid}", async (Guid id, UpdatePractitionerRequest req, SchedulingService s, CancellationToken ct) =>
                ToResult(await s.UpdatePractitionerAsync(id, req, ct)))
            .RequirePermission(SchedulingService.PractitionersPermission);

        // Working hours and time off; the week calendar.
        g.MapGet("/practitioners/{id:guid}/hours", async (Guid id, WorkingHoursService s, CancellationToken ct) => ToResult(await s.GetAsync(id, ct)))
            .RequirePermission(SchedulingService.AppointmentsPermission);

        g.MapPut("/practitioners/{id:guid}/hours", async (Guid id, SetSessionsRequest req, WorkingHoursService s, CancellationToken ct) =>
                ToResult(await s.SetSessionsAsync(id, req, ct)))
            .RequirePermission(SchedulingService.PractitionersPermission);

        g.MapPost("/practitioners/{id:guid}/time-off", async (Guid id, AddTimeOffRequest req, WorkingHoursService s, CancellationToken ct) =>
                ToResult(await s.AddTimeOffAsync(id, req, ct)))
            .RequirePermission(SchedulingService.PractitionersPermission);

        g.MapDelete("/practitioners/{id:guid}/time-off/{timeOffId:guid}", async (Guid id, Guid timeOffId, WorkingHoursService s, CancellationToken ct) =>
                ToResult(await s.RemoveTimeOffAsync(id, timeOffId, ct)))
            .RequirePermission(SchedulingService.PractitionersPermission);

        g.MapGet("/calendar", async (DateOnly? week, Guid? practitionerId, WorkingHoursService s, SchedulingService scheduling, CancellationToken ct) =>
                TypedResults.Ok(await s.WeekAsync(week, practitionerId, scheduling, ct)))
            .RequirePermission(PatientService.ReadPermission);

        g.MapGet("/appointments", async (DateTimeOffset? from, DateTimeOffset? to, Guid? practitionerId, Guid? patientId, SchedulingService s, CancellationToken ct) =>
                TypedResults.Ok(await s.ListAsync(from, to, practitionerId, patientId, ct)))
            .RequirePermission(PatientService.ReadPermission);

        g.MapPost("/appointments", async (BookAppointmentRequest req, SchedulingService s, CancellationToken ct) =>
                ToResult(await s.BookAsync(req, ct), a => $"/api/clinicos/appointments/{a.Id}"))
            .RequirePermission(SchedulingService.AppointmentsPermission);

        foreach (var action in new[] { "check-in", "cancel", "no-show" })
        {
            g.MapPost($"/appointments/{{id:guid}}/{action}", async (Guid id, StatusReasonRequest? req, SchedulingService s, CancellationToken ct) =>
                    ToResult(await s.ChangeStatusAsync(id, action, req?.Reason, ct)))
                .RequirePermission(SchedulingService.AppointmentsPermission);
        }

        // Encounters and notes
        g.MapPost("/encounters", async (StartEncounterRequest req, ClaimsPrincipal user, ClinicalService c, CancellationToken ct) =>
                ToResult(await c.StartAsync(req, user, ct), e => $"/api/clinicos/encounters/{e.Id}"))
            .RequirePermission(ClinicalService.WritePermission);

        g.MapGet("/encounters/{id:guid}", async (Guid id, ClaimsPrincipal user, ClinicalService c, CancellationToken ct) =>
                await c.GetAsync(id, user, ct) is { } e ? Results.Ok(e) : Results.NotFound())
            .RequirePermission(PatientService.ReadPermission);

        g.MapPut("/encounters/{id:guid}/note", async (Guid id, NoteRequest req, ClaimsPrincipal user, ClinicalService c, CancellationToken ct) =>
                ToResult(await c.SaveNoteAsync(id, req, user, ct)))
            .RequirePermission(ClinicalService.WritePermission);

        g.MapPost("/encounters/{id:guid}/note/sign", async (Guid id, SignNoteRequest req, ClaimsPrincipal user, ClinicalService c, CancellationToken ct) =>
                ToResult(await c.SignAsync(id, req, user, ct)))
            .RequirePermission(ClinicalService.SignPermission);

        g.MapPost("/encounters/{id:guid}/note/amend", async (Guid id, AmendNoteRequest req, ClaimsPrincipal user, ClinicalService c, CancellationToken ct) =>
                ToResult(await c.AmendAsync(id, req, user, ct)))
            .RequirePermission(ClinicalService.WritePermission);

        g.MapPost("/encounters/{id:guid}/close", async (Guid id, ClaimsPrincipal user, ClinicalService c, CancellationToken ct) =>
                ToResult(await c.CloseAsync(id, user, ct)))
            .RequirePermission(ClinicalService.WritePermission);

        // Follow-ups
        g.MapGet("/follow-ups", async (string? status, bool? mine, ClinicalService c, CancellationToken ct) =>
                TypedResults.Ok(await c.ListFollowUpsAsync(status, mine == true, null, ct)))
            .RequirePermission(PatientService.ReadPermission);

        // Stock: items, movements (received, used, counted) and history.
        g.MapGet("/stock/items", async (bool? all, StockService s, CancellationToken ct) => TypedResults.Ok(await s.ListAsync(all == true, ct)))
            .RequirePermission(StockService.Permission);
        g.MapPost("/stock/items", async (StockItemRequest req, StockService s, CancellationToken ct) => ToResult(await s.SaveAsync(null, req, ct)))
            .RequirePermission(StockService.Permission);
        g.MapPut("/stock/items/{id:guid}", async (Guid id, StockItemRequest req, StockService s, CancellationToken ct) => ToResult(await s.SaveAsync(id, req, ct)))
            .RequirePermission(StockService.Permission);
        g.MapPost("/stock/items/{id:guid}/movements", async (Guid id, StockMovementRequest req, StockService s, CancellationToken ct) => ToResult(await s.MoveAsync(id, req, ct)))
            .RequirePermission(StockService.Permission);
        g.MapGet("/stock/items/{id:guid}/movements", async (Guid id, StockService s, CancellationToken ct) => ToResult(await s.HistoryAsync(id, ct)))
            .RequirePermission(StockService.Permission);

        // Expenses and the daily cash closing (front desk and owner).
        g.MapGet("/expenses", async (DateOnly? from, DateOnly? to, ExpenseService s, CancellationToken ct) => ToResult(await s.ListAsync(from, to, ct)))
            .RequirePermission(BillingService.Permission);
        g.MapPost("/expenses", async (ExpenseRequest req, ExpenseService s, CancellationToken ct) => ToResult(await s.AddAsync(req, ct)))
            .RequirePermission(BillingService.Permission);
        g.MapPost("/expenses/{id:guid}/void", async (Guid id, VoidExpenseRequest req, ExpenseService s, CancellationToken ct) => ToResult(await s.VoidAsync(id, req, ct)))
            .RequirePermission(BillingService.Permission);
        g.MapGet("/day-close", async (DateOnly? day, ExpenseService s, CancellationToken ct) => TypedResults.Ok(await s.SheetAsync(day, ct)))
            .RequirePermission(BillingService.Permission);
        g.MapPost("/day-close", async (CloseDayRequest req, ExpenseService s, CancellationToken ct) => ToResult(await s.CloseAsync(req, ct)))
            .RequirePermission(BillingService.Permission);

        // Staged payments on an issued invoice.
        g.MapGet("/invoices/{id:guid}/instalments", async (Guid id, InstalmentService s, CancellationToken ct) => ToResult(await s.GetAsync(id, ct)))
            .RequirePermission(BillingService.Permission);
        g.MapPut("/invoices/{id:guid}/instalments", async (Guid id, SetInstalmentsRequest req, InstalmentService s, CancellationToken ct) => ToResult(await s.SetAsync(id, req, ct)))
            .RequirePermission(BillingService.Permission);
        g.MapDelete("/invoices/{id:guid}/instalments", async (Guid id, InstalmentService s, CancellationToken ct) => ToResult(await s.ClearAsync(id, ct)))
            .RequirePermission(BillingService.Permission);
        g.MapGet("/instalments/due", async (int? days, InstalmentService s, CancellationToken ct) => TypedResults.Ok(await s.DueAsync(days ?? 7, ct)))
            .RequirePermission(BillingService.Permission);

        g.MapGet("/recalls/lapsed", async (int? months, RecallService r, CancellationToken ct) => ToResult(await r.LapsedAsync(months ?? 6, ct)))
            .RequirePermission(SchedulingService.AppointmentsPermission);

        g.MapPost("/follow-ups", async (CreateFollowUpRequest req, ClinicalService c, CancellationToken ct) =>
                ToResult(await c.CreateFollowUpAsync(req, ct), f => $"/api/clinicos/follow-ups/{f.Id}"))
            .RequirePermission(ClinicalService.FollowUpPermission);

        g.MapPost("/follow-ups/{id:guid}/complete", async (Guid id, CompleteFollowUpRequest req, ClinicalService c, CancellationToken ct) =>
                ToResult(await c.CompleteFollowUpAsync(id, req, ct)))
            .RequirePermission(ClinicalService.FollowUpPermission);

        // Billing
        g.MapGet("/invoices", async (string? status, Guid? patientId, BillingService b, CancellationToken ct) => TypedResults.Ok(await b.ListAsync(status, patientId, ct)))
            .RequirePermission(BillingService.Permission);

        g.MapPost("/invoices", async (CreateInvoiceRequest req, ClaimsPrincipal user, BillingService b, CancellationToken ct) =>
                ToResult(await b.CreateAsync(req, user, ct), i => $"/api/clinicos/invoices/{i.Id}"))
            .RequirePermission(BillingService.Permission);

        g.MapGet("/invoices/{id:guid}", async (Guid id, BillingService b, CancellationToken ct) =>
                await b.GetAsync(id, ct) is { } i ? Results.Ok(i) : Results.NotFound())
            .RequirePermission(BillingService.Permission);

        g.MapPost("/invoices/{id:guid}/lines", async (Guid id, InvoiceLineRequest req, ClaimsPrincipal user, BillingService b, CancellationToken ct) => ToResult(await b.AddLineAsync(id, req, user, ct)))
            .RequirePermission(BillingService.Permission);

        g.MapDelete("/invoices/{id:guid}/lines/{lineId:guid}", async (Guid id, Guid lineId, BillingService b, CancellationToken ct) => ToResult(await b.RemoveLineAsync(id, lineId, ct)))
            .RequirePermission(BillingService.Permission);

        g.MapPut("/invoices/{id:guid}/options", async (Guid id, InvoiceOptionsRequest req, BillingService b, CancellationToken ct) => ToResult(await b.SetOptionsAsync(id, req, ct)))
            .RequirePermission(BillingService.Permission);

        g.MapPost("/invoices/{id:guid}/credit-notes", async (Guid id, CreditNoteRequest req, BillingService b, CancellationToken ct) => ToResult(await b.CreditAsync(id, req, ct)))
            .RequirePermission(BillingService.Permission);

        g.MapGet("/invoices/{id:guid}/credit-notes/{noteId:guid}/pdf", async (Guid id, Guid noteId, ClinicDocuments docs, CancellationToken ct) => Pdf(await docs.CreditNoteAsync(id, noteId, ct)))
            .RequirePermission(BillingService.Permission);

        g.MapPost("/invoices/{id:guid}/issue", async (Guid id, BillingService b, CancellationToken ct) => ToResult(await b.IssueAsync(id, ct)))
            .RequirePermission(BillingService.Permission);

        g.MapPost("/invoices/{id:guid}/void", async (Guid id, VoidInvoiceRequest req, BillingService b, CancellationToken ct) => ToResult(await b.VoidAsync(id, req, ct)))
            .RequirePermission(BillingService.Permission);

        g.MapPost("/invoices/{id:guid}/payments", async (Guid id, PaymentRequest req, BillingService b, CancellationToken ct) =>
                ToResult(await b.PayAsync(id, req, ct), r => $"/api/clinicos/invoices/{id}"))
            .RequirePermission(BillingService.Permission);

        g.MapGet("/invoices/{id:guid}/payments/{paymentId:guid}/receipt", async (Guid id, Guid paymentId, BillingService b, CancellationToken ct) =>
                await b.ReceiptAsync(id, paymentId, ct) is { } r ? Results.Ok(r) : Results.NotFound())
            .RequirePermission(BillingService.Permission);

        // Allergies
        g.MapPost("/patients/{id:guid}/allergies", async (Guid id, AllergyRequest req, PrescriptionService rx, CancellationToken ct) =>
                ToResult(await rx.AddAllergyAsync(id, req, ct)))
            .RequirePermission(ClinicalService.WritePermission);

        g.MapPost("/patients/{id:guid}/allergies/{allergyId:guid}/entered-in-error", async (Guid id, Guid allergyId, AllergyErrorRequest req, PrescriptionService rx, CancellationToken ct) =>
                ToResult(await rx.MarkAllergyInErrorAsync(id, allergyId, req, ct)))
            .RequirePermission(ClinicalService.WritePermission);

        // Prescriptions (written by clinicians; signed only by the encounter's practitioner)
        g.MapPut("/encounters/{id:guid}/prescription", async (Guid id, SavePrescriptionRequest req, ClaimsPrincipal user, PrescriptionService rx, CancellationToken ct) =>
                ToResult(await rx.SaveAsync(id, req, user, ct)))
            .RequirePermission(PrescriptionService.WritePermission);

        g.MapPost("/encounters/{id:guid}/prescription/sign", async (Guid id, SignPrescriptionRequest req, ClaimsPrincipal user, PrescriptionService rx, CancellationToken ct) =>
                ToResult(await rx.SignAsync(id, req, user, ct)))
            .RequirePermission(ClinicalService.SignPermission);

        g.MapPost("/encounters/{id:guid}/prescriptions/{prescriptionId:guid}/void", async (Guid id, Guid prescriptionId, VoidPrescriptionRequest req, ClaimsPrincipal user, PrescriptionService rx, CancellationToken ct) =>
                ToResult(await rx.VoidAsync(id, prescriptionId, req, user, ct)))
            .RequirePermission(PrescriptionService.WritePermission);

        g.MapGet("/encounters/{id:guid}/prescriptions/{prescriptionId:guid}/pdf", async (Guid id, Guid prescriptionId, ClinicDocuments docs, CancellationToken ct) =>
                Pdf(await docs.PrescriptionAsync(id, prescriptionId, ct)))
            .RequirePermission(PatientService.ReadPermission);

        g.MapGet("/prescription-templates", async (PrescriptionService rx, CancellationToken ct) => TypedResults.Ok(await rx.TemplatesAsync(ct)))
            .RequirePermission(PrescriptionService.WritePermission);

        g.MapPost("/prescription-templates", async (TemplateRequest req, PrescriptionService rx, CancellationToken ct) =>
                ToResult(await rx.SaveTemplateAsync(req, ct), t => $"/api/clinicos/prescription-templates/{t.Id}"))
            .RequirePermission(PrescriptionService.WritePermission);

        g.MapPost("/prescription-templates/{id:guid}/retire", async (Guid id, PrescriptionService rx, CancellationToken ct) =>
                ToResult(await rx.RetireTemplateAsync(id, ct)))
            .RequirePermission(PrescriptionService.WritePermission);

        // Patient reminders (outbox; delivered only through a configured provider)
        g.MapGet("/messages", async (string? status, Guid? patientId, MessagingService m, CancellationToken ct) => TypedResults.Ok(await m.ListAsync(status, patientId, ct)))
            .RequirePermission(MessagingService.ViewPermission);

        g.MapGet("/messages/status", async (MessagingService m, CancellationToken ct) => TypedResults.Ok(await m.StatusAsync(ct)))
            .RequirePermission(MessagingService.ViewPermission);

        g.MapPost("/messages/run", async (MessagingService m, CancellationToken ct) => TypedResults.Ok(await m.RunAsync(ct)))
            .RequirePermission(MessagingService.ManagePermission);

        g.MapGet("/message-templates", async (MessagingService m, CancellationToken ct) => TypedResults.Ok(await m.TemplatesAsync(ct)))
            .RequirePermission(MessagingService.ViewPermission);

        g.MapPut("/message-templates", async (MessageTemplateRequest req, MessagingService m, CancellationToken ct) => ToResult(await m.SaveTemplateAsync(req, ct)))
            .RequirePermission(MessagingService.ManagePermission);

        g.MapPost("/message-templates/preview", async (MessagePreviewRequest req, MessagingService m, CancellationToken ct) => ToResult(await m.PreviewAsync(req, ct)))
            .RequirePermission(MessagingService.ViewPermission);

        // Price list and treatment estimates
        g.MapGet("/price-list", async (bool? all, EstimateService s, CancellationToken ct) => TypedResults.Ok(await s.PriceListAsync(all == true, ct)))
            .RequirePermission(PatientService.ReadPermission);

        g.MapPost("/price-list", async (PriceItemRequest req, EstimateService s, CancellationToken ct) =>
                ToResult(await s.SavePriceItemAsync(null, req, ct), p => $"/api/clinicos/price-list/{p.Id}"))
            .RequirePermission(EstimateService.Permission);

        g.MapPut("/price-list/{id:guid}", async (Guid id, PriceItemRequest req, EstimateService s, CancellationToken ct) => ToResult(await s.SavePriceItemAsync(id, req, ct)))
            .RequirePermission(EstimateService.Permission);

        g.MapGet("/estimates", async (string? status, Guid? patientId, EstimateService s, CancellationToken ct) => TypedResults.Ok(await s.ListAsync(status, patientId, ct)))
            .RequirePermission(EstimateService.Permission);

        g.MapPost("/estimates", async (CreateEstimateRequest req, EstimateService s, CancellationToken ct) =>
                ToResult(await s.CreateAsync(req, ct), e => $"/api/clinicos/estimates/{e.Id}"))
            .RequirePermission(EstimateService.Permission);

        g.MapGet("/estimates/{id:guid}", async (Guid id, EstimateService s, CancellationToken ct) =>
                await s.GetAsync(id, ct) is { } e ? Results.Ok(e) : Results.NotFound())
            .RequirePermission(EstimateService.Permission);

        g.MapPut("/estimates/{id:guid}", async (Guid id, UpdateEstimateRequest req, EstimateService s, CancellationToken ct) => ToResult(await s.UpdateAsync(id, req, ct)))
            .RequirePermission(EstimateService.Permission);

        g.MapPost("/estimates/{id:guid}/issue", async (Guid id, EstimateService s, CancellationToken ct) => ToResult(await s.IssueAsync(id, ct)))
            .RequirePermission(EstimateService.Permission);

        g.MapPost("/estimates/{id:guid}/decision", async (Guid id, EstimateDecisionRequest req, EstimateService s, CancellationToken ct) => ToResult(await s.DecideAsync(id, req, ct)))
            .RequirePermission(EstimateService.Permission);

        g.MapPost("/estimates/{id:guid}/invoice", async (Guid id, EstimateService s, CancellationToken ct) => ToResult(await s.ConvertAsync(id, ct)))
            .RequirePermission(EstimateService.Permission);

        g.MapGet("/estimates/{id:guid}/pdf", async (Guid id, ClinicDocuments docs, CancellationToken ct) => Pdf(await docs.EstimateAsync(id, ct)))
            .RequirePermission(EstimateService.Permission);

        // Printed documents (first print is the archived original; later prints are marked as copies)
        g.MapGet("/invoices/{id:guid}/pdf", async (Guid id, ClinicDocuments docs, CancellationToken ct) => Pdf(await docs.InvoiceAsync(id, ct)))
            .RequirePermission(BillingService.Permission);

        g.MapGet("/invoices/{id:guid}/payments/{paymentId:guid}/receipt.pdf", async (Guid id, Guid paymentId, ClinicDocuments docs, CancellationToken ct) =>
                Pdf(await docs.ReceiptAsync(id, paymentId, ct)))
            .RequirePermission(BillingService.Permission);

        g.MapGet("/encounters/{id:guid}/summary.pdf", async (Guid id, ClaimsPrincipal user, ClinicDocuments docs, CancellationToken ct) =>
                Pdf(await docs.VisitSummaryAsync(id, user, ct)))
            .RequirePermission(PatientService.ReadPermission);

        // Reports
        g.MapGet("/reports/cash", async (DateOnly? day, ClinicReports reports, CancellationToken ct) => TypedResults.Ok(await reports.CashDayAsync(day, ct)))
            .RequirePermission(BillingService.Permission);

        g.MapGet("/reports/accounts.csv", async (DateOnly? from, DateOnly? to, ClinicReports reports, CancellationToken ct) =>
                await reports.AccountsCsvAsync(from, to, ct) is { } csv
                    ? Results.File(System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(csv)).ToArray(), "text/csv; charset=utf-8", "accounts.csv")
                    : Results.ValidationProblem(new Dictionary<string, string[]> { ["period"] = ["Choose a period of at most one year."] }))
            .RequirePermission(ClinicReports.Permission);

        g.MapGet("/reports/analytics", async (DateOnly? from, DateOnly? to, ClinicAnalyticsService analytics, CancellationToken ct) => ToResult(await analytics.GetAsync(from, to, ct)))
            .RequirePermission(ClinicReports.Permission);

        g.MapGet("/reports/summary", async (DateOnly? from, DateOnly? to, ClinicReports reports, CancellationToken ct) => ToResult(await reports.SummaryAsync(from, to, ct)))
            .RequirePermission(ClinicReports.Permission);
    }

    private static IResult Pdf(ClinicResult<GeneratedPdf> r) =>
        r.Value is { } pdf
            ? new PdfFileResult(pdf)
            : ToResult(r);

    private sealed class PdfFileResult(GeneratedPdf pdf) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers["X-Document-Copy"] = pdf.Original ? "original" : "duplicate";
            httpContext.Response.Headers.CacheControl = "no-store";
            return Results.File(pdf.Bytes, "application/pdf", pdf.FileName).ExecuteAsync(httpContext);
        }
    }

    private static IResult ToResult<T>(ClinicResult<T> r, Func<T, string>? createdAt = null)
    {
        if (r.Value is { } value)
        {
            return createdAt is null ? Results.Ok(value) : Results.Created(createdAt(value), value);
        }

        var status = r.Code switch
        {
            ClinicProblems.NotFound => StatusCodes.Status404NotFound,
            ClinicProblems.Forbidden => StatusCodes.Status403Forbidden,
            ClinicProblems.ReauthenticationRequired => StatusCodes.Status401Unauthorized,
            ClinicProblems.Validation or ClinicProblems.SignatureMeaningRequired => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status409Conflict,
        };
        var extensions = new Dictionary<string, object?> { ["code"] = r.Code };
        if (r.Extra is not null)
        {
            extensions["candidates"] = r.Extra;
        }

        return Results.Problem(title: r.Problem, statusCode: status, extensions: extensions);
    }
}
