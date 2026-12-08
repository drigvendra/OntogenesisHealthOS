using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Platform.Data;
using Microsoft.EntityFrameworkCore;

namespace HealthOS.ClinicOS.Core;

public sealed record MergePatientsRequest(Guid MergedId, string Reason);

public sealed record UndoMergeRequest(string Reason);

/// <summary>Side-by-side check before merging: which details differ and what the duplicate record holds.</summary>
public sealed record MergePreviewDto(PatientSummary Survivor, PatientSummary Merged, IReadOnlyList<string> Differences, IReadOnlyDictionary<string, int> MergedRecordCounts,
    IReadOnlyList<string> Problems);

public sealed record PatientMergeDto(Guid Id, Guid SurvivorId, string SurvivorMrn, Guid MergedId, string MergedMrn, string Reason, DateTimeOffset MergedAt, string? MergedByName,
    DateTimeOffset? UndoneAt, string? UndoneByName, string? UndoReason);

/// <summary>Patients linked by merges: a record plus every record merged into it (directly or through an earlier merge).</summary>
internal static class PatientGroups
{
    public const string MergedMessage = "This record was merged into another patient record. Open that record to add anything new.";

    public static async Task<List<Guid>> IdsAsync(ClinicDbContext db, Guid patientId, CancellationToken ct)
    {
        var all = new List<Guid> { patientId };
        var frontier = new List<Guid> { patientId };
        for (var depth = 0; depth < 20 && frontier.Count > 0; depth++)
        {
            var current = frontier;
            frontier = await db.Patients.AsNoTracking().Where(p => p.MergedIntoId != null && current.Contains(p.MergedIntoId.Value)).Select(p => p.Id)
                .ToListAsync(ct).ConfigureAwait(false);
            frontier.RemoveAll(all.Contains);
            all.AddRange(frontier);
        }

        return all;
    }

    /// <summary>The active record a (possibly merged) record now belongs to.</summary>
    public static async Task<Guid> SurvivorAsync(ClinicDbContext db, Guid patientId, CancellationToken ct)
    {
        var id = patientId;
        for (var depth = 0; depth < 20; depth++)
        {
            var current = id;
            if (await db.Patients.AsNoTracking().Where(p => p.Id == current).Select(p => p.MergedIntoId).SingleOrDefaultAsync(ct).ConfigureAwait(false) is not { } next)
            {
                return id;
            }

            id = next;
        }

        return id;
    }

    public static Task<bool> IsMergedAsync(ClinicDbContext db, Guid patientId, CancellationToken ct) =>
        db.Patients.AnyAsync(p => p.Id == patientId && p.MergedIntoId != null, ct);
}

