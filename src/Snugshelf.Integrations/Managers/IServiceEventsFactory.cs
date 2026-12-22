using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Requests;

namespace Snugshelf.Integrations.Managers;

/// <summary>The event services of one addon id (decision 9); both ignore service ids of other addons.</summary>
public sealed record AddonServiceEvents(string AddonId, IMediaManagerEvents MediaManager, IRequestBackendEvents RequestBackend);

/// <summary>
/// Creates the media manager and request backend events bound to one addon id (decision 9, a host singleton): the host
/// gives each addon its own, the built-in *arr code asks with its addon id. A folder change maps to libraries of the
/// service's content kinds and goes to <see cref="ManagerScanDebouncer"/>; a queue change triggers the request sync, a
/// holdings change the holdings sync.
/// </summary>
public interface IServiceEventsFactory
{
    AddonServiceEvents For(string addonId);
}
