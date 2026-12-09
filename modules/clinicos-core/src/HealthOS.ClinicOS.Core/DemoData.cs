using System.Security.Claims;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace HealthOS.ClinicOS.Core;

/// <summary>profile: "general", "dental" or "eye" (which example price list, notes and specialty to use).</summary>
public sealed record DemoSeedRequest(string? Profile);

public sealed record DemoSeedResult(
    int Practitioners, int PriceItems, int Patients, int Appointments, int Encounters, int Invoices, int Estimates, int FollowUps,
    IReadOnlyList<Guid> PatientIds, IReadOnlyList<string> Skipped, int BookingRequests = 0);

/// <summary>
/// Fills an empty clinic with invented (synthetic) patients and a realistic week, so staff can try the system before go-live
/// and demos never need real data. Everything goes through the same services as the screens, as the signed-in member, so
/// every rule and audit entry applies. It never signs notes or prescriptions: drafts are left for a clinician to sign.
/// Refused unless <c>ClinicOS:DemoData:Enabled</c> is true for this deployment and the clinic has no patients yet.
/// </summary>
public sealed class DemoDataService(
    ClinicDbContext db, IConfiguration configuration, PatientService patients, SchedulingService scheduling, WorkingHoursService hours,
    ClinicalService clinical, BillingService billing, EstimateService estimates, PrescriptionService prescriptions,
    IRequestContext ctx, TimeProvider clock)
{
    public const string Permission = "clinicos.demo.seed";
    public const string EnabledSetting = "ClinicOS:DemoData:Enabled";

    // Invented names and details. Emails use the reserved example.com domain; no phone numbers, so nothing can reach a real person.
    private static readonly (string Given, string Family, string Sex, int Year, int Month, int Day)[] People =
    [
        ("Aarav", "Sharma", "male", 1988, 3, 14), ("Diya", "Patel", "female", 1992, 7, 2), ("Vihaan", "Reddy", "male", 1975, 11, 23),
        ("Ananya", "Iyer", "female", 2001, 1, 9), ("Kabir", "Singh", "male", 1966, 5, 30), ("Meera", "Nair", "female", 1983, 9, 17),
        ("Arjun", "Gupta", "male", 1995, 12, 5), ("Ishita", "Banerjee", "female", 1979, 4, 21), ("Rohan", "Mehta", "male", 2010, 8, 11),
        ("Saanvi", "Joshi", "female", 2014, 2, 27), ("Aditya", "Kulkarni", "male", 1958, 6, 8), ("Kavya", "Menon", "female", 1990, 10, 19),
        ("Vivaan", "Chopra", "male", 1986, 1, 31), ("Priya", "Deshpande", "female", 1972, 3, 3), ("Reyansh", "Bose", "male", 2005, 7, 24),
        ("Tara", "Pillai", "female", 1998, 11, 12), ("Krishna", "Rao", "male", 1969, 9, 6), ("Nisha", "Verma", "female", 1981, 5, 15),
        ("Dev", "Malhotra", "male", 1993, 2, 18), ("Aisha", "Khan", "female", 1987, 12, 28), ("Yash", "Agarwal", "male", 1977, 8, 4),
        ("Pooja", "Saxena", "female", 1964, 4, 10), ("Sai", "Krishnan", "male", 2008, 6, 22), ("Lakshmi", "Subramanian", "female", 1955, 10, 1),
    ];

    private static readonly (string Code, string Name, string Category, long PriceMinor)[] GeneralPrices =
    [
        ("CONSULT", "Consultation", "Consultations", 50000), ("FOLLOWUP", "Follow-up consultation", "Consultations", 30000),
        ("DRESSING", "Wound dressing", "Procedures", 20000), ("ECG", "ECG", "Investigations", 40000),
        ("INJ", "Injection (administration)", "Procedures", 10000), ("NEB", "Nebulisation", "Procedures", 25000),
    ];

    private static readonly (string Code, string Name, string Category, long PriceMinor)[] DentalPrices =
    [
        ("DCONSULT", "Dental consultation", "Consultations", 30000), ("IOPA", "Intraoral X-ray (IOPA)", "Diagnostics", 20000),
        ("SCALING", "Scaling and polishing", "Preventive", 120000), ("FILLING", "Composite filling", "Restorative", 150000),
        ("RCT-MOLAR", "Root canal treatment (molar)", "Endodontics", 600000), ("EXTRACTION", "Extraction (simple)", "Surgery", 80000),
        ("CROWN-PFM", "Porcelain-fused-to-metal crown", "Prosthodontics", 700000),
    ];

    private static readonly (string Code, string Name, string Category, long PriceMinor)[] EyePrices =
    [
        ("ECONSULT", "Comprehensive eye examination", "Consultations", 50000), ("REFRACTION", "Refraction and spectacle prescription", "Optometry", 30000),
        ("IOP", "Tonometry (eye pressure)", "Investigations", 20000), ("BIOMETRY", "Biometry (IOL power calculation)", "Investigations", 150000),
        ("CATARACT", "Cataract surgery (phaco with foldable IOL)", "Surgery", 2500000), ("YAG", "YAG laser capsulotomy", "Laser", 400000),
        ("EFOLLOWUP", "Post-operative review", "Consultations", 0),
    ];

    private static readonly (string Subjective, string Objective, string Assessment, string Plan)[] EyeNotes =
    [
        ("Blurred distance vision, both eyes, for six months.", "VA 6/9 right, 6/12 left; improves with pinhole.", "Myopia with astigmatism (synthetic example).", "Refraction done; spectacles prescribed."),
        ("Difficulty reading small print.", "VA 6/6 both eyes; near vision N10.", "Presbyopia (synthetic example).", "Reading addition prescribed; review in a year."),
        ("Gradual dimming of vision, right eye.", "VA 6/36 right; lens opacity on slit lamp.", "Cataract, right eye (synthetic example).", "Biometry; cataract surgery discussed and estimated."),
    ];

    private static readonly (string Subjective, string Objective, string Assessment, string Plan)[] GeneralNotes =
    [
        ("Sore throat and mild fever for two days.", "Temp 37.9 °C. Pharynx red, no exudate.", "Viral pharyngitis (synthetic example).", "Fluids, rest, review in 3 days if not better."),
        ("Follow-up of blood pressure.", "BP 134/86 mmHg, pulse 78.", "Hypertension, improving (synthetic example).", "Continue current plan; recheck in 4 weeks."),
        ("Cough for one week, no breathlessness.", "Chest clear, SpO2 98%.", "Acute bronchitis (synthetic example).", "Steam inhalation; return if worse."),
    ];

    private static readonly (string Subjective, string Objective, string Assessment, string Plan)[] DentalNotes =
    [
        ("Pain on chewing, lower right, for a week.", "Deep caries 46, tender to percussion.", "Symptomatic pulpitis 46 (synthetic example).", "IOPA taken; root canal treatment planned."),
        ("Routine check-up and cleaning.", "Mild calculus, gums bleed on probing.", "Gingivitis (synthetic example).", "Scaling and polishing; oral hygiene advice."),
        ("Sensitivity to cold, upper left.", "Small cavity 26 occlusal.", "Dentine caries 26 (synthetic example).", "Composite filling next visit."),
    ];

    /// <summary>True when this deployment allows demo data and the clinic is still empty.</summary>
    public async Task<bool> AvailableAsync(CancellationToken ct) =>
        configuration.GetValue<bool>(EnabledSetting) && !await db.Patients.AnyAsync(ct).ConfigureAwait(false);

    public async Task<ClinicResult<DemoSeedResult>> SeedAsync(DemoSeedRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!configuration.GetValue<bool>(EnabledSetting))
        {
            return ClinicResult<DemoSeedResult>.Fail(ClinicProblems.Forbidden, "Demo data is switched off for this deployment.");
        }

        var profile = req.Profile ?? "general";
        if (profile is not ("general" or "dental" or "eye"))
        {
            return ClinicResult<DemoSeedResult>.Invalid("The profile is 'general', 'dental' or 'eye'.");
        }

        if (await db.Patients.AnyAsync(ct).ConfigureAwait(false))
        {
            return ClinicResult<DemoSeedResult>.Fail(ClinicProblems.Conflict, "Demo data can only be added to a clinic with no patients, so it never mixes with real records.");
        }

        var skipped = new List<string>();
        var zone = await hours.ZoneAsync(ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);

        // Practitioners: the members allowed to write notes (the person adding the demo data is one of them if they hold that permission).
        var practitioners = await db.Practitioners.Where(p => p.Active).OrderBy(p => p.CreatedAt).Select(p => p.Id).ToListAsync(ct).ConfigureAwait(false);
        var addedPractitioners = 0;
        if (practitioners.Count == 0)
        {
            foreach (var candidate in (await scheduling.CandidatesAsync(ct).ConfigureAwait(false)).Take(3))
            {
                var added = await scheduling.AddPractitionerAsync(new AddPractitionerRequest(candidate.UserId, profile switch { "dental" => "Dentist", "eye" => "Ophthalmologist", _ => "General practitioner" }, null), ct).ConfigureAwait(false);
                if (added.Value is { } p)
                {
                    practitioners.Add(p.Id);
                    addedPractitioners++;
                }
            }
        }

        if (practitioners.Count == 0)
        {
            return ClinicResult<DemoSeedResult>.Fail(ClinicProblems.Conflict, "No member can be a practitioner. Give a member a role that can write clinical notes, then try again.");
        }

        // Working hours, typical of an Indian clinic: Monday to Saturday, 09:00-13:00 and 17:00-20:00. Existing hours are kept.
        var sessions = Enumerable.Range(1, 6).SelectMany(d => new[] { new SessionDto(d, new TimeOnly(9, 0), new TimeOnly(13, 0)), new SessionDto(d, new TimeOnly(17, 0), new TimeOnly(20, 0)) }).ToList();
        foreach (var id in practitioners)
        {
            if (!await db.PractitionerSessions.AnyAsync(s => s.PractitionerId == id, ct).ConfigureAwait(false))
            {
                await hours.SetSessionsAsync(id, new SetSessionsRequest(sessions), ct).ConfigureAwait(false);
            }
        }

        // Example price list, only when the clinic has none yet.
        var priceItems = 0;
        if (!await db.PriceItems.AnyAsync(ct).ConfigureAwait(false))
        {
            foreach (var (code, name, category, price) in profile switch { "dental" => DentalPrices, "eye" => EyePrices, _ => GeneralPrices })
            {
                if ((await estimates.SavePriceItemAsync(null, new PriceItemRequest(code, name, category, price, true), ct).ConfigureAwait(false)).Value is not null)
                {
                    priceItems++;
                }
            }
        }

        var prices = await estimates.PriceListAsync(false, ct).ConfigureAwait(false);

        // Patients with consent to treatment and data processing; every other one has agreed to reminders.
        var patientIds = new List<Guid>();
        for (var i = 0; i < People.Length; i++)
        {
            var (given, family, sex, y, m, d) = People[i];
            var registered = await patients.RegisterAsync(new RegisterPatientRequest(given, family, new DateOnly(y, m, d), sex, null,
                $"{given}.{family}@example.com".ToLowerInvariant(), null), ct).ConfigureAwait(false);
            if (registered.Value is not { } p)
            {
                skipped.Add($"Patient {i + 1}: {registered.Problem}");
                continue;
            }

            patientIds.Add(p.Id);
            await patients.GrantConsentAsync(p.Id, new GrantConsentRequest(ConsentKinds.Treatment, "Demo data"), ct).ConfigureAwait(false);
            await patients.GrantConsentAsync(p.Id, new GrantConsentRequest(ConsentKinds.DataProcessing, "Demo data"), ct).ConfigureAwait(false);
            if (i % 2 == 0)
            {
                await patients.GrantConsentAsync(p.Id, new GrantConsentRequest(ConsentKinds.Communication, "Demo data"), ct).ConfigureAwait(false);
            }
        }

        if (patientIds.Count < 8)
        {
            return ClinicResult<DemoSeedResult>.Fail(ClinicProblems.Conflict, "The demo patients could not be registered: " + string.Join(" ", skipped));
        }

        // A likely duplicate, to practise merging (same person, typed differently at the front desk).
        var duplicate = await patients.RegisterAsync(new RegisterPatientRequest("Arav", "Sharma", new DateOnly(1988, 3, 14), "male", null, null,
            "Demo data: a likely duplicate of the first patient, to practise merging."), ct).ConfigureAwait(false);
        if (duplicate.Value is { } dup)
        {
            await patients.GrantConsentAsync(dup.Id, new GrantConsentRequest(ConsentKinds.Treatment, "Demo data"), ct).ConfigureAwait(false);
        }

        await prescriptions.AddAllergyAsync(patientIds[2], new AllergyRequest("Penicillin", "Rash", "moderate"), ct).ConfigureAwait(false);
        await prescriptions.AddAllergyAsync(patientIds[5], new AllergyRequest("Ibuprofen", "Breathlessness", "severe"), ct).ConfigureAwait(false);

        // Today's list and the rest of the week. Slots already past today are treated as seen (or a no-show).
        var appointments = 0;
        var encounters = 0;
        var invoices = 0;
        var slots = new[] { new TimeOnly(9, 30), new TimeOnly(10, 0), new TimeOnly(10, 30), new TimeOnly(11, 30), new TimeOnly(12, 0), new TimeOnly(17, 30), new TimeOnly(18, 0), new TimeOnly(18, 30), new TimeOnly(19, 0) };
        var notes = profile switch { "dental" => DentalNotes, "eye" => EyeNotes, _ => GeneralNotes };
        var consult = prices.FirstOrDefault(p => p.Code is "CONSULT" or "DCONSULT" or "ECONSULT") ?? prices.FirstOrDefault();
        var next = 0;
        Guid NextPatient() => patientIds[next++ % patientIds.Count];
        var days = Enumerable.Range(0, 8).Select(today.AddDays).Where(d => WorkingHoursService.IsoWeekday(d) <= 6).Take(5).ToList();
        foreach (var day in days)
        {
            foreach (var (practitioner, index) in practitioners.Select((p, i) => (p, i)))
            {
                var daySlots = day == today ? slots : slots.Where((_, i) => (i + index + day.DayNumber) % 3 == 0).ToArray();
                foreach (var slot in daySlots)
                {
                    var local = day.ToDateTime(slot);
                    var startsAt = new DateTimeOffset(local, zone.GetUtcOffset(local));
                    if (startsAt < now.AddHours(-11))
                    {
                        continue;
                    }

                    var reason = profile switch
                    {
                        "dental" => appointments % 3 == 0 ? "Toothache" : appointments % 3 == 1 ? "Check-up and cleaning" : "Filling",
                        "eye" => appointments % 3 == 0 ? "Blurred vision" : appointments % 3 == 1 ? "Spectacle check" : "Post-operative review",
                        _ => appointments % 3 == 0 ? "Fever" : appointments % 3 == 1 ? "BP review" : "Cough",
                    };
                    var booked = await scheduling.BookAsync(new BookAppointmentRequest(NextPatient(), practitioner, startsAt, 30, reason), ct).ConfigureAwait(false);
                    if (booked.Value is not { } appt)
                    {
                        skipped.Add($"Appointment {day:yyyy-MM-dd} {slot:HH:mm}: {booked.Problem}");
                        continue;
                    }

                    appointments++;
                    if (startsAt > now)
                    {
                        continue;
                    }

                    // Past slots today: most were seen (draft note, paid or part-paid invoice); one did not come; one is still waiting.
                    var seenIndex = appointments % 5;
                    if (seenIndex == 4)
                    {
                        await scheduling.ChangeStatusAsync(appt.Id, "no-show", null, ct).ConfigureAwait(false);
                        continue;
                    }

                    await scheduling.ChangeStatusAsync(appt.Id, "check-in", null, ct).ConfigureAwait(false);
                    if (seenIndex == 3)
                    {
                        continue;
                    }

                    var started = await clinical.StartAsync(new StartEncounterRequest(appt.Id, null, null), user, ct).ConfigureAwait(false);
                    if (started.Value is not { } encounter)
                    {
                        skipped.Add($"Encounter: {started.Problem}");
                        continue;
                    }

                    encounters++;
                    var n = notes[encounters % notes.Length];
                    await clinical.SaveNoteAsync(encounter.Id, new NoteRequest(n.Subjective, n.Objective, n.Assessment, n.Plan), user, ct).ConfigureAwait(false);
                    if (consult is null)
                    {
                        continue;
                    }

                    var invoice = await billing.CreateAsync(new CreateInvoiceRequest(appt.PatientId, encounter.Id, [new InvoiceLineRequest(null, 1, null, consult.Id)]), user, ct).ConfigureAwait(false);
                    if (invoice.Value is not { } inv || (await billing.IssueAsync(inv.Id, ct).ConfigureAwait(false)).Value is not { } issued)
                    {
                        skipped.Add($"Invoice: {invoice.Problem}");
                        continue;
                    }

                    invoices++;
                    var amount = seenIndex == 2 ? issued.BalanceMinor / 2 : issued.BalanceMinor;
                    if (amount > 0)
                    {
                        await billing.PayAsync(inv.Id, new PaymentRequest(amount, seenIndex == 1 ? "upi" : "cash", null), ct).ConfigureAwait(false);
                    }
                }
            }
        }

        // An issued treatment estimate waiting for the patient's decision.
        var estimateCount = 0;
        var planned = profile switch
        {
            "dental" => prices.Where(p => p.Code is "RCT-MOLAR" or "CROWN-PFM" or "IOPA").ToList(),
            "eye" => prices.Where(p => p.Code is "BIOMETRY" or "CATARACT").ToList(),
            _ => prices.Where(p => p.Code is "ECG" or "FOLLOWUP").ToList(),
        };
        if (planned.Count > 0)
        {
            var est = await estimates.CreateAsync(new CreateEstimateRequest(patientIds[0], null,
                planned.Select(p => new EstimateLineRequest(p.Id, null, profile == "dental" && p.Code != "IOPA" ? 46 : null, 1, null)).ToList(), null,
                "Demo data: example treatment estimate."), ct).ConfigureAwait(false);
            if (est.Value is { } e && (await estimates.IssueAsync(e.Id, ct).ConfigureAwait(false)).Value is not null)
            {
                estimateCount++;
            }
        }

        // Follow-ups for the coming weeks.
        var followUps = 0;
        foreach (var (patient, days2, text) in new[] { (patientIds[1], 7, "Phone to check how the patient is doing."), (patientIds[3], 14, "Review test results with the patient."), (patientIds[6], 28, "Remind the patient to book a review visit.") })
        {
            if ((await clinical.CreateFollowUpAsync(new CreateFollowUpRequest(patient, null, text, today.AddDays(days2), null), ct).ConfigureAwait(false)).Value is not null)
            {
                followUps++;
            }
        }

        // Two online booking requests waiting for the front desk (as if made on the clinic's booking page), two days ahead,
        // at times the demo appointments leave free.
        var bookingRequests = 0;
        if (practitioners.Count > 0)
        {
            var inTwoDays = today.AddDays(2);
            foreach (var (name, phone, at, why) in new[] { ("Kiran Synthetic", "919876500011", new TimeOnly(11, 0), "Toothache"), ("Neha Synthetic", "919876500012", new TimeOnly(19, 30), "Check-up") })
            {
                var local = inTwoDays.ToDateTime(at);
                db.Set<BookingRequest>().Add(new BookingRequest
                {
                    Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, Reference = $"B-DEMO{bookingRequests + 1:00}", PractitionerId = practitioners[0],
                    StartsAt = new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime(), Minutes = 30, Name = name, Phone = phone,
                    Reason = why + " (demo data)", CreatedAt = now,
                });
                bookingRequests++;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        var result = new DemoSeedResult(addedPractitioners, priceItems, patientIds.Count + (duplicate.Value is null ? 0 : 1), appointments, encounters, invoices,
            estimateCount, followUps, patientIds, skipped, bookingRequests);
        await db.AppendAuditAsync(new AuditRecord("clinicos.demo.seeded", "tenant", ctx.TenantId!.Value.ToString(),
            Details: new Dictionary<string, object?>
            {
                ["profile"] = profile, ["patients"] = result.Patients, ["appointments"] = appointments, ["encounters"] = encounters, ["invoices"] = invoices, ["bookingRequests"] = bookingRequests, ["skipped"] = skipped.Count,
            }), ct).ConfigureAwait(false);
        return ClinicResult<DemoSeedResult>.Ok(result);
    }
}
