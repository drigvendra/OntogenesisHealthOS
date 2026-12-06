namespace HealthOS.Core.Notifications.Contracts;

/// <summary>
/// A notification to members of the active tenant. The title and link are also emailed, so they must never
/// contain patient or record content: say what happened and link to the item (e.g. "An SOP is waiting for your approval").
/// </summary>
public sealed record NotificationRequest(IReadOnlyCollection<Guid> RecipientUserIds, string Category, string Title, string? Link);

public sealed record NotificationDto(Guid Id, string Category, string Title, string? Link, DateTimeOffset CreatedAt, DateTimeOffset? ReadAt);

/// <summary>Sends in-app notifications (and queues email when enabled) to active members of the active tenant.</summary>
public interface INotifier
{
    /// <returns>The number of recipients notified (non-members are skipped).</returns>
    Task<int> NotifyAsync(NotificationRequest request, CancellationToken cancellationToken);
}
