namespace Snugshelf.Core.Events;

/// <summary>
/// Client event <c>notification</c> (D155): the notification box of <see cref="UserId"/> changed. <see cref="Change"/> is
/// one of the constants below; the client reloads list and unread count. Only the own user.
/// </summary>
public sealed record NotificationClientEvent(Guid UserId, string Change, Guid? NotificationId) : IClientEvent
{
    public const string Created = "created";
    public const string Read = "read";
    public const string ReadAll = "read-all";
    public const string Deleted = "deleted";

    public string EventType => ClientEventTypes.Notification;

    public object Data => new { change = Change, notificationId = NotificationId };
}

/// <summary>Client event <c>notification-prefs</c>: the stored notification switches of <see cref="UserId"/> (D155). Only the own user.</summary>
public sealed record NotificationPrefsClientEvent(Guid UserId, IReadOnlyList<string> Off) : IClientEvent
{
    public string EventType => ClientEventTypes.NotificationPrefs;

    public object Data => new { off = Off };
}
