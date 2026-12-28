using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Scanning;
using Snugshelf.Scanning.Probing;

namespace Snugshelf.IntegrationTests.Benchmarks;

/// <summary>
/// Benchmark 2 (ROADMAP M1, Kriterium „2.000 Dateien in &lt; 5 min“) mit echtem ffprobe. Den Lauf mit Fake-Probe deckt
/// <c>ScanTests.Two_thousand_files_are_scanned_in_under_five_minutes</c> in jedem <c>verify.js</c> ab. Ordner mit realen
/// Dateien über <c>SNUGSHELF_BENCHMARK_MEDIA</c> (Typ über <c>SNUGSHELF_BENCHMARK_MEDIA_TYPE</c>, <c>movies</c> oder
/// <c>shows</c>, Standard <c>movies</c>), ohne die Variable 2.000 Kopien von <c>tests/fixtures/scanning/probe-sample.mkv</c>
/// (echtes ffprobe, aber winzige Dateien). Ohne ffprobe übersprungen.
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class RealProbeScanBenchmark(PostgresFixture postgres)
{
    private const int Copies = 2000;
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(5);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Scan_with_real_ffprobe()
    {
        Bench.SkipUnlessEnabled();
        Assert.SkipUnless(FfprobeMediaProbe.Locate() is not null, "ffprobe not found (jellyfin-ffmpeg or PATH).");
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var media = Environment.GetEnvironmentVariable("SNUGSHELF_BENCHMARK_MEDIA");
        var type = Environment.GetEnvironmentVariable("SNUGSHELF_BENCHMARK_MEDIA_TYPE") is { Length: > 0 } t ? t : VideoTypeNames.Movies;
        string root;
        string source;
        if (media is { Length: > 0 })
        {
            Assert.True(Directory.Exists(media), $"SNUGSHELF_BENCHMARK_MEDIA {media} does not exist.");
            root = media;
            source = "SNUGSHELF_BENCHMARK_MEDIA";
        }
        else
        {
            type = VideoTypeNames.Movies;
            root = host.Folder("probe");
            var sample = Path.Combine(Bench.Fixtures("scanning"), "probe-sample.mkv");
            for (var n = 0; n < Copies; n++)
            {
                var folder = Path.Combine(root, $"Movie {n} (2000)");
                Directory.CreateDirectory(folder);
                File.Copy(sample, Path.Combine(folder, $"Movie {n} (2000).mkv"));
            }
            source = $"{Copies} copies of probe-sample.mkv";
        }
        var library = await host.CreateLibraryAsync("Real", type, root);

        var watch = Stopwatch.StartNew();
        var summary = await host.Host.Services.GetRequiredService<LibraryScanner>()
            .RunAsync(library.Id, new ScanJobParameters(null, ScanTriggers.Manual), _ => { }, Ct);
        watch.Stop();
        // Proportional zur Zahl der Dateien: 2.000 in 5 min.
        var allowed = Limit * Math.Max(1, summary.Added / 2000.0);
        await Bench.ReportAsync($"B2 Sqlite: {summary.Added} files ({source}, {type}) with real ffprobe in {Bench.S(watch.Elapsed)}, "
            + $"{summary.Added / Math.Max(watch.Elapsed.TotalMinutes, 1e-9):F0} files/min, limit {Bench.S(allowed)}");
        Assert.True(summary.Added > 0, "No files found.");
        Assert.True(watch.Elapsed < allowed, $"Scan took {watch.Elapsed}, allowed {allowed}.");
    }
}
