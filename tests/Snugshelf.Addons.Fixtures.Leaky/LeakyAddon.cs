using Snugshelf.Addons.Abstractions;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Data;

namespace Snugshelf.Addons.Fixtures.Leaky;

public sealed class LeakyAddon : IAddon
{
    public void Configure(IAddonBuilder builder) => ArgumentNullException.ThrowIfNull(builder);

    /// <summary>A public signature with a host type, which the contract boundary test must find.</summary>
    public static SnugshelfDbContext Pass(SnugshelfDbContext db) => db;
}
