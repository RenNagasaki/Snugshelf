using Snugshelf.Addons.Abstractions.Managers;
using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Core.Problems;

namespace Snugshelf.Integrations.Registries;

/// <summary>
/// A built-in request backend (decision 13): the contract backend plus the addon id its service rows carry and its
/// service kind. Registered as a singleton in registry order; runs without the addon guard.
/// </summary>
public interface IBuiltInRequestBackend : IRequestBackend
{
    string AddonId { get; }

    string Kind { get; }

    /// <summary>
    /// The server text and the failing body field of a refusal of <see cref="IRequestBackend.ValidateOverrides"/> (D173):
    /// built-in backends answer English messages only; <c>null</c> when the backend explains none.
    /// </summary>
    BuiltInRefusal? ExplainOverrides(string overridesJson) => null;
}

/// <summary>The server text of a built-in refusal and the request body field it names, if any.</summary>
public sealed record BuiltInRefusal(ProblemText Text, ProblemField? Field = null);

/// <summary>
/// A built-in media manager (decision 13): the contract manager plus the addon id its service rows carry and its
/// service kind. Registered as a singleton in registry order; runs without the addon guard.
/// </summary>
public interface IBuiltInMediaManager : IMediaManager
{
    string AddonId { get; }

    string Kind { get; }
}
