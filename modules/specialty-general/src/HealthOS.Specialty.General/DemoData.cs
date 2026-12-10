using System.Security.Claims;
using HealthOS.Platform.Data;
using HealthOS.Specialty.General.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace HealthOS.Specialty.General;

/// <summary>The demo patients ClinicOS has just created (see ClinicOS demo data).</summary>
public sealed record GeneralDemoRequest(IReadOnlyList<Guid> PatientIds);

public sealed record GeneralDemoResult(int VitalSigns, IReadOnlyList<string> Skipped);

/// <summary>
/// Adds example vital signs (three visits over the last months, so trends show) to demo patients through the same service as
/// the record. Nothing is signed: certificates are left for a doctor. Refused unless the deployment allows demo data
/// (<c>ClinicOS:DemoData:Enabled</c>) and the clinic has no vital signs or certificates yet.
/// </summary>
public sealed class GeneralDemoService(GeneralDbContext db, VitalsService vitals, IConfiguration configuration, TimeProvider clock)
{
    public const string Permission = "specialty.general.demo.seed";

    // Per patient: (systolic, diastolic, pulse, temperature °F, SpO2, weight kg, height cm, fasting sugar) at 90, 45 and 3 days ago.
    private static readonly (int Sys, int Dia, int Pulse, decimal Temp, int Spo2, decimal Weight, decimal Height, int? Sugar)[][] Readings =
    [
        [(148, 94, 82, 98.4m, 98, 82.5m, 170m, 132), (142, 90, 78, 98.2m, 98, 81.0m, 170m, 124), (134, 86, 76, 98.6m, 99, 79.8m, 170m, 112)],
        [(118, 76, 72, 98.6m, 99, 58.0m, 158m, null), (116, 74, 70, 98.4m, 99, 58.4m, 158m, null), (120, 78, 74, 101.2m, 97, 57.6m, 158m, null)],
        [(132, 84, 88, 98.0m, 96, 91.2m, 176m, 168), (128, 82, 84, 98.2m, 97, 89.9m, 176m, 151), (126, 80, 80, 98.4m, 97, 88.4m, 176m, 138)],
        [(104, 66, 64, 97.8m, 99, 49.5m, 152m, null), (108, 70, 66, 98.0m, 99, 50.1m, 152m, null), (110, 70, 68, 98.2m, 99, 50.6m, 152m, 94)],
    ];

    public async Task<GeneralResult<GeneralDemoResult>> SeedAsync(GeneralDemoRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!configuration.GetValue<bool>("ClinicOS:DemoData:Enabled"))
        {
            return GeneralResult<GeneralDemoResult>.Fail(GeneralProblems.Conflict, "Demo data is switched off for this deployment.");
        }

        if (req.PatientIds is not { Count: > 0 } ids || ids.Count > 100)
        {
            return GeneralResult<GeneralDemoResult>.Fail(GeneralProblems.Validation, "Give the demo patients (1 to 100).");
        }

        if (await db.Vitals.AnyAsync(ct).ConfigureAwait(false) || await db.Certificates.AnyAsync(ct).ConfigureAwait(false))
        {
            return GeneralResult<GeneralDemoResult>.Fail(GeneralProblems.Conflict, "Demo vital signs can only be added to a clinic with none, so they never mix with real ones.");
        }

        var now = clock.GetUtcNow();
        var skipped = new List<string>();
        var count = 0;
        for (var i = 0; i < Readings.Length && i < ids.Count; i++)
        {
            var daysAgo = new[] { 90, 45, 3 };
            for (var visit = 0; visit < Readings[i].Length; visit++)
            {
                var r = Readings[i][visit];
                var result = await vitals.RecordDemoVitalsAsync(ids[i], new VitalsRequest(null, now.AddDays(-daysAgo[visit]).AddHours(-i), r.Sys, r.Dia, r.Pulse, r.Temp, "F",
                    16, r.Spo2, r.Weight, visit == 0 ? r.Height : null, r.Sugar, r.Sugar is null ? null : SugarTimings.Fasting, "Demo readings"), user, ct).ConfigureAwait(false);
                if (result.Value is null)
                {
                    skipped.Add($"Vital signs for demo patient {i + 1}: {result.Problem}");
                    break;
                }

                count++;
            }
        }

        await db.AppendAuditAsync(new AuditRecord("specialty.general.demo.seeded", "tenant", null,
            Details: new Dictionary<string, object?> { ["vitalSigns"] = count, ["skipped"] = skipped.Count }), ct).ConfigureAwait(false);
        return GeneralResult<GeneralDemoResult>.Ok(new GeneralDemoResult(count, skipped));
    }
}
