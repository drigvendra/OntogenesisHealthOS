using System.Security.Claims;
using System.Text.Json;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Workflows.Contracts;
using HealthOS.Modules.Sdk.Configuration;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using HealthOS.Specialty.Dental.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Specialty.Dental;

public sealed class ToothFinding
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public Guid? EncounterId { get; set; }
    public short Tooth { get; set; }
    public string Surfaces { get; set; } = "";
    public required string Condition { get; set; }
    public string? Note { get; set; }
    public string Details { get; set; } = "{}";
    public int? FormVersion { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public Guid RecordedBy { get; set; }
    public DateTimeOffset? EnteredInErrorAt { get; set; }
    public Guid? EnteredInErrorBy { get; set; }
    public string? ErrorReason { get; set; }
}

public sealed class TreatmentItem
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public short? Tooth { get; set; }
    public string Surfaces { get; set; } = "";
    public required string Procedure { get; set; }
    public string? Note { get; set; }
    public Guid WorkflowInstanceId { get; set; }
    public required string Stage { get; set; }
    public required string StageLabel { get; set; }
    public bool Finished { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class Recall
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public DateOnly DueOn { get; set; }
    public required string Reason { get; set; }
    public required string Status { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public Guid? ClosedBy { get; set; }
}

public sealed class DentalImage
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public Guid? EncounterId { get; set; }
    public Guid CoreDocumentId { get; set; }
    public required string Kind { get; set; }
    public short? Tooth { get; set; }
    public DateOnly TakenOn { get; set; }
    public string? Note { get; set; }
    public required string FileName { get; set; }
    public required string ContentType { get; set; }
    public long SizeBytes { get; set; }
    public DateTimeOffset UploadedAt { get; set; }
    public Guid UploadedBy { get; set; }
    public DateTimeOffset? EnteredInErrorAt { get; set; }
    public Guid? EnteredInErrorBy { get; set; }
    public string? ErrorReason { get; set; }
}

public sealed class DentalDbContext(DbContextOptions<DentalDbContext> options) : ModuleDbContext(options)
{
    public const string SchemaName = "specialty_dental";

    protected override string Schema => SchemaName;

