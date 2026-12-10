using System.Globalization;
using System.Security.Claims;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Tenancy.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using HealthOS.Platform.Documents;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

/// <summary>What to share; <paramref name="LinkBase"/> is the clinic's public feedback address (for feedback requests).</summary>
public sealed record ShareRequest(string? Kind, Guid Id, string? LinkBase = null);

/// <summary>A WhatsApp "click to chat" link with the message filled in; the member's own WhatsApp sends it.</summary>
public sealed record ShareLink(string Channel, string Url, string Text, string PhoneMasked);

public sealed record UpiRequest(string Link, string QrPngBase64, long AmountMinor, string Currency, string PayeeUpiId, string PayeeName, string Note);

/// <summary>
/// Sharing with the patient through the clinic's own WhatsApp: HealthOS builds a short message and a wa.me link to the
/// patient's number; nothing is sent by HealthOS and no provider is involved. Only for patients whose consent to be contacted
/// is recorded. Messages carry no clinical details (documents such as a prescription PDF are attached by the member in
/// WhatsApp). Every share is audited with the kind and record id, never the text. UPI payment requests carry the exact balance
/// and the invoice number; HealthOS is not told when a payment is made, so payments are still recorded by the clinic.
/// </summary>
public sealed class ShareService(
    ClinicDbContext db, PatientService patients, BillingService billing, EstimateService estimates, IBrandProfileProvider brand, ISettingsReader settings,
    IPermissionEvaluator permissions, FeedbackService feedback)
{
    public const string UpiIdSetting = "clinicos.billing.upiId";
    public const string UpiNameSetting = "clinicos.billing.upiPayeeName";

    public async Task<ClinicResult<UpiRequest>> UpiAsync(Guid invoiceId, CancellationToken ct)
    {
        if (await billing.GetAsync(invoiceId, ct).ConfigureAwait(false) is not { } inv)
        {
            return ClinicResult<UpiRequest>.NotFound("Invoice");
        }

        return await UpiForAsync(inv, ct).ConfigureAwait(false);
    }

    public async Task<ClinicResult<ShareLink>> WhatsAppAsync(Guid patientId, ShareRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        var kind = req.Kind ?? "";
        var permission = kind switch
        {
            "appointment" => SchedulingService.AppointmentsPermission,
            "invoice" or "estimate" => BillingService.Permission,
            "prescription" => PatientService.ReadPermission,
            "followup" => ClinicalService.FollowUpPermission,
            "recall" => SchedulingService.AppointmentsPermission,
            "feedback" => SchedulingService.AppointmentsPermission,
            _ => null,
        };
        if (permission is null)
        {
            return ClinicResult<ShareLink>.Invalid("Share an appointment, invoice, estimate, prescription, follow-up, recall or feedback request.");
        }

        if (!(await permissions.EvaluateAsync(user, permission, ct).ConfigureAwait(false)).Granted)
        {
            return ClinicResult<ShareLink>.Fail(ClinicProblems.Forbidden, "You may not share this kind of record.");
        }

        if (await patients.OpenAsync(patientId, "share-whatsapp", ct).ConfigureAwait(false) is not { } patient)
        {
            return ClinicResult<ShareLink>.NotFound("Patient");
        }

        if (WhatsAppNumber(patient.Phone) is not { } number)
        {
            return ClinicResult<ShareLink>.Fail(ClinicProblems.Conflict, "The patient has no mobile number on record. Add one to the patient's details first.");
        }

        if (!await patients.HasConsentAsync(patientId, ConsentKinds.Communication, ct).ConfigureAwait(false))
        {
            return ClinicResult<ShareLink>.Fail(ClinicProblems.Conflict, "The patient has not agreed to be contacted. Record their consent to communication first.");
        }

        var (profile, _) = await brand.GetAsync(ct).ConfigureAwait(false);
        var zone = TimeZoneInfo.TryFindSystemTimeZoneById(profile.TimeZone, out var z) ? z : TimeZoneInfo.Utc;
        var clinic = profile.DisplayName;
        var call = string.IsNullOrWhiteSpace(profile.Phone) ? "" : $" Call us on {profile.Phone} if you have any questions.";
        var hello = $"Hello {patient.GivenName},";
        var records = await PatientGroups.IdsAsync(db, patientId, ct).ConfigureAwait(false);
        string text;
        switch (kind)
        {
            case "appointment":
                var appt = await (from a in db.Appointments.AsNoTracking()
                                  join p in db.Practitioners on a.PractitionerId equals p.Id
                                  where a.Id == req.Id && records.Contains(a.PatientId)
                                  select new { a.StartsAt, a.Status, p.DisplayName }).SingleOrDefaultAsync(ct).ConfigureAwait(false);
                if (appt is null)
                {
                    return ClinicResult<ShareLink>.NotFound("Appointment");
                }

                if (appt.Status != "booked")
                {
                    return ClinicResult<ShareLink>.Fail(ClinicProblems.Conflict, "Only upcoming appointments can be shared.");
                }

                var local = TimeZoneInfo.ConvertTime(appt.StartsAt, zone);
                text = $"{hello} your appointment at {clinic} is on {local.ToString("ddd d MMM yyyy", CultureInfo.InvariantCulture)} at {local.ToString("h:mm tt", CultureInfo.InvariantCulture)} with {appt.DisplayName}.{call}";
                break;

            case "invoice":
                if (await billing.GetAsync(req.Id, ct).ConfigureAwait(false) is not { } inv || !records.Contains(inv.PatientId))
                {
                    return ClinicResult<ShareLink>.NotFound("Invoice");
                }

                if (inv.Status != "issued")
                {
                    return ClinicResult<ShareLink>.Fail(ClinicProblems.Conflict, "Only issued invoices can be shared.");
                }

                text = $"{hello} your invoice {inv.Number} from {clinic} is for {Money.Format(inv.TotalMinor, inv.Currency)}.";
                if (inv.BalanceMinor > 0)
                {
                    text += $" Balance due: {Money.Format(inv.BalanceMinor, inv.Currency)}.";
                    if ((await UpiForAsync(inv, ct).ConfigureAwait(false)).Value is { } upi)
                    {
                        text += $" Pay by UPI to {upi.PayeeUpiId} (note: {inv.Number}) or tap: {upi.Link}";
                    }
                }
                else
                {
                    text += " Thank you, it is fully paid.";
                }

                text += call;
                break;

            case "estimate":
                if (await estimates.GetAsync(req.Id, ct).ConfigureAwait(false) is not { } est || !records.Contains(est.PatientId))
                {
                    return ClinicResult<ShareLink>.NotFound("Estimate");
                }

                if (est.Status == "draft")
                {
                    return ClinicResult<ShareLink>.Fail(ClinicProblems.Conflict, "Issue the estimate before sharing it.");
                }

                text = $"{hello} your treatment estimate {est.Number} from {clinic} comes to {Money.Format(est.TotalMinor, est.Currency)} and is valid until {est.ValidUntil.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}.{call}";
                break;

            case "followup":
                // The task's own wording may be clinical; the message only says a follow-up visit is due.
                var due = await db.FollowUps.AsNoTracking().Where(f => f.Id == req.Id && records.Contains(f.PatientId)).Select(f => new { f.DueOn, f.Status }).SingleOrDefaultAsync(ct).ConfigureAwait(false);
                if (due is null)
                {
                    return ClinicResult<ShareLink>.NotFound("Follow-up");
                }

                if (due.Status != "open")
                {
                    return ClinicResult<ShareLink>.Fail(ClinicProblems.Conflict, "This follow-up is already completed.");
                }

                text = $"{hello} this is a reminder from {clinic}: your follow-up visit is due on {due.DueOn.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}. Reply here or call us to choose a time.{call}";
                break;

            case "recall":
                // Patients not seen for a while: the id is the patient's own; the message names only the clinic and when they last came.
                var last = await db.Encounters.AsNoTracking().Where(e => records.Contains(e.PatientId)).MaxAsync(e => (DateTimeOffset?)e.StartedAt, ct).ConfigureAwait(false);
                if (req.Id != patientId || last is null)
                {
                    return ClinicResult<ShareLink>.NotFound("Visit");
                }

                text = $"{hello} it has been a while since your last visit to {clinic} ({TimeZoneInfo.ConvertTime(last.Value, zone).ToString("MMMM yyyy", CultureInfo.InvariantCulture)}). A regular check-up keeps small problems small. Reply here or call us to book a time.{call}";
                break;

            case "feedback":
                if (req.LinkBase is not { Length: > 10 and <= 200 } linkBase || !Uri.TryCreate(linkBase, UriKind.Absolute, out var lb) || lb.Scheme is not ("https" or "http"))
                {
                    return ClinicResult<ShareLink>.Invalid("The feedback page address is missing.");
                }

                if (!await db.Encounters.AsNoTracking().AnyAsync(e => records.Contains(e.PatientId), ct).ConfigureAwait(false))
                {
                    return ClinicResult<ShareLink>.Fail(ClinicProblems.Conflict, "Ask for feedback after the patient's visit.");
                }

                var (token, doctor) = await feedback.CreateAsync(patientId, records, ct).ConfigureAwait(false);
                text = $"{hello} thank you for visiting {clinic}{(doctor is null ? "" : $" and seeing {doctor}")}. How was your visit? It takes 30 seconds: {linkBase.TrimEnd('/')}/{token}";
                break;

            default:
                var rx = await db.Prescriptions.AsNoTracking().SingleOrDefaultAsync(p => p.Id == req.Id && records.Contains(p.PatientId), ct).ConfigureAwait(false);
                if (rx is null)
                {
                    return ClinicResult<ShareLink>.NotFound("Prescription");
                }

                if (rx.Status != "signed")
                {
                    return ClinicResult<ShareLink>.Fail(ClinicProblems.Conflict, "Only signed prescriptions can be shared.");
                }

                text = $"{hello} your prescription {rx.Number} from {clinic} is attached. Please follow your doctor's instructions.{call}";
                break;
        }

        await db.AppendAuditAsync(new AuditRecord("clinicos.share.whatsapp", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["kind"] = kind, ["subjectId"] = req.Id }), ct).ConfigureAwait(false);
        return ClinicResult<ShareLink>.Ok(new ShareLink("whatsapp", $"https://wa.me/{number}?text={Uri.EscapeDataString(text)}", text, Mask(number)));
    }

    /// <summary>An Indian mobile number in WhatsApp's international form (91 + 10 digits), or null when the number is not one.</summary>
    public static string? WhatsAppNumber(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone))
        {
            return null;
        }

        var digits = new string(phone.Where(char.IsAsciiDigit).ToArray());
        if (digits.Length == 11 && digits[0] == '0')
        {
            digits = digits[1..];
        }

        if (digits.Length == 10)
        {
            digits = "91" + digits;
        }

        return digits.Length == 12 && digits.StartsWith("91", StringComparison.Ordinal) && digits[2] is >= '6' and <= '9' ? digits : null;
    }

    private static string Mask(string number) => new string('•', number.Length - 4) + number[^4..];

    private async Task<ClinicResult<UpiRequest>> UpiForAsync(InvoiceDto inv, CancellationToken ct)
    {
        if (inv.Status != "issued" || inv.BalanceMinor <= 0)
        {
            return ClinicResult<UpiRequest>.Fail(ClinicProblems.Conflict, "Nothing is due on this invoice.");
        }

        if (inv.Currency != "INR")
        {
            return ClinicResult<UpiRequest>.Fail(ClinicProblems.Conflict, "UPI payments are in Indian rupees only.");
        }

        var vpa = (await settings.GetAsync(UpiIdSetting, null, ct).ConfigureAwait(false)).Value.GetString()?.Trim();
        if (!PaymentQr.IsValidUpiId(vpa))
        {
            return ClinicResult<UpiRequest>.Fail(ClinicProblems.Conflict, "Set the clinic's UPI ID (clinicos.billing.upiId) in Configuration to ask for UPI payments.");
        }

        var name = (await settings.GetAsync(UpiNameSetting, null, ct).ConfigureAwait(false)).Value.GetString()?.Trim();
        if (string.IsNullOrEmpty(name))
        {
            name = (await brand.GetAsync(ct).ConfigureAwait(false)).Profile.DisplayName;
        }

        var link = PaymentQr.UpiLink(vpa!, name, inv.BalanceMinor, inv.Number);
        return ClinicResult<UpiRequest>.Ok(new UpiRequest(link, Convert.ToBase64String(PaymentQr.Png(link)), inv.BalanceMinor, inv.Currency, vpa!, name, inv.Number));
    }
}
