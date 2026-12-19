using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Import;
using Snugshelf.Core.Libraries;
using Snugshelf.Import;
using Snugshelf.Import.Matching;
using Snugshelf.Import.Runs;
using Snugshelf.Import.Sources;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import;
using Snugshelf.IntegrationTests.Import.Runs;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Kinds.TestLibraryTypes;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>
/// The import maps its own vocabulary to roles (D165): a <c>Movie</c> finds a <c>film</c> by external id, an
/// <c>Episode</c> finds a <c>folge</c> by the series id and its numbers, a <c>schnipsel</c> is never a target. Both providers.
/// </summary>
public sealed class RoleImportTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string SerieTvdb = "78874";

    private sealed record Targets(Guid Films, Guid Serien, Guid Schnipsel, Item Film, Item Folge1, Item Folge2, Item Clip);

    private static Task<ImportHarness> StartAsync(DatabaseKind kind, PostgresFixture postgres) =>
        ImportHarness.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton(new ImportRunOptions { ScanPollInterval = TimeSpan.FromMilliseconds(50), BatchSize = 2 });
            AddTo(s);
        });

    private static async Task<Targets> TargetsAsync(ImportHarness h)
    {
        var host = h.Host;
        var filmFolder = host.Folder("filme");
        var serienFolder = host.Folder("serien");
        var schnipselFolder = host.Folder("schnipsel");
        var films = await host.CreateLibraryAsync("Filme", Films, filmFolder);
        var serien = await host.CreateLibraryAsync("Serien", Serien, serienFolder);
        var schnipsel = await host.CreateLibraryAsync("Schnipsel", Schnipsel, schnipselFolder);
        var film = await host.AddItemAsync(films.Id, Film, "Matrix", file: Path.Combine(filmFolder, "matrix.mkv"));
        var serie = await host.AddItemAsync(serien.Id, TestLibraryTypes.Serie, "Firefly");
        var staffel = await host.AddItemAsync(serien.Id, Staffel, "Staffel 1", serie.Id, index: 1);
        var folge1 = await host.AddItemAsync(serien.Id, Folge, "E1", staffel.Id, Path.Combine(serienFolder, "s01e01.mkv"), 1);
        var folge2 = await host.AddItemAsync(serien.Id, Folge, "E2", staffel.Id, Path.Combine(serienFolder, "s01e02.mkv"), 2);
        var clip = await host.AddItemAsync(schnipsel.Id, SchnipselKind, "Matrix Trailer", file: Path.Combine(schnipselFolder, "trailer.mkv"));
        await using var db = await host.ContextAsync();
        await db.Items.Where(i => i.Id == folge1.Id || i.Id == folge2.Id).ExecuteUpdateAsync(u => u.SetProperty(i => i.ParentIndexNumber, 1), Ct);
        db.ExternalIds.AddRange(
            new ExternalId { ItemId = film.Id, Provider = "tmdb", Value = "603" },
            new ExternalId { ItemId = clip.Id, Provider = "tmdb", Value = "604" },
            new ExternalId { ItemId = serie.Id, Provider = "tvdb", Value = SerieTvdb });
        await db.SaveChangesAsync(Ct);
        return new Targets(films.Id, serien.Id, schnipsel.Id, film, folge1, folge2, clip);
    }

    private static SourceItem Episode(string key, int number) => new(key, "3", ImportItemKind.Episode, new Dictionary<string, string>(),
        new SourceEpisode(new Dictionary<string, string> { ["tvdb"] = SerieTvdb }, 1, number, EpisodeOrderingRules.File, null), null, $"E{number}", null, null, false);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_run_matches_a_film_by_external_id_and_a_folge_by_its_numbers(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        var targets = await TargetsAsync(h);
        using (var mapped = await h.Host.SendAsync(HttpMethod.Put, $"/import/sources/{h.SourceId}", new ImportSourceUpdate(Libraries:
            [new ImportSourceLibraryView("1", h.LibraryId), new ImportSourceLibraryView("2", targets.Films), new ImportSourceLibraryView("3", targets.Serien)])))
            Assert.True(mapped.StatusCode == HttpStatusCode.OK, await mapped.Content.ReadAsStringAsync(Ct));
        await h.MarkScannedAsync();
        h.Fake.Libraries.Add(new SourceLibrary("2", "Filme", ImportItemKind.Movie, RunHarness.T0.AddYears(-1)));
        h.Fake.Libraries.Add(new SourceLibrary("3", "Serien", ImportItemKind.Show, RunHarness.T0.AddYears(-1)));
        h.Fake.Items.AddRange([RunHarness.Movie("2:m", "603", library: "2"), Episode("3:e2", 2)]);
        var user = await h.AddAccountAsync("a");
        h.SetStates("a", RunHarness.State("2:m", 1, [1], watched: true), RunHarness.State("3:e2", 2, [2, 3], watched: true));

        var (job, run) = await h.RunAsync();

        Assert.Equal(JobState.Succeeded, job.State);
        Assert.Empty(run!.Report!.UnmatchedItems);
        await using var db = await h.Host.ContextAsync();
        var sourceItems = await db.ImportSourceItems.AsNoTracking().Where(s => s.ImportSourceId == h.SourceId)
            .OrderBy(s => s.SourceItemKey).Select(s => new { s.SourceItemKey, s.Kind, s.ItemId, s.Status }).ToListAsync(Ct);
        Assert.Equal(
            [("2:m", ImportItemKind.Movie, (Guid?)targets.Film.Id, ImportMatchStatus.Matched), ("3:e2", ImportItemKind.Episode, targets.Folge2.Id, ImportMatchStatus.Matched)],
            sourceItems.Select(s => (s.SourceItemKey, s.Kind, s.ItemId, s.Status)));
        var film = await h.StateAsync(user, targets.Film.Id);
        var folge = await h.StateAsync(user, targets.Folge2.Id);
        Assert.Equal((true, 1), (film!.Watched, film.PlayCount));
        Assert.Equal((true, 2), (folge!.Watched, folge.PlayCount));
        Assert.Null(await h.StateAsync(user, targets.Folge1.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_schnipsel_is_never_a_match_target_and_its_library_no_mapping_target(DatabaseKind kind)
    {
        await using var h = await StartAsync(kind, postgres);
        var targets = await TargetsAsync(h);
        var matcher = h.Host.Host.Services.GetRequiredService<IImportMatcher>();
        await using var db = await h.Host.ContextAsync();
        var trailer = new SourceSnapshot("4", ImportItemKind.Movie, new Dictionary<string, string> { ["tmdb"] = "604" }, null,
            Path.Combine(h.Host.Folder("schnipsel"), "trailer.mkv"));

        var inSchnipsel = await matcher.MatchAsync(db, trailer, new MatchScope(targets.Schnipsel, EpisodeOrderingRules.DefaultFileNumbering, [], SourcePlatform.Posix), Ct);
        var film = await matcher.MatchAsync(db, trailer with { ExternalIds = new Dictionary<string, string> { ["tmdb"] = "603" } },
            new MatchScope(targets.Films, EpisodeOrderingRules.DefaultFileNumbering, [], SourcePlatform.Posix), Ct);

        Assert.Equal((ImportMatchStatus.Unmatched, (Guid?)null), (inSchnipsel.Status, inSchnipsel.ItemId));
        Assert.Equal((ImportMatchStatus.Matched, (Guid?)targets.Film.Id, ImportMatcher.ByExternalId), (film.Status, film.ItemId, film.By));

        using var refused = await h.Host.SendAsync(HttpMethod.Put, $"/import/sources/{h.SourceId}",
            new ImportSourceUpdate(Libraries: [new ImportSourceLibraryView("1", h.LibraryId), new ImportSourceLibraryView("4", targets.Schnipsel)]));
        Assert.Equal((HttpStatusCode.BadRequest, ImportSourceService.BadRequestCode), (refused.StatusCode, await ItemHost.CodeAsync(refused)));
        Assert.Equal([h.LibraryId], await db.ImportSourceLibraries.Where(l => l.ImportSourceId == h.SourceId).Select(l => l.LibraryId).ToListAsync(Ct));
    }
}
