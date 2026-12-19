using System.Text.Json.Nodes;

namespace Snugshelf.Addons.Abstractions;

/// <summary>Raises admin notices on behalf of the addon (host service).</summary>
public interface IAddonNotices
{
    /// <summary>
    /// Raises a notice with the local <paramref name="code"/> (rule of <see cref="AddonNames"/>); the host stores it as
    /// <c>&lt;addonId&gt;.&lt;code&gt;</c>.
    /// </summary>
    Task RaiseAsync(string code, JsonObject? detail = null, CancellationToken cancellationToken = default);
}
