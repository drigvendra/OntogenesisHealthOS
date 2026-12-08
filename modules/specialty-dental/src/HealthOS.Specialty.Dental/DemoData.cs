using System.Security.Claims;
using System.Text.Json;
using HealthOS.Platform.Data;
using HealthOS.Specialty.Dental.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace HealthOS.Specialty.Dental;

/// <summary>The demo patients ClinicOS has just created (see ClinicOS demo data).</summary>
public sealed record DentalDemoRequest(IReadOnlyList<Guid> PatientIds);

public sealed record DentalDemoResult(int Findings, int PlanItems, int Recalls, IReadOnlyList<string> Skipped);

/// <summary>
/// Adds example tooth findings, treatment plan items and recalls to demo patients, through the same service as the chart.
/// Refused unless the deployment allows demo data (<c>ClinicOS:DemoData:Enabled</c>) and the clinic has no dental records yet.
/// </summary>
public sealed class DentalDemoService(DentalDbContext db, DentalService dental, IConfiguration configuration)
{
    public const string Permission = "specialty.dental.demo.seed";

    private static readonly (int Tooth, string[] Surfaces, string Finding)[][] Charts =
    [
        [(46, ["occlusal", "distal"], "caries"), (36, ["occlusal"], "restoration"), (18, [], "missing")],
        [(26, ["occlusal"], "caries"), (14, ["occlusal"], "restoration")],
        [(37, ["mesial"], "caries"), (48, [], "missing"), (16, ["occlusal"], "restoration")],
        [(21, [], "fracture")],
    ];

    private static readonly (int? Tooth, string[] Surfaces, string Procedure)[][] Plans =
    [
        [(46, [], "Root canal treatment"), (46, [], "Porcelain-fused-to-metal crown")],
        [(26, ["occlusal"], "Composite filling")],
        [(37, ["mesial"], "Composite filling"), (null, [], "Scaling and polishing")],
        [(21, [], "Composite build-up")],
    ];

    public async Task<DentalResult<DentalDemoResult>> SeedAsync(DentalDemoRequest req, ClaimsPrincipal user, CancellationToken ct)
    {
        if (!configuration.GetValue<bool>("ClinicOS:DemoData:Enabled"))
        {
            return DentalResult<DentalDemoResult>.Fail(DentalProblems.Conflict, "Demo data is switched off for this deployment.");
        }

        if (req.PatientIds is not { Count: > 0 } ids || ids.Count > 100)
        {
            return DentalResult<DentalDemoResult>.Fail(DentalProblems.Validation, "Give the demo patients (1 to 100).");
        }

        if (await db.Findings.AnyAsync(ct).ConfigureAwait(false) || await db.Items.AnyAsync(ct).ConfigureAwait(false) || await db.Recalls.AnyAsync(ct).ConfigureAwait(false))
        {
            return DentalResult<DentalDemoResult>.Fail(DentalProblems.Conflict, "Demo dental records can only be added to a clinic with no dental records, so they never mix with real ones.");
        }

        var skipped = new List<string>();

        // The clinic may have published its own finding form: use only findings it offers.
        var (form, _) = await dental.FormAsync(ct).ConfigureAwait(false);
        var offered = form.Fields.FirstOrDefault(f => f.Id == "finding")?.Options;
        var (findings, items, recalls) = (0, 0, 0);
        for (var i = 0; i < Math.Min(ids.Count, Charts.Length); i++)
        {
            foreach (var (tooth, surfaces, finding) in Charts[i])
            {
                if (offered is { Count: > 0 } && !offered.Contains(finding))
                {
                    skipped.Add($"Finding '{finding}' is not offered by this clinic's finding form.");
                    continue;
                }

                var values = new Dictionary<string, JsonElement>
                {
                    ["tooth"] = JsonSerializer.SerializeToElement(tooth), ["finding"] = JsonSerializer.SerializeToElement(finding),
                };
                if (surfaces.Length > 0)
                {
                    values["surface"] = JsonSerializer.SerializeToElement(surfaces);
                }

                var r = await dental.RecordFindingAsync(ids[i], new RecordFindingRequest(null, values), user, ct).ConfigureAwait(false);
                if (r.Value is null)
                {
                    skipped.Add($"Finding: {r.Problem}");
                }
                else
                {
                    findings++;
                }
            }

            foreach (var (tooth, surfaces, procedure) in Plans[i])
            {
                var r = await dental.PlanAsync(ids[i], new PlanItemRequest(tooth, surfaces, procedure, "Demo data"), user, ct).ConfigureAwait(false);
                if (r.Value is null)
                {
                    skipped.Add($"Plan item: {r.Problem}");
                }
                else
                {
                    items++;
                }
            }
        }

        // Six-monthly check-up recalls for a few patients.
        foreach (var id in ids.Skip(Charts.Length).Take(4))
        {
            var r = await dental.AddRecallAsync(id, new RecallRequest(null, 6, "Six-monthly check-up and cleaning"), user, ct).ConfigureAwait(false);
            if (r.Value is null)
            {
                skipped.Add($"Recall: {r.Problem}");
            }
            else
            {
                recalls++;
            }
        }

        await db.AppendAuditAsync(new AuditRecord("specialty.dental.demo.seeded", "tenant", null,
            Details: new Dictionary<string, object?> { ["findings"] = findings, ["planItems"] = items, ["recalls"] = recalls, ["skipped"] = skipped.Count }), ct).ConfigureAwait(false);
        return DentalResult<DentalDemoResult>.Ok(new DentalDemoResult(findings, items, recalls, skipped));
    }
}
