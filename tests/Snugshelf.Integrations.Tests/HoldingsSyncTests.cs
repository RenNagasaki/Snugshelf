using Snugshelf.Addons.Abstractions.Requests;
using Snugshelf.Core.Entities;
using Snugshelf.Integrations.Sync;

namespace Snugshelf.Integrations.Tests;

/// <summary>The pure parts of the generic holdings sync (decision 7): the normalized answer and the content comparison.</summary>
public sealed class HoldingsSyncTests
{
    private static RequestHolding Holding(string entryKey, string quality = "4", IReadOnlyList<int>? seasons = null, params (string Provider, string Key)[] ids) =>
        new(entryKey, seasons is null ? "movie" : "series", ids.ToDictionary(i => i.Provider, i => i.Key, StringComparer.Ordinal), quality, seasons);

    [Fact]
    public void Normalize_orders_by_entry_key_ordinal_keeps_the_first_of_a_repeated_key_and_sorts_held_seasons()
    {
        var normalized = HoldingsSync.Normalize(
        [
            Holding("20", "a"),
            Holding("100", "b", [3, 1, 3, 2]),
            Holding("20", "c"),
            Holding("9", "d"),
        ]);

        Assert.Equal(
            [("100", "b", "1,2,3"), ("20", "a", (string?)null), ("9", "d", null)],
            normalized.Select(h => (h.EntryKey, h.QualityKey, h.HeldSeasons is null ? null : string.Join(',', h.HeldSeasons))));
    }

    [Fact]
    public void Same_content_compares_everything_but_id_and_time()
    {
        var stored = new ExternalHolding
        {
            ServiceId = Guid.CreateVersion7(), ExternalEntryKey = "201", ContentKind = "series", QualityKey = "4", HeldSeasons = [1, 2],
            SyncedAt = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero),
        };
        ExternalHoldingCatalogueId[] ids =
        [
            new() { HoldingId = stored.Id, Provider = "tmdb", Key = "920201" },
            new() { HoldingId = stored.Id, Provider = "tvdb", Key = "370201" },
        ];
        var fresh = Holding("201", "4", [1, 2], ("tvdb", "370201"), ("tmdb", "920201"));

        Assert.True(HoldingsSync.SameContent(stored, ids, fresh));
        Assert.False(HoldingsSync.SameContent(stored, ids, fresh with { HeldSeasons = [1] }));
        Assert.False(HoldingsSync.SameContent(stored, ids, fresh with { HeldSeasons = null }));
        Assert.False(HoldingsSync.SameContent(stored, ids, fresh with { QualityKey = "9" }));
        Assert.False(HoldingsSync.SameContent(stored, ids, fresh with { ContentKind = "movie" }));
        Assert.False(HoldingsSync.SameContent(stored, ids, Holding("201", "4", [1, 2], ("tvdb", "370201"))));
        Assert.False(HoldingsSync.SameContent(stored, ids, Holding("201", "4", [1, 2], ("tvdb", "370201"), ("tmdb", "1"))));
        Assert.False(HoldingsSync.SameContent(stored, ids, Holding("201", "4", [1, 2], ("tvdb", "370201"), ("tmdb", "920201"), ("imdb", "tt1"))));
    }
}
