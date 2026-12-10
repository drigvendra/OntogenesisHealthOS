namespace HealthOS.ClinicOS.Core.Contracts;

public static class ClinicProblems
{
    public const string NotFound = "NOT_FOUND";
    public const string Validation = "VALIDATION";
    public const string Conflict = "CONFLICT";
    public const string Forbidden = "FORBIDDEN";
    public const string PossibleDuplicate = "POSSIBLE_DUPLICATE";
    public const string ConsentRequired = "CONSENT_REQUIRED";
    public const string DoubleBooked = "DOUBLE_BOOKED";
    public const string OutsideHours = "OUTSIDE_HOURS";
    public const string PatientMerged = "PATIENT_MERGED";
    public const string ReauthenticationRequired = "REAUTH_REQUIRED";
    public const string SignatureMeaningRequired = "SIGNATURE_MEANING_REQUIRED";
    public const string AllergiesNotReviewed = "ALLERGIES_NOT_REVIEWED";
}

public static class ConsentKinds
{
    public const string Treatment = "treatment";
    public const string DataProcessing = "data-processing";
    public const string Communication = "communication";
    public static readonly IReadOnlyList<string> All = [Treatment, DataProcessing, Communication];
}

public sealed record PatientSummary(Guid Id, string Mrn, string GivenName, string FamilyName, DateOnly DateOfBirth, string Sex);

public sealed record DuplicateCandidate(Guid Id, string Mrn, string GivenName, string FamilyName, DateOnly DateOfBirth, IReadOnlyList<string> Reasons);

public sealed record ConsentDto(Guid Id, string Kind, string Status, DateTimeOffset GrantedAt, string? GrantedByName, DateTimeOffset? WithdrawnAt, string? Note);

public sealed record AllergyDto(Guid Id, string Substance, string? Reaction, string Severity, string Status, DateTimeOffset RecordedAt, string? RecordedByName, string? ErrorReason);

public sealed record PatientDto(
    Guid Id, string Mrn, string GivenName, string FamilyName, DateOnly DateOfBirth, string Sex, string? Phone, string? Email,
    DateTimeOffset CreatedAt, IReadOnlyList<ConsentDto> Consents, IReadOnlyList<AllergyDto> Allergies,
    Guid? MergedIntoId = null, string? MergedIntoMrn = null, IReadOnlyList<MergedRecordRef>? MergedRecords = null, DateTimeOffset? PhotoUpdatedAt = null);

/// <summary>A duplicate record merged into this one: its history is shown with this record; the merge can be undone.</summary>
public sealed record MergedRecordRef(Guid MergeId, Guid PatientId, string Mrn, string Name, DateTimeOffset MergedAt, string Reason);

public sealed record PrescriptionItemDto(string Medicine, string Dose, string Frequency, string? Timing, string Duration, string? Quantity, string? Instructions);

public sealed record PrescriptionDto(
    Guid Id, string Number, Guid EncounterId, Guid PatientId, string Status, IReadOnlyList<PrescriptionItemDto> Items, string? Advice,
    DateTimeOffset UpdatedAt, DateTimeOffset? SignedAt, string? SignedByName, string? SignatureMeaning, bool AllergiesReviewed, string? SignatureSha256,
    DateTimeOffset? VoidedAt, string? VoidReason);

public sealed record PrescriptionTemplateDto(Guid Id, string Name, IReadOnlyList<PrescriptionItemDto> Items, string? Advice);

public sealed record EncounterSummary(Guid Id, DateTimeOffset StartedAt, string PractitionerName, string Status, string? NoteStatus);

public sealed record InvoiceSummary(Guid Id, string Number, Guid PatientId, string PatientName, string Mrn, string Currency, string Status,
    long TotalMinor, long PaidMinor, long BalanceMinor, DateTimeOffset CreatedAt);

public sealed record PatientChartDto(
    PatientDto Patient, IReadOnlyList<AppointmentDto> Appointments, IReadOnlyList<EncounterSummary> Encounters,
    IReadOnlyList<FollowUpDto> FollowUps, IReadOnlyList<InvoiceSummary> Invoices, IReadOnlyList<EstimateSummary> Estimates);

public sealed record PractitionerDto(Guid Id, Guid UserId, string DisplayName, string Specialty, string? RegistrationNumber, bool Active);

public sealed record PersonDto(Guid UserId, string? DisplayName);

public sealed record AppointmentDto(
    Guid Id, Guid PatientId, string PatientName, string Mrn, Guid PractitionerId, string PractitionerName,
    DateTimeOffset StartsAt, DateTimeOffset EndsAt, string? Reason, string Status, string? StatusReason, Guid? EncounterId);

public sealed record NoteDto(
    Guid Id, int Version, Guid? AmendsNoteId, string? AmendmentReason, string Subjective, string Objective, string Assessment, string Plan,
    string Status, Guid AuthorUserId, string? AuthorName, DateTimeOffset UpdatedAt, DateTimeOffset? SignedAt, Guid? SignedBy, string? SignedByName,
    string? SignatureMeaning, string? ContentSha256, string? SignatureSha256, bool Superseded);

