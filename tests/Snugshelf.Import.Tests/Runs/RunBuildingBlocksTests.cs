using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Import.Matching;
using Snugshelf.Import.Runs;

namespace Snugshelf.Import.Tests.Runs;

/// <summary>Doppelfolgen (D97), „Quelle zurückgesetzt?“ (D90) und die Form des Berichts (H-7, R-M7).</summary>
public class RunBuildingBlocksTests
{
    private static readonly Guid Item = Guid.CreateVersion7();

    [Fact]
    public void Double_episode_keeps_the_one_matched_by_numbers()
    {
        var parts = PartEpisodeRule.Parts([
            new PartCandidate("e24", "2", Item, ByNumbers: false, 24),
            new PartCandidate("e23", "2", Item, ByNumbers: true, 23),
        ]);

        Assert.Equal(["e24"], parts);
    }

    [Fact]
    public void Without_a_number_match_the_smallest_episode_counts()
    {
        var parts = PartEpisodeRule.Parts([
            new PartCandidate("b", "2", Item, false, 7),
            new PartCandidate("a", "2", Item, false, 6),
            new PartCandidate("c", "3", Item, false, 7),
        ]);

        // Andere Quell-Bibliothek (4K) zählt eigenständig.
        Assert.Equal(["b"], parts);
    }

    [Fact]
    public void Numbers_come_back_from_the_stored_snapshot()
    {
        var snapshot = new SourceSnapshot("2", ImportItemKind.Episode, new Dictionary<string, string>(),
            new SourceEpisode(new Dictionary<string, string> { ["tvdb"] = "1" }, 1, 23, "file", null), null);

        Assert.Equal((1, 23), PartEpisodeRule.NumbersOf(snapshot.ExternalIdsJson()));
        Assert.Null(PartEpisodeRule.NumbersOf("{}"));
        Assert.Null(PartEpisodeRule.NumbersOf("kein json"));
    }

    [Fact]
    public void Known_history_key_with_another_time_is_a_reset()
    {
        var user = Guid.CreateVersion7();
        var known = new KnownPlayKeys();
        known.Add(user, "17:1000");

        Assert.True(known.IsReset(user, "17:2000", "1:plex://a"));
        Assert.False(known.IsReset(user, "17:1000", "1:plex://a"));
        Assert.False(known.IsReset(user, "18:2000", "1:plex://a"));
        Assert.False(known.IsReset(Guid.CreateVersion7(), "17:2000", "1:plex://a"));
    }

    [Fact]
    public void Keys_without_history_id_are_never_a_reset()
    {
        // D90: ohne Historie-ID {SourceItemKey}:{playedAt}, ein weiterer Zeitpunkt ist eine weitere Wiedergabe.
        var user = Guid.CreateVersion7();
        var known = new KnownPlayKeys();
        known.Add(user, "1:plex://a:1000");

        Assert.False(known.IsReset(user, "1:plex://a:2000", "1:plex://a"));
    }

    private static ImportRunReport Report(int unmatched) => new([], [], [], false, false, false, 0, 0, [],
        [.. Enumerable.Range(0, unmatched).Select(i => new ImportRunUnmatchedItem($"k{i}", "1", ImportItemKind.Movie, $"=Titel, \"{i}\"", 2000, ImportMatchStatus.Unmatched, [], "noMatch"))],
        false, new Dictionary<string, string>());

    [Fact]
    public void Response_is_truncated_but_the_csv_has_every_item()
    {
        var report = Report(ImportRunReport.MaxUnmatchedInResponse + 3);
        var run = new ImportRun { Status = ImportRunStatus.Succeeded, Report = ImportRunReports.Write(report) };

        var view = ImportRunReports.View(run, withReport: true);
        var csv = ImportRunReports.Csv(run, ImportRunReports.Read(run.Report));

        Assert.True(view.Report!.UnmatchedItemsTruncated);
        Assert.Equal(ImportRunReport.MaxUnmatchedInResponse, view.Report.UnmatchedItems.Count);
        Assert.Equal(ImportRunReport.MaxUnmatchedInResponse + 3, csv.Split("\r\n").Count(l => l.StartsWith("unmatched,", StringComparison.Ordinal)));
        Assert.Contains("\"'=Titel, \"\"0\"\"\"", csv, StringComparison.Ordinal);
        Assert.Null(ImportRunReports.View(run, withReport: false).Report);
    }

    [Fact]
    public void Empty_report_reads_as_none()
    {
        Assert.Null(ImportRunReports.Read("{}"));
        Assert.Null(ImportRunReports.Read(null));
        Assert.NotNull(ImportRunReports.Read(ImportRunReports.Write(Report(1))));
    }

    [Theory]
    [InlineData(ImportMatchStatus.Unmatched, 0, "noMatch")]
    [InlineData(ImportMatchStatus.Conflict, 2, "multiple")]
    [InlineData(ImportMatchStatus.Conflict, 0, "orderingMismatch")]
    public void Reason_of_an_unmatched_item(ImportMatchStatus status, int candidates, string reason) =>
        Assert.Equal(reason, ImportRunReports.ReasonOf(status, candidates));
}
