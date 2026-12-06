using System.ComponentModel.DataAnnotations;
using HealthOS.Modules.Sdk.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Options;

namespace HealthOS.CoreApi.Security;

public sealed class OidcSettings
{
    public const string Section = "Authentication:Oidc";

    [Required, Url]
    public string Authority { get; set; } = string.Empty;

    [Required]
    public string ClientId { get; set; } = string.Empty;

    [Required]
    public string ClientSecret { get; set; } = string.Empty;

    /// <summary>Only false for local development against http://localhost Keycloak.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>
    /// Origin the browser uses (e.g. https://admin.example.com). When set, OIDC callback URIs are built from
    /// it instead of the request Host header — needed behind proxies and load balancers.
    /// </summary>
    [Url]
    public string? PublicOrigin { get; set; }
}

/// <summary>
/// Backend-for-frontend authentication: the SPA never sees OAuth tokens. core-api runs the OIDC
/// authorization-code + PKCE flow and issues an HttpOnly session cookie.
/// </summary>
public static class BffAuthentication
{
    public const string OidcScheme = OpenIdConnectDefaults.AuthenticationScheme;
    public const string CsrfHeader = "X-CSRF";

    public static IServiceCollection AddBffAuthentication(this IServiceCollection services, IHostEnvironment env)
    {
        services.AddOptions<OidcSettings>()
            .BindConfiguration(OidcSettings.Section)
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddAuthentication(o =>
            {
                // Challenges go to the cookie handler, which returns 401/403 for APIs. The OIDC redirect is
                // only started explicitly from /bff/login, so a fetch() never gets bounced to the IdP.
                o.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
                o.DefaultChallengeScheme = CookieAuthenticationDefaults.AuthenticationScheme;
            })
            .AddCookie(o =>
            {
                o.Cookie.Name = env.IsDevelopment() ? "healthos.session" : "__Host-healthos";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Lax;
                o.Cookie.SecurePolicy = env.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                o.ExpireTimeSpan = TimeSpan.FromMinutes(30);
                o.SlidingExpiration = true;
                // APIs return status codes instead of redirecting to a login page.
                o.Events.OnRedirectToLogin = ctx => StatusOrRedirect(ctx, StatusCodes.Status401Unauthorized);
                o.Events.OnRedirectToAccessDenied = ctx => StatusOrRedirect(ctx, StatusCodes.Status403Forbidden);
            })
            .AddOpenIdConnect(OidcScheme, _ => { });

        services.AddOptions<OpenIdConnectOptions>(OidcScheme)
            .Configure<IOptions<OidcSettings>>((o, settings) =>
            {
                var s = settings.Value;
                o.Authority = s.Authority;
                o.ClientId = s.ClientId;
                o.ClientSecret = s.ClientSecret;
                o.RequireHttpsMetadata = s.RequireHttpsMetadata;
                o.ResponseType = "code";
                // Authorization response as a top-level GET redirect: works with SameSite=Lax cookies
                // (form_post would need SameSite=None, which browsers reject without HTTPS). The code is
                // single-use and bound to the PKCE verifier.
                o.ResponseMode = "query";
                o.CorrelationCookie.SameSite = SameSiteMode.Lax;
                o.NonceCookie.SameSite = SameSiteMode.Lax;
                o.UsePkce = true;
                o.SaveTokens = true;
                o.MapInboundClaims = false;
                o.GetClaimsFromUserInfoEndpoint = true;
                o.CallbackPath = "/bff/signin-oidc";
                o.SignedOutCallbackPath = "/bff/signout-callback-oidc";
                o.Scope.Clear();
                o.Scope.Add("openid");
                o.Scope.Add("profile");
                o.Scope.Add("email");
                o.ClaimActions.Remove("acr");
                // Keep auth_time: electronic signatures require a fresh sign-in (see /bff/login?reauth=true).
                o.ClaimActions.Remove("auth_time");
                o.TokenValidationParameters.NameClaimType = "name";
                o.Events.OnTicketReceived = ProvisionUserAsync;
                if (!string.IsNullOrWhiteSpace(s.PublicOrigin))
                {
                    var origin = s.PublicOrigin.TrimEnd('/');
                    o.Events.OnRedirectToIdentityProvider = ctx =>
                    {
                        // The handler stores this URI in the login state after this event and presents it
                        // again when redeeming the authorization code.
                        ctx.ProtocolMessage.RedirectUri = origin + o.CallbackPath;
                        return Task.CompletedTask;
                    };
                    o.Events.OnRedirectToIdentityProviderForSignOut = ctx =>
                    {
                        ctx.ProtocolMessage.PostLogoutRedirectUri = origin + o.SignedOutCallbackPath;
                        return Task.CompletedTask;
                    };
                }
            });

        return services;
    }