public sealed record FollowUpDto(
    Guid Id, Guid PatientId, string PatientName, Guid? EncounterId, string Description, DateOnly DueOn, Guid? AssignedTo, string? AssignedToName,
    string Status, bool Overdue, DateTimeOffset? CompletedAt, string? Outcome);

public sealed record EncounterDto(
    Guid Id, Guid PatientId, string PatientName, string Mrn, Guid? AppointmentId, Guid PractitionerId, string PractitionerName, Guid PractitionerUserId,
    DateTimeOffset StartedAt, string Status, DateTimeOffset? ClosedAt, IReadOnlyList<NoteDto> Notes, IReadOnlyList<FollowUpDto> FollowUps,
    IReadOnlyList<PrescriptionDto> Prescriptions, IReadOnlyList<AllergyDto> Allergies);

/// <summary>An invoice line: gross amount, discount, taxable value, tax at the line's rate (basis points: 1800 = 18%).</summary>
public sealed record InvoiceLineDto(
    Guid Id, string Description, int Quantity, long UnitPriceMinor, long AmountMinor, long DiscountMinor = 0, string? DiscountReason = null,
    int TaxRateBp = 0, long TaxMinor = 0, string? SacCode = null, long TaxableMinor = 0, long TotalMinor = 0, long CreditedTaxableMinor = 0);

public sealed record CreditNoteDto(
    Guid Id, string Number, string Reason, long TaxableMinor, long TaxMinor, long TotalMinor, long RefundMinor, string? RefundMethod,
    DateTimeOffset CreatedAt, string? CreatedByName);

public sealed record PaymentDto(Guid Id, string ReceiptNumber, long AmountMinor, string Method, string? Reference, DateTimeOffset ReceivedAt, string? ReceivedByName);

public sealed record InvoiceDto(
    Guid Id, string Number, Guid PatientId, string PatientName, string Mrn, Guid? EncounterId, string Currency, string Status,
    long TotalMinor, long PaidMinor, long BalanceMinor, DateTimeOffset CreatedAt, DateTimeOffset? IssuedAt, DateTimeOffset? VoidedAt, string? VoidReason,
    IReadOnlyList<InvoiceLineDto> Lines, IReadOnlyList<PaymentDto> Payments,
    string TaxMode = "none", bool InterState = false, long GrossMinor = 0, long DiscountMinor = 0, long TaxableMinor = 0, long TaxMinor = 0,
    long CreditedMinor = 0, long RefundedMinor = 0, IReadOnlyList<CreditNoteDto>? CreditNotes = null);

public sealed record ReceiptDto(
    Guid PaymentId, string ReceiptNumber, string InvoiceNumber, string PatientName, string Mrn, string Currency, long AmountMinor, string Method, string? Reference,
    DateTimeOffset ReceivedAt, string? ReceivedByName, long InvoiceTotalMinor, long BalanceAfterMinor, IReadOnlyList<InvoiceLineDto> Lines);

public sealed record ClinicSummaryDto(
    DateOnly From, DateOnly To, int NewPatients, int Appointments, int Completed, int Cancelled, int NoShows, int Encounters,
    int UnsignedNotesOlderThan24Hours, int OpenFollowUps, int OverdueFollowUps, string Currency, long InvoicedMinor, long CollectedMinor, long OutstandingMinor);

/// <summary>What the signed-in member may do in ClinicOS (the UI offers only these; each endpoint still checks).</summary>
public sealed record ClinicCapabilities(
    bool ReadPatients, bool Register, bool ManageConsent, bool ManagePractitioners, bool ManageAppointments, bool WriteNotes, bool SignNotes,
    bool ManageFollowUps, bool ManageBilling, bool Reports, bool Prescribe, bool Discount, bool ManageMessages,
    bool ImportPatients = false, bool MergePatients = false, bool DemoData = false);

public sealed record PatientRef(Guid Id, string Mrn, string DisplayName, DateOnly DateOfBirth, string Sex, Guid? MergedIntoId = null);

public sealed record EncounterRef(Guid Id, Guid PatientId, string Status, Guid PractitionerUserId);

/// <summary>A clinic practitioner as printed on documents (name, specialty, registration number).</summary>
public sealed record PractitionerRef(Guid Id, Guid UserId, string DisplayName, string Specialty, string? RegistrationNumber, bool Active);

/// <summary>
/// ClinicOS records for specialty packs (active tenant). Packs keep their own data in their own schema and reach
/// patients and encounters only through this interface.
/// </summary>
public interface IClinicRecords
{
    /// <summary>Opens a patient for the given purpose; the access is written to the audit trail. Null if not found.</summary>
    Task<PatientRef?> OpenPatientAsync(Guid patientId, string purpose, CancellationToken cancellationToken);

    Task<EncounterRef?> GetEncounterAsync(Guid encounterId, CancellationToken cancellationToken);

    /// <summary>True when the patient's consent to treatment is currently recorded.</summary>
    Task<bool> HasTreatmentConsentAsync(Guid patientId, CancellationToken cancellationToken);

