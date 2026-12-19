using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Cleanup.Api;
using Snugshelf.Core.Cleanup;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Cleanup.Rules;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using static Snugshelf.IntegrationTests.Cleanup.Rules.RuleHostExtensions;
using static Snugshelf.IntegrationTests.Kinds.TestLibraryTypes;

namespace Snugshelf.IntegrationTests.Kinds;

/// <summary>
/// Deletion rules over the test library types (D165): scopes map to roles, the library gates are capability checks over
/// the type's kinds. Both providers.
/// </summary>
public sealed class RoleCleanupTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CleanupRuleInput Rule(string name, CleanupScope scope, Guid library) =>
        new(Name: name, Scope: scope, Action: CleanupAction.NotifyOnly, LibraryIds: [library], Conditions: And(AddedOver(30)));

    private static async Task<HttpResponseMessage> PreviewAsync(ItemHost host, CleanupRuleView rule) =>
        await host.SendJsonAsync(HttpMethod.Post, $"/cleanup/rules/{rule.Id}/preview");

    private static async Task<List<(Guid ItemId, long Bytes)>> HitsAsync(ItemHost host, CleanupRuleView rule) =>
        [.. (await host.ReadAsync<CleanupPreview>(await PreviewAsync(host, rule))).Items.Select(i => (i.ItemId, i.Bytes)).OrderBy(i => i.ItemId)];

    private static async Task AgeAsync(ItemHost host, int days, params Guid[] itemIds)
    {
        var at = DateTimeOffset.UtcNow.AddDays(-days);
        await using var db = await host.ContextAsync();
        await db.Items.Where(i => itemIds.Contains(i.Id)).ExecuteUpdateAsync(u => u.SetProperty(i => i.AddedAt, at).SetProperty(i => i.CreatedAt, at), Ct);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Scopes_show_and_episode_on_testserien_and_movie_on_testfilms_pick_the_old_titles(DatabaseKind kind)
    {
        await using var host = await StartAsync(kind, postgres);
        var filmFolder = host.Folder("filme");
        var serienFolder = host.Folder("serien");
        var films = await host.CreateLibraryAsync("Filme", Films, filmFolder);
        var serien = await host.CreateLibraryAsync("Serien", Serien, serienFolder);
        var schnipsel = await host.CreateLibraryAsync("Schnipsel", Schnipsel, host.Folder("schnipsel"));
        var oldFilm = await host.AddItemAsync(films.Id, Film, "Alt", file: Path.Combine(filmFolder, "alt.mkv"));
        await host.AddItemAsync(films.Id, Film, "Neu", file: Path.Combine(filmFolder, "neu.mkv"));
        var oldSerie = await host.AddItemAsync(serien.Id, TestLibraryTypes.Serie, "Dark");
        var oldStaffel = await host.AddItemAsync(serien.Id, Staffel, "Staffel 1", oldSerie.Id, index: 1);
        var e1 = await host.AddItemAsync(serien.Id, Folge, "E1", oldStaffel.Id, Path.Combine(serienFolder, "dark-e1.mkv"), 1);
        var e2 = await host.AddItemAsync(serien.Id, Folge, "E2", oldStaffel.Id, Path.Combine(serienFolder, "dark-e2.mkv"), 2);
        var newSerie = await host.AddItemAsync(serien.Id, TestLibraryTypes.Serie, "1899");
        var newStaffel = await host.AddItemAsync(serien.Id, Staffel, "Staffel 1", newSerie.Id, index: 1);
        await host.AddItemAsync(serien.Id, Folge, "E1", newStaffel.Id, Path.Combine(serienFolder, "1899-e1.mkv"), 1);
        await AgeAsync(host, 400, oldFilm.Id, oldSerie.Id, oldStaffel.Id, e1.Id, e2.Id);

        var movies = await host.CreateRuleAsync(Rule("Filme", CleanupScope.Movie, films.Id));
        var shows = await host.CreateRuleAsync(Rule("Serien", CleanupScope.Show, serien.Id));
        var episodes = await host.CreateRuleAsync(Rule("Folgen", CleanupScope.Episode, serien.Id));

        Assert.Equal([(oldFilm.Id, 1L)], await HitsAsync(host, movies));
        Assert.Equal([(oldSerie.Id, 2L)], await HitsAsync(host, shows));
        Assert.Equal(new[] { (e1.Id, 1L), (e2.Id, 1L) }.OrderBy(i => i.Item1), await HitsAsync(host, episodes));

        Assert.Equal(CleanupErrors.RuleScopeInvalid,
            await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Post, "/cleanup/rules", Rule("B", CleanupScope.Movie, serien.Id)), HttpStatusCode.BadRequest));
        Assert.Equal(CleanupErrors.RuleScopeInvalid,
            await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Post, "/cleanup/rules", Rule("C", CleanupScope.Season, films.Id)), HttpStatusCode.BadRequest));
        Assert.Equal(CleanupErrors.RuleLibraryInvalid,
            await ProblemCodeAsync(await host.SendJsonAsync(HttpMethod.Post, "/cleanup/rules", Rule("D", CleanupScope.Movie, schnipsel.Id)), HttpStatusCode.BadRequest));
    }
}
