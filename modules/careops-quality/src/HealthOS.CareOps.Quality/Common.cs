using System.Security.Cryptography;
using System.Text;
using HealthOS.CareOps.Quality.Contracts;
using HealthOS.Core.Identity.Contracts;
using HealthOS.Core.Workflows.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HealthOS.CareOps.Quality;

/// <summary>Outcome of a CareOps operation: a value, or a problem code (CareOps or workflow) with a message for the user.</summary>
public sealed record QualityResult<T>(T? Value, string? Code = null, string? Problem = null)
{
    public static QualityResult<T> Ok(T value) => new(value);

    public static QualityResult<T> Fail(string code, string problem) => new(default, code, problem);

    public static QualityResult<T> From(WorkflowResult r) => Fail(r.ProblemCode ?? QualityProblems.Conflict, r.Problem ?? "The workflow step failed.");
}

internal static class QualityIds
{
    public const string ModuleId = "careops.quality";
    public const string SopWorkflow = "sop-approval";
    public const string DeviationWorkflow = "deviation-capa";
    public const string RevisionSubject = "careops.document-revision";
    public const string DeviationSubject = "careops.deviation";

    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static bool IsUniqueViolation(DbUpdateException ex) => ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    /// <summary>Next number for a prefix, e.g. SOP-0003. Callers retry on a unique-constraint conflict.</summary>
    public static async Task<string> NextNumberAsync(IQueryable<string> existing, string prefix, CancellationToken ct)
    {
        var numbers = await existing.Where(n => n.StartsWith(prefix + "-")).ToListAsync(ct).ConfigureAwait(false);
        var max = numbers.Select(n => int.TryParse(n.AsSpan(prefix.Length + 1), out var i) ? i : 0).DefaultIfEmpty(0).Max();
        return $"{prefix}-{max + 1:0000}";
    }
}

/// <summary>Resolves display names of members of the active tenant (cached per request).</summary>
public sealed class MemberNames(IMemberDirectory members)
{
    private readonly Dictionary<Guid, string?> _cache = [];

    public async Task<string?> NameAsync(Guid? userId, CancellationToken ct)
    {
        if (userId is not { } id)
        {
            return null;
        }

        if (!_cache.TryGetValue(id, out var name))
        {
            name = (await members.FindActiveMemberAsync(id, ct).ConfigureAwait(false))?.DisplayName;
            _cache[id] = name;
        }

        return name;
    }

    public async Task<WorkflowView> ViewAsync(WorkflowInstanceDto wf, CancellationToken ct)
    {
        var history = new List<WorkflowStepView>();
        foreach (var s in wf.History)
        {
            history.Add(new WorkflowStepView(s.Seq, s.TransitionId, s.FromState, s.ToState, s.ActorUserId, await NameAsync(s.ActorUserId, ct).ConfigureAwait(false),
                s.OccurredAt, s.Comment, s.SignatureMeaning, s.SignatureSha256));
        }

        return new WorkflowView(wf.Id, wf.State, wf.StateLabel, wf.DueAt, wf.Overdue, history,
            wf.Available.Select(a => new WorkflowActionView(a.Id, a.Label, a.To, a.RequiresESignature)).ToList());
    }
}
