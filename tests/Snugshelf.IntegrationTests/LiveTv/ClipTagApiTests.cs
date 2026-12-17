using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Tests;

namespace Snugshelf.IntegrationTests.LiveTv;

/// <summary>
/// <c>PUT /clips/{itemId}/tags</c>, <c>GET /clips</c> and <c>GET /clips/tags</c> (plan m6-clips T2): creator rule, check order
/// 401, 403, 400, 404, visibility, tag sources, paging and filters. Both providers.
/// </summary>
public sealed class ClipTagApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private const string BadRequest = "request.invalid";

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Put_replaces_manual_tags_keeps_folder_tags_and_publishes_only_on_a_change(DatabaseKind kind)
    {
        await using var h = await ItemHost.StartAsync(kind, postgres);
        var events = Capture(h);
        var (library, folder) = await AddLibraryAsync(h, LibraryTypeNames.Clips, "ads-lib");
        var spot = await AddClipAsync(h, library, folder, "ads/xmas/spot.mkv", "Spot One", tags: [("ads", ClipTagSource.Folder), ("xmas", ClipTagSource.Folder)]);

        var answer = await h.ReadAsync<string[]>(await h.SendAsync(HttpMethod.Put, $"/clips/{spot}/tags", new[] { "Night ", "night", "Outro", "ADS" }));

        Assert.Equal(["ads", "night", "outro", "xmas"], answer);
        Assert.Equal([("ads", ClipTagSource.Folder), ("night", ClipTagSource.Manual), ("outro", ClipTagSource.Manual), ("xmas", ClipTagSource.Folder)],
            await TagsAsync(h, spot));
        Assert.Equal([spot], Assert.Single(events).ItemIds);

        var again = await h.ReadAsync<string[]>(await h.SendAsync(HttpMethod.Put, $"/clips/{spot}/tags", new[] { "outro", "night", "ads" }));
        Assert.Equal(["ads", "night", "outro", "xmas"], again);
        Assert.Single(events);

        var cleared = await h.ReadAsync<string[]>(await h.SendAsync(HttpMethod.Put, $"/clips/{spot}/tags", Array.Empty<string>()));
        Assert.Equal(["ads", "xmas"], cleared);
        Assert.Equal([("ads", ClipTagSource.Folder), ("xmas", ClipTagSource.Folder)], await TagsAsync(h, spot));
        Assert.Equal(2, events.Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Put_derives_folder_tags_from_known_files_and_keeps_them_without_one(DatabaseKind kind)
    {
        await using var h = await ItemHost.StartAsync(kind, postgres);
        var (library, folder) = await AddLibraryAsync(h, LibraryTypeNames.Clips, "clips");
        var (_, foreignFolder) = await AddLibraryAsync(h, LibraryTypeNames.Clips, "foreign");
        var missing = await AddClipAsync(h, library, folder, "ads/xmas/spot.mkv", "Missing", missingSince: T0,
            tags: [("ads", ClipTagSource.Folder), ("xmas", ClipTagSource.Folder)]);
        var orphan = await AddClipAsync(h, library, null, "/nowhere/aaa/orphan.mkv", "Orphan", tags: [("old", ClipTagSource.Folder)]);
        var twoFiles = await AddClipAsync(h, library, folder, "ads/xmas/two.mkv", "Two", tags: [("ads", ClipTagSource.Folder), ("xmas", ClipTagSource.Folder)]);
        await AddFileAsync(h, twoFiles, foreignFolder, "aaa/two.mkv");

        Assert.Equal(["ads", "night", "xmas"], await h.ReadAsync<string[]>(await h.SendAsync(HttpMethod.Put, $"/clips/{missing}/tags", new[] { "night" })));
        Assert.Equal([("ads", ClipTagSource.Folder), ("night", ClipTagSource.Manual), ("xmas", ClipTagSource.Folder)], await TagsAsync(h, missing));

        Assert.Equal(["old", "x"], await h.ReadAsync<string[]>(await h.SendAsync(HttpMethod.Put, $"/clips/{orphan}/tags", new[] { "x" })));
        Assert.Equal([("old", ClipTagSource.Folder), ("x", ClipTagSource.Manual)], await TagsAsync(h, orphan));

        Assert.Equal(["ads", "xmas"], await h.ReadAsync<string[]>(await h.SendAsync(HttpMethod.Put, $"/clips/{twoFiles}/tags", Array.Empty<string>())));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Put_checks_sign_in_creator_body_and_item_in_this_order(DatabaseKind kind)
    {
        await using var h = await ItemHost.StartAsync(kind, postgres);
        var events = Capture(h);
        var (library, folder) = await AddLibraryAsync(h, LibraryTypeNames.Clips, "clips", """{"DefaultAgeRating":16}""");
        var (other, otherFolder) = await AddLibraryAsync(h, LibraryTypeNames.Clips, "other");
        var (movies, moviesFolder) = await AddLibraryAsync(h, LibraryTypeNames.Movies, "movies");
        var (deleting, deletingFolder) = await AddLibraryAsync(h, LibraryTypeNames.Clips, "deleting", deletingAt: T0);
        var clip = await AddClipAsync(h, library, folder, "ads/spot.mkv", "Spot", effective: 16, tags: [("ads", ClipTagSource.Folder)]);
        var otherClip = await AddClipAsync(h, other, otherFolder, "x.mkv", "Elsewhere");
        var movie = await AddClipAsync(h, movies, moviesFolder, "Heat (1995).mkv", "Heat", VideoKinds.Movie);
        var removed = await AddClipAsync(h, library, folder, "gone.mkv", "Gone", removedAt: T0);
        var inDeleting = await AddClipAsync(h, deleting, deletingFolder, "d.mkv", "Deleting");
        var plainUser = await AddUserAsync(h, canCreate: false, [library.Id]);
        var creator = await AddUserAsync(h, canCreate: true, [library.Id]);
        var youngCreator = await AddUserAsync(h, canCreate: true, [library.Id], maxAge: 12);

        var anonymous = await h.Client.PutAsync($"/api/v1/clips/{clip}/tags", new StringContent("[]", Encoding.UTF8, "application/json"), Ct);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        // LiveTvCreators = Admins: nobody but admins, also with the right.
        await ExpectAsync(h, HttpStatusCode.Forbidden, LiveTvErrors.CreateForbidden, $"/clips/{clip}/tags", "[]", plainUser);
        await ExpectAsync(h, HttpStatusCode.Forbidden, LiveTvErrors.CreateForbidden, $"/clips/{clip}/tags", "[]", creator);
        await SetCreatorsAsync(h, LiveTvCreators.AdminsAndAllowed);
        await ExpectAsync(h, HttpStatusCode.Forbidden, LiveTvErrors.CreateForbidden, $"/clips/{clip}/tags", "[]", plainUser);
        var tooMany = "[" + string.Join(",", Enumerable.Range(0, 101).Select(n => $"\"t{n}\"")) + "]";
        await ExpectAsync(h, HttpStatusCode.Forbidden, LiveTvErrors.CreateForbidden, $"/clips/{clip}/tags", tooMany, plainUser);
        Assert.Equal(["ads", "night"], await h.ReadAsync<string[]>(await h.SendAsync(HttpMethod.Put, $"/clips/{clip}/tags", new[] { "night" }, creator)));
        await ExpectAsync(h, HttpStatusCode.NotFound, "item.not_found", $"/clips/{otherClip}/tags", "[]", creator);
        await ExpectAsync(h, HttpStatusCode.NotFound, "item.not_found", $"/clips/{clip}/tags", "[]", youngCreator);

        await ExpectAsync(h, HttpStatusCode.BadRequest, BadRequest, $"/clips/{clip}/tags", null, null);
        await ExpectAsync(h, HttpStatusCode.BadRequest, BadRequest, $"/clips/{clip}/tags", "null", null);
        await ExpectAsync(h, HttpStatusCode.BadRequest, BadRequest, $"/clips/{clip}/tags", tooMany, null);
        await ExpectAsync(h, HttpStatusCode.BadRequest, BadRequest, $"/clips/{clip}/tags", """["ok", ""]""", null);
        await ExpectAsync(h, HttpStatusCode.BadRequest, BadRequest, $"/clips/{clip}/tags", $"[\"{new string('a', 101)}\"]", null);
        // 400 before 404: the body is checked before the item is looked up.
        await ExpectAsync(h, HttpStatusCode.BadRequest, BadRequest, $"/clips/{Guid.NewGuid()}/tags", "null", null);

        await ExpectAsync(h, HttpStatusCode.NotFound, "item.not_found", $"/clips/{Guid.NewGuid()}/tags", "[]", null);
        await ExpectAsync(h, HttpStatusCode.NotFound, "item.not_found", $"/clips/{movie}/tags", "[]", null);
        await ExpectAsync(h, HttpStatusCode.NotFound, "item.not_found", $"/clips/{removed}/tags", "[]", null);
        await ExpectAsync(h, HttpStatusCode.NotFound, "item.not_found", $"/clips/{inDeleting}/tags", "[]", null);

        Assert.Equal([("ads", ClipTagSource.Folder), ("night", ClipTagSource.Manual)], await TagsAsync(h, clip));
        Assert.Equal([clip], Assert.Single(events).ItemIds);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task List_pages_by_title_with_every_field_and_filters_by_tag_and_text(DatabaseKind kind)
    {
        await using var h = await ItemHost.StartAsync(kind, postgres);
        var (library, folder) = await AddLibraryAsync(h, LibraryTypeNames.Clips, "clips", """{"DefaultAgeRating":16}""");
        var (movies, moviesFolder) = await AddLibraryAsync(h, LibraryTypeNames.Movies, "movies");
        var spot = await AddClipAsync(h, library, folder, "ads/xmas/spot.mkv", "Spot One", effective: 12, runtime: TimeSpan.FromMilliseconds(90_500),
            contentRating: "DE:12", ageRating: 12, tags: [("ads", ClipTagSource.Folder), ("night", ClipTagSource.Manual), ("xmas", ClipTagSource.Folder)]);
        var logo = await AddClipAsync(h, library, folder, "idents/logo.mp4", "Logo", effective: 16, tags: [("idents", ClipTagSource.Folder)]);
        var root = await AddClipAsync(h, library, folder, "root.mkv", "Root", effective: 16);
        await AddClipAsync(h, movies, moviesFolder, "Spot (2001).mkv", "Spot Movie", VideoKinds.Movie);

        var first = await h.ReadAsync<ClipPage>(await h.SendAsync(HttpMethod.Get, $"/clips?libraryId={library.Id}&limit=2"));
        Assert.Equal([logo, root], first.Items.Select(i => i.Id));
        Assert.NotNull(first.NextCursor);
        var second = await h.ReadAsync<ClipPage>(await h.SendAsync(HttpMethod.Get, $"/clips?libraryId={library.Id}&limit=2&cursor={first.NextCursor}"));
        var view = Assert.Single(second.Items);
        Assert.Null(second.NextCursor);

        Assert.Equal((spot, library.Id, "Spot One", (long?)90_500, "DE:12", (int?)12, (int?)12, T0),
            (view.Id, view.LibraryId, view.Title, view.RuntimeMs, view.ContentRating, view.AgeRating, view.EffectiveAgeRating, view.AddedAt));
        Assert.Equal([("ads", ClipTagSource.Folder), ("night", ClipTagSource.Manual), ("xmas", ClipTagSource.Folder)], view.Tags.Select(t => (t.Tag, t.Source)));
        var logoView = first.Items[0];
        Assert.Equal(((long?)null, (string?)null, (int?)null, (int?)16), (logoView.RuntimeMs, logoView.ContentRating, logoView.AgeRating, logoView.EffectiveAgeRating));

        async Task<Guid[]> IdsAsync(string query) =>
            [.. (await h.ReadAsync<ClipPage>(await h.SendAsync(HttpMethod.Get, "/clips" + query))).Items.Select(i => i.Id)];
        Assert.Equal([logo, root, spot], await IdsAsync(""));
        Assert.Equal([spot], await IdsAsync("?tag=ADS"));
        Assert.Equal([spot], await IdsAsync("?tag=%20Night%20"));
        Assert.Equal([spot], await IdsAsync("?q=spot"));
        Assert.Equal([logo, root, spot], await IdsAsync("?q=&tag="));
        Assert.Empty(await IdsAsync($"?libraryId={movies.Id}"));
        Assert.Empty(await IdsAsync($"?libraryId={Guid.NewGuid()}"));

        foreach (var invalid in new[] { "limit=0", "limit=201", "cursor=garbage", "tag=" + new string('a', 101), "q=" + new string('a', 101) })
        {
            var response = await h.SendAsync(HttpMethod.Get, "/clips?" + invalid);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest, invalid);
            Assert.Equal(BadRequest, await ItemHost.CodeAsync(response));
        }
        Assert.Equal(HttpStatusCode.OK, (await h.SendAsync(HttpMethod.Get, "/clips?limit=200")).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task List_and_tags_answer_only_creators_and_leave_out_invisible_removed_and_deleting_clips(DatabaseKind kind)
    {
        await using var h = await ItemHost.StartAsync(kind, postgres);
        var (a, folderA) = await AddLibraryAsync(h, LibraryTypeNames.Clips, "a");
        var (b, folderB) = await AddLibraryAsync(h, LibraryTypeNames.Clips, "b");
        var (deleting, deletingFolder) = await AddLibraryAsync(h, LibraryTypeNames.Clips, "deleting", deletingAt: T0);
        var spot = await AddClipAsync(h, a, folderA, "ads/xmas/spot.mkv", "Spot", tags: [("ads", ClipTagSource.Folder), ("xmas", ClipTagSource.Folder)]);
        var logo = await AddClipAsync(h, a, folderA, "idents/logo.mkv", "Logo", tags: [("idents", ClipTagSource.Folder), ("night", ClipTagSource.Manual)]);
        var bumper = await AddClipAsync(h, b, folderB, "ads/bumper.mkv", "Bumper", tags: [("ads", ClipTagSource.Folder)]);
        await AddClipAsync(h, a, folderA, "ads/gone.mkv", "Gone", removedAt: T0, tags: [("ads", ClipTagSource.Folder), ("gone", ClipTagSource.Folder)]);
        await AddClipAsync(h, deleting, deletingFolder, "ads/d.mkv", "Deleting", tags: [("ads", ClipTagSource.Folder), ("doomed", ClipTagSource.Folder)]);
        var plainUser = await AddUserAsync(h, canCreate: false, [a.Id, b.Id]);
        var creatorOfA = await AddUserAsync(h, canCreate: true, [a.Id]);
        await SetCreatorsAsync(h, LiveTvCreators.AdminsAndAllowed);

        foreach (var url in new[] { "/api/v1/clips", "/api/v1/clips/tags" })
            Assert.Equal(HttpStatusCode.Unauthorized, (await h.Client.GetAsync(url, Ct)).StatusCode);
        foreach (var url in new[] { "/clips", "/clips/tags", "/clips?limit=0" })
        {
            var response = await h.SendAsync(HttpMethod.Get, url, userId: plainUser);
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, url);
            Assert.Equal(LiveTvErrors.CreateForbidden, await ItemHost.CodeAsync(response));
        }

        Assert.Equal([bumper, logo, spot], (await h.ReadAsync<ClipPage>(await h.SendAsync(HttpMethod.Get, "/clips"))).Items.Select(i => i.Id));
        Assert.Equal([logo, spot], (await h.ReadAsync<ClipPage>(await h.SendAsync(HttpMethod.Get, "/clips", userId: creatorOfA))).Items.Select(i => i.Id));

        async Task<(string, int)[]> CountsAsync(string query, Guid? user = null) =>
            [.. (await h.ReadAsync<ClipTagCount[]>(await h.SendAsync(HttpMethod.Get, "/clips/tags" + query, userId: user))).Select(c => (c.Tag, c.Count))];
        Assert.Equal([("ads", 2), ("idents", 1), ("night", 1), ("xmas", 1)], await CountsAsync(""));
        Assert.Equal([("ads", 1), ("idents", 1), ("night", 1), ("xmas", 1)], await CountsAsync($"?libraryId={a.Id}"));
        Assert.Equal([("ads", 1)], await CountsAsync($"?libraryId={b.Id}"));
        Assert.Equal([("ads", 1), ("idents", 1), ("night", 1), ("xmas", 1)], await CountsAsync("", creatorOfA));
        Assert.Empty(await CountsAsync($"?libraryId={b.Id}", creatorOfA));
    }

    private static ConcurrentQueue<ClipTagsChanged> Capture(ItemHost h)
    {
        var events = new ConcurrentQueue<ClipTagsChanged>();
        // Lives as long as the host; the bus is disposed with it.
        h.Host.Services.GetRequiredService<IEventBus>().Subscribe<ClipTagsChanged>(events.Enqueue);
        return events;
    }

    private static async Task ExpectAsync(ItemHost h, HttpStatusCode status, string code, string url, string? json, Guid? userId)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, "/api/v1" + url)
        {
            Content = json is null ? null : new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = userId is { } id ? TestAuth.User(id) : TestAuth.Admin(h.AdminId);
        var response = await h.Client.SendAsync(request, Ct);
        Assert.True(response.StatusCode == status, $"{url} {json?[..Math.Min(json.Length, 20)]}: {response.StatusCode} {await response.Content.ReadAsStringAsync(Ct)}");
        Assert.Equal(code, await ItemHost.CodeAsync(response));
    }

    private static async Task<(Library Library, LibraryFolder Folder)> AddLibraryAsync(ItemHost h, string type, string name, string settings = "{}",
        DateTimeOffset? deletingAt = null)
    {
        var library = new Library { Name = name, Type = type, Settings = settings, CreatedAt = T0, DeletingAt = deletingAt };
        var folder = new LibraryFolder { Path = h.Folder(name) };
        library.Folders.Add(folder);
        await using var db = await h.ContextAsync();
        db.Libraries.Add(library);
        await db.SaveChangesAsync(Ct);
        return (library, folder);
    }

    private static async Task<Guid> AddClipAsync(ItemHost h, Library library, LibraryFolder? folder, string path, string title, ItemKind? kind = null,
        int? effective = null, TimeSpan? runtime = null, string? contentRating = null, int? ageRating = null, DateTimeOffset? missingSince = null,
        DateTimeOffset? removedAt = null, (string Tag, ClipTagSource Source)[]? tags = null)
    {
        var item = new Item
        {
            LibraryId = library.Id, Kind = kind ?? VideoKinds.Clip, Title = title, SortTitle = title, AddedAt = T0, CreatedAt = T0, UpdatedAt = T0, RemovedAt = removedAt,
            EffectiveAgeRating = effective, AgeRating = ageRating, ContentRating = contentRating, Runtime = runtime,
        };
        var version = new MediaVersion { ItemId = item.Id };
        var file = new MediaFile
        {
            MediaVersionId = version.Id, LibraryFolderId = folder?.Id, Path = folder is null ? path : folder.Path + "/" + path, Size = 1, MTime = T0,
            MissingSince = missingSince,
        };
        await using var db = await h.ContextAsync();
        db.AddRange(item, version, file);
        foreach (var (tag, source) in tags ?? [])
            db.ClipTags.Add(new ClipTag { ItemId = item.Id, Tag = tag, Source = source });
        await db.SaveChangesAsync(Ct);
        return item.Id;
    }

    private static async Task AddFileAsync(ItemHost h, Guid itemId, LibraryFolder folder, string relative)
    {
        await using var db = await h.ContextAsync();
        var version = await db.MediaVersions.SingleAsync(v => v.ItemId == itemId, Ct);
        db.MediaFiles.Add(new MediaFile { MediaVersionId = version.Id, LibraryFolderId = folder.Id, Path = folder.Path + "/" + relative, Size = 1, MTime = T0 });
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<Guid> AddUserAsync(ItemHost h, bool canCreate, Guid[] libraries, int? maxAge = null)
    {
        var id = await h.AddUserAsync();
        await using var db = await h.ContextAsync();
        var user = await db.Users.SingleAsync(u => u.Id == id, Ct);
        user.CanCreateChannels = canCreate;
        user.MaxAge = maxAge;
        foreach (var library in libraries)
            db.UserLibraryAccess.Add(new UserLibraryAccess { UserId = id, LibraryId = library });
        await db.SaveChangesAsync(Ct);
        return id;
    }

    private static async Task SetCreatorsAsync(ItemHost h, LiveTvCreators creators)
    {
        await using var db = await h.ContextAsync();
        var settings = await db.ServerSettings.SingleAsync(s => s.Id == ServerSettings.SingletonId, Ct);
        settings.LiveTvCreators = creators;
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<List<(string Tag, ClipTagSource Source)>> TagsAsync(ItemHost h, Guid itemId)
    {
        await using var db = await h.ContextAsync();
        return [.. (await db.ClipTags.AsNoTracking().Where(t => t.ItemId == itemId).ToListAsync(Ct))
            .OrderBy(t => t.Tag, StringComparer.Ordinal).Select(t => (t.Tag, t.Source))];
    }
}