/// <summary>
/// Merging duplicate patients. The duplicate is linked to the surviving record; nothing is moved or rewritten, so signed
/// notes, issued invoices and prescriptions stay exactly as they were made. Both records must be active. A merge can be
/// undone (with a reason); entries made on the surviving record after the merge stay there.
/// </summary>
public sealed class PatientMergeService(ClinicDbContext db, ClinicNames names, IRequestContext ctx, TimeProvider clock)
{
    public async Task<ClinicResult<MergePreviewDto>> PreviewAsync(Guid survivorId, Guid mergedId, CancellationToken ct)
    {
        var both = await db.Patients.AsNoTracking().Where(p => p.Id == survivorId || p.Id == mergedId).ToListAsync(ct).ConfigureAwait(false);
        if (both.SingleOrDefault(p => p.Id == survivorId) is not { } survivor || both.SingleOrDefault(p => p.Id == mergedId) is not { } merged)
        {
            return ClinicResult<MergePreviewDto>.NotFound("Patient");
        }

        var differences = new List<string>();
        if (PatientService.Fold(survivor.GivenName) != PatientService.Fold(merged.GivenName)) { differences.Add("given name"); }
        if (PatientService.Fold(survivor.FamilyName) != PatientService.Fold(merged.FamilyName)) { differences.Add("family name"); }
        if (survivor.DateOfBirth != merged.DateOfBirth) { differences.Add("date of birth"); }
        if (survivor.Sex != merged.Sex) { differences.Add("sex"); }
        if (survivor.Phone != merged.Phone) { differences.Add("phone"); }
        if (survivor.Email != merged.Email) { differences.Add("email"); }

        var ids = await PatientGroups.IdsAsync(db, mergedId, ct).ConfigureAwait(false);
        var counts = new Dictionary<string, int>
        {
            ["appointments"] = await db.Appointments.CountAsync(x => ids.Contains(x.PatientId), ct).ConfigureAwait(false),
            ["encounters"] = await db.Encounters.CountAsync(x => ids.Contains(x.PatientId), ct).ConfigureAwait(false),
            ["invoices"] = await db.Invoices.CountAsync(x => ids.Contains(x.PatientId), ct).ConfigureAwait(false),
            ["estimates"] = await db.Estimates.CountAsync(x => ids.Contains(x.PatientId), ct).ConfigureAwait(false),
            ["allergies"] = await db.Allergies.CountAsync(x => ids.Contains(x.PatientId), ct).ConfigureAwait(false),
            ["consents"] = await db.Consents.CountAsync(x => ids.Contains(x.PatientId), ct).ConfigureAwait(false),
        };
        var problems = Problems(survivor, merged);
        if (await OpenWorkAsync(merged, ct).ConfigureAwait(false) is { } open) { problems.Add(open); }
        return ClinicResult<MergePreviewDto>.Ok(new MergePreviewDto(Summary(survivor), Summary(merged), differences, counts, problems));
    }

    public async Task<ClinicResult<PatientMergeDto>> MergeAsync(Guid survivorId, MergePatientsRequest req, CancellationToken ct)
    {
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500)
        {
            return ClinicResult<PatientMergeDto>.Invalid("Give the reason for the merge (up to 500 characters).");
        }

        var both = await db.Patients.Where(p => p.Id == survivorId || p.Id == req.MergedId).ToListAsync(ct).ConfigureAwait(false);
        if (both.SingleOrDefault(p => p.Id == survivorId) is not { } survivor || both.SingleOrDefault(p => p.Id == req.MergedId) is not { } merged)
        {
            return ClinicResult<PatientMergeDto>.NotFound("Patient");
        }

        if (Problems(survivor, merged) is [var problem, ..])
        {
            return ClinicResult<PatientMergeDto>.Fail(ClinicProblems.PatientMerged, problem);
        }

        if (await OpenWorkAsync(merged, ct).ConfigureAwait(false) is { } open)
        {
            return ClinicResult<PatientMergeDto>.Fail(ClinicProblems.Conflict, open);
        }

