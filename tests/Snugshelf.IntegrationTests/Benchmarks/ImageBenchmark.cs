using System.Diagnostics;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Images;

namespace Snugshelf.IntegrationTests.Benchmarks;

/// <summary>
/// Benchmarks 3 und 4 (ROADMAP M1, D66 Punkt 7): Speicher des Item-Teils des Sichtbarkeits-Caches
/// (<see cref="ItemVisibilityIndex"/>) mit gut 50.000 Items und ~100 Poster-Abrufe eines Users mit <c>MaxAge</c> und
/// eingeschränktem Bibliothekszugriff, als Ersatz für die Home-Seite (<c>GET /home</c> kommt mit M2, Nachmessung dort).
/// </summary>
[Trait(Bench.Category, Bench.Name)]
public sealed class ImageBenchmark(PostgresFixture postgres)
{
    private const int Shows = 500;
    private const int Posters = 100;
    private const int Parallel = 6;
    private const int Width = 320;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Freigabe je Serie: ohne, 0, 6, 12, 16, 18. Ein User mit <c>MaxAge</c> 12 und <c>UnratedPolicy</c> hide sieht 3 von 6.</summary>
    private static int? Rating(int show) => (show % 6) switch
    {
        0 => null,
        1 => 0,
        2 => 6,
        3 => 12,
        4 => 16,
        _ => 18,
    };

    private static bool VisibleAt12(int? rating) => rating is { } r && r <= 12;

