using System.Text.Json;
using Snugshelf.Addons.Abstractions.Events;
using Snugshelf.Addons.Abstractions.Store;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// Domain event subscriptions: each counts <c>count:&lt;event&gt;</c>, keeps the event under <c>last:&lt;event&gt;</c> and
/// throws while the switch <c>throw-&lt;event&gt;</c> is on.
/// </summary>
internal abstract class CountingHandler<TEvent>(IAddonStore store, string eventName) : IAddonEventHandler<TEvent>
    where TEvent : class
{
    public async Task HandleAsync(TEvent domainEvent, CancellationToken cancellationToken)
    {
        if (await FixtureState.IsOnAsync(store, FixtureState.ThrowOn(eventName), cancellationToken))
            throw new InvalidOperationException($"The Full fixture throws on {eventName} by request.");
        await FixtureState.IncrementAsync(store, eventName, cancellationToken);
        await FixtureState.SetLastAsync(store, eventName, domainEvent, cancellationToken);
    }
}

internal sealed class ItemPurgedHandler(IAddonStore store) : CountingHandler<AddonItemPurged>(store, "item-purged");

internal sealed class LibraryDeletedHandler(IAddonStore store) : CountingHandler<AddonLibraryDeleted>(store, "library-deleted");

internal sealed class UserDeletedHandler(IAddonStore store) : CountingHandler<AddonUserDeleted>(store, "user-deleted");

internal sealed class ItemIdentityChangedHandler(IAddonStore store) : CountingHandler<AddonItemIdentityChanged>(store, "item-identity-changed");

/// <summary>
/// Visibility of client event <c>ping</c>: admins always; others when the payload's <c>targetUserId</c> is theirs. A
/// payload with <c>"throw": true</c> makes the rule throw (the host counts that as not visible).
/// </summary>
internal static class PingRule
{
    public static bool IsVisible(AddonSubscriber subscriber, JsonElement payload)
    {
        ArgumentNullException.ThrowIfNull(subscriber);
        if (payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty("throw", out var shouldThrow)
            && shouldThrow.ValueKind == JsonValueKind.True)
        {
            throw new InvalidOperationException("The ping rule throws by request.");
        }
        if (subscriber.IsAdmin)
            return true;
        return payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty("targetUserId", out var target)
            && target.ValueKind == JsonValueKind.String
            && target.TryGetGuid(out var userId)
            && userId == subscriber.UserId;
    }
}
