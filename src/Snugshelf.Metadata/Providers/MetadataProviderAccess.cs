using Snugshelf.Addons.Abstractions.Metadata;
using Snugshelf.Core.Metadata.Providers;

namespace Snugshelf.Metadata.Providers;

/// <summary>
/// A built-in metadata provider of this module (D169 (1)): the contract provider plus its id. Registered as a singleton
/// through <see cref="MetadataProviderServices"/>; the registration order is the registry order of the built-ins
/// (<c>nfo</c>, then <c>tmdb</c>). Built-ins run without the addon guard and its time limit; every other member is the
/// contract's.
/// </summary>
public interface IBuiltInMetadataProvider : IMetadataProvider
{
    string Id { get; }
}

/// <summary>
/// The metadata providers of this start as contract instances, built-ins and addon providers alike (the host's
/// adapter). An addon provider comes wrapped: every call runs in a fresh addon scope inside the failure guard with its
/// time limit, a failure or the limit surfaces as <c>ProviderUnavailableException</c> after the guard reported it.
/// The order and the static members come from <see cref="IMetadataProviderRegistry"/>.
/// </summary>
public interface IMetadataProviders
{
    /// <summary>The provider registered as <paramref name="id"/>, <c>null</c> when none is.</summary>
    IMetadataProvider? Find(string id);
}
