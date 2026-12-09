using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Workflows.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using HealthOS.Specialty.Vision.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Specialty.Vision;

public sealed class EyeExam
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public Guid? EncounterId { get; set; }
    public DateTimeOffset ExaminedAt { get; set; }
    public Guid ExaminedBy { get; set; }
    public int? FormVersion { get; set; }
    public Guid? CorrectsExamId { get; set; }
    public string? CorrectionReason { get; set; }
}

public sealed class EyeMeasurement
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ExamId { get; set; }
    public required string Eye { get; set; }
    public string? VisualAcuity { get; set; }
    public decimal? IopMmHg { get; set; }
    public decimal? Sphere { get; set; }
    public decimal? Cylinder { get; set; }
    public short? Axis { get; set; }
    public decimal? AddPower { get; set; }
    public string Details { get; set; } = "{}";
}

public sealed class EyeProcedure
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public Guid? EncounterId { get; set; }
    public required string Eye { get; set; }
    public required string Name { get; set; }
    public string? Note { get; set; }
    public DateTimeOffset PerformedAt { get; set; }
    public Guid PerformedBy { get; set; }
}

public sealed class ProcedureFollowUp
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ProcedureId { get; set; }
    public Guid PatientId { get; set; }
    public DateOnly DueOn { get; set; }
    public Guid WorkflowInstanceId { get; set; }
    public required string State { get; set; }
    public required string StateLabel { get; set; }
    public bool Closed { get; set; }
    public string? ReviewNote { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public Guid? ReviewedBy { get; set; }
}

public sealed class SpectaclePrescription
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public Guid ExamId { get; set; }
    public required string Number { get; set; }
    public required string LensType { get; set; }
    public required string Usage { get; set; }
    public decimal? PdMm { get; set; }
    public string? Notes { get; set; }
    public decimal? RightSphere { get; set; }
    public decimal? RightCylinder { get; set; }
    public short? RightAxis { get; set; }
    public decimal? RightAdd { get; set; }
    public string? RightAcuity { get; set; }
    public decimal? LeftSphere { get; set; }
    public decimal? LeftCylinder { get; set; }
    public short? LeftAxis { get; set; }
    public decimal? LeftAdd { get; set; }
    public string? LeftAcuity { get; set; }
    public DateOnly ValidUntil { get; set; }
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
    public string Kind { get; set; } = "spectacles";
    public decimal? RightBaseCurve { get; set; }
    public decimal? RightDiameter { get; set; }
    public decimal? LeftBaseCurve { get; set; }
    public decimal? LeftDiameter { get; set; }
    public string? LensBrand { get; set; }
    public string? Replacement { get; set; }
}