    [Fact]
    public async Task Item_part_of_the_visibility_cache_with_50000_items()
    {
        Bench.SkipUnlessEnabled();
        await using var host = await ItemHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var library = await host.CreateLibraryAsync("Big", ItemHost.Shows, host.Folder("big"));
        var count = await BenchItems.SeedShowsAsync(host.ContextAsync, library.Id, library.Folders[0].Id, Shows, Rating, Ct);
        var user = await UserAsync(host, [library.Id]);
        List<(Guid Id, int? Rating)> items;
        await using (var context = await host.ContextAsync())
        {
            items = [.. (await context.Items.AsNoTracking().Select(i => new { i.Id, i.EffectiveAgeRating }).ToListAsync(Ct))
                .Select(i => (i.Id, i.EffectiveAgeRating))];
        }
        var ids = items.Select(i => i.Id).ToList();
        var index = host.Host.Services.GetRequiredService<ItemVisibilityIndex>();
        var cache = host.Host.Services.GetRequiredService<IItemVisibilityCache>();
        Assert.NotNull(await cache.GetViewerAsync(user, Ct));

        // Speicher je Runde: über die öffentliche API füllen (GetManyAsync wie POST /images/sign, Blöcke zu 500), messen, leeren,
        // messen. Log-Events des Hosts aus dem Füllen (EF-Befehle im CapturingSink) stehen in beiden Messungen und fallen heraus.
        const int rounds = 5;
        var samples = new List<double>();
        var fillTime = TimeSpan.Zero;
        var lookupTime = TimeSpan.Zero;
        var visible = 0;
        for (var round = 0; round < rounds; round++)
        {
            var fill = Stopwatch.StartNew();
            foreach (var chunk in ids.Chunk(500))
                await index.GetManyAsync(chunk, Ct);
            fill.Stop();
            fillTime = round == 0 ? fill.Elapsed : fillTime;
            var filled = Bench.ManagedBytes();
            if (round == 0)
            {
                // Warme Abfragen über den Cache (wie GET /images je Bild) und Prüfung des Ergebnisses.
                var lookup = Stopwatch.StartNew();
                foreach (var (id, rating) in items)
                {
                    var canSee = await cache.CanSeeItemAsync(user, id, Ct);
                    Assert.Equal(VisibleAt12(rating), canSee);
                    visible += canSee ? 1 : 0;
                }
                lookupTime = lookup.Elapsed;
            }
            index.Clear();
            samples.Add((filled - Bench.ManagedBytes()) / (double)count);
        }

        var perEntry = Bench.Percentile(samples, 50);
        await Bench.ReportAsync($"B3 Sqlite: {count} items, item part of the visibility cache {perEntry * count / 1024 / 1024:F1} MB "
            + $"({perEntry:F0} bytes per entry, median of {rounds} rounds filled minus cleared, rounds {string.Join("/", samples.Select(v => v.ToString("F0")))}), "
            + $"fill in blocks of 500 {Bench.S(fillTime)}, "
            + $"{count} warm CanSeeItemAsync {lookupTime.TotalMilliseconds * 1000 / count:F1} µs each, {visible} visible for MaxAge 12");
        Assert.Equal(count, items.Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Hundred_posters_for_a_user_with_age_limit_and_library_access(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var allowed = await host.CreateLibraryAsync("Allowed", ItemHost.Shows, host.Folder("allowed"));
        var other = await host.CreateLibraryAsync("Other", ItemHost.Shows, host.Folder("other"));
        var count = await BenchItems.SeedShowsAsync(host.ContextAsync, allowed.Id, allowed.Folders[0].Id, Shows, Rating, Ct);
        count += await BenchItems.SeedShowsAsync(host.ContextAsync, other.Id, other.Folders[0].Id, 10, Rating, Ct);
        var user = await UserAsync(host, [allowed.Id]);

        // Poster an Serien: 100 sichtbare, dazu 20 verborgene (über der Grenze bzw. fremde Bibliothek), die /images/sign weglässt.
        var store = host.Host.Services.GetRequiredService<ImageStore>();
        var source = Poster();
        List<(Guid Id, int? Rating, Guid LibraryId)> shows;
        await using (var context = await host.ContextAsync())
        {
            shows = [.. (await context.Items.AsNoTracking().Where(i => i.Kind == VideoKinds.Show).OrderBy(i => i.SortTitle)
                .Select(i => new { i.Id, i.EffectiveAgeRating, i.LibraryId }).ToListAsync(Ct)).Select(i => (i.Id, i.EffectiveAgeRating, i.LibraryId))];
        }
        var visibleShows = shows.Where(s => s.LibraryId == allowed.Id && VisibleAt12(s.Rating)).Take(Posters).ToList();
        var hiddenShows = shows.Where(s => s.LibraryId == allowed.Id && !VisibleAt12(s.Rating)).Take(10)
            .Concat(shows.Where(s => s.LibraryId == other.Id).Take(10)).ToList();
        var imageIds = new List<Guid>();
        await using (var context = await host.ContextAsync())
        {
            foreach (var show in visibleShows.Concat(hiddenShows))
            {
                var stored = (await store.StoreAsync(show.Id, ImageKind.Poster, "bench:" + show.Id, source, Ct))!;
                var image = new ItemImage { ItemId = show.Id, Kind = ImageKind.Poster, Path = stored.Path, BlurHash = stored.BlurHash };
                context.ItemImages.Add(image);
                imageIds.Add(image.Id);
            }
            await context.SaveChangesAsync(Ct);
        }

        var cache = host.Host.Services.GetRequiredService<IItemVisibilityCache>();
        var lines = new List<string>();
        async Task RowAsync(string name)
        {
            var sign = Stopwatch.StartNew();
            var signed = await host.ReadAsync<List<SignedImage>>(await host.SendAsync(HttpMethod.Post, "/images/sign", new { imageIds }, userId: user));
            sign.Stop();
            Assert.Equal(Posters, signed.Count);
            var (values, total) = await FetchAsync(host, signed.Select(i => i.Url));
            lines.Add($"{name}: sign {Bench.Ms(sign.Elapsed.TotalMilliseconds)}, {values.Count} GET p50 {Bench.Ms(Bench.Percentile(values, 50))} "
                + $"p95 {Bench.Ms(Bench.Percentile(values, 95))}, total {Bench.Ms(total.TotalMilliseconds)}");
        }

        await RowAsync("cold (first call, sizes are made)");
        await RowAsync("warm");
        cache.InvalidateAll();
        await RowAsync("visibility cache dropped (InvalidateAll)");
        var sizes = Path.Combine(store.Root, "sizes");
        if (Directory.Exists(sizes))
            Directory.Delete(sizes, recursive: true);
        await RowAsync("size cache sizes/ cleared (SkiaSharp again)");

        await Bench.ReportAsync($"B4 {kind}: {count} items, {Posters} posters ({imageIds.Count - Posters} hidden ones left out by sign), "
            + $"source 1000x1500 JPEG, w={Width} webp, {Parallel} parallel, user with MaxAge 12 and 1 of 2 libraries");
        foreach (var line in lines)
            await Bench.ReportAsync($"B4 {kind} {line}");
    }

    /// <summary>
    /// B4 mit der echten Startseite (M2 Nachzug): fünf sichtbare Bibliotheken zu je 100 Serien (Hub „Zuletzt hinzugefügt“
    /// mit je 20 Karten, zusammen 100 Poster) und eine fremde, User mit <c>MaxAge</c> 12. Je Reihe <c>GET /home</c>, dann
    /// alle Poster der Karten mit 6 parallel.
    /// </summary>
    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Home_page_with_hundred_posters_for_a_user_with_age_limit(DatabaseKind kind)
    {
        Bench.SkipUnlessEnabled();
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var allowed = new List<Guid>();
        var count = 0;
        for (var l = 0; l < 5; l++)
        {
            var library = await host.CreateLibraryAsync($"Allowed {l}", ItemHost.Shows, host.Folder($"allowed{l}"));
            count += await BenchItems.SeedShowsAsync(host.ContextAsync, library.Id, library.Folders[0].Id, 100, Rating, Ct);
            allowed.Add(library.Id);
        }
        var other = await host.CreateLibraryAsync("Other", ItemHost.Shows, host.Folder("other"));
        count += await BenchItems.SeedShowsAsync(host.ContextAsync, other.Id, other.Folders[0].Id, 100, Rating, Ct);
        var user = await UserAsync(host, [.. allowed]);

        // Poster an alle Karten der Startseite (die Hubs hängen nicht an Bildern).
        var first = await host.ReadAsync<HomeDto>(await host.SendAsync(HttpMethod.Get, "/home", userId: user));
        var cardIds = first.Hubs.SelectMany(h => h.Items).Select(c => c.Id).ToList();
        Assert.Equal(Posters, cardIds.Count);
        var store = host.Host.Services.GetRequiredService<ImageStore>();
        var source = Poster();
        await using (var context = await host.ContextAsync())
        {
            foreach (var id in cardIds)
            {
                var stored = (await store.StoreAsync(id, ImageKind.Poster, "bench:" + id, source, Ct))!;
                context.ItemImages.Add(new ItemImage { ItemId = id, Kind = ImageKind.Poster, Path = stored.Path, BlurHash = stored.BlurHash });
            }
            await context.SaveChangesAsync(Ct);
        }

        var cache = host.Host.Services.GetRequiredService<IItemVisibilityCache>();
        var lines = new List<string>();
        async Task RowAsync(string name)
        {
            var home = Stopwatch.StartNew();
            var view = await host.ReadAsync<HomeDto>(await host.SendAsync(HttpMethod.Get, "/home", userId: user));
            home.Stop();
            var urls = view.Hubs.SelectMany(h => h.Items).Select(c => c.Poster?.Url).OfType<string>().ToList();
            Assert.Equal(Posters, urls.Count);
            var (values, total) = await FetchAsync(host, urls);
            lines.Add($"{name}: GET /home {Bench.Ms(home.Elapsed.TotalMilliseconds)}, {values.Count} GET p50 {Bench.Ms(Bench.Percentile(values, 50))} "
                + $"p95 {Bench.Ms(Bench.Percentile(values, 95))}, posters total {Bench.Ms(total.TotalMilliseconds)}");
        }

        await RowAsync("cold (first call, sizes are made)");
        await RowAsync("warm");
        cache.InvalidateAll();
        await RowAsync("visibility cache dropped (InvalidateAll)");

        await Bench.ReportAsync($"B4-home {kind}: {count} items in 6 libraries, {first.Hubs.Count} hubs, {Posters} posters, "
            + $"source 1000x1500 JPEG, w={Width} webp, {Parallel} parallel, user with MaxAge 12 and 5 of 6 libraries");
        foreach (var line in lines)
            await Bench.ReportAsync($"B4-home {kind} {line}");
    }

    /// <summary>Lädt die Bilder mit <c>w=320</c> und 6 parallel (alle 200), gibt die Latenz je Abruf und die Gesamtdauer zurück.</summary>
    private static async Task<(List<double> Latencies, TimeSpan Total)> FetchAsync(ItemHost host, IEnumerable<string> urls)
    {
        var latencies = new System.Collections.Concurrent.ConcurrentBag<double>();
        var total = Stopwatch.StartNew();
        await System.Threading.Tasks.Parallel.ForEachAsync(urls, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = Ct }, async (url, ct) =>
        {
            var started = Stopwatch.GetTimestamp();
            using var response = await host.Client.GetAsync($"/{url}&w={Width}", ct);
            var body = await response.Content.ReadAsByteArrayAsync(ct);
            latencies.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            Assert.True(response.StatusCode == HttpStatusCode.OK && body.Length > 0, $"{response.StatusCode} for {url}");
        });
        total.Stop();
        return ([.. latencies], total.Elapsed);
    }

    private sealed record HomeDto(List<HubDto> Hubs);

    private sealed record HubDto(List<CardDto> Items);

    private sealed record CardDto(Guid Id, ImageDto? Poster);

    private sealed record ImageDto(string Url);

    /// <summary>User mit Zugriff auf die genannten Bibliotheken und <c>MaxAge</c> 12, beides über die API.</summary>
    private static async Task<Guid> UserAsync(ItemHost host, Guid[] libraryIds)
    {
        var user = await host.AddUserAsync();
        var access = await host.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds });
        Assert.True(access.StatusCode == HttpStatusCode.OK, await access.Content.ReadAsStringAsync(Ct));
        var patch = await host.SendAsync(HttpMethod.Patch, $"/users/{user}", new { maxAge = 12, unratedPolicy = "hide" });
        Assert.True(patch.StatusCode == HttpStatusCode.OK, await patch.Content.ReadAsStringAsync(Ct));
        return user;
    }

    /// <summary>Ein Poster in der Größe eines TMDB-Originals (verkleinert auf 1000×1500), JPEG mit Verlauf statt Einheitsfarbe.</summary>
    private static byte[] Poster()
    {
        using var bitmap = new SKBitmap(1000, 1500);
        using (var canvas = new SKCanvas(bitmap))
        using (var paint = new SKPaint())
        {
            paint.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(1000, 1500),
                [SKColors.DarkBlue, SKColors.Orange, SKColors.ForestGreen], SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, 1000, 1500, paint);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }
}
