using System.Security.Claims;
using System.Text.Json;
using HealthOS.Platform.Data;
using HealthOS.Specialty.Dental.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace HealthOS.Specialty.Dental;

/// <summary>The demo patients ClinicOS has just created (see ClinicOS demo data).</summary>
public sealed record DentalDemoRequest(IReadOnlyList<Guid> PatientIds);

public sealed record DentalDemoResult(int Findings, int PlanItems, int Recalls, IReadOnlyList<string> Skipped, int PerioCharts = 0, int LabOrders = 0);

/// <summary>
/// Adds example tooth findings, treatment plan items and recalls to demo patients, through the same service as the chart.
/// Refused unless the deployment allows demo data (<c>ClinicOS:DemoData:Enabled</c>) and the clinic has no dental records yet.
/// </summary>
public sealed class DentalDemoService(DentalDbContext db, DentalService dental, PeriodontalService perio, LabOrderService labs, IConfiguration configuration, TimeProvider clock)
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

        // A periodontal chart for the first patient: mostly healthy, with deeper bleeding pockets around the lower molars.
        var perioCharts = 0;
        int[] teeth = [17, 16, 15, 14, 13, 12, 11, 21, 22, 23, 24, 25, 26, 27, 47, 46, 45, 44, 43, 42, 41, 31, 32, 33, 34, 35, 36, 37];
        var entries = teeth.Select(t =>
        {
            var deep = t is 46 or 47 or 36;
            var sites = Enumerable.Range(0, 6).Select(i => new PerioSite(deep && i is 0 or 2 or 3 ? 5 + (t % 2) : 2 + ((t + i) % 2), deep ? 1 : 0, deep && i != 1)).ToList();
            return new PerioToothEntry(t, false, sites, deep ? 1 : 0, deep && t % 10 >= 6 ? 1 : null);
        }).Append(new PerioToothEntry(18, true, null, null, null)).ToList();
        var chart = await perio.RecordAsync(ids[0], new PerioExamRequest(null, "Demo data: baseline periodontal chart", entries, null, null), ct).ConfigureAwait(false);
        if (chart.Value is null)
        {
            skipped.Add($"Periodontal chart: {chart.Problem}");
        }
        else
        {
            perioCharts++;
        }

        // Lab work: a crown with the lab and a night guard just ordered.
        var labOrders = 0;
        var crownItem = await db.Items.AsNoTracking().Where(x => x.PatientId == ids[0] && x.Tooth == 46 && x.Procedure.Contains("crown")).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var crown = await labs.CreateAsync(ids[0], new LabOrderRequest("Synthetic Dental Lab", "Crown", [46], "A2", "PFM", "Demo data: light occlusal contact", today.AddDays(7), crownItem), ct).ConfigureAwait(false);
        if (crown.Value is { } c)
        {
            labOrders++;
            await labs.ActAsync(ids[0], c.Id, "send", null, ct).ConfigureAwait(false);
        }
        else
        {
            skipped.Add($"Lab order: {crown.Problem}");
        }

        if (ids.Count > 2)
        {
            var guard = await labs.CreateAsync(ids[2], new LabOrderRequest("Synthetic Dental Lab", "Night guard", [], null, "Hard acrylic", null, today.AddDays(10), null), ct).ConfigureAwait(false);
            if (guard.Value is null)
            {
                skipped.Add($"Lab order: {guard.Problem}");
            }
            else
            {
                labOrders++;
            }
        }

        await db.AppendAuditAsync(new AuditRecord("specialty.dental.demo.seeded", "tenant", null,
            Details: new Dictionary<string, object?> { ["findings"] = findings, ["planItems"] = items, ["recalls"] = recalls, ["perioCharts"] = perioCharts, ["labOrders"] = labOrders, ["skipped"] = skipped.Count }), ct).ConfigureAwait(false);
        return DentalResult<DentalDemoResult>.Ok(new DentalDemoResult(findings, items, recalls, skipped, perioCharts, labOrders));
    }
}