    /// <summary>
    /// The patient's own id plus the ids of duplicate records merged into it (their history belongs to this patient).
    /// Specialty packs read records for all of these ids; new records are written to the patient's own id only.
    /// </summary>
    Task<IReadOnlyList<Guid>> PatientRecordIdsAsync(Guid patientId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<Guid>>([patientId]);

    /// <summary>Display names of patients (for lists such as recalls due); identifiers the caller already holds.</summary>
    Task<IReadOnlyDictionary<Guid, PatientRef>> DescribePatientsAsync(IReadOnlyCollection<Guid> patientIds, CancellationToken cancellationToken);

    /// <summary>The member's practitioner profile in this clinic, if they have one (for names and registration numbers on documents).</summary>
    Task<PractitionerRef?> PractitionerForUserAsync(Guid userId, CancellationToken cancellationToken) => Task.FromResult<PractitionerRef?>(null);

    /// <summary>The practitioner's own handwritten signature image (PNG/JPEG) for documents they signed, or null.</summary>
    Task<byte[]?> PractitionerSignatureImageAsync(Guid practitionerId, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
}

/// <summary>Clinic-level preferences the UI needs (from configuration).</summary>
public sealed record ClinicPreferences(string Currency, string PaperSize, int EstimateValidDays, int AppointmentMinutes, string TaxMode = "none");

/// <summary>A day's takings by payment method (in the clinic's time zone).</summary>
public sealed record CashDaySummary(DateOnly Day, string TimeZone, string Currency, IReadOnlyList<CashMethodTotal> Methods, long ReceivedMinor, long RefundedMinor,
    long NetMinor, int Receipts, int CreditNotes);

public sealed record CashMethodTotal(string Method, long ReceivedMinor, long RefundedMinor, int Count);

public sealed record PriceItemDto(Guid Id, string Code, string Name, string? Category, long PriceMinor, bool Active, int TaxRateBp = 0, string? SacCode = null);

public sealed record EstimateLineDto(Guid Id, Guid? PriceItemId, string Description, int? Tooth, int Quantity, long UnitPriceMinor, long AmountMinor);

/// <summary>Status is the stored lifecycle; <c>Expired</c> is computed (issued and past its validity date).</summary>
public sealed record EstimateDto(
    Guid Id, string Number, Guid PatientId, string PatientName, string Mrn, Guid? EncounterId, string Currency, string Status, bool Expired, DateOnly ValidUntil,
    string? Notes, long TotalMinor, DateTimeOffset CreatedAt, DateTimeOffset? IssuedAt, DateTimeOffset? DecidedAt, string? DecidedByName, string? DecisionMethod,
    string? DecisionNote, Guid? InvoiceId, string? InvoiceNumber, IReadOnlyList<EstimateLineDto> Lines);

public sealed record EstimateSummary(Guid Id, string Number, Guid PatientId, string PatientName, string Mrn, string Currency, string Status, bool Expired,
    DateOnly ValidUntil, long TotalMinor, DateTimeOffset CreatedAt, Guid? InvoiceId);

public static class MessageKinds
{
    public const string AppointmentReminder = "appointment-reminder";
    public const string RecallReminder = "recall-reminder";
    public static readonly IReadOnlyList<string> All = [AppointmentReminder, RecallReminder];
}

public sealed record PatientMessageDto(
    Guid Id, Guid PatientId, string? PatientName, string Kind, Guid SubjectId, DateTimeOffset ScheduledFor, DateTimeOffset EventAt, string Status,
    string? StatusReason, string? Channel, string? Recipient, string? Body, string? Provider, int Attempts, DateTimeOffset CreatedAt, DateTimeOffset? ProcessedAt);

public sealed record MessageTemplateDto(string Kind, string Language, string Body, bool Custom, IReadOnlyList<string> Placeholders);

/// <summary>Messaging status for the clinic: whether reminders are on, and whether a delivery provider is configured.</summary>
public sealed record MessagingStatusDto(bool Enabled, string Channel, string Language, string Provider, bool ProviderConfigured, int AppointmentHoursBefore, int RecallDaysBefore);

/// <summary>
/// Patient reminders for specialty packs (e.g. dental recalls). One message per kind and subject; queuing the same subject
/// again only moves its time while it is still queued. Delivery, consent checks and templates are ClinicOS's job.
/// </summary>
public interface IPatientMessaging
{
    /// <param name="eventAt">When the thing being reminded about happens (e.g. the recall due date at 10:00 local).</param>
    Task QueueAsync(Guid patientId, string kind, Guid subjectId, DateTimeOffset eventAt, CancellationToken cancellationToken);

    /// <summary>Queues a reminder for something due on a calendar day (placed at 10:00 in the clinic's time zone).</summary>
    Task QueueForDayAsync(Guid patientId, string kind, Guid subjectId, DateOnly day, CancellationToken cancellationToken);

    Task CancelAsync(string kind, Guid subjectId, string reason, CancellationToken cancellationToken);
}
