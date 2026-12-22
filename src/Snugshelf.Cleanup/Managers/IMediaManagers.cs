using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Services;
using Snugshelf.Core.Entities;

namespace Snugshelf.Cleanup.Managers;

/// <summary>
/// The media managers of this start as contract instances (decision 13, implemented by the host). An addon manager comes
/// guarded: a fresh scope, a time limit and the value checks per call; a failure, timeout or invalid value answers as the
/// service not answering and raises <c>addon.handler_failed</c> once per addon and hour. A built-in comes unwrapped.
/// Registration order and availability: <c>IMediaManagerRegistry</c>.
/// </summary>
public interface IMediaManagers
{
    /// <summary>The manager of <paramref name="kind"/> of <paramref name="addonId"/>; <c>null</c> when none is registered. Throws before the freeze.</summary>
    IMediaManager? For(string addonId, string kind);

    /// <summary>The contract view of a service row, the same mapping the request side uses.</summary>
    ServiceRecord Record(ExternalService row);
}
