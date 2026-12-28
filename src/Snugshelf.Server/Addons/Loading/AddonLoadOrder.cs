using Snugshelf.Server.Addons.FirstParty;

namespace Snugshelf.Server.Addons.Loading;

/// <summary>
/// The order the loader handles addons in and <see cref="Registries.AddonRegistry"/> keeps (ADDONS.md 4.2): first-party ids
/// (<see cref="FirstPartyBundleContents.IsFirstPartyId"/>) before all others, each group in ordinal id order.
/// </summary>
public sealed class AddonLoadOrder : IComparer<string>
{
    public static AddonLoadOrder Instance { get; } = new();

    private AddonLoadOrder()
    {
    }

    public int Compare(string? x, string? y)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        var firstParty = FirstPartyBundleContents.IsFirstPartyId(y).CompareTo(FirstPartyBundleContents.IsFirstPartyId(x));
        return firstParty != 0 ? firstParty : string.CompareOrdinal(x, y);
    }
}