    /// <summary>
    /// Just-in-time provisioning: map the IdP subject to an internal user id and store it in the
    /// session so modules never depend on IdP-specific identifiers.
    /// </summary>
    internal static async Task ProvisionUserAsync(TicketReceivedContext ctx)
    {
        var principal = ctx.Principal;
        var subject = principal?.FindFirst("sub")?.Value;
        var issuer = principal?.FindFirst("iss")?.Value ?? principal?.FindFirst("sub")?.Issuer;
        if (principal?.Identity is not System.Security.Claims.ClaimsIdentity identity || subject is null || issuer is null)
        {
            ctx.Fail("Identity provider did not supply a subject.");
            return;
        }

        var directory = ctx.HttpContext.RequestServices.GetRequiredService<HealthOS.Core.Identity.Contracts.IUserDirectory>();
        var userId = await directory.EnsureUserAsync(
            new HealthOS.Core.Identity.Contracts.ExternalIdentity(issuer, subject, principal.FindFirst("name")?.Value, principal.FindFirst("email")?.Value),
            ctx.HttpContext.RequestAborted).ConfigureAwait(false);

        identity.AddClaim(new System.Security.Claims.Claim(HealthOS.Modules.Sdk.Security.HealthOsClaims.UserId, userId.ToString()));

        // Convenience: a user with exactly one active tenant starts in it. Others choose via
        // PUT /api/core/identity/session/tenant. Membership is re-validated on every request anyway.
        var context = ctx.HttpContext.RequestServices.GetRequiredService<HealthOS.Modules.Sdk.Context.RequestContext>();
        context.SetUser(userId);
        var access = ctx.HttpContext.RequestServices.GetRequiredService<HealthOS.Core.Identity.Contracts.IAccessControl>();
        var tenants = await access.GetActiveTenantIdsAsync(userId, ctx.HttpContext.RequestAborted).ConfigureAwait(false);
        if (tenants.Count == 1)
        {
            identity.AddClaim(new System.Security.Claims.Claim(HealthOS.Modules.Sdk.Security.HealthOsClaims.TenantId, tenants[0].ToString()));
        }
    }

    private static Task StatusOrRedirect(RedirectContext<CookieAuthenticationOptions> ctx, int status)
    {
        if (IsApiRequest(ctx.Request))
        {
            ctx.Response.StatusCode = status;
            return Task.CompletedTask;
        }

        ctx.Response.Redirect(ctx.RedirectUri);
        return Task.CompletedTask;
    }

    internal static bool IsApiRequest(HttpRequest request) =>
        request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase);

    public static void MapBffEndpoints(this IEndpointRouteBuilder app)
    {
        var bff = app.MapGroup("/bff").WithTags("bff");

        bff.MapGet("/login", (string? returnUrl, bool? reauth) =>
            {
                var target = IsLocalUrl(returnUrl) ? returnUrl! : "/";
                // reauth forces the identity provider to ask for credentials again (used before e-signatures).
                AuthenticationProperties props = reauth == true
                    ? new Microsoft.AspNetCore.Authentication.OpenIdConnect.OpenIdConnectChallengeProperties { RedirectUri = target, Prompt = "login", MaxAge = TimeSpan.Zero }
                    : new AuthenticationProperties { RedirectUri = target };
                return Results.Challenge(props, [OidcScheme]);
            })
            .AllowPublic("Starts the OIDC login flow; anonymous by definition.");

        bff.MapPost("/logout", () => Results.SignOut(
                new AuthenticationProperties { RedirectUri = "/" },
                [CookieAuthenticationDefaults.AuthenticationScheme, OidcScheme]))
            .RequireAuthenticatedUser("Any signed-in user may end their own session.");
    }

    /// <summary>Prevents open redirects: only app-relative paths are accepted.</summary>
    internal static bool IsLocalUrl(string? url) =>
        !string.IsNullOrEmpty(url) &&
        url[0] == '/' &&
        (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));
}

/// <summary>
/// CSRF defense for cookie-authenticated APIs: every /api and /bff/logout request must carry
/// "X-CSRF: 1". Browsers cannot add custom headers cross-origin without a CORS preflight, which we never allow.
/// </summary>
public sealed class CsrfHeaderMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;
        var protectedPath = BffAuthentication.IsApiRequest(context.Request) ||
                            (path.StartsWithSegments("/bff/logout", StringComparison.OrdinalIgnoreCase));

        if (protectedPath && context.Request.Headers[BffAuthentication.CsrfHeader] != "1")
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return context.Response.WriteAsJsonAsync(new { title = "Missing anti-forgery header." });
        }

        return next(context);
    }
}
