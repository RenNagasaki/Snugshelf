using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.YouTube;
using static Snugshelf.IntegrationTests.YouTube.YouTubeHosts;

namespace Snugshelf.IntegrationTests.Addons.YouTubeUpgrade;

/// <summary>
/// The feed job for one user with 1000 subscribed channels of 15 videos, twice: the first run records every video, the second
/// one a day later refreshes every stored time and notifies the new ones. The host cuts an addon transaction after 10
/// seconds of real time, which would count as a failed user. Both providers.
/// </summary>
public sealed class YouTubeFeedLoadTests(PostgresFixture postgres)
{
    private const int Channels = 1000;

    private const int VideosPerChannel = 15;

    private const int NewVideos = 20;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Channel(int c) => $"UC{c:D22}";

    private static string VideoOf(int channel, int n) => Video((channel * 100) + n);

    private static void ServeFeed(FakeYouTube fake, int channel, IEnumerable<(int N, DateTimeOffset Published)> videos) =>
        fake.Feed(Channel(channel), $"Kanal {channel}", null, [.. videos.Select(v => (VideoOf(channel, v.N), $"Video {v.N}", v.Published))]);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Two_runs_over_1000_channels_store_every_video_within_the_transaction_limit(DatabaseKind kind)
    {
        var fake = new FakeYouTube { Subscriptions = [.. Enumerable.Range(0, Channels).Select(c => new FakeYouTube.Subscription(Channel(c), $"Kanal {c}", Start.AddYears(-1)))] };
        for (var c = 0; c < Channels; c++)
            ServeFeed(fake, c, Enumerable.Range(1, VideosPerChannel).Select(n => (n, Start.AddDays(-n))));
        var clock = new SetClock(Start);
        var transactions = new TransactionTimes();
        await using var host = await StartAsync(kind, postgres, fake, services: s =>
        {
            s.AddSingleton<TimeProvider>(clock);
            s.AddSingleton<IDbContextFactory<SnugshelfDbContext>>(sp => new SnugshelfDbContextFactory(sp.GetRequiredService<IDatabaseProvider>(),
                sp.GetRequiredService<ILoggerFactory>(), b => b.AddInterceptors(transactions), clock));
        });
        var library = await CreateLibraryAsync(host);
        var user = await UserAsync(host, library.Id);
        await YouTubeBackend.StoreLinkAsync(host, user, Start);
        await ConfigureClientAsync(host);

        var first = await RunAsync("first");

        Assert.Equal((1L, 0L, 0L, 1000L, 0L, 15_000L, 0L), first);
        Assert.Equal(Stored(Enumerable.Range(0, Channels).SelectMany(c => Enumerable.Range(1, VideosPerChannel).Select(n => (c, n, Start)))), await SeenAsync());

        clock.Now = Start.AddHours(25);
        for (var c = 0; c < NewVideos; c++)
            ServeFeed(fake, c, Enumerable.Range(1, VideosPerChannel - 1).Select(n => (n, Start.AddDays(-n))).Prepend((99, Start.AddHours(24))));

        var second = await RunAsync("second");

        Assert.Equal((1L, 0L, 0L, 1000L, 0L, 20L, 20L), second);
        // The oldest video of a channel with a new one is not listed any more and keeps its time.
        Assert.Equal(Stored(Enumerable.Range(0, Channels).SelectMany(c => Enumerable.Range(1, VideosPerChannel)
            .Select(n => (c, n, c < NewVideos && n == VideosPerChannel ? Start : clock.Now))
            .Concat(c < NewVideos ? [(c, 99, clock.Now)] : []))), await SeenAsync());
        Assert.Equal(Enumerable.Range(0, NewVideos).Select(c => (user, "yt:" + VideoOf(c, 99))), await NotifiedAsync(host));

        IEnumerable<StoredSeen> Stored(IEnumerable<(int Channel, int N, DateTimeOffset At)> videos) =>
            videos.Select(v => new StoredSeen(user, VideoOf(v.Channel, v.N), Channel(v.Channel), v.At)).OrderBy(v => v.VideoId, StringComparer.Ordinal);

        async Task<IEnumerable<StoredSeen>> SeenAsync() => (await YouTubeBackend.SeenAsync(host)).OrderBy(v => v.VideoId, StringComparer.Ordinal);

        async Task<(long, long, long, long, long, long, long)> RunAsync(string name)
        {
            transactions.Reset();
            var watch = Stopwatch.StartNew();
            var job = await YouTubeBackend.StartFeedsAsync(host);
            await FinishedAsync(host, job);
            TestContext.Current.TestOutputHelper?.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{kind}: {name} feed run over {Channels} channels in {watch.Elapsed.TotalSeconds:F2} s, longest transaction {transactions.Longest.TotalSeconds:F2} s"));
            var counters = await YouTubeBackend.CountersAsync(host, job);
            return (counters["links"], counters["skipped"], counters["failed"], counters["channels"], counters["feeds-failed"], counters["new-videos"],
                counters["notifications"]);
        }
    }

    /// <summary>Waits longer than <see cref="ItemHost.WaitForJobAsync"/>, so a slow run fails by its counters and not here.</summary>
    private static async Task FinishedAsync(ItemHost host, Guid job)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromMinutes(3);
        while (DateTime.UtcNow < deadline)
        {
            await using var db = await host.ContextAsync();
            if (await db.Jobs.AnyAsync(j => j.Id == job && j.State != JobState.Queued && j.State != JobState.Running, Ct))
                return;
            await Task.Delay(50, Ct);
        }
    }

    /// <summary>
    /// Stands still at <see cref="Now"/>, but its timers run in real time, so the transaction limit holds as in production.
    /// Timers of more than half a minute never fire: the addon's own ones would start runs next to the measured ones.
    /// </summary>
    private sealed class SetClock(DateTimeOffset start) : TimeProvider
    {
        private static readonly TimeSpan LongestTimer = TimeSpan.FromSeconds(30);

        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            base.CreateTimer(callback, state, dueTime > LongestTimer ? Timeout.InfiniteTimeSpan : dueTime, period);
    }

    private sealed class TransactionTimes : DbTransactionInterceptor
    {
        private readonly ConcurrentDictionary<Guid, long> _started = new();
        private readonly ConcurrentBag<TimeSpan> _took = [];

        public TimeSpan Longest => _took.IsEmpty ? TimeSpan.Zero : _took.Max();

        public void Reset() => _took.Clear();

        public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result,
            CancellationToken cancellationToken = default)
        {
            _started[eventData.TransactionId] = Stopwatch.GetTimestamp();
            return ValueTask.FromResult(result);
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (_started.TryRemove(eventData.TransactionId, out var started))
                _took.Add(Stopwatch.GetElapsedTime(started));
            return Task.CompletedTask;
        }
    }
}
