using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed class Patient
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Mrn { get; set; }
    public required string GivenName { get; set; }
    public required string FamilyName { get; set; }
    public DateOnly DateOfBirth { get; set; }
    public required string Sex { get; set; }
    public string? Phone { get; set; }
    public string? Email { get; set; }
    public string? DuplicateOverrideReason { get; set; }
    public Guid? MergedIntoId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedBy { get; set; }
}

public sealed class Consent
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public required string Kind { get; set; }
    public required string Status { get; set; }
    public DateTimeOffset GrantedAt { get; set; }
    public Guid GrantedBy { get; set; }
    public DateTimeOffset? WithdrawnAt { get; set; }
    public Guid? WithdrawnBy { get; set; }
    public string? Note { get; set; }
}

public sealed class Practitioner
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid UserId { get; set; }
    public required string DisplayName { get; set; }
    public required string Specialty { get; set; }
    public string? RegistrationNumber { get; set; }
    public bool Active { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class PatientMerge
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid SurvivorId { get; set; }
    public Guid MergedId { get; set; }
    public required string Reason { get; set; }
    public DateTimeOffset MergedAt { get; set; }
    public Guid MergedBy { get; set; }
    public DateTimeOffset? UndoneAt { get; set; }
    public Guid? UndoneBy { get; set; }
    public string? UndoReason { get; set; }
}

public sealed class PractitionerSession
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PractitionerId { get; set; }
    public short Weekday { get; set; }
    public TimeOnly Starts { get; set; }
    public TimeOnly Ends { get; set; }
}

public sealed class PractitionerTimeOff
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PractitionerId { get; set; }
    public DateOnly StartsOn { get; set; }
    public DateOnly EndsOn { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
}

public sealed class Appointment
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public Guid PractitionerId { get; set; }
    public DateTimeOffset StartsAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public string? Reason { get; set; }
    public required string Status { get; set; }
    public string? StatusReason { get; set; }
    public string? OutsideHoursReason { get; set; }
    public DateTimeOffset? CheckedInAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Encounter
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public Guid? AppointmentId { get; set; }
    public Guid PractitionerId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public Guid StartedBy { get; set; }
    public required string Status { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public Guid? ClosedBy { get; set; }
}

public sealed class ClinicalNote
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid EncounterId { get; set; }
    public Guid PatientId { get; set; }
    public int Version { get; set; }
    public Guid? AmendsNoteId { get; set; }
    public string? AmendmentReason { get; set; }
    public required string Subjective { get; set; }
    public required string Objective { get; set; }
    public required string Assessment { get; set; }
    public required string Plan { get; set; }
    public required string Status { get; set; }
    public Guid AuthorUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? SignedAt { get; set; }
    public Guid? SignedBy { get; set; }
    public string? SignatureMeaning { get; set; }
    public string? ContentSha256 { get; set; }
    public string? SignatureSha256 { get; set; }
}

public sealed class FollowUp
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public Guid? EncounterId { get; set; }
    public required string Description { get; set; }
    public DateOnly DueOn { get; set; }
    public Guid? AssignedTo { get; set; }
    public required string Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public Guid? CompletedBy { get; set; }
    public string? Outcome { get; set; }
}

public sealed class Invoice
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Number { get; set; }
    public Guid PatientId { get; set; }
    public Guid? EncounterId { get; set; }
    public required string Currency { get; set; }
    public required string Status { get; set; }
    public long TotalMinor { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset? IssuedAt { get; set; }
    public Guid? IssuedBy { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    public Guid? VoidedBy { get; set; }
    public string? VoidReason { get; set; }
    public string TaxMode { get; set; } = "none";
    public bool InterState { get; set; }
    public long CreditedMinor { get; set; }
}

public sealed class InvoiceLine
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid InvoiceId { get; set; }
    public required string Description { get; set; }
    public int Quantity { get; set; }
    public long UnitPriceMinor { get; set; }
    public long AmountMinor { get; set; }
    public int Position { get; set; }
    public long DiscountMinor { get; set; }
    public string? DiscountReason { get; set; }
    public int TaxRateBp { get; set; }
    public long TaxMinor { get; set; }
    public string? SacCode { get; set; }
    public Guid? PriceItemId { get; set; }
}

