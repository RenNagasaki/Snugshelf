using System.Text;

namespace Snugshelf.Addons.YouTube.Tests;

/// <summary>Seen rows: what counts as new, when a row is written, the trim rule and the retention.</summary>
public sealed class YouTubeSeenStoreTests
{
    private const string Channel = AccountFixture.Channel;

    private readonly AccountFixture _fixture = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string RowName { get; } = YouTubeStoreKeys.Seen(Channel);

    private Row? StoredRow => _fixture.Db.Committed(_fixture.User, FakeDatabase.StoreArea, RowName);

    [Fact]
    public async Task Only_videos_never_seen_are_added()
    {
        var link = await _fixture.LinkAsync();

        var first = await RecordAsync(link.Id, "video000001", "video000002");
        var second = await RecordAsync(link.Id, "video000002", "video000003");

        Assert.Equal(["video000001", "video000002"], first.Added.Order());
        Assert.Equal(["video000003"], second.Added);
    }

    [Fact]
    public async Task A_run_without_news_writes_nothing()
    {
        var link = await _fixture.LinkAsync();
        await RecordAsync(link.Id, "video000001");
        var (row, commits) = (StoredRow, _fixture.Db.Commits);
        _fixture.Time.Advance(TimeSpan.FromHours(23));

        var result = await RecordAsync(link.Id, "video000001");

        Assert.Equal(YouTubeWrite.Done, result.Status);
        Assert.Empty(result.Added);
        Assert.Equal((row, commits), (StoredRow, _fixture.Db.Commits));
    }

    [Fact]
    public async Task A_sighting_a_day_old_is_renewed_without_being_new()
    {
        var link = await _fixture.LinkAsync();
        await RecordAsync(link.Id, "video000001");
        _fixture.Time.Advance(TimeSpan.FromDays(1));

        var result = await RecordAsync(link.Id, "video000001");

        Assert.Empty(result.Added);
        Assert.Equal(AccountFixture.Noon.AddDays(1), (await _fixture.Seen.GetAsync(_fixture.User, Ct))[Channel]["video000001"]);
    }

    [Fact]
    public async Task Entries_over_30_days_go_when_their_row_is_written()
    {
        var link = await _fixture.LinkAsync();
        PutRow(("video000001", AccountFixture.Noon.AddDays(-30).AddSeconds(-1)), ("video000002", AccountFixture.Noon.AddDays(-30)));

        await RecordAsync(link.Id, "video000003");

        Assert.Equal(["video000002", "video000003"], (await _fixture.Seen.GetAsync(_fixture.User, Ct))[Channel].Keys.Order());
    }

    [Fact]
    public async Task A_video_seen_over_30_days_ago_and_still_listed_is_not_new()
    {
        var link = await _fixture.LinkAsync();
        PutRow(("video000001", AccountFixture.Noon.AddDays(-40)));

        var result = await RecordAsync(link.Id, "video000001");

        Assert.Empty(result.Added);
        Assert.Equal(AccountFixture.Noon, (await _fixture.Seen.GetAsync(_fixture.User, Ct))[Channel]["video000001"]);
    }

    [Fact]
    public async Task A_row_over_the_value_limit_loses_its_oldest_entries_with_a_warning()
    {
        var link = await _fixture.LinkAsync();
        // 42 bytes an entry and 30 around them: 6240 entries are the most that fit 262144 bytes.
        PutRow([.. Enumerable.Range(1, 6240).Select(i => ($"v{i:D10}", AccountFixture.Noon.AddSeconds(-i)))]);

        var result = await RecordAsync(link.Id, "video000001", "video000002");

        var stored = (await _fixture.Seen.GetAsync(_fixture.User, Ct))[Channel];
        Assert.Equal(["video000001", "video000002"], result.Added.Order());
        Assert.Equal((6240, true, false, false), (stored.Count, stored.ContainsKey("v0000006238"), stored.ContainsKey("v0000006239"), stored.ContainsKey("v0000006240")));
        Assert.Equal(262110, Encoding.UTF8.GetByteCount(StoredRow!.Value));
        Assert.Contains("Warning: 2 of the oldest seen YouTube videos of a user were left out, their store row would be too large", _fixture.Logs.Lines);
    }

    [Fact]
    public async Task A_full_store_adds_nothing_and_keeps_the_link()
    {
        var link = await _fixture.LinkAsync();
        await RecordAsync(link.Id, "video000001");
        _fixture.Db.IsFull = true;

        var result = await RecordAsync(link.Id, "video000002");

        Assert.Equal(YouTubeWrite.Full, result.Status);
        Assert.Empty(result.Added);
        Assert.Equal(link, await _fixture.StoredLinkAsync());
        Assert.Equal(["video000001"], (await _fixture.Seen.GetAsync(_fixture.User, Ct))[Channel].Keys);
    }

    [Fact]
    public async Task A_run_that_fails_on_a_later_row_stores_none_of_its_rows()
    {
        var link = await _fixture.LinkAsync();
        var channels = Enumerable.Range(0, 40).Select(i => $"UC{i:D22}").ToList();
        var last = channels.Select(YouTubeStoreKeys.Seen).Max(StringComparer.Ordinal)!;
        _fixture.Db.BeforeWrite = id =>
        {
            _fixture.Db.IsFull = id.Name == last;
            return Task.CompletedTask;
        };

        var result = await _fixture.Seen.RecordAsync(_fixture.User, link.Id, [.. channels.Select(c => new YouTubeSighting(c, "video000001"))], Ct);

        Assert.Equal(YouTubeWrite.Full, result.Status);
        Assert.Equal(["link"], _fixture.Db.Names(_fixture.User, FakeDatabase.StoreArea));
    }

    [Fact]
    public async Task Retention_removes_old_sightings_and_an_empty_row()
    {
        var link = await _fixture.LinkAsync();
        PutRow(("video000001", AccountFixture.Noon.AddDays(-31)), ("video000002", AccountFixture.Noon.AddDays(-40)));

        var removed = 0;
        await _fixture.Db.RunAsync(async (transaction, stop) =>
        {
            removed = await _fixture.Seen.PruneAsync(transaction.Store, _fixture.User, link.Id, AccountFixture.Noon.AddDays(-30), stop);
            return true;
        }, Ct);

        Assert.Equal(2, removed);
        Assert.Null(StoredRow);
    }

    [Fact]
    public async Task Retention_leaves_the_sightings_of_a_later_link()
    {
        var link = await _fixture.LinkAsync();
        PutRow(("video000001", AccountFixture.Noon.AddDays(-31)));

        var removed = -1;
        await _fixture.Db.RunAsync(async (transaction, stop) =>
        {
            removed = await _fixture.Seen.PruneAsync(transaction.Store, _fixture.User, Guid.NewGuid(), AccountFixture.Noon.AddDays(-30), stop);
            return true;
        }, Ct);

        Assert.Equal(0, removed);
        Assert.Equal(1, StoredRow!.Version);
        Assert.Equal(link, await _fixture.StoredLinkAsync());
    }

    private Task<YouTubeSeenResult> RecordAsync(Guid linkId, params string[] videos) =>
        _fixture.Seen.RecordAsync(_fixture.User, linkId, [.. videos.Select(v => new YouTubeSighting(Channel, v))], Ct);

    private void PutRow(params (string Video, DateTimeOffset At)[] videos) =>
        _fixture.Db.Put(_fixture.User, FakeDatabase.StoreArea, RowName, YouTubeRows.ToJson(new Dictionary<string, Dictionary<string, DateTimeOffset>>
        {
            [Channel] = videos.ToDictionary(v => v.Video, v => v.At),
        }).GetRawText());
}
