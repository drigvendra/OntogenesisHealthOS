using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace HealthOS.CoreApi.Security;

/// <summary>
/// Request budgets per minute (configuration section <c>RateLimits</c>). Public pages are limited per client address,
/// sign-in starts per address, and the signed-in API per user (a ceiling for runaway scripts, far above normal use).
/// Behind a load balancer the client address must come from trusted forwarded headers (set up with hosting).
/// </summary>
public sealed class RateLimitOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>Public page views (booking page, images, feedback page) per address.</summary>
    public int PublicReadsPerMinute { get; set; } = 120;

    /// <summary>Public submissions (booking requests, feedback answers) per address.</summary>
    public int PublicWritesPerMinute { get; set; } = 10;

    /// <summary>Starts of the sign-in flow per address.</summary>
    public int SignInsPerMinute { get; set; } = 20;

    /// <summary>Signed-in API calls per user.</summary>
    public int ApiPerMinute { get; set; } = 1200;
}

public static class RateLimits
{
    public static IServiceCollection AddHealthOsRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var o = configuration.GetSection("RateLimits").Get<RateLimitOptions>() ?? new RateLimitOptions();
        services.AddRateLimiter(r =>
        {
            r.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            r.OnRejected = async (ctx, ct) =>
            {
                if (ctx.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry))
                {
                    ctx.HttpContext.Response.Headers.RetryAfter = Math.Ceiling(retry.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                }

                await Results.Problem(title: "Too many requests. Please wait a minute and try again.", statusCode: StatusCodes.Status429TooManyRequests)
                    .ExecuteAsync(ctx.HttpContext).ConfigureAwait(false);
            };
            r.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx => Partition(ctx, o));
        });
        return services;
    }

    private static RateLimitPartition<string> Partition(HttpContext ctx, RateLimitOptions o)
    {
        if (!o.Enabled)
        {
            return RateLimitPartition.GetNoLimiter("off");
        }

        var path = ctx.Request.Path;
        var address = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (path.StartsWithSegments("/api/public", StringComparison.OrdinalIgnoreCase))
        {
            var write = !HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method);
            return write ? PerMinute("public-write:" + address, o.PublicWritesPerMinute) : PerMinute("public-read:" + address, o.PublicReadsPerMinute);
        }

        if (path.StartsWithSegments("/bff/login", StringComparison.OrdinalIgnoreCase))
        {
            return PerMinute("sign-in:" + address, o.SignInsPerMinute);
        }

        if (path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
        {
            var user = ctx.User.Identity?.IsAuthenticated == true ? ctx.User.FindFirst("sub")?.Value ?? ctx.User.Identity.Name : null;
            return PerMinute("api:" + (user ?? address), o.ApiPerMinute);
        }

        return RateLimitPartition.GetNoLimiter("other");
    }

    private static RateLimitPartition<string> PerMinute(string key, int limit) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, limit),
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true,
        });
}