    public DbSet<ToothFinding> Findings => Set<ToothFinding>();
    public DbSet<TreatmentItem> Items => Set<TreatmentItem>();
    public DbSet<Recall> Recalls => Set<Recall>();
    public DbSet<DentalImage> Images => Set<DentalImage>();
    public DbSet<PerioExam> PerioExams => Set<PerioExam>();
    public DbSet<PerioTooth> PerioTeeth => Set<PerioTooth>();
    public DbSet<LabOrder> LabOrders => Set<LabOrder>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.Entity<PerioExam>(e =>
        {
            e.ToTable("perio_exam");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.EncounterId).HasColumnName("encounter_id");
            e.Property(x => x.RecordedAt).HasColumnName("recorded_at");
            e.Property(x => x.RecordedBy).HasColumnName("recorded_by");
            e.Property(x => x.Note).HasColumnName("note");
            e.Property(x => x.CorrectsExamId).HasColumnName("corrects_exam_id");
            e.Property(x => x.CorrectionReason).HasColumnName("correction_reason");
        });
        modelBuilder.Entity<PerioTooth>(e =>
        {
            e.ToTable("perio_tooth");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.ExamId).HasColumnName("exam_id");
            e.Property(x => x.Tooth).HasColumnName("tooth");
            e.Property(x => x.Missing).HasColumnName("missing");
            e.Property(x => x.Sites).HasColumnName("sites").HasColumnType("jsonb");
            e.Property(x => x.Mobility).HasColumnName("mobility");
            e.Property(x => x.Furcation).HasColumnName("furcation");
        });
        modelBuilder.Entity<LabOrder>(e =>
        {
            e.ToTable("lab_order");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.Number).HasColumnName("number");
            e.Property(x => x.TreatmentItemId).HasColumnName("treatment_item_id");
            e.Property(x => x.LabName).HasColumnName("lab_name");
            e.Property(x => x.WorkType).HasColumnName("work_type");
            e.Property(x => x.Teeth).HasColumnName("teeth");
            e.Property(x => x.Shade).HasColumnName("shade");
            e.Property(x => x.Material).HasColumnName("material");
            e.Property(x => x.Instructions).HasColumnName("instructions");
            e.Property(x => x.DueOn).HasColumnName("due_on");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.SentAt).HasColumnName("sent_at");
            e.Property(x => x.ReceivedAt).HasColumnName("received_at");
            e.Property(x => x.FittedAt).HasColumnName("fitted_at");
            e.Property(x => x.CancelledAt).HasColumnName("cancelled_at");
            e.Property(x => x.CancelReason).HasColumnName("cancel_reason");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
            e.Property(x => x.UpdatedBy).HasColumnName("updated_by");
        });
        modelBuilder.Entity<DentalImage>(e =>
        {
            e.ToTable("image");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.EncounterId).HasColumnName("encounter_id");
            e.Property(x => x.CoreDocumentId).HasColumnName("core_document_id");
            e.Property(x => x.Kind).HasColumnName("kind");
            e.Property(x => x.Tooth).HasColumnName("tooth");
            e.Property(x => x.TakenOn).HasColumnName("taken_on");
            e.Property(x => x.Note).HasColumnName("note");
            e.Property(x => x.FileName).HasColumnName("file_name");
            e.Property(x => x.ContentType).HasColumnName("content_type");
            e.Property(x => x.SizeBytes).HasColumnName("size_bytes");
            e.Property(x => x.UploadedAt).HasColumnName("uploaded_at");
            e.Property(x => x.UploadedBy).HasColumnName("uploaded_by");
            e.Property(x => x.EnteredInErrorAt).HasColumnName("entered_in_error_at");
            e.Property(x => x.EnteredInErrorBy).HasColumnName("entered_in_error_by");
            e.Property(x => x.ErrorReason).HasColumnName("error_reason");
        });
        modelBuilder.Entity<ToothFinding>(e =>
        {
            e.ToTable("tooth_finding");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.EncounterId).HasColumnName("encounter_id");
            e.Property(x => x.Tooth).HasColumnName("tooth");
            e.Property(x => x.Surfaces).HasColumnName("surfaces");
            e.Property(x => x.Condition).HasColumnName("condition");
            e.Property(x => x.Note).HasColumnName("note");
            e.Property(x => x.Details).HasColumnName("details").HasColumnType("jsonb");
            e.Property(x => x.FormVersion).HasColumnName("form_version");
            e.Property(x => x.RecordedAt).HasColumnName("recorded_at");
            e.Property(x => x.RecordedBy).HasColumnName("recorded_by");
            e.Property(x => x.EnteredInErrorAt).HasColumnName("entered_in_error_at");
            e.Property(x => x.EnteredInErrorBy).HasColumnName("entered_in_error_by");
            e.Property(x => x.ErrorReason).HasColumnName("error_reason");
        });
        modelBuilder.Entity<TreatmentItem>(e =>
        {
            e.ToTable("treatment_item");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.Tooth).HasColumnName("tooth");
            e.Property(x => x.Surfaces).HasColumnName("surfaces");
            e.Property(x => x.Procedure).HasColumnName("procedure");
            e.Property(x => x.Note).HasColumnName("note");
            e.Property(x => x.WorkflowInstanceId).HasColumnName("workflow_instance_id");
            e.Property(x => x.Stage).HasColumnName("stage");
            e.Property(x => x.StageLabel).HasColumnName("stage_label");
            e.Property(x => x.Finished).HasColumnName("finished");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        });
        modelBuilder.Entity<Recall>(e =>
        {
            e.ToTable("recall");
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.TenantId).HasColumnName("tenant_id");
            e.Property(x => x.PatientId).HasColumnName("patient_id");
            e.Property(x => x.DueOn).HasColumnName("due_on");
            e.Property(x => x.Reason).HasColumnName("reason");
            e.Property(x => x.Status).HasColumnName("status");
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.CreatedBy).HasColumnName("created_by");
            e.Property(x => x.ClosedAt).HasColumnName("closed_at");
            e.Property(x => x.ClosedBy).HasColumnName("closed_by");
        });
    }
}

