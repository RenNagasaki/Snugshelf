using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Requests;

namespace Snugshelf.Integrations.Registries;

/// <summary>
/// A built-in request backend (decision 13): the contract backend plus the addon id its service rows carry and its
/// service kind. Registered as a singleton in registry order; runs without the addon guard.
/// </summary>
public interface IBuiltInRequestBackend : IRequestBackend
{
    string AddonId { get; }

    string Kind { get; }
}

/// <summary>
/// A built-in media manager (decision 13): the contract manager plus the addon id its service rows carry and its
/// service kind. Registered as a singleton in registry order; runs without the addon guard.
/// </summary>
public interface IBuiltInMediaManager : IMediaManager
{
    string AddonId { get; }

    string Kind { get; }
}