public sealed class Payment
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid InvoiceId { get; set; }
    public required string ReceiptNumber { get; set; }
    public long AmountMinor { get; set; }
    public required string Method { get; set; }
    public string? Reference { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public Guid ReceivedBy { get; set; }
}

public sealed class IssuedDocument
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Kind { get; set; }
    public Guid SubjectId { get; set; }
    public Guid PatientId { get; set; }
    public Guid CoreDocumentId { get; set; }
    public required string Sha256 { get; set; }
    public DateTimeOffset IssuedAt { get; set; }
    public Guid IssuedBy { get; set; }
}

public sealed class Allergy
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public required string Substance { get; set; }
    public string? Reaction { get; set; }
    public required string Severity { get; set; }
    public required string Status { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public Guid RecordedBy { get; set; }
    public DateTimeOffset? ErrorAt { get; set; }
    public Guid? ErrorBy { get; set; }
    public string? ErrorReason { get; set; }
}

public sealed class Prescription
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Number { get; set; }
    public Guid EncounterId { get; set; }
    public Guid PatientId { get; set; }
    public Guid PractitionerId { get; set; }
    public string? Advice { get; set; }
    public required string Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? SignedAt { get; set; }
    public Guid? SignedBy { get; set; }
    public string? SignatureMeaning { get; set; }
    public bool AllergiesReviewed { get; set; }
    public string? ContentSha256 { get; set; }
    public string? SignatureSha256 { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    public Guid? VoidedBy { get; set; }
    public string? VoidReason { get; set; }
}

public sealed class PrescriptionItem
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PrescriptionId { get; set; }
    public int Position { get; set; }
    public required string Medicine { get; set; }
    public required string Dose { get; set; }
    public required string Frequency { get; set; }
    public string? Timing { get; set; }
    public required string Duration { get; set; }
    public string? Quantity { get; set; }
    public string? Instructions { get; set; }
}

public sealed class PrescriptionTemplate
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Name { get; set; }
    public required string Items { get; set; }
    public string? Advice { get; set; }
    public bool Active { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class PriceItem
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Code { get; set; }
    public required string Name { get; set; }
    public string? Category { get; set; }
    public long PriceMinor { get; set; }
    public bool Active { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedBy { get; set; }
    public int TaxRateBp { get; set; }
    public string? SacCode { get; set; }
}

public sealed class Estimate
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Number { get; set; }
    public Guid PatientId { get; set; }
    public Guid? EncounterId { get; set; }
    public required string Currency { get; set; }
    public required string Status { get; set; }
    public DateOnly ValidUntil { get; set; }
    public string? Notes { get; set; }
    public long TotalMinor { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset? IssuedAt { get; set; }
    public Guid? IssuedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public Guid? DecidedBy { get; set; }
    public string? DecisionMethod { get; set; }
    public string? DecisionNote { get; set; }
    public Guid? InvoiceId { get; set; }
}

public sealed class EstimateLine
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid EstimateId { get; set; }
    public int Position { get; set; }
    public Guid? PriceItemId { get; set; }
    public required string Description { get; set; }
    public short? Tooth { get; set; }
    public int Quantity { get; set; }
    public long UnitPriceMinor { get; set; }
    public long AmountMinor { get; set; }
}

public sealed class CreditNote
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Number { get; set; }
    public Guid InvoiceId { get; set; }
    public required string Reason { get; set; }
    public long TaxableMinor { get; set; }
    public long TaxMinor { get; set; }
    public long TotalMinor { get; set; }
    public long RefundMinor { get; set; }
    public string? RefundMethod { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
}

public sealed class CreditNoteLine
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid CreditNoteId { get; set; }
    public Guid InvoiceLineId { get; set; }
    public long TaxableMinor { get; set; }
    public long TaxMinor { get; set; }
}

public sealed class MessageTemplate
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public required string Kind { get; set; }
    public required string Language { get; set; }
    public required string Body { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedBy { get; set; }
}