public sealed record DentalResult<T>(T? Value, string? Code = null, string? Problem = null, IReadOnlyDictionary<string, string>? Errors = null)
{
    public static DentalResult<T> Ok(T v) => new(v);

    public static DentalResult<T> Fail(string code, string problem, IReadOnlyDictionary<string, string>? errors = null) => new(default, code, problem, errors);
}

public sealed record RecordFindingRequest(Guid? EncounterId, Dictionary<string, JsonElement> Values);

public sealed record EnteredInErrorRequest(string Reason);

public sealed record PlanItemRequest(int? Tooth, IReadOnlyList<string>? Surfaces, string Procedure, string? Note);

public sealed record StageRequest(string? Comment, string? SignatureMeaning);

public sealed record RecallRequest(DateOnly? DueOn, int? Months, string Reason);

public sealed record CloseRecallRequest(bool Cancelled);

/// <summary>
/// Odontogram, treatment plan and recalls on top of ClinicOS. Findings are validated against the organization's published
/// "dental-finding" form (or the built-in default), so options are configured without code changes. Treatment items move
/// through the published "treatment-plan" workflow (managed by this pack). Findings are permanent; mistakes are marked as
/// entered in error. Recording clinical data needs the patient's treatment consent.
/// </summary>
public sealed class DentalService(
    DentalDbContext db, IClinicRecords clinic, IPatientMessaging messaging, DentalImageService images, IWorkflowEngine workflows, IDefinitionProvider definitions, ISettingsReader settings,
    IMemberDirectory members, HealthOS.Modules.Sdk.Security.IPermissionEvaluator permissions, IRequestContext ctx, TimeProvider clock)
{
    public const string ReadPermission = "specialty.dental.chart.read";
    public const string WritePermission = "specialty.dental.chart.write";
    public const string FindingForm = "dental-finding";
    public const string PlanWorkflow = "treatment-plan";
    private const string ModuleId = "specialty.dental";

    private static readonly (char Letter, string Name)[] SurfaceNames = [('M', "mesial"), ('O', "occlusal"), ('D', "distal"), ('B', "buccal"), ('L', "lingual")];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Built-in finding form, used when the organization has not published its own "dental-finding" form.</summary>
    internal static readonly FormDefinition DefaultForm = new()
    {
        Code = FindingForm, Title = "Tooth finding",
        Fields =
        [
            new FieldDefinition { Id = "tooth", Label = "Tooth (FDI notation)", Type = FieldType.Integer, Required = true, Min = 11, Max = 85 },
            new FieldDefinition { Id = "surface", Label = "Surfaces", Type = FieldType.MultiChoice, Options = ["mesial", "distal", "occlusal", "buccal", "lingual"] },
            new FieldDefinition { Id = "finding", Label = "Finding", Type = FieldType.Choice, Required = true, Options = ["sound", "caries", "fracture", "missing", "restoration", "other"] },
            new FieldDefinition
            {
                Id = "findingNote", Label = "Describe the finding", Type = FieldType.Text, MaxLength = 300,
                RequiredWhen = new Condition { Field = "finding", Op = "equals", Value = JsonSerializer.SerializeToElement("other") },
            },
            new FieldDefinition { Id = "recallMonths", Label = "Recall in (months)", Type = FieldType.Integer, Min = 1, Max = 36 },
        ],
    };

    public static bool IsFdiTooth(int t) => (t / 10 is >= 1 and <= 4 && t % 10 is >= 1 and <= 8) || (t / 10 is >= 5 and <= 8 && t % 10 is >= 1 and <= 5);

    public async Task<(FormDefinition Form, int? Version)> FormAsync(CancellationToken ct) =>
        await definitions.GetAsync("form", FindingForm, null, ct).ConfigureAwait(false) is { } d
            ? (d.Document.Deserialize<FormDefinition>(Json)!, d.Version)
            : (DefaultForm, null);

    public async Task<DentalResult<DentalChartDto>> ChartAsync(Guid patientId, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await clinic.OpenPatientAsync(patientId, "dental-chart", ct).ConfigureAwait(false) is not { } patient)
        {
            return DentalResult<DentalChartDto>.Fail(DentalProblems.NotFound, "Patient not found.");
        }

        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        var findings = await db.Findings.AsNoTracking().Where(f => group.Contains(f.PatientId)).OrderByDescending(f => f.RecordedAt).ToListAsync(ct).ConfigureAwait(false);
        var teeth = findings.Where(f => f.EnteredInErrorAt is null).GroupBy(f => f.Tooth)
            .Select(g => g.First()).OrderBy(f => f.Tooth).Select(f => new ToothState(f.Tooth, f.Condition, f.Surfaces, f.RecordedAt)).ToList();
        var names = new Dictionary<Guid, string?>();
        var findingDtos = new List<FindingDto>();
        foreach (var f in findings)
        {
            if (!names.TryGetValue(f.RecordedBy, out var name))
            {
                names[f.RecordedBy] = name = (await members.FindActiveMemberAsync(f.RecordedBy, ct).ConfigureAwait(false))?.DisplayName;
            }

            findingDtos.Add(new FindingDto(f.Id, f.Tooth, f.Surfaces, f.Condition, f.Note,
                JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(f.Details, Json) ?? [], f.EncounterId, f.RecordedAt, name, f.EnteredInErrorAt is not null, f.ErrorReason));
        }

        var plan = new List<TreatmentItemDto>();
        foreach (var item in await db.Items.AsNoTracking().Where(i => group.Contains(i.PatientId)).OrderByDescending(i => i.CreatedAt).ToListAsync(ct).ConfigureAwait(false))
        {
            plan.Add(await ItemDtoAsync(item, user, ct).ConfigureAwait(false));
        }

        var (form, version) = await FormAsync(ct).ConfigureAwait(false);
        var today = Today();
        var recalls = (await db.Recalls.AsNoTracking().Where(r => group.Contains(r.PatientId)).OrderByDescending(r => r.DueOn).ToListAsync(ct).ConfigureAwait(false))
            .Select(r => new RecallDto(r.Id, r.PatientId, patient.DisplayName, patient.Mrn, r.DueOn, r.Reason, r.Status, r.Status == "open" && r.DueOn < today)).ToList();
        return DentalResult<DentalChartDto>.Ok(new DentalChartDto(patient.Id, patient.DisplayName, patient.Mrn, teeth, findingDtos, plan, recalls,
            new FindingFormInfo(version is null ? "built-in" : "published", version,
                form.Fields.FirstOrDefault(f => f.Id == "finding")?.Options ?? [], form.Fields.FirstOrDefault(f => f.Id == "surface")?.Options ?? [],
                form.Fields.Any(f => f.Id == "recallMonths")),
            await images.ListAsync(patientId, ct).ConfigureAwait(false),
            (await permissions.EvaluateAsync(user, WritePermission, ct).ConfigureAwait(false)).Granted));
    }

    public async Task<DentalResult<DentalChartDto>> RecordFindingAsync(Guid patientId, RecordFindingRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (await RequirePatientAsync(patientId, req.EncounterId, ct).ConfigureAwait(false) is { } problem)
        {
            return DentalResult<DentalChartDto>.Fail(problem.Code, problem.Message);
        }

        var values = req.Values ?? [];
        var (form, version) = await FormAsync(ct).ConfigureAwait(false);
        if (form.Fields.All(f => f.Id != "tooth") || form.Fields.All(f => f.Id != "finding"))
        {
            return DentalResult<DentalChartDto>.Fail(DentalProblems.Validation, "The published dental-finding form must have 'tooth' and 'finding' fields.");
        }

        var errors = FormEngine.ValidateValues(form, values);
        if (errors.Count > 0)
        {
            return DentalResult<DentalChartDto>.Fail(DentalProblems.Validation, "Check the highlighted fields.", errors);
        }

        var tooth = values["tooth"].GetInt32();
        if (!IsFdiTooth(tooth))
        {
            return DentalResult<DentalChartDto>.Fail(DentalProblems.Validation, "Use FDI notation (11-48 permanent, 51-85 primary teeth).",
                new Dictionary<string, string> { ["tooth"] = "not an FDI tooth number" });
        }

        var surfaces = values.TryGetValue("surface", out var s) && s.ValueKind == JsonValueKind.Array
            ? Surfaces(s.EnumerateArray().Select(x => x.GetString() ?? ""))
            : "";
        var now = clock.GetUtcNow();
        var structural = new HashSet<string>(StringComparer.Ordinal) { "tooth", "surface", "finding", "findingNote" };
        var finding = new ToothFinding
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PatientId = patientId, EncounterId = req.EncounterId, Tooth = (short)tooth,
            Surfaces = surfaces, Condition = values["finding"].GetString()!, Note = values.TryGetValue("findingNote", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null,
            Details = JsonSerializer.Serialize(values.Where(kv => !structural.Contains(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value), Json),
            FormVersion = version, RecordedAt = now, RecordedBy = ctx.UserId!.Value,
        };
        db.Findings.Add(finding);
        Recall? recallFromFinding = null;
        if (values.TryGetValue("recallMonths", out var rm) && rm.ValueKind == JsonValueKind.Number)
        {
            recallFromFinding = NewRecall(patientId, Today().AddMonths(rm.GetInt32()), $"Review tooth {tooth} ({finding.Condition})");
            db.Recalls.Add(recallFromFinding);
        }

        await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.dental.finding.recorded", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["findingId"] = finding.Id, ["tooth"] = tooth, ["formVersion"] = version }), ct).ConfigureAwait(false);
        if (recallFromFinding is not null)
        {
            await messaging.QueueForDayAsync(patientId, MessageKinds.RecallReminder, recallFromFinding.Id, recallFromFinding.DueOn, ct).ConfigureAwait(false);
        }
        return await ChartAsync(patientId, user, ct).ConfigureAwait(false);
    }

    public async Task<DentalResult<DentalChartDto>> MarkInErrorAsync(Guid patientId, Guid findingId, EnteredInErrorRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Length > 500)
        {
            return DentalResult<DentalChartDto>.Fail(DentalProblems.Validation, "Give the reason (up to 500 characters).");
        }

        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (await db.Findings.SingleOrDefaultAsync(f => f.Id == findingId && group.Contains(f.PatientId), ct).ConfigureAwait(false) is not { } f)
        {
            return DentalResult<DentalChartDto>.Fail(DentalProblems.NotFound, "Finding not found.");
        }

        if (f.EnteredInErrorAt is not null)
        {
            return DentalResult<DentalChartDto>.Fail(DentalProblems.Conflict, "This finding is already marked as entered in error.");
        }

        f.EnteredInErrorAt = clock.GetUtcNow();
        f.EnteredInErrorBy = ctx.UserId!.Value;
        f.ErrorReason = req.Reason.Trim();
        await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.dental.finding.entered-in-error", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["findingId"] = f.Id }), ct).ConfigureAwait(false);
        return await ChartAsync(patientId, user, ct).ConfigureAwait(false);
    }

    public async Task<DentalResult<DentalChartDto>> PlanAsync(Guid patientId, PlanItemRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(req.Procedure) || req.Procedure.Length > 100 || req.Note?.Length > 500 || (req.Tooth is { } t && !IsFdiTooth(t)))
        {
            return DentalResult<DentalChartDto>.Fail(DentalProblems.Validation, "Give the procedure (up to 100 characters), a valid FDI tooth if any, and a note of up to 500 characters.");
        }

        if (await RequirePatientAsync(patientId, null, ct).ConfigureAwait(false) is { } problem)
        {
            return DentalResult<DentalChartDto>.Fail(problem.Code, problem.Message);
        }

        var now = clock.GetUtcNow();
        var id = Guid.CreateVersion7(now);
        var started = await workflows.StartManagedAsync(PlanWorkflow, "specialty.dental.treatment-item", id.ToString(), null,
            new WorkflowOwnership(ModuleId, $"/clinic/dental/patients/{patientId}"), user, ct).ConfigureAwait(false);
        if (started.Instance is not { } wf)
        {
            return started.ProblemCode == WorkflowProblems.UnknownDefinition
                ? DentalResult<DentalChartDto>.Fail(DentalProblems.WorkflowNotConfigured, $"The '{PlanWorkflow}' workflow is not published for this organization (the dental-clinic template includes it).")
                : DentalResult<DentalChartDto>.Fail(DentalProblems.Conflict, started.Problem ?? "The plan item could not be started.");
        }

        db.Items.Add(new TreatmentItem
        {
            Id = id, TenantId = ctx.TenantId!.Value, PatientId = patientId, Tooth = req.Tooth is { } tooth ? (short)tooth : null,
            Surfaces = Surfaces(req.Surfaces ?? []), Procedure = req.Procedure.Trim(), Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(),
            WorkflowInstanceId = wf.Id, Stage = wf.State, StageLabel = wf.StateLabel, Finished = wf.Completed, CreatedAt = now, CreatedBy = ctx.UserId!.Value, UpdatedAt = now,
        });
        await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.dental.treatment.planned", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["itemId"] = id, ["tooth"] = req.Tooth }), ct).ConfigureAwait(false);
        return await ChartAsync(patientId, user, ct).ConfigureAwait(false);
    }

    public async Task<DentalResult<DentalChartDto>> StageAsync(Guid patientId, Guid itemId, string transitionId, StageRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (await db.Items.SingleOrDefaultAsync(i => i.Id == itemId && group.Contains(i.PatientId), ct).ConfigureAwait(false) is not { } item)
        {
            return DentalResult<DentalChartDto>.Fail(DentalProblems.NotFound, "Treatment item not found.");
        }

        var taken = await workflows.TakeAsync(item.WorkflowInstanceId, transitionId, user, req.Comment, req.SignatureMeaning, ct).ConfigureAwait(false);
        if (taken.Instance is not { } wf)
        {
            return DentalResult<DentalChartDto>.Fail(taken.ProblemCode ?? DentalProblems.Conflict, taken.Problem ?? "The step could not be taken.");
        }

        (item.Stage, item.StageLabel, item.Finished, item.UpdatedAt) = (wf.State, wf.StateLabel.Length > 100 ? wf.StateLabel[..100] : wf.StateLabel, wf.Completed, clock.GetUtcNow());
        await db.SaveChangesWithAuditAsync(new AuditRecord($"specialty.dental.treatment.{transitionId}", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["itemId"] = item.Id, ["stage"] = wf.State }), ct).ConfigureAwait(false);
        return await ChartAsync(patientId, user, ct).ConfigureAwait(false);
    }

    public async Task<DentalResult<DentalChartDto>> AddRecallAsync(Guid patientId, RecallRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        var months = req.Months ?? (int)(await settings.GetAsync("specialty.dental.recall.defaultMonths", null, ct).ConfigureAwait(false)).Value.GetInt64();
        var due = req.DueOn ?? Today().AddMonths(months);
        if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Length > 300 || due < Today() || due > Today().AddYears(5))
        {
            return DentalResult<DentalChartDto>.Fail(DentalProblems.Validation, "Give a reason (up to 300 characters) and a due date within five years.");
        }

        if (await RequirePatientAsync(patientId, null, ct).ConfigureAwait(false) is { } problem)
        {
            return DentalResult<DentalChartDto>.Fail(problem.Code, problem.Message);
        }

        var recall = NewRecall(patientId, due, req.Reason.Trim());
        db.Recalls.Add(recall);
        await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.dental.recall.created", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["recallId"] = recall.Id }), ct).ConfigureAwait(false);
        await messaging.QueueForDayAsync(patientId, MessageKinds.RecallReminder, recall.Id, recall.DueOn, ct).ConfigureAwait(false);
        return await ChartAsync(patientId, user, ct).ConfigureAwait(false);
    }

    public async Task<DentalResult<DentalChartDto>> CloseRecallAsync(Guid patientId, Guid recallId, CloseRecallRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (await db.Recalls.SingleOrDefaultAsync(r => r.Id == recallId && group.Contains(r.PatientId), ct).ConfigureAwait(false) is not { } r)
        {
            return DentalResult<DentalChartDto>.Fail(DentalProblems.NotFound, "Recall not found.");
        }

        if (r.Status != "open")
        {
            return DentalResult<DentalChartDto>.Fail(DentalProblems.Conflict, "The recall is already closed.");
        }

        (r.Status, r.ClosedAt, r.ClosedBy) = (req.Cancelled ? "cancelled" : "done", clock.GetUtcNow(), ctx.UserId!.Value);
        await db.SaveChangesWithAuditAsync(new AuditRecord($"specialty.dental.recall.{r.Status}", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["recallId"] = r.Id }), ct).ConfigureAwait(false);
        await messaging.CancelAsync(MessageKinds.RecallReminder, r.Id, $"Recall {r.Status}", ct).ConfigureAwait(false);
        return await ChartAsync(patientId, user, ct).ConfigureAwait(false);
    }

    /// <summary>Open recalls due within the next <paramref name="days"/> days (and overdue ones).</summary>
    public async Task<IReadOnlyList<RecallDto>> DueRecallsAsync(int days, CancellationToken ct)
    {
        var until = Today().AddDays(Math.Clamp(days, 0, 365));
        var rows = await db.Recalls.AsNoTracking().Where(r => r.Status == "open" && r.DueOn <= until).OrderBy(r => r.DueOn).Take(500).ToListAsync(ct).ConfigureAwait(false);
        var patients = await clinic.DescribePatientsAsync(rows.Select(r => r.PatientId).Distinct().ToList(), ct).ConfigureAwait(false);
        var today = Today();
        return rows.Select(r => new RecallDto(r.Id, r.PatientId, patients.GetValueOrDefault(r.PatientId)?.DisplayName, patients.GetValueOrDefault(r.PatientId)?.Mrn,
            r.DueOn, r.Reason, r.Status, r.DueOn < today)).ToList();
    }

    private async Task<TreatmentItemDto> ItemDtoAsync(TreatmentItem i, ClaimsPrincipal user, CancellationToken ct)
    {
        var wf = i.Finished ? null : await workflows.GetAsync(i.WorkflowInstanceId, user, ct).ConfigureAwait(false);
        return new TreatmentItemDto(i.Id, i.Tooth, i.Surfaces, i.Procedure, i.Note, i.Stage, i.StageLabel, i.Finished,
            wf?.Available.Select(a => new StageAction(a.Id, a.Label, a.RequiresESignature)).ToList() ?? [], i.CreatedAt);
    }

    internal async Task<(string Code, string Message)?> RequirePatientAsync(Guid patientId, Guid? encounterId, CancellationToken ct)
    {
        if (await clinic.OpenPatientAsync(patientId, "dental-record", ct).ConfigureAwait(false) is not { } patient)
        {
            return (DentalProblems.NotFound, "Patient not found.");
        }

        if (patient.MergedIntoId is not null)
        {
            return (ClinicProblems.PatientMerged, "This record was merged into another patient record. Open that record to add anything new.");
        }

        if (encounterId is { } eid && (await clinic.GetEncounterAsync(eid, ct).ConfigureAwait(false))?.PatientId != patientId)
        {
            return (DentalProblems.Validation, "The encounter does not belong to this patient.");
        }

        return await clinic.HasTreatmentConsentAsync(patientId, ct).ConfigureAwait(false)
            ? null
            : (DentalProblems.ConsentRequired, "The patient's consent to treatment is not recorded.");
    }

    private Recall NewRecall(Guid patientId, DateOnly due, string reason) => new()
    {
        Id = Guid.CreateVersion7(clock.GetUtcNow()), TenantId = ctx.TenantId!.Value, PatientId = patientId, DueOn = due, Reason = reason.Length > 300 ? reason[..300] : reason,
        Status = "open", CreatedAt = clock.GetUtcNow(), CreatedBy = ctx.UserId!.Value,
    };

    private static string Surfaces(IEnumerable<string> names)
    {
        var set = names.Select(n => n.Trim().ToLowerInvariant()).ToHashSet();
        return string.Concat(SurfaceNames.Where(s => set.Contains(s.Name) || set.Contains(s.Letter.ToString().ToLowerInvariant())).Select(s => s.Letter));
    }

    private DateOnly Today() => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
}
