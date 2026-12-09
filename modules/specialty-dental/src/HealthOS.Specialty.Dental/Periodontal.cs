using System.Text.Json;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using HealthOS.Specialty.Dental.Contracts;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.Specialty.Dental;

public sealed class PerioExam
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid PatientId { get; set; }
    public Guid? EncounterId { get; set; }
    public DateTimeOffset RecordedAt { get; set; }
    public Guid RecordedBy { get; set; }
    public string? Note { get; set; }
    public Guid? CorrectsExamId { get; set; }
    public string? CorrectionReason { get; set; }
}

public sealed class PerioTooth
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public Guid ExamId { get; set; }
    public short Tooth { get; set; }
    public bool Missing { get; set; }
    public string Sites { get; set; } = "[]";
    public short? Mobility { get; set; }
    public short? Furcation { get; set; }
}

/// <summary>One probing site. Depth and recession in millimetres; recession is negative for gingival overgrowth.</summary>
public sealed record PerioSite(int? Depth, int? Recession, bool Bleeding);

/// <summary>A tooth on the chart: six sites in the order DB, B, MB, DL, L, ML (buccal then lingual/palatal, distal to mesial).</summary>
public sealed record PerioToothEntry(int Tooth, bool Missing, IReadOnlyList<PerioSite>? Sites, int? Mobility, int? Furcation);

public sealed record PerioExamRequest(Guid? EncounterId, string? Note, IReadOnlyList<PerioToothEntry>? Teeth, Guid? CorrectsExamId, string? CorrectionReason);

/// <summary>Counts over the measured sites — a display aid for the clinician, not a diagnosis or a staging.</summary>
public sealed record PerioSummary(int TeethPresent, int SitesMeasured, int BleedingSites, decimal BleedingPercent, int SitesDepth4To5, int SitesDepth6Plus, decimal? MeanDepth);

public sealed record PerioToothDto(int Tooth, bool Missing, IReadOnlyList<PerioSite> Sites, int? Mobility, int? Furcation);

public sealed record PerioExamDto(
    Guid Id, DateTimeOffset RecordedAt, string? RecordedByName, Guid? EncounterId, string? Note, Guid? CorrectsExamId, string? CorrectionReason, bool Superseded,
    IReadOnlyList<PerioToothDto> Teeth, PerioSummary Summary);

/// <summary>
/// Periodontal charting for the permanent dentition: probing depth, recession and bleeding at six sites per tooth, with tooth
/// mobility (0–3) and furcation involvement (0–3, molars and upper first premolars). A chart is permanent; a correction is a new
/// chart referencing the one it corrects. Summary counts are shown to help the clinician compare visits; no diagnosis,
/// classification or staging is made by the software.
/// </summary>
public sealed class PeriodontalService(DentalDbContext db, DentalService dental, IClinicRecords clinic, IMemberDirectory members, IRequestContext ctx, TimeProvider clock)
{
    public const int SitesPerTooth = 6;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static bool IsPermanentTooth(int t) => t / 10 is >= 1 and <= 4 && t % 10 is >= 1 and <= 8;

    /// <summary>Furcations exist on molars and on upper first premolars (two roots).</summary>
    public static bool CanHaveFurcation(int t) => t % 10 is >= 6 and <= 8 || t is 14 or 24;

