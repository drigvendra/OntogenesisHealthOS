using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Specialty.General;

public sealed class VitalSigns
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public Guid? EncounterId { get; set; }
    public DateTimeOffset TakenAt { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public Guid RecordedBy { get; set; }
    public short? Systolic { get; set; }
    public short? Diastolic { get; set; }
    public short? Pulse { get; set; }
    public decimal? Temperature { get; set; }
    public string? TemperatureUnit { get; set; }
    public short? RespiratoryRate { get; set; }
    public short? Spo2 { get; set; }
    public decimal? WeightKg { get; set; }
    public decimal? HeightCm { get; set; }
    public short? BloodSugarMgDl { get; set; }
    public string? SugarTiming { get; set; }
    public string? Note { get; set; }
    public Guid? CorrectsId { get; set; }
    public string? CorrectionReason { get; set; }
}

public sealed class MedicalCertificate
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public Guid? EncounterId { get; set; }
    public required string Number { get; set; }
    public required string Kind { get; set; }
    public DateOnly ExaminedOn { get; set; }
    public DateOnly? FromDate { get; set; }
    public DateOnly? ToDate { get; set; }
    public string? Condition { get; set; }
    public string? Purpose { get; set; }
    public string? Body { get; set; }
    public string? Remarks { get; set; }
    public DateTimeOffset SignedAt { get; set; }
    public Guid SignedBy { get; set; }
    public required string SignatureMeaning { get; set; }
    public required string ContentSha256 { get; set; }
    public required string SignatureSha256 { get; set; }
    public string Status { get; set; } = "signed";
    public string? VoidReason { get; set; }
    public DateTimeOffset? VoidedAt { get; set; }
    public Guid? VoidedBy { get; set; }
    public Guid? CoreDocumentId { get; set; }
    public string? DocumentSha256 { get; set; }
}

public sealed class PatientCondition
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public required string Name { get; set; }
    public string? Since { get; set; }
    public string? Note { get; set; }
    public string Status { get; set; } = "active";
    public DateTimeOffset RecordedAt { get; set; }
    public Guid RecordedBy { get; set; }
    public DateTimeOffset? ChangedAt { get; set; }
    public Guid? ChangedBy { get; set; }
    public string? ChangeReason { get; set; }
}

public sealed class GeneralDbContext(DbContextOptions<GeneralDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "specialty_general";

    protected override string Schema => SchemaName;

    public DbSet<VitalSigns> Vitals => Set<VitalSigns>();
    public DbSet<MedicalCertificate> Certificates => Set<MedicalCertificate>();
    public DbSet<PatientCondition> Conditions => Set<PatientCondition>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<VitalSigns>(e =>
        {
            e.ToTable("vital_signs");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.EncounterId).HasColumnName("encounter_id");
            e.Property(x => x.TakenAt).HasColumnName("taken_at");
            e.Property(x => x.RecordedAt).HasColumnName("recorded_at");
            e.Property(x => x.RecordedBy).HasColumnName("recorded_by");
            e.Property(x => x.Systolic).HasColumnName("systolic");
            e.Property(x => x.Diastolic).HasColumnName("diastolic");
            e.Property(x => x.Pulse).HasColumnName("pulse");
            e.Property(x => x.Temperature).HasColumnName("temperature").HasPrecision(4, 1);
            e.Property(x => x.TemperatureUnit).HasColumnName("temperature_unit").HasMaxLength(1).IsFixedLength();
            e.Property(x => x.RespiratoryRate).HasColumnName("respiratory_rate");
            e.Property(x => x.Spo2).HasColumnName("spo2");
            e.Property(x => x.WeightKg).HasColumnName("weight_kg").HasPrecision(5, 1);
            e.Property(x => x.HeightCm).HasColumnName("height_cm").HasPrecision(4, 1);
            e.Property(x => x.BloodSugarMgDl).HasColumnName("blood_sugar_mg_dl");
            e.Property(x => x.SugarTiming).HasColumnName("sugar_timing").HasMaxLength(10);
            e.Property(x => x.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(x => x.CorrectsId).HasColumnName("corrects_id");
            e.Property(x => x.CorrectionReason).HasColumnName("correction_reason").HasMaxLength(500);
        });
        modelBuilder.Entity<PatientCondition>(e =>
        {
            e.ToTable("patient_condition");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(200);
            e.Property(x => x.Since).HasColumnName("since").HasMaxLength(40);
            e.Property(x => x.Note).HasColumnName("note").HasMaxLength(500);
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(16);
            e.Property(x => x.RecordedAt).HasColumnName("recorded_at");
            e.Property(x => x.RecordedBy).HasColumnName("recorded_by");
            e.Property(x => x.ChangedAt).HasColumnName("changed_at");
            e.Property(x => x.ChangedBy).HasColumnName("changed_by");
            e.Property(x => x.ChangeReason).HasColumnName("change_reason").HasMaxLength(500);
        });
        modelBuilder.Entity<MedicalCertificate>(e =>
        {
            e.ToTable("medical_certificate");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.EncounterId).HasColumnName("encounter_id");
            e.Property(x => x.Number).HasColumnName("number").HasMaxLength(30);
            e.Property(x => x.Kind).HasColumnName("kind").HasMaxLength(12);
            e.Property(x => x.ExaminedOn).HasColumnName("examined_on");
            e.Property(x => x.FromDate).HasColumnName("from_date");
            e.Property(x => x.ToDate).HasColumnName("to_date");
            e.Property(x => x.Condition).HasColumnName("condition").HasMaxLength(300);
            e.Property(x => x.Purpose).HasColumnName("purpose").HasMaxLength(200);
            e.Property(x => x.Body).HasColumnName("body").HasMaxLength(2000);
            e.Property(x => x.Remarks).HasColumnName("remarks").HasMaxLength(500);
            e.Property(x => x.SignedAt).HasColumnName("signed_at");
            e.Property(x => x.SignedBy).HasColumnName("signed_by");
            e.Property(x => x.SignatureMeaning).HasColumnName("signature_meaning").HasMaxLength(200);
            e.Property(x => x.ContentSha256).HasColumnName("content_sha256").HasMaxLength(64).IsFixedLength();
            e.Property(x => x.SignatureSha256).HasColumnName("signature_sha256").HasMaxLength(64).IsFixedLength();
            e.Property(x => x.Status).HasColumnName("status").HasMaxLength(10);
            e.Property(x => x.VoidReason).HasColumnName("void_reason").HasMaxLength(500);
            e.Property(x => x.VoidedAt).HasColumnName("voided_at");
            e.Property(x => x.VoidedBy).HasColumnName("voided_by");
            e.Property(x => x.CoreDocumentId).HasColumnName("core_document_id");
            e.Property(x => x.DocumentSha256).HasColumnName("document_sha256").HasMaxLength(64).IsFixedLength();
        });
    }
}

public sealed record GeneralResult<T>(T? Value, string? Code = null, string? Problem = null, IReadOnlyDictionary<string, string>? Errors = null)
{
    public static GeneralResult<T> Ok(T v) => new(v);

    public static GeneralResult<T> Fail(string code, string problem, IReadOnlyDictionary<string, string>? errors = null) => new(default, code, problem, errors);
}
