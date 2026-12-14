using System.Globalization;

namespace Snugshelf.Addons.Abstractions.Jobs;

/// <summary>
/// A lock registered with <c>AddLock</c>: builds the keys <c>addon:&lt;rank&gt;:&lt;addonId&gt;:&lt;name&gt;[:&lt;suffix&gt;]</c>
/// that <see cref="IAddonLocks"/> accepts. The rank comes from the addon band 100..199, so every addon lock orders after
/// every core lock; within the band locks are taken in ascending rank.
/// </summary>
public sealed class AddonLockKey
{
    public const string Prefix = "addon:";

    public const int MinRank = 100;

    public const int MaxRank = 199;

    private readonly string _key;

    public AddonLockKey(string addonId, string name, int rank)
    {
        ArgumentException.ThrowIfNullOrEmpty(addonId);
        if (!AddonNames.IsValidLocalName(name))
            throw new ArgumentException($"'{name}' does not match {AddonNames.LocalNamePattern}.", nameof(name));
        ArgumentOutOfRangeException.ThrowIfLessThan(rank, MinRank);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(rank, MaxRank);
        AddonId = addonId;
        Name = name;
        Rank = rank;
        _key = string.Create(CultureInfo.InvariantCulture, $"{Prefix}{rank}:{addonId}:{name}");
    }

    public string AddonId { get; }

    public string Name { get; }

    public int Rank { get; }

    /// <summary>The key of the lock as a whole.</summary>
    public string Key() => _key;

    /// <summary>The key of one instance of the lock, for example per item id.</summary>
    public string Key(string suffix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(suffix);
        return _key + ":" + suffix;
    }

    public override string ToString() => _key;
}
