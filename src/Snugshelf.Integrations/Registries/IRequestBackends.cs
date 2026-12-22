using Snugshelf.Addons.Abstractions.Requests;

namespace Snugshelf.Integrations.Registries;

/// <summary>
/// The request backends of this start as contract instances (decision 13, implemented by the host). An addon backend
/// comes guarded: a fresh scope, a time limit and the value checks per call; a failure, timeout or invalid value answers
/// as the service not answering (a send fails with <c>addon.handler_failed</c>) and raises <c>addon.handler_failed</c>
/// once per addon and hour. A guarded backend's send failure codes come ready to store as <c>&lt;addonId&gt;.&lt;code&gt;</c>.
/// A built-in comes unwrapped. Registration order and availability: <c>IRequestBackendRegistry</c>.
/// </summary>
public interface IRequestBackends
{
    /// <summary>The backend of <paramref name="kind"/> of <paramref name="addonId"/>; <c>null</c> when none is registered. Throws before the freeze.</summary>
    IRequestBackend? For(string addonId, string kind);
}
