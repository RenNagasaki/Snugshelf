namespace Snugshelf.Addons.Abstractions.Requests;

/// <summary>
/// The triggers of a request backend (contract 1.5.0), a host service bound to the calling addon: ids of services of other
/// addons are ignored. The host runs the request sync or the holdings sync soon (15 s quiet, at most 1 min).
/// </summary>
public interface IRequestBackendEvents
{
    /// <summary>The queue or the entry states of <paramref name="serviceId"/> changed (request sync).</summary>
    void QueueChanged(Guid serviceId);

    /// <summary>The titles <paramref name="serviceId"/> holds changed (holdings sync).</summary>
    void HoldingsChanged(Guid serviceId);
}

