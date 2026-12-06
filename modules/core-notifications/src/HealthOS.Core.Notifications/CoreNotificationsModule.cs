using HealthOS.Core.Notifications.Contracts;
using HealthOS.Modules.Sdk.Composition;
using HealthOS.Modules.Sdk.Context;
using HealthOS.Modules.Sdk.Security;
using HealthOS.Platform.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace HealthOS.Core.Notifications;

public sealed record NotificationChannels(bool InApp, bool Email);

public sealed class CoreNotificationsModule : HealthOsModule
{
    public override void ConfigureServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDatabase<NotificationsDbContext>(Manifest.Id, NotificationsDbContext.SchemaName);
        services.Configure<EmailOptions>(configuration.GetSection("Notifications:Email"));
        services.AddScoped<INotifier, Notifier>();
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddSingleton<EmailDispatcher>();
        services.AddHostedService(sp => sp.GetRequiredService<EmailDispatcher>());
    }

    public override void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var g = endpoints.MapGroup("/api/core/notifications").WithTags("core.notifications");
        const string Own = "Every member reads and dismisses only their own notifications (enforced by row-level security).";

        g.MapGet("/", async (bool? unreadOnly, NotificationsDbContext db, IRequestContext ctx, CancellationToken ct) =>
            {
                if (ctx.TenantId is null)
                {
                    return TypedResults.Ok(new List<NotificationDto>());
                }

                var q = db.Notifications.AsNoTracking().Where(n => n.RecipientUserId == ctx.UserId);
                if (unreadOnly == true) { q = q.Where(n => n.ReadAt == null); }
                return TypedResults.Ok(await q.OrderByDescending(n => n.CreatedAt).Take(100)
                    .Select(n => new NotificationDto(n.Id, n.Category, n.Title, n.Link, n.CreatedAt, n.ReadAt)).ToListAsync(ct));
            })
            .RequireAuthenticatedUser(Own);

        g.MapGet("/unread-count", async (NotificationsDbContext db, IRequestContext ctx, CancellationToken ct) =>
                TypedResults.Ok(new { count = ctx.TenantId is null ? 0 : await db.Notifications.CountAsync(n => n.RecipientUserId == ctx.UserId && n.ReadAt == null, ct) }))
            .RequireAuthenticatedUser(Own);

        g.MapGet("/channels", (IOptions<EmailOptions> email) => TypedResults.Ok(new NotificationChannels(true, email.Value.Enabled)))
            .RequireAuthenticatedUser("Shows whether email delivery is configured; no data.");

        g.MapPost("/{id:guid}/read", async (Guid id, NotificationsDbContext db, IRequestContext ctx, TimeProvider clock, CancellationToken ct) =>
            {
                if (ctx.TenantId is null ||
                    await db.Notifications.AsNoTracking().SingleOrDefaultAsync(n => n.Id == id && n.RecipientUserId == ctx.UserId, ct) is not { } n)
                {
                    return Results.NotFound();
                }

                if (n.ReadAt is null)
                {
                    await db.Notifications.Where(x => x.Id == id && x.ReadAt == null)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.ReadAt, clock.GetUtcNow()), ct);
                }

                return Results.NoContent();
            })
            .RequireAuthenticatedUser(Own);

        g.MapPost("/read-all", async (NotificationsDbContext db, IRequestContext ctx, TimeProvider clock, CancellationToken ct) =>
            {
                if (ctx.TenantId is not null)
                {
                    await db.Notifications.Where(n => n.RecipientUserId == ctx.UserId && n.ReadAt == null)
                        .ExecuteUpdateAsync(s => s.SetProperty(n => n.ReadAt, clock.GetUtcNow()), ct);
                }

                return Results.NoContent();
            })
            .RequireAuthenticatedUser(Own);
    }
}