public sealed class PatientMessage
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public required string Kind { get; set; }
    public Guid SubjectId { get; set; }
    public DateTimeOffset ScheduledFor { get; set; }
    public DateTimeOffset EventAt { get; set; }
    public required string Status { get; set; }
    public string? StatusReason { get; set; }
    public string? Channel { get; set; }
    public string? Recipient { get; set; }
    public string? Body { get; set; }
    public string? Provider { get; set; }
    public string? ProviderMessageId { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ProcessedAt { get; set; }
}

public sealed class ClinicDbContext(DbContextOptions<ClinicDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "clinicos";

    protected override string Schema => SchemaName;

    public DbSet<Patient> Patients => Set<Patient>();
    public DbSet<Consent> Consents => Set<Consent>();
    public DbSet<Practitioner> Practitioners => Set<Practitioner>();
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<Encounter> Encounters => Set<Encounter>();
    public DbSet<ClinicalNote> Notes => Set<ClinicalNote>();
    public DbSet<FollowUp> FollowUps => Set<FollowUp>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<IssuedDocument> IssuedDocuments => Set<IssuedDocument>();
    public DbSet<MessageTemplate> MessageTemplates => Set<MessageTemplate>();
    public DbSet<PatientMessage> PatientMessages => Set<PatientMessage>();
    public DbSet<PatientMerge> PatientMerges => Set<PatientMerge>();
    public DbSet<PractitionerSession> PractitionerSessions => Set<PractitionerSession>();
    public DbSet<PractitionerTimeOff> PractitionerTimeOff => Set<PractitionerTimeOff>();
    public DbSet<CreditNote> CreditNotes => Set<CreditNote>();
    public DbSet<CreditNoteLine> CreditNoteLines => Set<CreditNoteLine>();
    public DbSet<PriceItem> PriceItems => Set<PriceItem>();
    public DbSet<Estimate> Estimates => Set<Estimate>();
    public DbSet<EstimateLine> EstimateLines => Set<EstimateLine>();
    public DbSet<Allergy> Allergies => Set<Allergy>();
    public DbSet<Prescription> Prescriptions => Set<Prescription>();
    public DbSet<PrescriptionItem> PrescriptionItems => Set<PrescriptionItem>();
    public DbSet<PrescriptionTemplate> PrescriptionTemplates => Set<PrescriptionTemplate>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<PatientMerge>(e =>
        {
            e.ToTable("patient_merge");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.SurvivorId).HasColumnName("survivor_id");
            e.Property(x => x.MergedId).HasColumnName("merged_id");
            e.Property(x => x.Reason).HasColumnName("reason");
            e.Property(x => x.MergedAt).HasColumnName("merged_at");
            e.Property(x => x.MergedBy).HasColumnName("merged_by");
            e.Property(x => x.UndoneAt).HasColumnName("undone_at");
            e.Property(x => x.UndoneBy).HasColumnName("undone_by");
            e.Property(x => x.UndoReason).HasColumnName("undo_reason");
        });
        modelBuilder.Entity<PractitionerSession>(e =>
        {
            e.ToTable("practitioner_session");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PractitionerId).HasColumnName("practitioner_id");
            e.Property(x => x.Weekday).HasColumnName("weekday");
            e.Property(x => x.Starts).HasColumnName("starts");
            e.Property(x => x.Ends).HasColumnName("ends");
        });
        modelBuilder.Entity<PractitionerTimeOff>(e =>
        {
            e.ToTable("practitioner_time_off");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PractitionerId).HasColumnName("practitioner_id");
            e.Property(x => x.StartsOn).HasColumnName("starts_on");
            e.Property(x => x.EndsOn).HasColumnName("ends_on");
            e.Property(x => x.Reason).HasColumnName("reason");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
        });
        modelBuilder.Entity<MessageTemplate>(e =>
        {
            e.ToTable("message_template");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Kind).HasColumnName("kind");
            e.Property(x => x.Language).HasColumnName("language");
            e.Property(x => x.Body).HasColumnName("body");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.UpdatedBy).HasColumnName("updated_by");
        });
        modelBuilder.Entity<PatientMessage>(e =>
        {
            e.ToTable("patient_message");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.Kind).HasColumnName("kind");
            e.Property(x => x.SubjectId).HasColumnName("subject_id");
            e.Property(x => x.ScheduledFor).HasColumnName("scheduled_for");
            e.Property(x => x.EventAt).HasColumnName("event_at");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.StatusReason).HasColumnName("status_reason");
            e.Property(x => x.Channel).HasColumnName("channel");
            e.Property(x => x.Recipient).HasColumnName("recipient");
            e.Property(x => x.Body).HasColumnName("body");
            e.Property(x => x.Provider).HasColumnName("provider");
            e.Property(x => x.ProviderMessageId).HasColumnName("provider_message_id");
            e.Property(x => x.Attempts).HasColumnName("attempts");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.ProcessedAt).HasColumnName("processed_at");
        });
        modelBuilder.Entity<CreditNote>(e =>
        {
            e.ToTable("credit_note");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Number).HasColumnName("number");
            e.Property(x => x.InvoiceId).HasColumnName("invoice_id");
            e.Property(x => x.Reason).HasColumnName("reason");
            e.Property(x => x.TaxableMinor).HasColumnName("taxable_minor");
            e.Property(x => x.TaxMinor).HasColumnName("tax_minor");
            e.Property(x => x.TotalMinor).HasColumnName("total_minor");
            e.Property(x => x.RefundMinor).HasColumnName("refund_minor");
            e.Property(x => x.RefundMethod).HasColumnName("refund_method");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
        });
        modelBuilder.Entity<CreditNoteLine>(e =>
        {
            e.ToTable("credit_note_line");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.CreditNoteId).HasColumnName("credit_note_id");
            e.Property(x => x.InvoiceLineId).HasColumnName("invoice_line_id");
            e.Property(x => x.TaxableMinor).HasColumnName("taxable_minor");
            e.Property(x => x.TaxMinor).HasColumnName("tax_minor");
        });
        modelBuilder.Entity<CreditNote>().HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId);
        modelBuilder.Entity<CreditNoteLine>().HasOne<CreditNote>().WithMany().HasForeignKey(x => x.CreditNoteId);

        // Relationships mirror the database foreign keys so EF Core orders inserts and updates correctly
        // (e.g. a new invoice is inserted before the estimate that now points at it).
        modelBuilder.Entity<InvoiceLine>().HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId);
        modelBuilder.Entity<Payment>().HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId);
        modelBuilder.Entity<EstimateLine>().HasOne<Estimate>().WithMany().HasForeignKey(x => x.EstimateId);
        modelBuilder.Entity<Estimate>().HasOne<Invoice>().WithMany().HasForeignKey(x => x.InvoiceId);
        modelBuilder.Entity<PrescriptionItem>().HasOne<Prescription>().WithMany().HasForeignKey(x => x.PrescriptionId);
        modelBuilder.Entity<PriceItem>(e =>
        {
            e.ToTable("price_item");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Code).HasColumnName("code");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.Category).HasColumnName("category");
            e.Property(x => x.PriceMinor).HasColumnName("price_minor");
            e.Property(x => x.Active).HasColumnName("active");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.UpdatedBy).HasColumnName("updated_by");
            e.Property(x => x.TaxRateBp).HasColumnName("tax_rate_bp");
            e.Property(x => x.SacCode).HasColumnName("sac_code");
        });
        modelBuilder.Entity<Estimate>(e =>
        {
            e.ToTable("estimate");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Number).HasColumnName("number");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.EncounterId).HasColumnName("encounter_id");
            e.Property(x => x.Currency).HasColumnName("currency");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.ValidUntil).HasColumnName("valid_until");
            e.Property(x => x.Notes).HasColumnName("notes");
            e.Property(x => x.TotalMinor).HasColumnName("total_minor");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.IssuedAt).HasColumnName("issued_at");
            e.Property(x => x.IssuedBy).HasColumnName("issued_by");
            e.Property(x => x.DecidedAt).HasColumnName("decided_at");
            e.Property(x => x.DecidedBy).HasColumnName("decided_by");
            e.Property(x => x.DecisionMethod).HasColumnName("decision_method");
            e.Property(x => x.DecisionNote).HasColumnName("decision_note");
            e.Property(x => x.InvoiceId).HasColumnName("invoice_id");
        });
        modelBuilder.Entity<EstimateLine>(e =>
        {
            e.ToTable("estimate_line");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.EstimateId).HasColumnName("estimate_id");
            e.Property(x => x.Position).HasColumnName("position");
            e.Property(x => x.PriceItemId).HasColumnName("price_item_id");
            e.Property(x => x.Description).HasColumnName("description");
            e.Property(x => x.Tooth).HasColumnName("tooth");
            e.Property(x => x.Quantity).HasColumnName("quantity");
            e.Property(x => x.UnitPriceMinor).HasColumnName("unit_price_minor");
            e.Property(x => x.AmountMinor).HasColumnName("amount_minor");
        });
        modelBuilder.Entity<Allergy>(e =>
        {
            e.ToTable("allergy");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.Substance).HasColumnName("substance");
            e.Property(x => x.Reaction).HasColumnName("reaction");
            e.Property(x => x.Severity).HasColumnName("severity");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.RecordedAt).HasColumnName("recorded_at");
            e.Property(x => x.RecordedBy).HasColumnName("recorded_by");
            e.Property(x => x.ErrorAt).HasColumnName("error_at");
            e.Property(x => x.ErrorBy).HasColumnName("error_by");
            e.Property(x => x.ErrorReason).HasColumnName("error_reason");
        });
        modelBuilder.Entity<Prescription>(e =>
        {
            e.ToTable("prescription");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Number).HasColumnName("number");
            e.Property(x => x.EncounterId).HasColumnName("encounter_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.PractitionerId).HasColumnName("practitioner_id");
            e.Property(x => x.Advice).HasColumnName("advice");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.SignedAt).HasColumnName("signed_at");
            e.Property(x => x.SignedBy).HasColumnName("signed_by");
            e.Property(x => x.SignatureMeaning).HasColumnName("signature_meaning");
            e.Property(x => x.AllergiesReviewed).HasColumnName("allergies_reviewed");
            e.Property(x => x.ContentSha256).HasColumnName("content_sha256");
            e.Property(x => x.SignatureSha256).HasColumnName("signature_sha256");
            e.Property(x => x.VoidedAt).HasColumnName("voided_at");
            e.Property(x => x.VoidedBy).HasColumnName("voided_by");
            e.Property(x => x.VoidReason).HasColumnName("void_reason");
        });
        modelBuilder.Entity<PrescriptionItem>(e =>
        {
            e.ToTable("prescription_item");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PrescriptionId).HasColumnName("prescription_id");
            e.Property(x => x.Position).HasColumnName("position");
            e.Property(x => x.Medicine).HasColumnName("medicine");
            e.Property(x => x.Dose).HasColumnName("dose");
            e.Property(x => x.Frequency).HasColumnName("frequency");
            e.Property(x => x.Timing).HasColumnName("timing");
            e.Property(x => x.Duration).HasColumnName("duration");
            e.Property(x => x.Quantity).HasColumnName("quantity");
            e.Property(x => x.Instructions).HasColumnName("instructions");
        });
        modelBuilder.Entity<PrescriptionTemplate>(e =>
        {
            e.ToTable("prescription_template");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.Items).HasColumnName("items").HasColumnType("jsonb");
            e.Property(x => x.Advice).HasColumnName("advice");
            e.Property(x => x.Active).HasColumnName("active");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        });
        modelBuilder.Entity<IssuedDocument>(e =>
        {
            e.ToTable("issued_document");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Kind).HasColumnName("kind");
            e.Property(x => x.SubjectId).HasColumnName("subject_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.CoreDocumentId).HasColumnName("core_document_id");
            e.Property(x => x.Sha256).HasColumnName("sha256");
            e.Property(x => x.IssuedAt).HasColumnName("issued_at");
            e.Property(x => x.IssuedBy).HasColumnName("issued_by");
        });
        modelBuilder.Entity<PatientSignature>(e =>
        {
            e.ToTable("patient_signature");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.SubjectKind).HasColumnName("subject_kind");
            e.Property(x => x.SubjectId).HasColumnName("subject_id");
            e.Property(x => x.SignerName).HasColumnName("signer_name");
            e.Property(x => x.SignerRelation).HasColumnName("signer_relation");
            e.Property(x => x.Statement).HasColumnName("statement");
            e.Property(x => x.Image).HasColumnName("image");
            e.Property(x => x.ImageSha256).HasColumnName("image_sha256");
            e.Property(x => x.SignedAt).HasColumnName("signed_at");
            e.Property(x => x.CapturedBy).HasColumnName("captured_by");
        });
        modelBuilder.Entity<BookingRequest>(e =>
        {
            e.ToTable("booking_request");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Reference).HasColumnName("reference");
            e.Property(x => x.PractitionerId).HasColumnName("practitioner_id");
            e.Property(x => x.StartsAt).HasColumnName("starts_at");
            e.Property(x => x.Minutes).HasColumnName("minutes");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.Phone).HasColumnName("phone");
            e.Property(x => x.Reason).HasColumnName("reason");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.DecidedAt).HasColumnName("decided_at");
            e.Property(x => x.DecidedBy).HasColumnName("decided_by");
            e.Property(x => x.DeclineReason).HasColumnName("decline_reason");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.AppointmentId).HasColumnName("appointment_id");
        });
        modelBuilder.Entity<FeedbackRequest>(e =>
        {
            e.ToTable("feedback_request");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Token).HasColumnName("token");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.PractitionerId).HasColumnName("practitioner_id");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.Rating).HasColumnName("rating");
            e.Property(x => x.Comment).HasColumnName("comment");
            e.Property(x => x.RespondedAt).HasColumnName("responded_at");
        });
        modelBuilder.Entity<StockItem>(e =>
        {
            e.ToTable("stock_item");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.Category).HasColumnName("category");
            e.Property(x => x.Unit).HasColumnName("unit");
            e.Property(x => x.Sku).HasColumnName("sku");
            e.Property(x => x.Quantity).HasColumnName("quantity");
            e.Property(x => x.ReorderLevel).HasColumnName("reorder_level");
            e.Property(x => x.CostMinor).HasColumnName("cost_minor");
            e.Property(x => x.Active).HasColumnName("active");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        });
        modelBuilder.Entity<StockMovement>(e =>
        {
            e.ToTable("stock_movement");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.ItemId).HasColumnName("item_id");
            e.Property(x => x.Kind).HasColumnName("kind");
            e.Property(x => x.Quantity).HasColumnName("quantity");
            e.Property(x => x.QuantityAfter).HasColumnName("quantity_after");
            e.Property(x => x.Note).HasColumnName("note");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
        });
        modelBuilder.Entity<Expense>(e =>
        {
            e.ToTable("expense");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.SpentOn).HasColumnName("spent_on");
            e.Property(x => x.Category).HasColumnName("category");
            e.Property(x => x.Description).HasColumnName("description");
            e.Property(x => x.AmountMinor).HasColumnName("amount_minor");
            e.Property(x => x.Currency).HasColumnName("currency");
            e.Property(x => x.Method).HasColumnName("method");
            e.Property(x => x.PaidTo).HasColumnName("paid_to");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.VoidedAt).HasColumnName("voided_at");
            e.Property(x => x.VoidedBy).HasColumnName("voided_by");
            e.Property(x => x.VoidReason).HasColumnName("void_reason");
        });
        modelBuilder.Entity<DayClosing>(e =>
        {
            e.ToTable("day_closing");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Day).HasColumnName("day");
            e.Property(x => x.Currency).HasColumnName("currency");
            e.Property(x => x.CollectedMinor).HasColumnName("collected_minor");
            e.Property(x => x.CashCollectedMinor).HasColumnName("cash_collected_minor");
            e.Property(x => x.CashExpensesMinor).HasColumnName("cash_expenses_minor");
            e.Property(x => x.ExpectedCashMinor).HasColumnName("expected_cash_minor");
            e.Property(x => x.CountedCashMinor).HasColumnName("counted_cash_minor");
            e.Property(x => x.Note).HasColumnName("note");
            e.Property(x => x.ClosedAt).HasColumnName("closed_at");
            e.Property(x => x.ClosedBy).HasColumnName("closed_by");
        });
        modelBuilder.Entity<InvoiceInstalment>(e =>
        {
            e.ToTable("invoice_instalment");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.InvoiceId).HasColumnName("invoice_id");
            e.Property(x => x.Position).HasColumnName("position");
            e.Property(x => x.DueOn).HasColumnName("due_on");
            e.Property(x => x.AmountMinor).HasColumnName("amount_minor");
            e.Property(x => x.Label).HasColumnName("label");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
        });
        modelBuilder.Entity<PractitionerProfile>(e =>
        {
            e.ToTable("practitioner_profile");
            e.HasKey(x => x.PractitionerId);
            e.Property(x => x.PractitionerId).HasColumnName("practitioner_id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Bio).HasColumnName("bio");
            e.Property(x => x.Qualification).HasColumnName("qualification");
            e.Property(x => x.Photo).HasColumnName("photo");
            e.Property(x => x.PhotoContentType).HasColumnName("photo_content_type");
            e.Property(x => x.Signature).HasColumnName("signature");
            e.Property(x => x.SignatureContentType).HasColumnName("signature_content_type");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.UpdatedBy).HasColumnName("updated_by");
        });
        modelBuilder.Entity<PatientPhoto>(e =>
        {
            e.ToTable("patient_photo");
            e.HasKey(x => x.PatientId);
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Content).HasColumnName("content");
            e.Property(x => x.ContentType).HasColumnName("content_type");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.UpdatedBy).HasColumnName("updated_by");
        });
        modelBuilder.Entity<Patient>(e =>
        {
            e.ToTable("patient");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Mrn).HasColumnName("mrn");
            e.Property(x => x.GivenName).HasColumnName("given_name");
            e.Property(x => x.FamilyName).HasColumnName("family_name");
            e.Property(x => x.DateOfBirth).HasColumnName("date_of_birth");
            e.Property(x => x.Sex).HasColumnName("sex");
            e.Property(x => x.Phone).HasColumnName("phone");
            e.Property(x => x.Email).HasColumnName("email");
            e.Property(x => x.DuplicateOverrideReason).HasColumnName("duplicate_override_reason");
            e.Property(x => x.MergedIntoId).HasColumnName("merged_into_id");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.UpdatedBy).HasColumnName("updated_by");
        });
        modelBuilder.Entity<Consent>(e =>
        {
            e.ToTable("consent");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.Kind).HasColumnName("kind");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.GrantedAt).HasColumnName("granted_at");
            e.Property(x => x.GrantedBy).HasColumnName("granted_by");
            e.Property(x => x.WithdrawnAt).HasColumnName("withdrawn_at");
            e.Property(x => x.WithdrawnBy).HasColumnName("withdrawn_by");
            e.Property(x => x.Note).HasColumnName("note");
        });
        modelBuilder.Entity<Practitioner>(e =>
        {
            e.ToTable("practitioner");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.UserId).HasColumnName("user_id");
            e.Property(x => x.DisplayName).HasColumnName("display_name");
            e.Property(x => x.Specialty).HasColumnName("specialty");
            e.Property(x => x.RegistrationNumber).HasColumnName("registration_number");
            e.Property(x => x.Active).HasColumnName("active");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
        });
        modelBuilder.Entity<Appointment>(e =>
        {
            e.ToTable("appointment");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.PractitionerId).HasColumnName("practitioner_id");
            e.Property(x => x.StartsAt).HasColumnName("starts_at");
            e.Property(x => x.EndsAt).HasColumnName("ends_at");
            e.Property(x => x.Reason).HasColumnName("reason");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.StatusReason).HasColumnName("status_reason");
            e.Property(x => x.OutsideHoursReason).HasColumnName("outside_hours_reason");
            e.Property(x => x.CheckedInAt).HasColumnName("checked_in_at");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        });
        modelBuilder.Entity<Encounter>(e =>
        {
            e.ToTable("encounter");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.AppointmentId).HasColumnName("appointment_id");
            e.Property(x => x.PractitionerId).HasColumnName("practitioner_id");
            e.Property(x => x.StartedAt).HasColumnName("started_at");
            e.Property(x => x.StartedBy).HasColumnName("started_by");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.ClosedAt).HasColumnName("closed_at");
            e.Property(x => x.ClosedBy).HasColumnName("closed_by");
        });
        modelBuilder.Entity<ClinicalNote>(e =>
        {
            e.ToTable("clinical_note");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.EncounterId).HasColumnName("encounter_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.Version).HasColumnName("version");
            e.Property(x => x.AmendsNoteId).HasColumnName("amends_note_id");
            e.Property(x => x.AmendmentReason).HasColumnName("amendment_reason");
            e.Property(x => x.Subjective).HasColumnName("subjective");
            e.Property(x => x.Objective).HasColumnName("objective");
            e.Property(x => x.Assessment).HasColumnName("assessment");
            e.Property(x => x.Plan).HasColumnName("plan");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.AuthorUserId).HasColumnName("author_user_id");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.SignedAt).HasColumnName("signed_at");
            e.Property(x => x.SignedBy).HasColumnName("signed_by");
            e.Property(x => x.SignatureMeaning).HasColumnName("signature_meaning");
            e.Property(x => x.ContentSha256).HasColumnName("content_sha256");
            e.Property(x => x.SignatureSha256).HasColumnName("signature_sha256");
        });
        modelBuilder.Entity<FollowUp>(e =>
        {
            e.ToTable("follow_up");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.EncounterId).HasColumnName("encounter_id");
            e.Property(x => x.Description).HasColumnName("description");
            e.Property(x => x.DueOn).HasColumnName("due_on");
            e.Property(x => x.AssignedTo).HasColumnName("assigned_to");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.CompletedAt).HasColumnName("completed_at");
            e.Property(x => x.CompletedBy).HasColumnName("completed_by");
            e.Property(x => x.Outcome).HasColumnName("outcome");
        });
        modelBuilder.Entity<Invoice>(e =>
        {
            e.ToTable("invoice");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.Number).HasColumnName("number");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.EncounterId).HasColumnName("encounter_id");
            e.Property(x => x.Currency).HasColumnName("currency");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.TotalMinor).HasColumnName("total_minor");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.IssuedAt).HasColumnName("issued_at");
            e.Property(x => x.IssuedBy).HasColumnName("issued_by");
            e.Property(x => x.VoidedAt).HasColumnName("voided_at");
            e.Property(x => x.VoidedBy).HasColumnName("voided_by");
            e.Property(x => x.VoidReason).HasColumnName("void_reason");
            e.Property(x => x.TaxMode).HasColumnName("tax_mode");
            e.Property(x => x.InterState).HasColumnName("inter_state");
            e.Property(x => x.CreditedMinor).HasColumnName("credited_minor");
        });
        modelBuilder.Entity<InvoiceLine>(e =>
        {
            e.ToTable("invoice_line");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.InvoiceId).HasColumnName("invoice_id");
            e.Property(x => x.Description).HasColumnName("description");
            e.Property(x => x.Quantity).HasColumnName("quantity");
            e.Property(x => x.UnitPriceMinor).HasColumnName("unit_price_minor");
            e.Property(x => x.AmountMinor).HasColumnName("amount_minor");
            e.Property(x => x.Position).HasColumnName("position");
            e.Property(x => x.DiscountMinor).HasColumnName("discount_minor");
            e.Property(x => x.DiscountReason).HasColumnName("discount_reason");
            e.Property(x => x.TaxRateBp).HasColumnName("tax_rate_bp");
            e.Property(x => x.TaxMinor).HasColumnName("tax_minor");
            e.Property(x => x.SacCode).HasColumnName("sac_code");
            e.Property(x => x.PriceItemId).HasColumnName("price_item_id");
        });
        modelBuilder.Entity<Payment>(e =>
        {
            e.ToTable("payment");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.InvoiceId).HasColumnName("invoice_id");
            e.Property(x => x.ReceiptNumber).HasColumnName("receipt_number");
            e.Property(x => x.AmountMinor).HasColumnName("amount_minor");
            e.Property(x => x.Method).HasColumnName("method");
            e.Property(x => x.Reference).HasColumnName("reference");
            e.Property(x => x.ReceivedAt).HasColumnName("received_at");
            e.Property(x => x.ReceivedBy).HasColumnName("received_by");
        });
    }
}
