using System.Text.Json;

namespace Snugshelf.Addons.Abstractions.Store;

/// <summary>
/// An extra part of the user's data export (<c>GET /users/me/export</c>, key <c>addons</c> then the addon id). User and
/// user-item store rows are exported without it; a part adds what the addon keeps elsewhere.
/// </summary>
public interface IAddonExportPart
{
    /// <summary>Property name inside the addon's export object (rule of <see cref="AddonNames"/>; <c>user</c> is taken by the rows).</summary>
    string Name { get; }

    /// <summary>Writes exactly one JSON value (object or array) for <paramref name="userId"/>.</summary>
    Task WriteAsync(Guid userId, Utf8JsonWriter writer, CancellationToken cancellationToken);
}
