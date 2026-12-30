using System.Net;

namespace Snugshelf.Addons.Tmdb.Tests;

/// <summary>The catalogue provider over a fake TMDB.</summary>
internal sealed class CatalogueFixture
{
    public CatalogueFixture(string key = "v3key", HttpMessageHandler? handler = null, TimeSpan? fireAtOnce = null, IAnimeCurrentSeason? season = null)
    {
        Tmdb = new TmdbFixture(key, handler: handler, fireAtOnce: fireAtOnce);
        Seasons = new TmdbAiredSeasons(Tmdb.Client, Tmdb.Context);
        Provider = new TmdbCatalogueProvider(Tmdb.Client, Tmdb.Budget, Seasons, season ?? new NoSeason());
    }

    public TmdbFixture Tmdb { get; }

    public TestClock Clock => Tmdb.Clock;

    public StubHandler Handler => Tmdb.Handler;

    public TmdbAiredSeasons Seasons { get; }

    public TmdbCatalogueProvider Provider { get; }

    /// <summary>For tests that never ask for the current season.</summary>
    private sealed class NoSeason : IAnimeCurrentSeason
    {
        public Task<IReadOnlyList<TmdbDiscoverItem>> GetAsync(string contentKind, string language, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("This test has no current season.");
    }
}

/// <summary>
/// The show 1 with <paramref name="seasons"/> seasons, each with one episode; a season answers after <paramref name="wait"/>
/// on the clock, the show at once.
/// </summary>
internal sealed class SeasonHandler(int seasons, TimeSpan wait, Func<TimeProvider> clock) : HttpMessageHandler
{
    private readonly SemaphoreSlim _waiting = new(0);
    private readonly Lock _gate = new();
    private readonly List<string> _asked = [];
    private int _open;

    /// <summary>The most seasons asked at the same time.</summary>
    public int Peak { get; private set; }

    /// <summary>The season paths asked since the last call.</summary>
    public IReadOnlyList<string> TakeAsked()
    {
        lock (_gate)
        {
            List<string> asked = [.. _asked];
            _asked.Clear();
            return asked;
        }
    }

    /// <summary>Completes when <paramref name="count"/> more seasons wait on the clock.</summary>
    public async Task WaitingAsync(int count, CancellationToken cancellationToken)
    {
        for (var i = 0; i < count; i++)
            await _waiting.WaitAsync(cancellationToken);
    }

    public static DateOnly AirDate(int season) => new DateOnly(1980, 1, 1).AddYears(season);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path == "/3/tv/1")
        {
            var list = Enumerable.Range(1, seasons).Select(n => $$"""{"season_number":{{n}},"episode_count":1,"air_date":"{{AirDate(n):yyyy-MM-dd}}"}""");
            return Json($$"""{"id":1,"name":"Long","seasons":[{{string.Join(',', list)}}]}""");
        }
        lock (_gate)
        {
            _asked.Add(path);
            Peak = Math.Max(Peak, ++_open);
        }
        try
        {
            if (wait > TimeSpan.Zero)
            {
                var answer = Task.Delay(wait, clock(), cancellationToken);
                _waiting.Release();
                await answer;
            }
            var season = int.Parse(path[(path.LastIndexOf('/') + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            return Json($$"""{"episodes":[{"episode_number":7,"air_date":"{{AirDate(season % 1000):yyyy-MM-dd}}"}]}""");
        }
        finally
        {
            lock (_gate)
                _open--;
        }
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
}
