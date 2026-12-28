using Snugshelf.Addons.Abstractions.Http;
using Snugshelf.Addons.Abstractions.Security;

namespace Snugshelf.Addons.Abstractions.Building;

/// <summary>
/// Registrations only a first-party addon (id <c>snugshelf.*</c>) may use (contract 1.8.0). The host's builder implements
/// it, so an addon casts the builder it gets in <see cref="IAddon.Configure"/>. The host checks every registration
/// after <see cref="IAddon.Configure"/> like those of <see cref="IAddonBuilder"/>; any use by another addon refuses that addon.
/// </summary>
public interface IFirstPartyBuilder : IAddonBuilder
{
    /// <summary>
    /// Answers the operation <paramref name="operationId"/> the host declares for this addon in its own API: the host
    /// keeps route, parameters, schemas, authorization, rate limit and enrichment, <paramref name="handler"/> gives the
    /// result. Listed in <c>contributes.legacyOperations</c> under the operation id, which gets no prefix. Refused: an
    /// operation the host does not declare for this addon, the same operation twice, an unlisted one.
    /// <para>A declared operation without a handler answers 404 <c>addon.not_found</c>, unless the host gives it an answer
    /// of its own. A handler keeps answering after the addon is disabled until the restart.</para>
    /// </summary>
    void HandleLegacy(string operationId, Func<AddonLegacyRequest, Task<AddonResult>> handler);

    /// <summary>
    /// Adds <c>https://&lt;host&gt;</c> to <paramref name="directive"/> of every response of the server while a library of
    /// <paramref name="libraryType"/> exists that is not being deleted and the addon is loaded and enabled. Listed in
    /// <c>contributes.csp</c> like <see cref="IAddonBuilder.AddCspSource"/>, with the same host syntax. Refused: a
    /// library type that is not this addon's own, an unknown directive, an invalid host, the same source twice.
    /// </summary>
    void AddLibraryCspSource(string libraryType, AddonCspDirective directive, string host);
}