public sealed class VisionDbContext(DbContextOptions<VisionDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "specialty_vision";

    protected override string Schema => SchemaName;

    public DbSet<EyeExam> Exams => Set<EyeExam>();
    public DbSet<EyeMeasurement> Measurements => Set<EyeMeasurement>();
    public DbSet<EyeProcedure> Procedures => Set<EyeProcedure>();
    public DbSet<ProcedureFollowUp> FollowUps => Set<ProcedureFollowUp>();
    public DbSet<SpectaclePrescription> Spectacles => Set<SpectaclePrescription>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<EyeExam>(e =>
        {
            e.ToTable("eye_exam");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.EncounterId).HasColumnName("encounter_id");
            e.Property(x => x.ExaminedAt).HasColumnName("examined_at");
            e.Property(x => x.ExaminedBy).HasColumnName("examined_by");
            e.Property(x => x.FormVersion).HasColumnName("form_version");
            e.Property(x => x.CorrectsExamId).HasColumnName("corrects_exam_id");
            e.Property(x => x.CorrectionReason).HasColumnName("correction_reason");
        });
        modelBuilder.Entity<EyeMeasurement>(e =>
        {
            e.ToTable("eye_measurement");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.ExamId).HasColumnName("exam_id");
            e.Property(x => x.Eye).HasColumnName("eye");
            e.Property(x => x.VisualAcuity).HasColumnName("visual_acuity");
            e.Property(x => x.IopMmHg).HasColumnName("iop_mmhg");
            e.Property(x => x.Sphere).HasColumnName("sphere");
            e.Property(x => x.Cylinder).HasColumnName("cylinder");
            e.Property(x => x.Axis).HasColumnName("axis");
            e.Property(x => x.AddPower).HasColumnName("add_power");
            e.Property(x => x.Details).HasColumnName("details").HasColumnType("jsonb");
        });
        modelBuilder.Entity<EyeProcedure>(e =>
        {
            e.ToTable("eye_procedure");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.EncounterId).HasColumnName("encounter_id");
            e.Property(x => x.Eye).HasColumnName("eye");
            e.Property(x => x.Name).HasColumnName("name");
            e.Property(x => x.Note).HasColumnName("note");
            e.Property(x => x.PerformedAt).HasColumnName("performed_at");
            e.Property(x => x.PerformedBy).HasColumnName("performed_by");
        });
        modelBuilder.Entity<SpectaclePrescription>(e =>
        {
            e.ToTable("spectacle_prescription");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.ExamId).HasColumnName("exam_id");
            e.Property(x => x.Number).HasColumnName("number");
            e.Property(x => x.LensType).HasColumnName("lens_type");
            e.Property(x => x.Usage).HasColumnName("usage");
            e.Property(x => x.PdMm).HasColumnName("pd_mm");
            e.Property(x => x.Notes).HasColumnName("notes");
            e.Property(x => x.RightSphere).HasColumnName("right_sphere");
            e.Property(x => x.RightCylinder).HasColumnName("right_cylinder");
            e.Property(x => x.RightAxis).HasColumnName("right_axis");
            e.Property(x => x.RightAdd).HasColumnName("right_add");
            e.Property(x => x.RightAcuity).HasColumnName("right_acuity");
            e.Property(x => x.LeftSphere).HasColumnName("left_sphere");
            e.Property(x => x.LeftCylinder).HasColumnName("left_cylinder");
            e.Property(x => x.LeftAxis).HasColumnName("left_axis");
            e.Property(x => x.LeftAdd).HasColumnName("left_add");
            e.Property(x => x.LeftAcuity).HasColumnName("left_acuity");
            e.Property(x => x.ValidUntil).HasColumnName("valid_until");
            e.Property(x => x.SignedAt).HasColumnName("signed_at");
            e.Property(x => x.SignedBy).HasColumnName("signed_by");
            e.Property(x => x.SignatureMeaning).HasColumnName("signature_meaning");
            e.Property(x => x.ContentSha256).HasColumnName("content_sha256");
            e.Property(x => x.SignatureSha256).HasColumnName("signature_sha256");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.VoidReason).HasColumnName("void_reason");
            e.Property(x => x.VoidedAt).HasColumnName("voided_at");
            e.Property(x => x.VoidedBy).HasColumnName("voided_by");
            e.Property(x => x.CoreDocumentId).HasColumnName("core_document_id");
            e.Property(x => x.DocumentSha256).HasColumnName("document_sha256");
            e.Property(x => x.Kind).HasColumnName("kind");
            e.Property(x => x.RightBaseCurve).HasColumnName("right_base_curve");
            e.Property(x => x.RightDiameter).HasColumnName("right_diameter");
            e.Property(x => x.LeftBaseCurve).HasColumnName("left_base_curve");
            e.Property(x => x.LeftDiameter).HasColumnName("left_diameter");
            e.Property(x => x.LensBrand).HasColumnName("lens_brand");
            e.Property(x => x.Replacement).HasColumnName("replacement");
        });
        modelBuilder.Entity<ProcedureFollowUp>(e =>
        {
            e.ToTable("procedure_follow_up");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.ProcedureId).HasColumnName("procedure_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.DueOn).HasColumnName("due_on");
            e.Property(x => x.WorkflowInstanceId).HasColumnName("workflow_instance_id");
            e.Property(x => x.State).HasColumnName("state");
            e.Property(x => x.StateLabel).HasColumnName("state_label");
            e.Property(x => x.Closed).HasColumnName("closed");
            e.Property(x => x.ReviewNote).HasColumnName("review_note");
            e.Property(x => x.ReviewedAt).HasColumnName("reviewed_at");
            e.Property(x => x.ReviewedBy).HasColumnName("reviewed_by");
        });
    }
}

