using System.Collections.Concurrent;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Libraries;

namespace Snugshelf.IntegrationTests.LiveTv;

/// <summary>
/// Age rating and settings of clips libraries (plan <c>m6-clips</c> T3): library default, override through
/// <c>PATCH /items</c>, a default or rating country change recomputes through <c>metadata-refresh</c> without TMDB,
/// fix-match and candidates refused for clips. Both providers.
/// </summary>
public sealed class ClipRatingTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Ratings(string? ContentRating, int? AgeRating, int? EffectiveAgeRating);

    private static async Task<Ratings> RatingsAsync(ItemHost host, Guid itemId)
    {
        await using var context = await host.ContextAsync();
        return await context.Items.AsNoTracking().Where(i => i.Id == itemId)
            .Select(i => new Ratings(i.ContentRating, i.AgeRating, i.EffectiveAgeRating)).SingleAsync(Ct);
    }

    private static async Task<Item> AddClipAsync(ItemHost host, LibraryView library, string title)
    {
        var file = Path.Combine(library.Folders[0].Path, title + ".mkv");
        await File.WriteAllTextAsync(file, "", Ct);
        return await host.AddItemAsync(library.Id, ItemKind.Clip, title, file: file, folderId: library.Folders[0].Id);
    }

    private static async Task PatchContentRatingAsync(ItemHost host, Guid itemId, string contentRating) =>
        await host.ReadAsync<ItemView>(await host.SendAsync(HttpMethod.Patch, $"/items/{itemId}", new { contentRating }));

    private static async Task<int> LibraryRefreshJobsAsync(ItemHost host, Guid libraryId)
    {
        await using var context = await host.ContextAsync();
        return await context.Jobs.AsNoTracking()
            .CountAsync(j => j.Kind == JobKinds.MetadataRefresh && j.TargetType == JobTargetTypes.Library && j.TargetId == libraryId, Ct);
    }

    private static async Task<(HttpStatusCode Status, string? Code)> CreateAsync(ItemHost host, string type, object settings, Guid? arrInstanceId = null)
    {
        var folder = host.Folder(Guid.NewGuid().ToString("N"));
        var response = await host.SendAsync(HttpMethod.Post, "/libraries", new { name = "L", type, folders = new[] { folder }, settings, arrInstanceId });
        return (response.StatusCode, response.IsSuccessStatusCode ? null : await ItemHost.CodeAsync(response));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Clips_library_keeps_a_valid_default_and_refuses_other_settings_and_arr(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Filler", LibraryTypeNames.Clips, host.Folder("filler"), new { defaultAgeRating = 16 });
        var read = await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Get, $"/libraries/{library.Id}"));
        Assert.Equal(LibraryTypeNames.Clips, read.Type);
        Assert.Equal(16, read.Settings["DefaultAgeRating"]!.GetValue<int>());

        Assert.Equal((HttpStatusCode.BadRequest, ItemErrors.SettingInvalid), await CreateAsync(host, LibraryTypeNames.Clips, new { defaultAgeRating = 7 }));
        Assert.Equal((HttpStatusCode.BadRequest, ItemErrors.SettingInvalid), await CreateAsync(host, LibraryTypeNames.Clips, new { defaultAgeRating = "16" }));
        Assert.Equal((HttpStatusCode.BadRequest, ItemErrors.SettingInvalid), await CreateAsync(host, LibraryTypeNames.Movies, new { defaultAgeRating = 16 }));
        Assert.Equal((HttpStatusCode.BadRequest, ItemErrors.SettingInvalid), await CreateAsync(host, LibraryTypeNames.Clips, new { language = "de-DE" }));

        // An *arr instance is refused on a clips library before its existence is checked; a movies library reports the unknown id.
        var arr = Guid.NewGuid();
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), await CreateAsync(host, LibraryTypeNames.Clips, new { }, arr));
        Assert.Equal((HttpStatusCode.BadRequest, LibraryService.ArrInstanceNotFoundCode), await CreateAsync(host, LibraryTypeNames.Movies, new { }, arr));
        var folders = library.Folders.Select(f => f.Path).ToArray();
        var update = await host.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}", new { name = "Filler", folders, arrInstanceId = arr });
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid"), (update.StatusCode, await ItemHost.CodeAsync(update)));

        await using var context = await host.ContextAsync();
        Assert.Equal(1, await context.Libraries.CountAsync(Ct));
        Assert.Null(await context.Libraries.Where(l => l.Id == library.Id).Select(l => l.ArrInstanceId).SingleAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Override_and_default_change_set_the_effective_rating_without_tmdb_or_identity_events(DatabaseKind kind)
    {
        var web = new FakeWeb();
        await using var host = await ItemHost.StartAsync(kind, postgres, s => FakeProviders.Use(s, web));
        var library = await host.CreateLibraryAsync("Filler", LibraryTypeNames.Clips, host.Folder("filler"), new { defaultAgeRating = 16 });
        Assert.Equal("US", library.RatingCountry);
        var overridden = await AddClipAsync(host, library, "Overridden");
        var plain = await AddClipAsync(host, library, "Plain");
        var cleared = await AddClipAsync(host, library, "Cleared");

        // DE:12 is rated by the prefix table although the library is US; clearing it falls back to the library default.
        await PatchContentRatingAsync(host, overridden.Id, "DE:12");
        Assert.Equal(new Ratings("DE:12", 12, 12), await RatingsAsync(host, overridden.Id));
        await PatchContentRatingAsync(host, cleared.Id, "DE:18");
        Assert.Equal(new Ratings("DE:18", 18, 18), await RatingsAsync(host, cleared.Id));
        await PatchContentRatingAsync(host, cleared.Id, "");
        Assert.Equal(new Ratings(null, null, 16), await RatingsAsync(host, cleared.Id));
        Assert.Equal(0, await LibraryRefreshJobsAsync(host, library.Id));

        var bus = host.Host.Services.GetRequiredService<IEventBus>();
        var identity = new ConcurrentQueue<ItemIdentityChanged>();
        var changed = new ConcurrentQueue<ItemsChanged>();
        using var identitySubscription = bus.Subscribe<ItemIdentityChanged>(identity.Enqueue);
        using var changedSubscription = bus.Subscribe<ItemsChanged>(changed.Enqueue);

        var folders = library.Folders.Select(f => f.Path).ToArray();
        await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}",
            new { name = "Filler", folders, settings = new { defaultAgeRating = 6 } }));
        Assert.Equal(1, await LibraryRefreshJobsAsync(host, library.Id));
        await host.WaitForIdleAsync(JobKinds.MetadataRefresh);

        await using (var context = await host.ContextAsync())
        {
            var job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Kind == JobKinds.MetadataRefresh && j.TargetId == library.Id, Ct);
            Assert.Equal(JobState.Succeeded, job.State);
        }
        Assert.Equal(new Ratings("DE:12", 12, 12), await RatingsAsync(host, overridden.Id));
        Assert.Equal(new Ratings(null, null, 6), await RatingsAsync(host, plain.Id));
        Assert.Equal(new Ratings(null, null, 6), await RatingsAsync(host, cleared.Id));
        Assert.Equal(0, web.Calls);
        Assert.Empty(identity);
        var refreshed = Assert.Single(changed);
        Assert.Equal(library.Id, refreshed.LibraryId);
        Assert.Equal(new[] { cleared.Id, overridden.Id, plain.Id }.Order(), refreshed.ItemIds.Order());

        await using (var context = await host.ContextAsync())
        {
            Assert.False(await context.ExternalIds.AnyAsync(Ct));
            Assert.False(await context.ItemImages.AnyAsync(Ct));
            Assert.Equal(3, await context.Items.CountAsync(i => i.Kind == ItemKind.Clip && i.RemovedAt == null, Ct));
        }

        // Saving the same default again enqueues nothing.
        await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}",
            new { name = "Filler", folders, settings = new { defaultAgeRating = 6 } }));
        Assert.Equal(1, await LibraryRefreshJobsAsync(host, library.Id));

        // Removing the default: not rated, the override stays.
        await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}",
            new { name = "Filler", folders, settings = new { } }));
        Assert.Equal(2, await LibraryRefreshJobsAsync(host, library.Id));
        await host.WaitForIdleAsync(JobKinds.MetadataRefresh);
        Assert.Equal(new Ratings(null, null, null), await RatingsAsync(host, plain.Id));
        Assert.Equal(new Ratings("DE:12", 12, 12), await RatingsAsync(host, overridden.Id));
        Assert.Equal(0, web.Calls);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rating_country_change_rates_the_override_with_the_new_table(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Filler", LibraryTypeNames.Clips, host.Folder("filler"), new { defaultAgeRating = 16 });
        var clip = await AddClipAsync(host, library, "Spot");

        // "12" has no row in the US table: not mapped, the default applies.
        await PatchContentRatingAsync(host, clip.Id, "12");
        Assert.Equal(new Ratings("12", null, 16), await RatingsAsync(host, clip.Id));

        var folders = library.Folders.Select(f => f.Path).ToArray();
        await host.ReadAsync<LibraryView>(await host.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}", new { name = "Filler", folders, ratingCountry = "DE" }));
        await host.WaitForIdleAsync(JobKinds.MetadataRefresh);

        Assert.Equal(new Ratings("12", 12, 12), await RatingsAsync(host, clip.Id));
        Assert.Equal(1, await LibraryRefreshJobsAsync(host, library.Id));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Fix_match_and_candidates_are_refused_for_clips(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var library = await host.CreateLibraryAsync("Filler", LibraryTypeNames.Clips, host.Folder("filler"), new { defaultAgeRating = 16 });
        var clip = await AddClipAsync(host, library, "Spot");

        var match = await host.SendAsync(HttpMethod.Post, $"/items/{clip.Id}/match", new { provider = "tmdb", value = "603" });
        Assert.Equal((HttpStatusCode.BadRequest, ItemErrors.MatchInvalid), (match.StatusCode, await ItemHost.CodeAsync(match)));
        var candidates = await host.SendAsync(HttpMethod.Get, $"/items/{clip.Id}/match/candidates?query=x");
        Assert.Equal((HttpStatusCode.BadRequest, ItemErrors.MatchInvalid), (candidates.StatusCode, await ItemHost.CodeAsync(candidates)));

        await using var context = await host.ContextAsync();
        Assert.False(await context.ExternalIds.AnyAsync(Ct));
        Assert.Equal("[]", await context.Items.Where(i => i.Id == clip.Id).Select(i => i.LockedFields).SingleAsync(Ct));
        Assert.False(await context.Jobs.AnyAsync(j => j.Kind == JobKinds.MetadataRefresh, Ct));
    }
}
