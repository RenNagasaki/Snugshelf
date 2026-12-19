using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.LibraryTypes.Video;

namespace Snugshelf.IntegrationTests.Benchmarks;

/// <summary>
/// Gemeinsames der Benchmarks (ROADMAP M1 „Ausstiegskriterien“, Anleitung DEPLOYMENT „Benchmarks (Referenz-Hardware)“):
/// nur mit <c>SNUGSHELF_BENCHMARK=1</c>, Trait <c>Category=Benchmark</c> (Start über <c>tools/bench.sh</c>), Messwerte in
/// die Testausgabe und an <c>SNUGSHELF_BENCHMARK_OUT</c> angehängt.
/// </summary>
internal static class Bench
{
    public const string Category = "Category";

    public const string Name = "Benchmark";

    private static readonly SemaphoreSlim OutputLock = new(1, 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Als erste Anweisung jedes Benchmarks: Testdaten erst danach anlegen, sonst verlängert er <c>verify.js</c>.</summary>
    public static void SkipUnlessEnabled()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("SNUGSHELF_BENCHMARK") == "1", "Benchmark, only with SNUGSHELF_BENCHMARK=1.");
        // Zahlen in der Ausgabe unabhängig von der Sprache des Rechners (Dezimalpunkt), fließt mit dem async-Ablauf des Tests.
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
    }

    /// <summary>Postgres-Läufe der reinen SQLite-Kriterien nur als Vergleich (<c>SNUGSHELF_BENCHMARK_COMPARE=1</c>).</summary>
    public static bool Compare => Environment.GetEnvironmentVariable("SNUGSHELF_BENCHMARK_COMPARE") == "1";

    public static async Task ReportAsync(string line)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(line);
        if (Environment.GetEnvironmentVariable("SNUGSHELF_BENCHMARK_OUT") is not { Length: > 0 } output)
            return;
        await OutputLock.WaitAsync(Ct);
        try
        {
            await File.AppendAllTextAsync(output, line + Environment.NewLine, Ct);
        }
        finally
        {
            OutputLock.Release();
        }
    }

    /// <summary>Perzentil (nächster Rang) in Millisekunden, 0 bei leerer Liste.</summary>
    public static double Percentile(IReadOnlyCollection<double> values, double percent)
    {
        if (values.Count == 0)
            return 0;
        var sorted = values.Order().ToArray();
        var rank = (int)Math.Ceiling(percent / 100 * sorted.Length);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
    }

    /// <summary>Verwalteter Speicher nach einer blockierenden, kompaktierenden Sammlung (auch LOH).</summary>
    public static long ManagedBytes()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        return GC.GetTotalMemory(forceFullCollection: false);
    }

    public static string Ms(double value) => value.ToString("F0", CultureInfo.InvariantCulture) + " ms";

    public static string S(TimeSpan value) => value.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + " s";

    /// <summary><c>SQLITE_BUSY</c> (5) oder <c>SQLITE_LOCKED</c> (6) irgendwo in der Kette der inneren Ausnahmen.</summary>
    public static bool IsBusy(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is SqliteException { SqliteErrorCode: 5 or 6 })
                return true;
            if (e is AggregateException aggregate && aggregate.InnerExceptions.Any(IsBusy))
                return true;
        }
        return false;
    }

    /// <summary>Ordner der Fixtures (<c>tests/fixtures/&lt;name&gt;</c>) oberhalb des Testausgabe-Ordners.</summary>
    public static string Fixtures(string name)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "fixtures", name);
            if (Directory.Exists(candidate))
                return candidate;
        }
        throw new DirectoryNotFoundException($"tests/fixtures/{name} not found above {AppContext.BaseDirectory}");
    }
}

/// <summary>Echte, leere Dateien in Serien-Struktur wie <c>ScanTests.Two_thousand_files_…</c>.</summary>
internal static class BenchMedia
{
    public static int WriteShows(string root, int shows, int seasons, int episodes)
    {
        var count = 0;
        for (var show = 0; show < shows; show++)
        {
            for (var season = 1; season <= seasons; season++)
            {
                var folder = Path.Combine(root, $"Show {show} (2000)", $"Season {season:00}");
                Directory.CreateDirectory(folder);
                for (var episode = 1; episode <= episodes; episode++)
                {
                    File.Create(Path.Combine(folder, $"Show {show} - S{season:00}E{episode:00} - Title.mkv")).Dispose();
                    count++;
                }
            }
        }
        return count;
    }

