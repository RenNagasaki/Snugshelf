using System.Text.Json;

namespace Snugshelf.Addons.Abstractions.Store;

/// <summary>A stored value with the <see cref="Version"/> an optimistic write passes back.</summary>
public sealed record AddonStoreEntry(AddonStoreTarget Target, string Key, JsonElement Value, long Version, DateTimeOffset UpdatedAt);

/// <summary>One page of a prefix listing, ordered by key; <see cref="NextAfterKey"/> is <c>null</c> on the last page.</summary>
public sealed record AddonStorePage(IReadOnlyList<AddonStoreEntry> Entries, string? NextAfterKey);
