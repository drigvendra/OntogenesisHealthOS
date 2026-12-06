using System.Security.Cryptography;
using System.Text;
using HealthOS.ClinicOS.Core.Contracts;
using HealthOS.Core.Identity.Contracts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HealthOS.ClinicOS.Core;

/// <summary>Outcome of a ClinicOS operation: a value, or a problem code with a message for the user (never PHI-bearing internals).</summary>
public sealed record ClinicResult<T>(T? Value, string? Code = null, string? Problem = null, object? Extra = null)
{
    public static ClinicResult<T> Ok(T value) => new(value);

    public static ClinicResult<T> Fail(string code, string problem, object? extra = null) => new(default, code, problem, extra);

    public static ClinicResult<T> Invalid(string problem) => Fail(ClinicProblems.Validation, problem);

    public static ClinicResult<T> NotFound(string what) => Fail(ClinicProblems.NotFound, $"{what} not found.");
}

internal static class ClinicDb
{
    public static string Sha256(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static bool Is(DbUpdateException ex, string sqlState) => ex.InnerException is PostgresException p && p.SqlState == sqlState;

    public static bool IsUnique(DbUpdateException ex) => Is(ex, PostgresErrorCodes.UniqueViolation);

    /// <summary>Next number for a prefix, e.g. INV-000042. Callers retry on a unique-constraint conflict.</summary>
    public static async Task<string> NextNumberAsync(IQueryable<string> existing, string prefix, CancellationToken ct)
    {
        var numbers = await existing.Where(n => n.StartsWith(prefix + "-")).ToListAsync(ct).ConfigureAwait(false);
        var max = numbers.Select(n => long.TryParse(n.AsSpan(prefix.Length + 1), out var i) ? i : 0).DefaultIfEmpty(0).Max();
        return $"{prefix}-{max + 1:000000}";
    }

    /// <summary>Runs <paramref name="save"/> until it succeeds or a non-numbering conflict occurs (at most 4 attempts).</summary>
    public static async Task RetryOnNumberClashAsync(DbContext db, Func<Task> prepare, Func<Task> save)
    {
        for (var attempt = 0; ; attempt++)
        {
            await prepare().ConfigureAwait(false);
            try
            {
                await save().ConfigureAwait(false);
                return;
            }
            catch (DbUpdateException ex) when (IsUnique(ex) && attempt < 3)
            {
                db.ChangeTracker.Clear();
            }
        }
    }
}

/// <summary>Display names of members of the active tenant, cached per request.</summary>
public sealed class ClinicNames(IMemberDirectory members)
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
}
