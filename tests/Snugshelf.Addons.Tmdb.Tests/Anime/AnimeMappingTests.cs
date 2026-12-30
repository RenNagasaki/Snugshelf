using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.Building;
using Snugshelf.Addons.Abstractions.Items;
using Snugshelf.Addons.Abstractions.Jobs;

namespace Snugshelf.Addons.Tmdb.Tests;

/// <summary>Job and timer <c>anime-mapping</c>: the stored pairs, downloads that change nothing, versions, sizes and the timer rules.</summary>
public sealed class AnimeMappingTests
{
    private const string Fixture = """
        [
          {"anilist_id": 1, "mal_id": 1, "themoviedb_id": {"tv": 30991}, "type": "TV"},
          {"anilist_id": 2, "themoviedb_id": {"movie": [149, 150]}, "type": "MOVIE"},
          {"anilist_id": 3, "themoviedb_id": 4242},
          {"anilist_id": 4, "type": "OVA"},
          {"anilist_id": 5, "themoviedb_id": {"movie": []}},
          {"anilist_id": 6, "themoviedb_id": {"tv": 0}},
          {"anilist_id": 1, "themoviedb_id": {"tv": 99}},
          {"anilist_id": 17, "themoviedb_id": {"movie": 603}},
          {"mal_id": 7, "themoviedb_id": {"tv": 7}}
        ]
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<AnimeFixture> LoadedAsync(RecordingLogs? logs = null)
    {
        var anime = new AnimeFixture(logs);
        anime.Web.On(AnimeWeb.MappingPath, Fixture);
        await anime.Job.RunAsync(new JobContext(), Ct);
        logs?.Lines.Clear();
        return anime;
    }

    [Fact]
    public async Task The_job_stores_the_pairs_of_the_file_and_the_time_in_one_transaction()
    {
        var anime = new AnimeFixture();
        anime.Web.On(AnimeWeb.MappingPath, Fixture);
        var job = new JobContext();

        await anime.Job.RunAsync(job, Ct);

        Assert.Equal(new Dictionary<int, AnimeTmdbId>
        {
            [1] = new("series", "30991"),
            [2] = new("movie", "149"),
            [3] = new(null, "4242"),
            [17] = new("movie", "603"),
        }, await anime.Mapping.GetAsync(Ct));
        Assert.Equal(
            [
                ("anime-mapping-loaded", """{"loadedAt":"2026-12-29T12:00:00+00:00"}""", 1L),
                ("anime-mapping/0", "{}", 1L),
                ("anime-mapping/1", """{"1":"tv:30991","17":"movie:603"}""", 1L),
                ("anime-mapping/2", """{"2":"movie:149"}""", 1L),
                ("anime-mapping/3", """{"3":"4242"}""", 1L),
                .. "456789abcdef".Select(digit => ("anime-mapping/" + digit, "{}", 1L)),
            ],
            anime.Store.Rows);
        Assert.Equal(1, anime.Store.Commits);
        Assert.Equal("""{"mappings":4}""", job.Result!.ToJsonString());
        var request = Assert.Single(anime.Web.Requests);
        Assert.Equal(("anime-mapping", HttpMethod.Get, "https://raw.githubusercontent.com/Fribb/anime-lists/master/anime-list-full.json"),
            (request.Client, request.Method, request.Address.AbsoluteUri));
    }

    [Fact]
    public async Task A_later_download_replaces_every_row_and_the_time()
    {
        var anime = await LoadedAsync();
        anime.Clock.Advance(TimeSpan.FromDays(1));
        anime.Web.On(AnimeWeb.MappingPath, """[{"anilist_id": 26, "themoviedb_id": {"tv": 5}}]""");

        await anime.Job.RunAsync(new JobContext(), Ct);
        await anime.Job.RunAsync(new JobContext(), Ct);

        Assert.Equal(new Dictionary<int, AnimeTmdbId> { [26] = new("series", "5") }, await anime.Mapping.GetAsync(Ct));
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero), await anime.Mapping.GetLoadedAtAsync(Ct));
        Assert.All(anime.Store.Rows, r => Assert.Equal(3, r.Version));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "Not found", "the server answered 404")]
    [InlineData(HttpStatusCode.OK, "<html>maintenance</html>", "the file is no complete JSON array")]
    [InlineData(HttpStatusCode.OK, """{"anilist_id": 1}""", "the file is no complete JSON array")]
    [InlineData(HttpStatusCode.OK, """[{"anilist_id": 1, "themoviedb_id": {"tv": 5}}""", "the file is no complete JSON array")]
    [InlineData(HttpStatusCode.OK, """[{"anilist_id": 1, "themoviedb_id": {"tv": 5}}] x""", "the file is no complete JSON array")]
    [InlineData(HttpStatusCode.OK, "", "the file is no complete JSON array")]
    [InlineData(HttpStatusCode.OK, "[]", "the file holds no TMDB id")]
    [InlineData(HttpStatusCode.OK, """[{"anilist_id": 9}]""", "the file holds no TMDB id")]
    public Task A_failed_broken_or_empty_download_changes_no_row(HttpStatusCode status, string body, string reason) =>
        FailsWithoutAChangeAsync(() => new HttpResponseMessage(status) { Content = new StringContent(body) }, reason);

    [Fact]
    public Task A_network_error_changes_no_row_and_names_no_address() =>
        FailsWithoutAChangeAsync(() => throw new HttpRequestException("Connection refused (raw.githubusercontent.com:443)"), "the server is not reachable");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task A_file_over_64_mib_changes_no_row_with_and_without_a_length_header(bool hasLength) =>
        FailsWithoutAChangeAsync(() =>
        {
            var content = new StreamContent(new Blanks(AnimeMappingJob.MaxBytes + 1));
            if (hasLength)
                content.Headers.ContentLength = AnimeMappingJob.MaxBytes + 1;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }, "the file is larger than allowed");

    [Fact]
    public async Task A_silent_server_fails_the_job_after_5_minutes()
    {
        var anime = await LoadedAsync();
        var before = anime.Store.Rows;
        anime.Web.Hold(AnimeWeb.MappingPath);

        var run = anime.Job.RunAsync(new JobContext(), Ct);
        await anime.Web.ArrivedAsync(Ct);
        anime.Clock.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.False(run.IsCompleted);
        anime.Clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal("download_failed", (await Assert.ThrowsAsync<AddonJobFailedException>(() => run)).Code);
        Assert.Equal(before, anime.Store.Rows);
    }

    [Fact]
    public async Task A_stopped_job_stays_a_cancellation()
    {
        var anime = await LoadedAsync();
        anime.Web.Hold(AnimeWeb.MappingPath);
        using var stop = new CancellationTokenSource();

        var run = anime.Job.RunAsync(new JobContext(), stop.Token);
        await anime.Web.ArrivedAsync(Ct);
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }

    [Fact]
    public async Task A_row_another_writer_changed_starts_the_transaction_again()
    {
        var anime = await LoadedAsync();
        var others = 0;
        anime.Store.BeforeWrite = rowKey =>
        {
            if (rowKey == "anime-mapping/2" && others++ == 0)
                anime.Store.Put(rowKey, """{"2":"movie:1"}""");
        };

        await anime.Job.RunAsync(new JobContext(), Ct);

        Assert.Contains(("anime-mapping/2", """{"2":"movie:149"}""", 3L), anime.Store.Rows);
        Assert.Contains(("anime-mapping/1", """{"1":"tv:30991","17":"movie:603"}""", 2L), anime.Store.Rows);
        Assert.Equal((2, 2), (others, anime.Store.Commits));
    }

    [Fact]
    public async Task Writers_that_are_always_faster_and_a_full_store_leave_every_other_row()
    {
        var anime = await LoadedAsync();
        anime.Clock.Advance(TimeSpan.FromDays(1));
        var before = anime.Store.Rows;

        anime.Store.FullAt = "anime-mapping/f";
        await Assert.ThrowsAsync<InvalidOperationException>(() => anime.Job.RunAsync(new JobContext(), Ct));
        Assert.Equal(before, anime.Store.Rows);

        anime.Store.FullAt = null;
        anime.Store.BeforeWrite = rowKey =>
        {
            if (rowKey == "anime-mapping/f")
                anime.Store.Put(rowKey, "{}");
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => anime.Job.RunAsync(new JobContext(), Ct));
        Assert.Equal(before.Where(r => r.RowKey != "anime-mapping/f"), anime.Store.Rows.Where(r => r.RowKey != "anime-mapping/f"));
    }

    [Fact]
    public async Task Twice_the_real_number_of_pairs_stays_far_below_the_row_limit()
    {
        const int count = 2 * 8301;
        var anime = new AnimeFixture();
        // Seven digits on both sides, longer than any real id.
        anime.Web.On(AnimeWeb.MappingPath, "[" + string.Join(',', Enumerable.Range(0, count).Select(n =>
            $$"""{"anilist_id":{{1000000 + (n * 7)}},"themoviedb_id":{"movie":[{{9000000 + n}}]} }""")) + "]");

        await anime.Job.RunAsync(new JobContext(), Ct);

        var stored = await anime.Mapping.GetAsync(Ct);
        Assert.Equal((count, new AnimeTmdbId("movie", "9016601")), (stored.Count, stored[1000000 + ((count - 1) * 7)]));
        Assert.InRange(anime.Store.Rows.Max(r => Encoding.UTF8.GetByteCount(r.Value)), 20 * 1024, 32 * 1024);
    }

    [Fact]
    public async Task Rows_that_cannot_be_read_count_as_missing()
    {
        var anime = new AnimeFixture();
        anime.Store.Put("anime-mapping/0", "7");
        anime.Store.Put("anime-mapping/1", """{"1":"tv:30991","x":"tv:1","33":"tv:","49":"book:5","65":7}""");
        anime.Store.Put("anime-mapping-loaded", """{"loadedAt":"yesterday"}""");

        Assert.Equal(new Dictionary<int, AnimeTmdbId> { [1] = new("series", "30991") }, await anime.Mapping.GetAsync(Ct));
        Assert.Null(await anime.Mapping.GetLoadedAtAsync(Ct));
    }

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(false, null, false)]
    [InlineData(true, 0, false)]
    [InlineData(true, 86399, false)]
    [InlineData(true, 86400, true)]
    [InlineData(false, 86400, false)]
    public async Task The_timer_queues_the_job_only_with_an_anime_library_and_rows_missing_or_a_day_old(bool hasAnimeLibrary, int? ageInSeconds, bool queued)
    {
        var anime = ageInSeconds is null ? new AnimeFixture() : await LoadedAsync();
        anime.Clock.Advance(TimeSpan.FromSeconds(ageInSeconds ?? 0));
        var libraries = new Libraries(hasAnimeLibrary);
        var jobs = new Jobs();

        await new AnimeMappingTimer(anime.Mapping, libraries, jobs, anime.Context).RunAsync(Ct);

        Assert.Equal(queued ? ["anime-mapping"] : [], jobs.QueuedIfIdle);
        Assert.All(libraries.Asked, name => Assert.Equal("Anime", name));
    }

    [Fact]
    public void The_job_and_the_hourly_timer_with_its_first_run_after_2_minutes_are_registered()
    {
        var builder = DispatchProxy.Create<IAddonBuilder, RegistrationTests.RecordingBuilder>();
        AnimeRegistration.Register(builder);
        var recorder = (RegistrationTests.RecordingBuilder)(object)builder;

        Assert.Equal([("AddJob", typeof(AnimeMappingJob)), ("AddTimer", typeof(AnimeMappingTimer))], recorder.Calls.Select(c => (c.Method, c.Type)));
        Assert.Equal(["anime-mapping"], recorder.Calls[0].Arguments);
        Assert.Equal(["anime-mapping", TimeSpan.FromHours(1), TimeSpan.FromMinutes(2)], recorder.Calls[1].Arguments);
        Assert.Equal(
            [
                (typeof(AniListClient), typeof(AniListClient), ServiceLifetime.Singleton),
                (typeof(AnimeMappingStore), typeof(AnimeMappingStore), ServiceLifetime.Singleton),
                (typeof(IAnimeCurrentSeason), typeof(AnimeCurrentSeason), ServiceLifetime.Singleton),
            ],
            recorder.Services.Select(s => (s.ServiceType, s.ImplementationType!, s.Lifetime)));
    }

    private static async Task FailsWithoutAChangeAsync(Func<HttpResponseMessage> answer, string reason)
    {
        var logs = new RecordingLogs();
        var anime = await LoadedAsync(logs);
        var before = anime.Store.Rows;
        anime.Web.Clear(AnimeWeb.MappingPath).On(AnimeWeb.MappingPath, answer);

        var failure = await Assert.ThrowsAsync<AddonJobFailedException>(() => anime.Job.RunAsync(new JobContext(), Ct));

        Assert.Equal(("download_failed", null), (failure.Code, failure.InnerException));
        Assert.Equal(before, anime.Store.Rows);
        Assert.Equal(["The anime mapping could not be downloaded, the stored one stays: " + reason], logs.Lines.Select(l => l.Text));
    }

    private sealed class JobContext : IAddonJobContext
    {
        public Guid JobId => Guid.Empty;

        public JsonElement Parameters => default;

        public JsonObject? Result { get; private set; }

        public void ReportProgress(int done, int total)
        {
        }

        public void SetResult(JsonObject result) => Result = result;
    }

    private sealed class Libraries(bool hasAnimeLibrary) : ILibraryQuery
    {
        public List<string> Asked { get; } = [];

        public Task<IReadOnlyList<LibrarySummary>> ListAsync(AddonViewer viewer, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<LibrarySummary?> GetAsync(AddonViewer viewer, Guid libraryId, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<bool> AnyWithSettingAsync(string settingKey, CancellationToken cancellationToken = default)
        {
            Asked.Add(settingKey);
            return Task.FromResult(hasAnimeLibrary);
        }
    }

    private sealed class Jobs : IAddonJobScheduler
    {
        public List<string> QueuedIfIdle { get; } = [];

        public Task<Guid> EnqueueAsync(string name, JsonObject? parameters = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<Guid?> EnqueueIfIdleAsync(string name, CancellationToken cancellationToken = default)
        {
            QueuedIfIdle.Add(name);
            return Task.FromResult<Guid?>(Guid.Empty);
        }
    }

    /// <summary><paramref name="length"/> blanks that cannot tell their length.</summary>
    private sealed class Blanks(long length) : Stream
    {
        private long _left = length;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = (int)Math.Min(count, _left);
            buffer.AsSpan(offset, read).Fill((byte)' ');
            _left -= read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
