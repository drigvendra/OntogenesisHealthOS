using System.Security.Claims;
using System.Text.Json;
using HealthOS.Platform.Data;
using HealthOS.Specialty.Vision.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace HealthOS.Specialty.Vision;

/// <summary>The demo patients ClinicOS has just created (see ClinicOS demo data).</summary>
public sealed record VisionDemoRequest(IReadOnlyList<Guid> PatientIds);

public sealed record VisionDemoResult(int Exams, int Procedures, IReadOnlyList<string> Skipped);

/// <summary>
/// Adds example eye examinations (acuity, eye pressure, refraction) and procedures with their follow-up visits to demo
/// patients, through the same service as the eye record. Nothing is signed: spectacle prescriptions are left for a
/// prescriber to write and sign. Refused unless the deployment allows demo data (<c>ClinicOS:DemoData:Enabled</c>) and the
/// clinic has no eye records yet.
/// </summary>
public sealed class VisionDemoService(VisionDbContext db, VisionService vision, IConfiguration configuration, TimeProvider clock)
{
    public const string Permission = "specialty.vision.demo.seed";

    private sealed record Eye(string Side, string Acuity, decimal Iop, decimal? Sphere, decimal? Cylinder, int? Axis, decimal? Add);

    private static readonly Eye[][] Exams =
    [
        [new(Eyes.Right, "6/9", 16, -1.25m, -0.50m, 180, null), new(Eyes.Left, "6/12", 17, -1.75m, -0.75m, 170, null)],
        [new(Eyes.Right, "6/6", 14, 1.00m, null, null, 2.00m), new(Eyes.Left, "6/6", 15, 1.25m, null, null, 2.00m)],
        [new(Eyes.Right, "6/18", 24, -0.50m, null, null, null), new(Eyes.Left, "6/9", 23, -0.25m, null, null, null)],
        [new(Eyes.Right, "6/36", 18, null, null, null, null), new(Eyes.Left, "6/9", 17, null, null, null, null)],
        [new(Eyes.Right, "6/6", 13, -3.00m, -1.25m, 90, null), new(Eyes.Left, "6/6", 13, -2.75m, -1.00m, 85, null)],
        [new(Eyes.Right, "6/12", 15, 2.25m, -0.50m, 10, 2.50m), new(Eyes.Left, "6/12", 16, 2.00m, -0.25m, 175, 2.50m)],
    ];

    public async Task<VisionResult<VisionDemoResult>> SeedAsync(VisionDemoRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!configuration.GetValue<bool>("ClinicOS:DemoData:Enabled"))
        {
            return VisionResult<VisionDemoResult>.Fail(VisionProblems.Conflict, "Demo data is switched off for this deployment.");
        }

        if (req.PatientIds is not { Count: > 0 } ids || ids.Count > 100)
        {
            return VisionResult<VisionDemoResult>.Fail(VisionProblems.Validation, "Give the demo patients (1 to 100).");
        }

        if (await db.Exams.AnyAsync(ct).ConfigureAwait(false) || await db.Procedures.AnyAsync(ct).ConfigureAwait(false) || await db.Spectacles.AnyAsync(ct).ConfigureAwait(false))
        {
            return VisionResult<VisionDemoResult>.Fail(VisionProblems.Conflict, "Demo eye records can only be added to a clinic with no eye records, so they never mix with real ones.");
        }

        // The clinic may have published its own examination form: send the IOP method only if the form offers it.
        var (form, _) = await vision.FormAsync(ct).ConfigureAwait(false);
        var methods = form.Fields.FirstOrDefault(f => f.Id == "iopMethod")?.Options;
        var method = methods?.FirstOrDefault(m => m == "non-contact") ?? methods?.FirstOrDefault();

        var skipped = new List<string>();
        int exams = 0, procedures = 0;
        for (var i = 0; i < Exams.Length && i < ids.Count; i++)
        {
            var entries = Exams[i].Select(e =>
            {
                var values = new Dictionary<string, JsonElement> { ["visualAcuity"] = JsonSerializer.SerializeToElement(e.Acuity) };
                if (method is not null)
                {
                    values["iop"] = JsonSerializer.SerializeToElement(e.Iop);
                    values["iopMethod"] = JsonSerializer.SerializeToElement(method);
                }

                return new EyeEntry(e.Side, values, e.Sphere, e.Cylinder, e.Axis, e.Add);
            }).ToList();
            var r = await vision.RecordExamAsync(ids[i], new ExamRequest(null, entries, null, null), user, ct).ConfigureAwait(false);
            if (r.Value is null)
            {
                skipped.Add($"Examination for demo patient {i + 1}: {r.Problem}");
                continue;
            }

            exams++;
        }

        // Patient 4 (reduced vision in the right eye) had cataract surgery a few days ago; patient 3 a laser procedure last month.
        var now = clock.GetUtcNow();
        (int Patient, string Eye, string Name, int DaysAgo)[] done = [(3, Eyes.Right, "Cataract surgery (phacoemulsification with IOL)", 3), (2, Eyes.Both, "Laser peripheral iridotomy", 20)];
        foreach (var (patient, eye, name, daysAgo) in done)
        {
            if (patient >= ids.Count)
            {
                continue;
            }

            var r = await vision.RecordProcedureAsync(ids[patient], new ProcedureRequest(null, eye, name, now.AddDays(-daysAgo), "Demo procedure"), user, ct).ConfigureAwait(false);
            if (r.Value is null)
            {
                skipped.Add($"{name}: {r.Problem}");
                continue;
            }

            procedures++;
        }

        await db.AppendAuditAsync(new AuditRecord("specialty.vision.demo.seeded", "tenant", null,
            Details: new Dictionary<string, object?> { ["exams"] = exams, ["procedures"] = procedures, ["skipped"] = skipped.Count }), ct).ConfigureAwait(false);
        return VisionResult<VisionDemoResult>.Ok(new VisionDemoResult(exams, procedures, skipped));
    }
}
