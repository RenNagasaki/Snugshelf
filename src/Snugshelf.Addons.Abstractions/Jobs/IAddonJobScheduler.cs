using System.Text.Json.Nodes;

namespace Snugshelf.Addons.Abstractions.Jobs;

/// <summary>Enqueues the addon's own job kinds (host service); another addon's or a core kind is refused.</summary>
public interface IAddonJobScheduler
{
    /// <summary>Queues a job of the local kind <paramref name="name"/> and returns its id.</summary>
    Task<Guid> EnqueueAsync(string name, JsonObject? parameters = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Queues a job of the local kind <paramref name="name"/> without parameters and returns its id; <c>null</c>, and nothing
    /// queued, while a job of that kind is queued or running (contract 1.8.0). Two calls at the same moment may queue two.
    /// </summary>
    Task<Guid?> EnqueueIfIdleAsync(string name, CancellationToken cancellationToken = default);
}
