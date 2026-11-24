using Snugshelf.Core.Import;
using Snugshelf.Import.Matching;
using Snugshelf.Import.Runs;

namespace Snugshelf.Import.Tests.Runs;

/// <summary>Altwerte am vorigen Item (IMPORT „Neuabgleich“ › „UserItemState beider Items“, D31, D47) und Abbild aus der DB.</summary>
public class MovedStateRuleTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly ImportedSourceState Moved = new(true, T0, T0, 2, 900, 80);

    [Fact]
    public void Values_only_from_the_moved_record_fall_away()
    {
        var next = MovedStateRule.Apply(new SnugshelfState(true, T0, 900, T0, 80), Moved, new RemainingSupport(false, false));
        Assert.Equal(new SnugshelfState(false, null, 0, T0, null), next);
    }

    [Fact]
    public void Watched_set_later_in_Snugshelf_stays()
    {
        var later = T0.AddDays(3);
        var next = MovedStateRule.Apply(new SnugshelfState(true, later, 0, later, 70), Moved, new RemainingSupport(false, false));
        Assert.Equal(new SnugshelfState(true, later, 0, later, 70), next);
    }

    [Fact]
    public void Remaining_support_keeps_watched_and_rating()
    {
        var next = MovedStateRule.Apply(new SnugshelfState(true, T0, 900, T0, 80), Moved, new RemainingSupport(true, true));
        Assert.Equal(new SnugshelfState(true, T0, 0, T0, 80), next);
    }

    [Fact]
    public void Watched_without_source_time_uses_last_played()
    {
        var moved = Moved with { WatchedAt = null };
        var next = MovedStateRule.Apply(new SnugshelfState(true, T0, 0, T0, null), moved, new RemainingSupport(false, false));
        Assert.False(next.Watched);
    }

    [Fact]
    public void Stored_snapshot_has_the_same_hash_as_the_read_one()
    {
        var episode = new SourceEpisode(new Dictionary<string, string> { ["tvdb"] = "78874" }, 1, 2, "file", "tvdb.dvd");
        var read = new SourceSnapshot("2", Core.Entities.ItemKind.Episode, new Dictionary<string, string> { ["tvdb"] = "297999", ["IMDB"] = "tt1" }, episode, "/DATA/X.MKV");
        var stored = SourceSnapshot.FromStored("2", Core.Entities.ItemKind.Episode, read.ExternalIdsJson(), read.SourcePath);
        Assert.Equal(read.IdentityHash(), stored.IdentityHash());
        Assert.Equal(read.SearchKeys(), stored.SearchKeys());
        Assert.Empty(SourceSnapshot.FromStored("1", Core.Entities.ItemKind.Movie, "kaputt", null).ExternalIds);
    }
}
