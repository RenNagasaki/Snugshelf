using System.Net;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Integrations;
using Snugshelf.Core.Libraries;
using Snugshelf.Integrations.Arr;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary>
/// Request targets (D145): default switch under the partial unique index, cascade with the instance, the kind copy, and the
/// live validation of profiles, root folders and tags against <see cref="FakeArrHandler"/> (fixture values: Radarr profiles
/// 6/9, tags 3/5, root <c>/movies</c>; Sonarr profiles 4/8, tags 2/7, roots <c>/tv</c> and <c>/anime</c>).
/// </summary>
public sealed class ArrTargetTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<(HttpStatusCode, string)> ProblemAsync(HttpResponseMessage response) => ArrTestHost.ProblemAsync(response);

    private static async Task<ArrRequestTargetView> CreateAsync(ArrTestHost running, Guid instanceId, object body) =>
        await running.ReadAsync<ArrRequestTargetView>(await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{instanceId}/targets", body), HttpStatusCode.Created);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Default_switch_keeps_one_default_per_kind_and_quality_and_targets_go_with_their_instance(DatabaseKind kind)
    {
        await using var running = await ArrTestHost.StartAsync(kind, postgres);
        var movies = running.Folder("movies");
        await running.CreateLibraryAsync(LibraryTypeNames.Movies, movies);
        var radarr = (await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr.test", new ArrMapping("/movies", movies))).Instance;
        var radarr4k = (await running.CreateInstanceAtAsync(ArrKind.Radarr, "radarr4k.test", new ArrMapping("/movies", movies))).Instance;

        var standard = await CreateAsync(running, radarr.Id, new { name = "Standard", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies" });
        Assert.Equal((ArrKind.Radarr, true, false, ArrMinimumAvailability.Released, true), (standard.Kind, standard.IsDefault, standard.Is4K, standard.MinimumAvailability, standard.SearchOnAdd));
        Assert.Equal(((ArrSeriesType?)null, (bool?)null, 0L), (standard.SeriesType, standard.SeasonFolders, standard.Version));
        Assert.Empty(standard.Warnings);

        var uhd = await CreateAsync(running, radarr4k.Id, new { name = "4K", is4K = true, isDefault = true, qualityProfileId = 9, rootFolderPath = "/movies/", tags = new[] { 5, 5 } });
        Assert.Equal(("/movies", true, true), (uhd.RootFolderPath, uhd.Is4K, uhd.IsDefault));
        Assert.Equal([5], uhd.Tags);

        // A second standard default replaces the first one in the same transaction, the 4K default stays.
        var second = await CreateAsync(running, radarr4k.Id, new { name = "Standard too", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies" });
        await using (var context = await running.ContextAsync())
        {
            var defaults = await context.ExternalServiceTargets.AsNoTracking().Where(t => t.IsDefault).Select(t => new { t.Id, Is4K = t.Quality == ExternalQuality.Uhd }).ToListAsync(Ct);
            Assert.Equal([(second.Id, false), (uhd.Id, true)], defaults.OrderBy(d => d.Is4K).Select(d => (d.Id, d.Is4K)));
            var kinds = await context.ExternalServiceTargets.AsNoTracking()
                .Join(context.ExternalServices.AsNoTracking(), t => t.ServiceId, i => i.Id, (t, i) => new { Target = t.ContentKind, Instance = i.Kind }).ToListAsync(Ct);
            Assert.Equal(3, kinds.Count);
            Assert.All(kinds, k => Assert.Equal(ExternalContentKinds.ToKey(ArrKinds.ContentOf(ArrKinds.Parse(k.Instance))), k.Target));
        }

        // The cleared default got a new version: the old one is stale.
        var stale = await running.SendAsync(HttpMethod.Put, $"/integrations/arr/targets/{standard.Id}",
            new { name = "Standard", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies", version = 0 });
        Assert.Equal((HttpStatusCode.Conflict, ArrErrors.VersionConflict), await ProblemAsync(stale));
        var back = await running.ReadAsync<ArrRequestTargetView>(await running.SendAsync(HttpMethod.Put, $"/integrations/arr/targets/{standard.Id}",
            new { name = "Standard", isDefault = true, qualityProfileId = 6, rootFolderPath = "/movies", version = 1 }), HttpStatusCode.OK);
        Assert.Equal((true, 2L), (back.IsDefault, back.Version));

        var listed = await running.ReadAsync<ArrInstanceView>(await running.SendAsync(HttpMethod.Get, $"/integrations/arr/{radarr4k.Id}"), HttpStatusCode.OK);
        Assert.Equal([("Standard too", false), ("4K", true)], listed.Targets.Select(t => (t.Name, t.IsDefault)));

        Assert.Equal(HttpStatusCode.NoContent, (await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/{radarr4k.Id}")).StatusCode);
        await using (var context = await running.ContextAsync())
            Assert.Equal([standard.Id], await context.ExternalServiceTargets.AsNoTracking().Select(t => t.Id).ToListAsync(Ct));

        Assert.Equal(HttpStatusCode.NoContent, (await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/targets/{standard.Id}")).StatusCode);
        Assert.Equal((HttpStatusCode.NotFound, ArrErrors.TargetNotFound),
            await ProblemAsync(await running.SendAsync(HttpMethod.Delete, $"/integrations/arr/targets/{standard.Id}")));
        await using (var context = await running.ContextAsync())
            Assert.Equal(0, await context.ExternalServiceTargets.CountAsync(Ct));
    }

    [Fact]
    public async Task Target_api_rejects_unknown_values_fields_of_the_other_kind_duplicates_and_stale_versions()
    {
        await using var running = await ArrTestHost.StartAsync(DatabaseKind.Sqlite, postgres);
        var tv = running.Folder("tv");
        await running.CreateLibraryAsync(LibraryTypeNames.Shows, tv);
        var sonarr = (await running.CreateInstanceAsync(ArrKind.Sonarr, new ArrMapping("/tv", tv))).Instance;
        var radarr = (await running.CreateInstanceAsync(ArrKind.Radarr)).Instance;
        async Task<(HttpStatusCode, string)> Post(Guid instance, object body) =>
            await ProblemAsync(await running.SendAsync(HttpMethod.Post, $"/integrations/arr/{instance}/targets", body));

        Assert.Equal((HttpStatusCode.BadRequest, ArrErrors.TargetProfileInvalid), await Post(radarr.Id, new { name = "R", qualityProfileId = 99, rootFolderPath = "/movies" }));
        Assert.Equal((HttpStatusCode.BadRequest, ArrErrors.TargetRootInvalid), await Post(radarr.Id, new { name = "R", qualityProfileId = 6, rootFolderPath = "/nope" }));
        Assert.Equal((HttpStatusCode.BadRequest, ArrErrors.TargetTagInvalid), await Post(radarr.Id, new { name = "R", qualityProfileId = 6, rootFolderPath = "/movies", tags = new[] { 3, 42 } }));
        Assert.Equal((HttpStatusCode.BadRequest, ArrErrors.TargetFieldInvalid), await Post(radarr.Id, new { name = "R", qualityProfileId = 6, rootFolderPath = "/movies", seriesType = ArrSeriesType.Anime }));
        Assert.Equal((HttpStatusCode.BadRequest, ArrErrors.TargetFieldInvalid), await Post(radarr.Id, new { name = "R", qualityProfileId = 6, rootFolderPath = "/movies", seasonFolders = false }));
        Assert.Equal((HttpStatusCode.BadRequest, ArrErrors.TargetFieldInvalid), await Post(sonarr.Id, new { name = "S", qualityProfileId = 4, rootFolderPath = "/tv", minimumAvailability = ArrMinimumAvailability.Announced }));
        Assert.Equal((HttpStatusCode.BadRequest, ArrErrors.TargetProfileInvalid), await Post(sonarr.Id, new { name = "S", qualityProfileId = 4, rootFolderPath = "/tv", animeQualityProfileId = 99 }));
        Assert.Equal((HttpStatusCode.BadRequest, ArrErrors.TargetRootInvalid), await Post(sonarr.Id, new { name = "S", qualityProfileId = 4, rootFolderPath = "/tv", animeRootFolderPath = "/nope" }));
        Assert.Equal((HttpStatusCode.BadRequest, ArrErrors.TargetTagInvalid), await Post(sonarr.Id, new { name = "S", qualityProfileId = 4, rootFolderPath = "/tv", animeTags = new[] { 3 } }));
        Assert.Equal((HttpStatusCode.BadRequest, ArrErrors.TargetNameInvalid), await Post(sonarr.Id, new { name = " ", qualityProfileId = 4, rootFolderPath = "/tv" }));
        Assert.Equal((HttpStatusCode.NotFound, ArrErrors.NotFound), await Post(Guid.CreateVersion7(), new { name = "S", qualityProfileId = 4, rootFolderPath = "/tv" }));

        var hd = await CreateAsync(running, sonarr.Id, new
        {
            name = "HD", qualityProfileId = 4, rootFolderPath = "/tv", tags = new[] { 7 }, animeQualityProfileId = 8, animeRootFolderPath = "/anime", animeTags = new[] { 2 },
        });
        Assert.Equal((ArrSeriesType.Standard, true, true, (ArrMinimumAvailability?)null), (hd.SeriesType, hd.SeasonFolders, hd.SearchOnAdd, hd.MinimumAvailability));
        Assert.Equal((8, "/anime", 2), (hd.AnimeQualityProfileId, hd.AnimeRootFolderPath, Assert.Single(hd.AnimeTags)));
        // /anime has no path mapping and lies under no shows library folder.
        Assert.Equal([ArrErrors.TargetRootOutsideLibraries], hd.Warnings);
        Assert.Equal((HttpStatusCode.BadRequest, ArrErrors.TargetNameTaken), await Post(sonarr.Id, new { name = "HD", qualityProfileId = 8, rootFolderPath = "/tv" }));

        async Task<(HttpStatusCode, string)> Put(Guid target, object body) =>
            await ProblemAsync(await running.SendAsync(HttpMethod.Put, $"/integrations/arr/targets/{target}", body));
        Assert.Equal((HttpStatusCode.NotFound, ArrErrors.TargetNotFound), await Put(Guid.CreateVersion7(), new { name = "HD", qualityProfileId = 4, rootFolderPath = "/tv", version = 0 }));
        Assert.Equal((HttpStatusCode.BadRequest, ArrErrors.TargetFieldInvalid), await Put(hd.Id, new { name = "HD", qualityProfileId = 4, rootFolderPath = "/tv" }));
        Assert.Equal((HttpStatusCode.Conflict, ArrErrors.VersionConflict), await Put(hd.Id, new { name = "HD", qualityProfileId = 4, rootFolderPath = "/tv", version = 7 }));
        var changed = await running.ReadAsync<ArrRequestTargetView>(await running.SendAsync(HttpMethod.Put, $"/integrations/arr/targets/{hd.Id}",
            new { name = "HD", qualityProfileId = 8, rootFolderPath = "/tv", seriesType = ArrSeriesType.Daily, seasonFolders = false, searchOnAdd = false, version = 0 }),
            HttpStatusCode.OK);
        Assert.Equal((8, ArrSeriesType.Daily, false, false, 1L), (changed.QualityProfileId, changed.SeriesType, changed.SeasonFolders, changed.SearchOnAdd, changed.Version));
        Assert.Equal(((string?)null, 0), (changed.AnimeRootFolderPath, changed.AnimeTags.Count));
        Assert.Empty(changed.Warnings);

        await running.SendAsync(HttpMethod.Put, $"/integrations/arr/{sonarr.Id}", new { name = "Sonarr", baseUrl = "http://sonarr.test/base", apiKey = "wrong", pathMappings = new[] { new ArrMapping("/tv", tv) } });
        Assert.Equal((HttpStatusCode.BadGateway, ArrErrors.Unauthorized), await Post(sonarr.Id, new { name = "S2", qualityProfileId = 4, rootFolderPath = "/tv" }));
        running.Arr.Down = true;
        Assert.Equal((HttpStatusCode.BadGateway, ArrErrors.Unreachable), await Post(radarr.Id, new { name = "R", qualityProfileId = 6, rootFolderPath = "/movies" }));

        // Validation only reads.
        Assert.All(running.Arr.Methods, m => Assert.Equal(HttpMethod.Get, m));
    }
}
