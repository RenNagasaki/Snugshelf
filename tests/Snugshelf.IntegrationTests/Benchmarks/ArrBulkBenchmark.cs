using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Integrations.Arr;
using Snugshelf.IntegrationTests.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.IntegrationTests.Scanning;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Scanning;
using Snugshelf.Scanning.Probing;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.Benchmarks;

/// <summary>
/// Benchmark 7 (ROADMAP M1 Scanner: <c>dateAdded</c> „per Massenabruf je Scan, im Benchmark messen“): Vollscan von 50.000
/// Dateien einer Sonarr- bzw. Radarr-Bibliothek mit dem echten <see cref="ArrDateAdded"/> gegen eine nachgespielte
/// Instanz, die jeden Abruf um <see cref="Latency"/> verzögert und zählt. Erwartet: genau ein Aufruf von
/// <see cref="IArrDateAdded"/> je Scan, darin bei Radarr genau ein <c>GET /movie</c>, bei Sonarr ein <c>GET /series</c> und
/// genau ein <c>GET /episodefile</c> je Serie. Der Metadaten-Refresh ist durch einen leeren Handler ersetzt.
/// Since D145 the library has no instance link: the scanner asks by kind and library folders, one bulk call per instance.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class ArrBulkBenchmark(PostgresFixture postgres)
{
    private const int Series = 100;
    private const int Seasons = 10;
    private const int Episodes = 50;
    private const int Movies = 50_000;
    private static readonly TimeSpan Latency = TimeSpan.FromSeconds(2);
    private static readonly DateTimeOffset DateAdded = new(2021, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>Zählt die Aufrufe des echten <see cref="ArrDateAdded"/>; nur der Abruf nach Art zählt (D145).</summary>
    private sealed class CountingArrDates(ArrDateAdded inner) : IArrDateAdded
    {
        public int Calls;

        public Task<IReadOnlyDictionary<string, DateTimeOffset>> GetByPathAsync(
            ContentKind content, IReadOnlyList<string> libraryFolders, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            return inner.GetByPathAsync(content, libraryFolders, cancellationToken);
        }
    }

    private sealed class NoRefresh : IJobHandler
    {
        public string Kind => JobKinds.MetadataRefresh;

        public Task RunAsync(IJobContext context, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>
    /// Sonarr bzw. Radarr mit den Pfaden aus <see cref="BenchMedia"/> unter <c>/tv</c> bzw. <c>/movies</c>. Status und
    /// Wurzelordner (beim Anlegen der Instanz) ohne Wartezeit, die Abrufe für <c>dateAdded</c> mit <see cref="Latency"/>.
    /// </summary>
    private sealed class SlowArr(ArrKind kind) : DelayedHandler
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Requests { get; } = new();

        private static bool IsBulk(string path) => path is "/api/v3/movie" or "/api/v3/series" or "/api/v3/episodefile";

        protected override TimeSpan DelayFor(HttpRequestMessage request) => IsBulk(request.RequestUri!.AbsolutePath) ? Latency : TimeSpan.Zero;

        protected override HttpResponseMessage Answer(HttpRequestMessage request)
        {
            var uri = request.RequestUri!;
            Requests.Enqueue(uri.Host + uri.PathAndQuery);
            var app = kind == ArrKind.Sonarr ? "sonarr" : "radarr";
            string? body = uri.AbsolutePath switch
            {
                "/api/v3/system/status" => ArrFixtures.Read($"{app}-system-status.json"),
                "/api/v3/rootfolder" => "[]",
                "/api/v3/movie" when kind == ArrKind.Radarr => MoviesJson(),
                "/api/v3/series" when kind == ArrKind.Sonarr => SeriesJson(),
                "/api/v3/episodefile" when kind == ArrKind.Sonarr && uri.Query.StartsWith("?seriesId=", StringComparison.Ordinal) =>
                    EpisodeFilesJson(int.Parse(uri.Query["?seriesId=".Length..], System.Globalization.CultureInfo.InvariantCulture)),
                _ => null,
            };
            return body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }

        private static string SeriesJson()
        {
            var list = new JsonArray();
            for (var s = 0; s < Series; s++)
            {
                list.Add(new JsonObject
                {
                    ["id"] = s + 1, ["title"] = $"Show {s}", ["path"] = $"/tv/Show {s} (2000)",
                    ["statistics"] = new JsonObject { ["episodeFileCount"] = Seasons * Episodes },
                });
            }
            return list.ToJsonString();
        }

        private static string EpisodeFilesJson(int seriesId)
        {
            var s = seriesId - 1;
            var list = new JsonArray();
            for (var season = 1; season <= Seasons; season++)
            {
                for (var episode = 1; episode <= Episodes; episode++)
                {
                    list.Add(new JsonObject
                    {
                        ["id"] = (seriesId * 1000) + (season * 100) + episode, ["seriesId"] = seriesId, ["seasonNumber"] = season, ["size"] = 1,
                        ["path"] = $"/tv/Show {s} (2000)/Season {season:00}/Show {s} - S{season:00}E{episode:00} - Title.mkv",
                        ["dateAdded"] = DateAdded.ToString("O"),
                    });
                }
            }
            return list.ToJsonString();
        }

        private static string MoviesJson()
        {
            var list = new JsonArray();
            for (var m = 0; m < Movies; m++)
            {
                list.Add(new JsonObject
                {
                    ["id"] = m + 1, ["title"] = $"Movie {m}", ["path"] = $"/movies/Movie {m} (2000)", ["hasFile"] = true,
                    ["movieFile"] = new JsonObject
                    {
                        ["id"] = m + 1, ["path"] = $"/movies/Movie {m} (2000)/Movie {m} (2000).mkv", ["size"] = 1, ["dateAdded"] = DateAdded.ToString("O"),
                    },
                });
            }
            return list.ToJsonString();
        }
    }

    private sealed record PathMapping(string From, string To);

    [Theory]
    [InlineData(ArrKind.Sonarr)]
    [InlineData(ArrKind.Radarr)]
    public async Task Arr_date_added_is_fetched_in_bulk_for_50000_files(ArrKind kind)
    {
        Bench.SkipUnlessEnabled();
        var arr = new SlowArr(kind);
        CountingArrDates? counting = null;
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres, s =>
        {
            s.AddSingleton<IMediaProbe>(new FakeProbe());
            s.AddHttpClient(ArrApi.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => arr);
            s.AddSingleton<IArrDateAdded>(p => counting = new CountingArrDates(ActivatorUtilities.CreateInstance<ArrDateAdded>(p)));
            s.AddSingleton<IJobHandler, NoRefresh>();
        });
        var root = host.Folder(kind == ArrKind.Sonarr ? "tv" : "movies");
        var setup = Stopwatch.StartNew();
        var files = kind == ArrKind.Sonarr ? BenchMedia.WriteShows(root, Series, Seasons, Episodes) : BenchMedia.WriteMovies(root, Movies);
        setup.Stop();

        var from = kind == ArrKind.Sonarr ? "/tv/" : "/movies/";
        // Two instances of the kind (standard and 4K) report the same files: one bulk call each.
        string[] hosts = kind == ArrKind.Sonarr ? ["sonarr.test", "sonarr4k.test"] : ["radarr.test", "radarr4k.test"];
        foreach (var arrHost in hosts)
        {
            await host.ReadAsync<ArrInstanceCreated>(await host.SendAsync(HttpMethod.Post, "/integrations/arr",
                JsonContentFor(new { kind, name = arrHost, baseUrl = "http://" + arrHost, apiKey = FakeArrHandler.ApiKey, pathMappings = new[] { new PathMapping(from, root + "/") } })),
                HttpStatusCode.Created);
        }
        var library = await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Post, "/libraries", new
        {
            name = "bench", type = kind == ArrKind.Sonarr ? LibraryTypeNames.Shows : LibraryTypeNames.Movies, folders = new[] { root },
        }), HttpStatusCode.Created);
        while (arr.Requests.TryDequeue(out _))
        {
        }

        var scanner = host.Host.Services.GetRequiredService<LibraryScanner>();
        var watch = Stopwatch.StartNew();
        var summary = await scanner.RunAsync(library.Id, new ScanJobParameters(null, ScanTriggers.Manual), _ => { }, Ct);
        watch.Stop();

        var requests = arr.Requests.ToList();
        int fromArr;
        await using (var context = await host.ContextAsync())
        {
            fromArr = await context.Items.CountAsync(i => i.LibraryId == library.Id && i.AddedAtSource == AddedAtSource.Provider && i.AddedAtProvider == TransitionalAddedAtProviders.Arr
                && (i.Kind == VideoKinds.Episode || i.Kind == VideoKinds.Movie), Ct);
        }
        static string PathOf(string request) => request[request.IndexOf('/', StringComparison.Ordinal)..];
        var bulk = requests.Count(r => PathOf(r).StartsWith("/api/v3/movie", StringComparison.Ordinal) || PathOf(r).StartsWith("/api/v3/series", StringComparison.Ordinal));
        var perSeries = requests.Count(r => PathOf(r).StartsWith("/api/v3/episodefile", StringComparison.Ordinal));
        await Bench.ReportAsync($"B7 Sqlite {kind}: {files} files (setup {Bench.S(setup.Elapsed)}), full scan {Bench.S(watch.Elapsed)} with {summary.Added} added, "
            + $"IArrDateAdded calls {counting?.Calls}, HTTP {requests.Count} ({bulk} list, {perSeries} episodefile) à {Bench.S(Latency)}, "
            + $"{fromArr} items with AddedAtSource Arr");

        Assert.Equal(1, counting?.Calls);
        Assert.Equal(hosts.Length, bulk);
        Assert.All(hosts, h => Assert.Single(requests, r => r == h + (kind == ArrKind.Sonarr ? "/api/v3/series" : "/api/v3/movie")));
        Assert.Equal(kind == ArrKind.Sonarr ? hosts.Length * Series : 0, perSeries);
        Assert.Equal(kind == ArrKind.Sonarr ? hosts.Length * Series : 0,
            requests.Where(r => PathOf(r).StartsWith("/api/v3/episodefile", StringComparison.Ordinal)).Distinct().Count());
        Assert.Equal(files, fromArr);
    }

    private static object JsonContentFor(object body) => JsonSerializer.SerializeToElement(body, Json);
}