    public static int WriteMovies(string root, int movies)
    {
        for (var movie = 0; movie < movies; movie++)
        {
            var folder = Path.Combine(root, $"Movie {movie} (2000)");
            Directory.CreateDirectory(folder);
            File.Create(Path.Combine(folder, $"Movie {movie} (2000).mkv")).Dispose();
        }
        return movies;
    }
}

/// <summary>
/// Items einer Serien-Bibliothek direkt in der DB wie in <c>LibraryDeleteBenchmark</c> (A-1): je Serie 10 Staffeln à 9 Folgen
/// mit Version, Datei, Spur und externer ID, also 101 Items je Serie.
/// </summary>
internal static class BenchItems
{
    public const int ItemsPerShow = 101;

    /// <summary>Legt <paramref name="shows"/> Serien an, <paramref name="ageRating"/> bestimmt <c>EffectiveAgeRating</c> je Serie (Nachkommen erben).</summary>
    public static async Task<int> SeedShowsAsync(Func<Task<SnugshelfDbContext>> contexts, Guid libraryId, Guid folderId, int shows,
        Func<int, int?>? ageRating, CancellationToken cancellationToken)
    {
        var count = 0;
        var now = DateTimeOffset.UtcNow;
        for (var s = 0; s < shows; s++)
        {
            var rating = ageRating?.Invoke(s);
            await using var context = await contexts();
            context.ChangeTracker.AutoDetectChangesEnabled = false;
            var show = new Item
            {
                LibraryId = libraryId, Kind = VideoKinds.Show, Title = $"Show {s}", SortTitle = $"show {s}", AddedAt = now, CreatedAt = now, UpdatedAt = now,
                EffectiveAgeRating = rating,
            };
            context.Items.Add(show);
            context.ExternalIds.Add(new ExternalId { ItemId = show.Id, Provider = "tmdb", Value = s.ToString(CultureInfo.InvariantCulture) });
            count++;
            for (var n = 1; n <= 10; n++)
            {
                var season = new Item
                {
                    LibraryId = libraryId, ParentId = show.Id, Kind = VideoKinds.Season, IndexNumber = n, Title = $"Season {n}", SortTitle = $"season {n}",
                    AddedAt = now, CreatedAt = now, UpdatedAt = now, EffectiveAgeRating = rating,
                };
                context.Items.Add(season);
                count++;
                for (var e = 1; e <= 9; e++)
                {
                    var episode = new Item
                    {
                        LibraryId = libraryId, ParentId = season.Id, Kind = VideoKinds.Episode, IndexNumber = e, Title = $"E{e}", SortTitle = $"e{e}",
                        AddedAt = now, CreatedAt = now, UpdatedAt = now, EffectiveAgeRating = rating,
                    };
                    var version = new MediaVersion { ItemId = episode.Id };
                    var file = new MediaFile { MediaVersionId = version.Id, LibraryFolderId = folderId, Path = $"/big/{libraryId:N}/{s}/{n}/{e}.mkv", MTime = now, Size = 1 };
                    context.AddRange(episode, version, file, new MediaStream { MediaFileId = file.Id, Type = MediaStreamType.Video });
                    context.ExternalIds.Add(new ExternalId { ItemId = episode.Id, Provider = "tmdb", Value = $"{s}-{n}-{e}" });
                    count++;
                }
            }
            await context.SaveChangesAsync(cancellationToken);
        }
        return count;
    }
}

/// <summary>Antwortet nach einer festen Wartezeit, für Fremdsysteme mit Latenz (TMDB, Bild-Server, *arr).</summary>
internal abstract class DelayedHandler : HttpMessageHandler
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    protected abstract TimeSpan DelayFor(HttpRequestMessage request);

    protected abstract HttpResponseMessage Answer(HttpRequestMessage request);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Interlocked.Increment(ref _calls);
        var delay = DelayFor(request);
        if (delay > TimeSpan.Zero)
            await Task.Delay(delay, cancellationToken);
        return Answer(request);
    }
}
