using System.Text.Json.Nodes;

namespace Snugshelf.Addons.Abstractions.Jobs;

/// <summary>Enqueues the addon's own job kinds (host service); another addon's or a core kind is refused.</summary>
public interface IAddonJobScheduler
{
    /// <summary>Queues a job of the local kind <paramref name="name"/> and returns its id.</summary>
    Task<Guid> EnqueueAsync(string name, JsonObject? parameters = null, CancellationToken cancellationToken = default);
}