    public static IReadOnlyList<(string Field, string Message)> Validate(IReadOnlyList<PerioToothEntry>? teeth)
    {
        var errors = new List<(string, string)>();
        if (teeth is not { Count: > 0 and <= 32 })
        {
            errors.Add(("teeth", "Chart between 1 and 32 teeth."));
            return errors;
        }

        if (teeth.Select(t => t.Tooth).Distinct().Count() != teeth.Count)
        {
            errors.Add(("teeth", "Each tooth once."));
        }

        foreach (var t in teeth)
        {
            var key = $"tooth{t.Tooth}";
            if (!IsPermanentTooth(t.Tooth))
            {
                errors.Add((key, "Use FDI numbers of permanent teeth (11–48)."));
                continue;
            }

            if (t.Missing)
            {
                if (t.Sites is { Count: > 0 } || t.Mobility is not null || t.Furcation is not null)
                {
                    errors.Add((key, "A missing tooth has no measurements."));
                }

                continue;
            }

            if (t.Sites is not { Count: SitesPerTooth } sites)
            {
                errors.Add((key, "Give the six sites (DB, B, MB, DL, L, ML), leaving any unmeasured site empty."));
                continue;
            }

            if (sites.Any(s => s.Depth is < 0 or > 15))
            {
                errors.Add((key, "Probing depth is 0–15 mm."));
            }

            if (sites.Any(s => s.Recession is < -5 or > 15))
            {
                errors.Add((key, "Recession is −5 (overgrowth) to 15 mm."));
            }

            if (sites.Any(s => s.Bleeding && s.Depth is null))
            {
                errors.Add((key, "Bleeding is recorded on a probed site: enter its depth."));
            }

            if (t.Mobility is < 0 or > 3)
            {
                errors.Add((key, "Mobility is 0–3."));
            }

            if (t.Furcation is { } f && (f is < 0 or > 3 || !CanHaveFurcation(t.Tooth)))
            {
                errors.Add((key, CanHaveFurcation(t.Tooth) ? "Furcation is 0–3." : "Furcation applies to molars and upper first premolars only."));
            }
        }

        return errors;
    }

    public static PerioSummary Summarize(IReadOnlyList<PerioToothDto> teeth)
    {
        var present = teeth.Where(t => !t.Missing).ToList();
        var probed = present.SelectMany(t => t.Sites).Where(s => s.Depth is not null).ToList();
        var bleeding = probed.Count(s => s.Bleeding);
        return new PerioSummary(
            present.Count, probed.Count, bleeding,
            probed.Count == 0 ? 0 : Math.Round(100m * bleeding / probed.Count, 1),
            probed.Count(s => s.Depth is 4 or 5), probed.Count(s => s.Depth >= 6),
            probed.Count == 0 ? null : Math.Round((decimal)probed.Average(s => s.Depth!.Value), 1));
    }

    public async Task<DentalResult<IReadOnlyList<PerioExamDto>>> ListAsync(Guid patientId, CancellationToken ct)
    {
        if (await clinic.OpenPatientAsync(patientId, "perio-chart", ct).ConfigureAwait(false) is null)
        {
            return DentalResult<IReadOnlyList<PerioExamDto>>.Fail(DentalProblems.NotFound, "Patient not found.");
        }

        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        var exams = await db.PerioExams.AsNoTracking().Where(e => group.Contains(e.PatientId)).OrderByDescending(e => e.RecordedAt).ToListAsync(ct).ConfigureAwait(false);
        var ids = exams.Select(e => e.Id).ToList();
        var teeth = (await db.PerioTeeth.AsNoTracking().Where(t => ids.Contains(t.ExamId)).ToListAsync(ct).ConfigureAwait(false)).ToLookup(t => t.ExamId);
        var corrected = exams.Where(e => e.CorrectsExamId is not null).Select(e => e.CorrectsExamId!.Value).ToHashSet();
        var names = new Dictionary<Guid, string?>();
        var result = new List<PerioExamDto>();
        foreach (var e in exams)
        {
            if (!names.TryGetValue(e.RecordedBy, out var name))
            {
                names[e.RecordedBy] = name = (await members.FindActiveMemberAsync(e.RecordedBy, ct).ConfigureAwait(false))?.DisplayName;
            }

            var dtos = teeth[e.Id].OrderBy(t => Order(t.Tooth))
                .Select(t => new PerioToothDto(t.Tooth, t.Missing, JsonSerializer.Deserialize<List<PerioSite>>(t.Sites, Json) ?? [], t.Mobility, t.Furcation)).ToList();
            result.Add(new PerioExamDto(e.Id, e.RecordedAt, name, e.EncounterId, e.Note, e.CorrectsExamId, e.CorrectionReason, corrected.Contains(e.Id), dtos, Summarize(dtos)));
        }

        return DentalResult<IReadOnlyList<PerioExamDto>>.Ok(result);
    }

