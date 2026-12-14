namespace Snugshelf.Addons.Abstractions.Events;

/// <summary>
/// A read-only reaction to a core domain event (ADDONS.md 3 "Domain events"). Called after the core commit, in its own
/// scope; an exception is logged with the addon id and never stops the core or other subscribers.
/// </summary>
public interface IAddonEventHandler<in TEvent>
    where TEvent : class
{
    Task HandleAsync(TEvent domainEvent, CancellationToken cancellationToken);
}