        var now = clock.GetUtcNow();
        var merge = new PatientMerge
        {
            Id = Guid.CreateVersion7(now), TenantId = ctx.TenantId!.Value, SurvivorId = survivor.Id, MergedId = merged.Id, Reason = reason,
            MergedAt = now, MergedBy = ctx.UserId!.Value,
        };
        db.PatientMerges.Add(merge);
        merged.MergedIntoId = survivor.Id;
        merged.UpdatedAt = now;
        merged.UpdatedBy = ctx.UserId!.Value;
        try
        {
            await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.patient.merged", "patient", survivor.Id.ToString(),
                Details: new Dictionary<string, object?> { ["mergeId"] = merge.Id, ["mergedPatientId"] = merged.Id }), ct).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ClinicDb.IsUnique(ex))
        {
            return ClinicResult<PatientMergeDto>.Fail(ClinicProblems.PatientMerged, "This record has just been merged by someone else.");
        }

        return ClinicResult<PatientMergeDto>.Ok(await DtoAsync(merge, ct).ConfigureAwait(false));
    }

    public async Task<ClinicResult<PatientMergeDto>> UndoAsync(Guid mergeId, UndoMergeRequest req, CancellationToken ct)
    {
        var reason = req.Reason?.Trim();
        if (string.IsNullOrEmpty(reason) || reason.Length > 500)
        {
            return ClinicResult<PatientMergeDto>.Invalid("Give the reason for undoing the merge (up to 500 characters).");
        }

        if (await db.PatientMerges.SingleOrDefaultAsync(m => m.Id == mergeId, ct).ConfigureAwait(false) is not { } merge)
        {
            return ClinicResult<PatientMergeDto>.NotFound("Merge");
        }

        if (merge.UndoneAt is not null)
        {
            return ClinicResult<PatientMergeDto>.Fail(ClinicProblems.Conflict, "This merge has already been undone.");
        }

        var merged = await db.Patients.SingleAsync(p => p.Id == merge.MergedId, ct).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        merged.MergedIntoId = null;
        merged.UpdatedAt = now;
        merged.UpdatedBy = ctx.UserId!.Value;
        merge.UndoneAt = now;
        merge.UndoneBy = ctx.UserId!.Value;
        merge.UndoReason = reason;
        await db.SaveChangesWithAuditAsync(new AuditRecord("clinicos.patient.merge-undone", "patient", merge.SurvivorId.ToString(),
            Details: new Dictionary<string, object?> { ["mergeId"] = merge.Id, ["mergedPatientId"] = merge.MergedId }), ct).ConfigureAwait(false);
        return ClinicResult<PatientMergeDto>.Ok(await DtoAsync(merge, ct).ConfigureAwait(false));
    }

    /// <summary>Every merge this patient took part in, as survivor or as the merged record, including undone ones.</summary>
    public async Task<IReadOnlyList<PatientMergeDto>> HistoryAsync(Guid patientId, CancellationToken ct)
    {
        var result = new List<PatientMergeDto>();
        foreach (var m in await db.PatientMerges.AsNoTracking().Where(m => m.SurvivorId == patientId || m.MergedId == patientId).OrderByDescending(m => m.MergedAt)
                     .ToListAsync(ct).ConfigureAwait(false))
        {
            result.Add(await DtoAsync(m, ct).ConfigureAwait(false));
        }

        return result;
    }

    private static List<string> Problems(Patient survivor, Patient merged)
    {
        var problems = new List<string>();
        if (survivor.Id == merged.Id) { problems.Add("Choose two different records."); }
        if (survivor.MergedIntoId is not null) { problems.Add($"{survivor.Mrn} has itself been merged into another record; merge into that record instead."); }
        if (merged.MergedIntoId is not null) { problems.Add($"{merged.Mrn} has already been merged into another record."); }
        return problems;
    }

    /// <summary>Unfinished work on the duplicate must be finished first, so that nothing new is ever written to a merged record.</summary>
    private async Task<string?> OpenWorkAsync(Patient merged, CancellationToken ct)
    {
        var open = new List<string>();
        if (await db.Encounters.AnyAsync(e => e.PatientId == merged.Id && e.Status == "open", ct).ConfigureAwait(false)) { open.Add("open encounters"); }
        if (await db.Invoices.AnyAsync(i => i.PatientId == merged.Id && i.Status == "draft", ct).ConfigureAwait(false)) { open.Add("draft invoices"); }
        if (await db.Estimates.AnyAsync(e => e.PatientId == merged.Id && e.Status == "draft", ct).ConfigureAwait(false)) { open.Add("draft estimates"); }
        return open.Count == 0 ? null : $"{merged.Mrn} has {string.Join(", ", open)}. Finish or close them before merging.";
    }

    private static PatientSummary Summary(Patient p) => new(p.Id, p.Mrn, p.GivenName, p.FamilyName, p.DateOfBirth, p.Sex);

    private async Task<PatientMergeDto> DtoAsync(PatientMerge m, CancellationToken ct)
    {
        var mrns = await db.Patients.AsNoTracking().Where(p => p.Id == m.SurvivorId || p.Id == m.MergedId).ToDictionaryAsync(p => p.Id, p => p.Mrn, ct).ConfigureAwait(false);
        return new PatientMergeDto(m.Id, m.SurvivorId, mrns[m.SurvivorId], m.MergedId, mrns[m.MergedId], m.Reason, m.MergedAt, await names.NameAsync(m.MergedBy, ct).ConfigureAwait(false),
            m.UndoneAt, m.UndoneBy is { } u ? await names.NameAsync(u, ct).ConfigureAwait(false) : null, m.UndoReason);
    }
}