    public async Task<DentalResult<IReadOnlyList<PerioExamDto>>> RecordAsync(Guid patientId, PerioExamRequest req, CancellationToken ct)
    {
        var errors = Validate(req.Teeth);
        if (req.Note is { Length: > 1000 })
        {
            errors = [.. errors, ("note", "At most 1000 characters.")];
        }

        if (errors.Count > 0)
        {
            return DentalResult<IReadOnlyList<PerioExamDto>>.Fail(DentalProblems.Validation, "Check the highlighted teeth.",
                errors.GroupBy(e => e.Field).ToDictionary(g => g.Key, g => string.Join(" ", g.Select(e => e.Message))));
        }

        if (req.CorrectsExamId is not null && (string.IsNullOrWhiteSpace(req.CorrectionReason) || req.CorrectionReason.Length > 500))
        {
            return DentalResult<IReadOnlyList<PerioExamDto>>.Fail(DentalProblems.Validation, "Give the reason for the correction (up to 500 characters).");
        }

        if (await dental.RequirePatientAsync(patientId, req.EncounterId, ct).ConfigureAwait(false) is { } problem)
        {
            return DentalResult<IReadOnlyList<PerioExamDto>>.Fail(problem.Code, problem.Message);
        }

        var group = await clinic.PatientRecordIdsAsync(patientId, ct).ConfigureAwait(false);
        if (req.CorrectsExamId is { } corrects && !await db.PerioExams.AnyAsync(e => e.Id == corrects && group.Contains(e.PatientId), ct).ConfigureAwait(false))
        {
            return DentalResult<IReadOnlyList<PerioExamDto>>.Fail(DentalProblems.Validation, "The chart being corrected does not belong to this patient.");
        }

        var now = clock.GetUtcNow();
        var exam = new PerioExam
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, PatientId = patientId, EncounterId = req.EncounterId, RecordedAt = now, RecordedBy = ctx.UserId!.Value,
            Note = string.IsNullOrWhiteSpace(req.Note) ? null : req.Note.Trim(), CorrectsExamId = req.CorrectsExamId, CorrectionReason = req.CorrectionReason?.Trim(),
        };
        db.PerioExams.Add(exam);
        foreach (var t in req.Teeth!)
        {
            db.PerioTeeth.Add(new PerioTooth
            {
                Id = Guid.CreateVersion7(now), TenantId = exam.TenantId, ExamId = exam.Id, Tooth = (short)t.Tooth, Missing = t.Missing,
                Sites = t.Missing ? "[]" : JsonSerializer.Serialize(t.Sites, Json), Mobility = (short?)t.Mobility, Furcation = (short?)t.Furcation,
            });
        }

        await db.SaveChangesWithAuditAsync(new AuditRecord("specialty.dental.perio.recorded", "patient", patientId.ToString(),
            Details: new Dictionary<string, object?> { ["examId"] = exam.Id, ["teeth"] = req.Teeth!.Count, ["corrects"] = req.CorrectsExamId }), ct).ConfigureAwait(false);
        return await ListAsync(patientId, ct).ConfigureAwait(false);
    }

    /// <summary>Chart order, as on the odontogram: upper 18→11, 21→28, then lower 48→41, 31→38.</summary>
    private static int Order(int tooth) => (tooth / 10) switch
    {
        1 => 10 - tooth % 10,
        2 => 10 + tooth % 10,
        4 => 30 - tooth % 10,
        _ => 30 + tooth % 10,
    };
}