public sealed record VisionResult<T>(T? Value, string? Code = null, string? Problem = null, IReadOnlyDictionary<string, string>? Errors = null)
{
    public static VisionResult<T> Ok(T v) => new(v);

    public static VisionResult<T> Fail(string code, string problem, IReadOnlyDictionary<string, string>? errors = null) => new(default, code, problem, errors);
}

public sealed record EyeEntry(string Eye, Dictionary<string, JsonElement>? Values, decimal? Sphere, decimal? Cylinder, int? Axis, decimal? Add);

public sealed record ExamRequest(Guid? EncounterId, IReadOnlyList<EyeEntry> Eyes, Guid? CorrectsExamId, string? CorrectionReason);

public sealed record ProcedureRequest(Guid? EncounterId, string Eye, string Name, DateTimeOffset? PerformedAt, string? Note);

public sealed record FollowUpStepRequest(string? Comment, string? SignatureMeaning);

/// <summary>
/// Eye examinations with explicit laterality (one measurement row per eye; the database refuses anything else), refraction
/// with clinical step sizes, procedures with follow-up visits scheduled from configuration and moved through the published
/// "procedure-follow-up" workflow. Per-eye clinical fields follow the organization's published "eye-exam" form. IOP above the
/// configured reference is flagged for display only — no interpretation or diagnosis is made.
/// </summary>
public sealed partial class VisionService(
    VisionDbContext db, IClinicRecords clinic, IWorkflowEngine workflows, IDefinitionProvider definitions, ISettingsReader settings,
    IMemberDirectory members, SpectacleService spectacles, HealthOS.Modules.Sdk.Security.IPermissionEvaluator permissions, IRequestContext ctx, TimeProvider clock)
{
    public const string ReadPermission = "specialty.vision.exams.read";
    public const string WritePermission = "specialty.vision.exams.write";
    public const string ExamForm = "eye-exam";
    public const string FollowUpWorkflow = "procedure-follow-up";
    private const string ModuleId = "specialty.vision";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> Structural = new(StringComparer.Ordinal) { "eye", "visualAcuity", "iop" };

    [GeneratedRegex(@"^(\d{1,2}(\.\d)?/\d{1,3}(\.\d)?|CF|HM|LP|NLP)$")]
    private static partial Regex AcuityPattern();

    /// <summary>Built-in per-eye form, used when the organization has not published its own "eye-exam" form.</summary>
    internal static readonly FormDefinition DefaultForm = new()
    {
        Code = ExamForm, Title = "Eye examination",
        Fields =
        [
            new FieldDefinition { Id = "visualAcuity", Label = "Visual acuity (e.g. 6/6)", Type = FieldType.Text, MaxLength = 20 },
            new FieldDefinition { Id = "iop", Label = "Intraocular pressure", Type = FieldType.Decimal, Unit = "mmHg", Min = 0, Max = 80 },
            new FieldDefinition
            {
                Id = "iopMethod", Label = "IOP method", Type = FieldType.Choice, Options = ["Goldmann", "non-contact", "rebound"],
                VisibleWhen = new Condition { Field = "iop", Op = "isSet" }, RequiredWhen = new Condition { Field = "iop", Op = "isSet" },
            },
        ],
    };

    public async Task<(FormDefinition Form, int? Version)> FormAsync(CancellationToken ct) =>
        await definitions.GetAsync("form", ExamForm, null, ct).ConfigureAwait(false) is { } d
            ? (d.Document.Deserialize<FormDefinition>(Json)!, d.Version)
            : (DefaultForm, null);

    public async Task<VisionResult<VisionRecordDto>> RecordAsync(Guid patientId, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await clinic.OpenPatientAsync(patientId, "vision-record", ct).ConfigureAwait(false) is not { } patient)
        {
            return VisionResult<VisionRecordDto>.Fail(VisionProblems.NotFound, "Patient not found.");
        }

        var reference = await IopReferenceAsync(ct).ConfigureAwait(false);
        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        var exams = await db.Exams.AsNoTracking().Where(e => group.Contains(e.PatientId)).OrderByDescending(e => e.ExaminedAt).ToListAsync(ct).ConfigureAwait(false);
        var ids = exams.Select(e => e.Id).ToList();
        var measurements = (await db.Measurements.AsNoTracking().Where(m => ids.Contains(m.ExamId)).ToListAsync(ct).ConfigureAwait(false)).ToLookup(m => m.ExamId);
        var corrected = exams.Where(e => e.CorrectsExamId is not null).Select(e => e.CorrectsExamId!.Value).ToHashSet();
        var names = new Dictionary<Guid, string?>();
        async Task<string?> Name(Guid id)
        {
            if (!names.TryGetValue(id, out var n))
            {
                names[id] = n = (await members.FindActiveMemberAsync(id, ct).ConfigureAwait(false))?.DisplayName;
            }

            return n;
        }

        var examDtos = new List<ExamDto>();
        foreach (var e in exams)
        {
            var m = measurements[e.Id].ToList();
            examDtos.Add(new ExamDto(e.Id, e.ExaminedAt, await Name(e.ExaminedBy).ConfigureAwait(false), e.EncounterId, e.CorrectsExamId, e.CorrectionReason,
                corrected.Contains(e.Id), Dto(m.SingleOrDefault(x => x.Eye == Eyes.Right), reference), Dto(m.SingleOrDefault(x => x.Eye == Eyes.Left), reference)));
        }

        var procedures = await db.Procedures.AsNoTracking().Where(p => group.Contains(p.PatientId)).OrderByDescending(p => p.PerformedAt).ToListAsync(ct).ConfigureAwait(false);
        var followUps = await FollowUpDtosAsync(db.FollowUps.Where(f => group.Contains(f.PatientId)), user, ct).ConfigureAwait(false);
        var procDtos = new List<ProcedureDto>();
        foreach (var p in procedures)
        {
            procDtos.Add(new ProcedureDto(p.Id, p.Eye, p.Name, p.Note, p.PerformedAt, await Name(p.PerformedBy).ConfigureAwait(false), p.EncounterId,
                followUps.Where(f => f.ProcedureId == p.Id).OrderBy(f => f.DueOn).ToList()));
        }

        var (_, version) = await FormAsync(ct).ConfigureAwait(false);
        var canPrescribe = (await permissions.EvaluateAsync(user, SpectacleService.SignPermission, ct).ConfigureAwait(false)).Granted;
        return VisionResult<VisionRecordDto>.Ok(new VisionRecordDto(patient.Id, patient.DisplayName, patient.Mrn, reference,
            version is null ? "built-in" : $"published v{version}", examDtos, procDtos, await spectacles.ListAsync(group, ct).ConfigureAwait(false), canPrescribe));
    }

    public async Task<VisionResult<VisionRecordDto>> RecordExamAsync(Guid patientId, ExamRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (req.Eyes is not { Count: 1 or 2 } entries || entries.Select(e => e.Eye).Distinct().Count() != entries.Count || entries.Any(e => e.Eye is not (Eyes.Right or Eyes.Left)))
        {
            return VisionResult<VisionRecordDto>.Fail(VisionProblems.Validation, "Record the right eye, the left eye or both — each once, always named explicitly.");
        }

        if (req.CorrectsExamId is not null && (string.IsNullOrWhiteSpace(req.CorrectionReason) || req.CorrectionReason.Length > 500))
        {
            return VisionResult<VisionRecordDto>.Fail(VisionProblems.Validation, "Give the reason for the correction (up to 500 characters).");
        }

        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (req.CorrectsExamId is { } corrects && !await db.Exams.AnyAsync(e => e.Id == corrects && group.Contains(e.PatientId), ct).ConfigureAwait(false))
        {
            return VisionResult<VisionRecordDto>.Fail(VisionProblems.Validation, "The examination being corrected does not belong to this patient.");
        }

        if (await RequirePatientAsync(patientId, req.EncounterId, ct).ConfigureAwait(false) is { } problem)
        {
            return VisionResult<VisionRecordDto>.Fail(problem.Code, problem.Message);
        }

        var (form, version) = await FormAsync(ct).ConfigureAwait(false);
        var eyeField = form.Fields.FirstOrDefault(f => f.Id == "eye");
        var now = clock.GetUtcNow();
        var exam = new EyeExam
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PatientId = patientId, EncounterId = req.EncounterId, ExaminedAt = now,
            ExaminedBy = ctx.UserId!.Value, FormVersion = version, CorrectsExamId = req.CorrectsExamId, CorrectionReason = req.CorrectionReason?.Trim(),
        };
        db.Exams.Add(exam);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            var values = new Dictionary<string, JsonElement>(entry.Values ?? [], StringComparer.Ordinal);
            if (eyeField is not null)
            {
                // A form with an "eye" choice gets the option for this eye (e.g. "right (OD)"); laterality itself comes from the entry.
                var option = eyeField.Options.FirstOrDefault(o => o.StartsWith(entry.Eye, StringComparison.OrdinalIgnoreCase)) ?? entry.Eye;
                values["eye"] = JsonSerializer.SerializeToElement(option);
            }

            foreach (var (field, message) in FormEngine.ValidateValues(form, values))
            {
                errors[$"{entry.Eye}.{field}"] = message;
            }

            string? acuity = values.TryGetValue("visualAcuity", out var va) && va.ValueKind == JsonValueKind.String ? va.GetString()!.Trim().ToUpperInvariant() : null;
            if (acuity is { Length: > 0 } && !AcuityPattern().IsMatch(acuity))
            {
                errors[$"{entry.Eye}.visualAcuity"] = "use a Snellen fraction such as 6/6 or 20/20, or CF, HM, LP, NLP";
            }

            foreach (var (field, message) in Refraction(entry))
            {
                errors[$"{entry.Eye}.{field}"] = message;
            }

            db.Measurements.Add(new EyeMeasurement
            {
                Id = Guid.CreateVersion7(now), TenantId = exam.TenantId, ExamId = exam.Id, Eye = entry.Eye, VisualAcuity = string.IsNullOrEmpty(acuity) ? null : acuity,
                IopMmHg = values.TryGetValue("iop", out var iop) && iop.ValueKind == JsonValueKind.Number ? Math.Round(iop.GetDecimal(), 1) : null,
                Sphere = entry.Sphere, Cylinder = entry.Cylinder is 0 ? null : entry.Cylinder, Axis = entry.Cylinder is null or 0 ? null : (short?)entry.Axis, AddPower = entry.Add,
                Details = JsonSerializer.Serialize(values.Where(kv => !Structural.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value), Json),
            });
        }

        if (errors.Count > 0)
        {
            db.ChangeTracker.Clear();
            return VisionResult<VisionRecordDto>.Fail(VisionProblems.Validation, "Check the highlighted measurements.", errors);
        }

        await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.vision.exam.recorded", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["examId"] = exam.Id, ["eyes"] = entries.Select(e => e.Eye).ToList(), ["corrects"] = req.CorrectsExamId, ["formVersion"] = version }), ct).ConfigureAwait(false);
        return await RecordAsync(patientId, user, ct).ConfigureAwait(false);
    }

    public async Task<VisionResult<VisionRecordDto>> RecordProcedureAsync(Guid patientId, ProcedureRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var performed = req.PerformedAt ?? now;
        if (req.Eye is not (Eyes.Right or Eyes.Left or Eyes.Both) || string.IsNullOrWhiteSpace(req.Name) || req.Name.Length > 100 || req.Note?.Length > 1000
            || performed > now.AddMinutes(5) || performed < now.AddYears(-1))
        {
            return VisionResult<VisionRecordDto>.Fail(VisionProblems.Validation, "Give the eye (right, left or both), the procedure (up to 100 characters) and when it was performed (within the last year).");
        }

        if (await RequirePatientAsync(patientId, req.EncounterId, ct).ConfigureAwait(false) is { } problem)
        {
            return VisionResult<VisionRecordDto>.Fail(problem.Code, problem.Message);
        }

        var schedule = await ScheduleAsync(ct).ConfigureAwait(false);
        if (schedule is null)
        {
            return VisionResult<VisionRecordDto>.Fail(VisionProblems.Validation, "The follow-up schedule setting must be comma-separated days, e.g. 1,7,30.");
        }

        var procedure = new EyeProcedure
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PatientId = patientId, EncounterId = req.EncounterId, Eye = req.Eye, Name = req.Name.Trim(),
            Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(), PerformedAt = performed, PerformedBy = ctx.UserId!.Value,
        };
        db.Procedures.Add(procedure);
        var performedOn = DateOnly.FromDateTime(performed.UtcDateTime);
        foreach (var days in schedule)
        {
            var id = Guid.CreateVersion7(now);
            var started = await workflows.StartManagedAsync(FollowUpWorkflow, "specialty.vision.follow-up", id.ToString(), null,
                new WorkflowOwnership(ModuleId, $"/clinic/vision/patients/{patientId}"), user, ct).ConfigureAwait(false);
            if (started.Instance is not { } wf)
            {
                db.ChangeTracker.Clear();
                return started.ProblemCode == WorkflowProblems.UnknownDefinition
                    ? VisionResult<VisionRecordDto>.Fail(VisionProblems.WorkflowNotConfigured, $"The '{FollowUpWorkflow}' workflow is not published for this organization (the eye-clinic template includes it).")
                    : VisionResult<VisionRecordDto>.Fail(VisionProblems.Conflict, started.Problem ?? "The follow-up could not be scheduled.");
            }

            db.FollowUps.Add(new ProcedureFollowUp
            {
                Id = id, TenantId = procedure.TenantId, ProcedureId = procedure.Id, PatientId = patientId, DueOn = performedOn.AddDays(days),
                WorkflowInstanceId = wf.Id, State = wf.State, StateLabel = wf.StateLabel, Closed = wf.Completed,
            });
        }

        await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.vision.procedure.recorded", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["procedureId"] = procedure.Id, ["eye"] = procedure.Eye, ["followUps"] = schedule.Count }), ct).ConfigureAwait(false);
        return await RecordAsync(patientId, user, ct).ConfigureAwait(false);
    }

    public async Task<VisionResult<VisionRecordDto>> FollowUpStepAsync(Guid patientId, Guid followUpId, string transitionId, FollowUpStepRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (await db.FollowUps.SingleOrDefaultAsync(f => f.Id == followUpId && group.Contains(f.PatientId), ct).ConfigureAwait(false) is not { } f)
        {
            return VisionResult<VisionRecordDto>.Fail(VisionProblems.NotFound, "Follow-up not found.");
        }

        if (transitionId == "review" && (string.IsNullOrWhiteSpace(req.Comment) || req.Comment.Length > 2000))
        {
            return VisionResult<VisionRecordDto>.Fail(VisionProblems.Validation, "Record what was found at the follow-up visit (up to 2000 characters).");
        }

        var taken = await workflows.TakeAsync(f.WorkflowInstanceId, transitionId, user, req.Comment, req.SignatureMeaning, ct).ConfigureAwait(false);
        if (taken.Instance is not { } wf)
        {
            return VisionResult<VisionRecordDto>.Fail(taken.ProblemCode ?? VisionProblems.Conflict, taken.Problem ?? "The step could not be taken.");
        }

        if (transitionId == "review")
        {
            (f.ReviewNote, f.ReviewedAt, f.ReviewedBy) = (req.Comment!.Trim(), clock.GetUtcNow(), ctx.UserId!.Value);
        }

        (f.State, f.StateLabel, f.Closed) = (wf.State, wf.StateLabel.Length > 100 ? wf.StateLabel[..100] : wf.StateLabel, wf.Completed);
        await db.SaveChangesWithAuditAsync(new AuditRecord($"specialty.vision.follow-up.{transitionId}", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["followUpId"] = f.Id, ["state"] = wf.State }), ct).ConfigureAwait(false);
        return await RecordAsync(patientId, user, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ProcedureFollowUpDto>> DueFollowUpsAsync(int days, ClaimsPrincipal user, CancellationToken ct)
    {
        var until = Today().AddDays(Math.Clamp(days, 0, 365));
        return await FollowUpDtosAsync(db.FollowUps.Where(f => !f.Closed && f.DueOn <= until), user, ct, withPatients: true).ConfigureAwait(false);
    }

    private async Task<List<ProcedureFollowUpDto>> FollowUpDtosAsync(IQueryable<ProcedureFollowUp> q, ClaimsPrincipal user, CancellationToken ct, bool withPatients = false)
    {
        var rows = await (from f in q.AsNoTracking()
                          join p in db.Procedures on f.ProcedureId equals p.Id
                          orderby f.DueOn
                          select new { f, p.Name, p.Eye }).Take(500).ToListAsync(ct).ConfigureAwait(false);
        var patients = withPatients
            ? await clinic.DescribePatientsAsync(rows.Select(r => r.f.PatientId).Distinct().ToList(), ct).ConfigureAwait(false)
            : new Dictionary<Guid, PatientRef>();
        var today = Today();
        var result = new List<ProcedureFollowUpDto>(rows.Count);
        foreach (var r in rows)
        {
            var wf = r.f.Closed ? null : await workflows.GetAsync(r.f.WorkflowInstanceId, user, ct).ConfigureAwait(false);
            var patient = patients.GetValueOrDefault(r.f.PatientId);
            result.Add(new ProcedureFollowUpDto(r.f.Id, r.f.ProcedureId, r.f.PatientId, patient?.DisplayName, patient?.Mrn, r.Name, r.Eye, r.f.DueOn, r.f.State, r.f.StateLabel,
                r.f.Closed, !r.f.Closed && r.f.DueOn < today, r.f.ReviewNote,
                wf?.Available.Select(a => new FollowUpAction(a.Id, a.Label, a.RequiresESignature)).ToList() ?? []));
        }

        return result;
    }

    internal static IEnumerable<(string Field, string Message)> Refraction(EyeEntry e)
    {
        static bool Quarter(decimal v) => v * 4 == decimal.Truncate(v * 4);
        if (e.Sphere is { } s && (s is < -30 or > 30 || !Quarter(s))) { yield return ("sphere", "between -30.00 and +30.00 in 0.25 steps"); }
        if (e.Cylinder is { } c && (c is < -10 or > 10 || !Quarter(c))) { yield return ("cylinder", "between -10.00 and +10.00 in 0.25 steps"); }
        if (e.Cylinder is { } cyl && cyl != 0 && e.Axis is not (>= 1 and <= 180)) { yield return ("axis", "required with a cylinder: 1 to 180 degrees"); }
        if ((e.Cylinder is null or 0) && e.Axis is not null) { yield return ("axis", "only with a cylinder"); }
        if (e.Add is { } a && (a is < 0 or > 4 || !Quarter(a))) { yield return ("add", "between 0.00 and +4.00 in 0.25 steps"); }
    }

    private async Task<List<int>?> ScheduleAsync(CancellationToken ct)
    {
        var text = (await settings.GetAsync("specialty.vision.followUp.scheduleDays", null, ct).ConfigureAwait(false)).Value.GetString() ?? "";
        var days = new List<int>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var d) || d is < 0 or > 730)
            {
                return null;
            }

            days.Add(d);
        }

        return days.Count is > 0 and <= 12 ? days.Distinct().Order().ToList() : null;
    }

    private async Task<decimal> IopReferenceAsync(CancellationToken ct) =>
        (await settings.GetAsync("specialty.vision.iop.upperReference", null, ct).ConfigureAwait(false)).Value.GetDecimal();

    private static EyeMeasurementDto? Dto(EyeMeasurement? m, decimal reference) =>
        m is null ? null : new EyeMeasurementDto(m.Eye, m.VisualAcuity, m.IopMmHg, m.IopMmHg > reference, m.Sphere, m.Cylinder, m.Axis, m.AddPower,
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(m.Details, Json) ?? []);

    private async Task<(string Code, string Message)?> RequirePatientAsync(Guid patientId, Guid? encounterId, CancellationToken ct)
    {
        if (await clinic.OpenPatientAsync(patientId, "vision-record", ct).ConfigureAwait(false) is not { } patient)
        {
            return (VisionProblems.NotFound, "Patient not found.");
        }

        if (patient.MergedIntoId is not null)
        {
            return (ClinicProblems.PatientMerged, "This record was merged into another patient record. Open that record to add anything new.");
        }

        if (encounterId is { } eid && (await clinic.GetEncounterAsync(eid, ct).ConfigureAwait(false))?.PatientId != patientId)
        {
            return (VisionProblems.Validation, "The encounter does not belong to this patient.");
        }

        return await clinic.HasTreatmentConsentAsync(patientId, ct).ConfigureAwait(false)
            ? null
            : (VisionProblems.ConsentRequired, "The patient's consent to treatment is not recorded.");
    }

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
}
