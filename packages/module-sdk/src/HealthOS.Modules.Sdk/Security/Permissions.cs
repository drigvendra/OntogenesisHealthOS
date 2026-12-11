using System.Security.Claims;
using HealthOS.Modules.Sdk.Manifest;

namespace HealthOS.Modules.Sdk.Security;

/// <summary>Decides whether the current principal holds a permission in the current request context.</summary>
public interface IPermissionEvaluator
{
    Task<PermissionDecision> EvaluateAsync(ClaimsPrincipal user, string permission, CancellationToken cancellationToken);
}

public sealed record PermissionDecision(bool Granted, string Reason)
{
    public static PermissionDecision Allow(string reason) => new(true, reason);

    public static PermissionDecision Deny(string reason) => new(false, reason);
}

/// <summary>All permissions declared by modules in this package, keyed by code.</summary>
public sealed class PermissionCatalog
{
    private readonly Dictionary<string, (string ModuleId, PermissionDeclaration Declaration)> _byCode;

    public PermissionCatalog(IEnumerable<ModuleManifest> manifests)
    {
        ArgumentNullException.ThrowIfNull(manifests);
        _byCode = new Dictionary<string, (string, PermissionDeclaration)>(StringComparer.Ordinal);
        foreach (var m in manifests)
        {
            foreach (var p in m.Permissions)
            {
                if (!_byCode.TryAdd(p.Code, (m.Id, p)))
                {
                    throw new InvalidOperationException($"Permission '{p.Code}' is declared by more than one module.");
                }
            }
        }
    }

    public PermissionDeclaration? Find(string code) => _byCode.TryGetValue(code, out var v) ? v.Declaration : null;

    public IEnumerable<PermissionDeclaration> All => _byCode.Values.Select(v => v.Declaration);

    public IEnumerable<PermissionDeclaration> TenantScoped => All.Where(p => p.Scope == PermissionScope.Tenant);
}

public static class HealthOsClaims
{
    /// <summary>Internal HealthOS user id.</summary>
    public const string UserId = "hos_uid";

    /// <summary>Active tenant selected for this session (validated against membership on every request).</summary>
    public const string TenantId = "hos_tid";

    private static readonly HashSet<string> MultiFactorMethods = ["mfa", "otp", "hwk", "swk", "sms", "fido", "webauthn"];

    /// <summary>True when the OIDC "amr" claims show a second factor (RFC 8176).</summary>
    public static bool HasMultiFactor(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.FindAll("amr").Any(c => MultiFactorMethods.Contains(c.Value));
    }

    /// <summary>
    /// False only when the host has waived the second factor for local development (see <see cref="WaiveSecondFactorForDevelopment"/>):
    /// then a password sign-in passes every multi-factor and e-signature gate. Always true otherwise.
    /// </summary>
    public static bool SecondFactorRequired { get; private set; } = true;

    /// <summary>
    /// Waives the second factor for this process. The host calls this only in the Development environment, when
    /// <c>Authentication:SecondFactorRequired</c> is false; it refuses to start with that setting anywhere else.
    /// <see cref="HasMultiFactor"/> still reports what the sign-in actually used.
    /// </summary>
    public static void WaiveSecondFactorForDevelopment() => SecondFactorRequired = false;

    /// <summary>True when the user may do what needs a second factor: they used one, or it is waived for local development.</summary>
    public static bool MeetsSecondFactor(ClaimsPrincipal user) => !SecondFactorRequired || HasMultiFactor(user);

    /// <summary>How recent a sign-in must be for an electronic signature.</summary>
    public static readonly TimeSpan SignatureFreshness = TimeSpan.FromMinutes(5);

    /// <summary>
    /// True when the user may sign electronically now: multi-factor sign-in whose OIDC "auth_time" is within
    /// <see cref="SignatureFreshness"/> of <paramref name="now"/>.
    /// </summary>
    public static bool CanSignElectronically(ClaimsPrincipal user, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!SecondFactorRequired)
        {
            return true;
        }

        return HasMultiFactor(user) &&
               long.TryParse(user.FindFirst("auth_time")?.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var epoch) &&
               now - DateTimeOffset.FromUnixTimeSeconds(epoch) <= SignatureFreshness &&
               DateTimeOffset.FromUnixTimeSeconds(epoch) <= now.AddMinutes(1);
    }
}
