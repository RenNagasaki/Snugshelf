using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Integrations.Arr;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Libraries;
using Snugshelf.Server.Startup;
using Snugshelf.Server.Tests;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.Libraries;

/// <summary>Bibliotheken (M1 Welle 0): API, Sichtbarkeit pro User, Ordner, FKs der Item-Hierarchie (DATA_MODEL) auf beiden Providern.</summary>
public sealed class LibraryTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private sealed class Running(TestDatabase db, TestHost host) : IAsyncDisposable
    {
        public TestDatabase Db => db;

        public TestHost Host => host;

        public Guid AdminId { get; } = Guid.CreateVersion7();

        public HttpClient Client { get; } = host.CreateClient();

        public string Folder(string name)
        {
            var path = Path.Combine(db.Root, "media", name);
            Directory.CreateDirectory(path);
            return path;
        }

        public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null, Guid? userId = null)
        {
            var request = new HttpRequestMessage(method, "/api/v1" + url) { Content = body is null ? null : JsonContent.Create(body) };
            request.Headers.Authorization = userId is { } id ? TestAuth.User(id) : TestAuth.Admin(AdminId);
            return Client.SendAsync(request, Ct);
        }

        public async Task<LibraryView> CreateAsync(string name, params string[] folders)
        {
            var response = await SendAsync(HttpMethod.Post, "/libraries", new { name, type = LibraryTypeNames.Movies, folders });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<LibraryView>(Json, Ct))!;
        }

        public async Task<SnugshelfDbContext> ContextAsync() =>
            await host.Services.GetRequiredService<IDbContextFactory<SnugshelfDbContext>>().CreateDbContextAsync(Ct);

        public async Task<Guid> AddUserAsync()
        {
            await using var context = await ContextAsync();
            var name = "u" + Guid.NewGuid().ToString("N")[..8];
            var user = new User { Name = name, NameKey = User.NormalizeName(name), CreatedAt = DateTimeOffset.UtcNow };
            context.Users.Add(user);
            await context.SaveChangesAsync(Ct);
            return user.Id;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await host.DisposeAsync();
            db.Dispose();
        }
    }

    private async Task<Running> StartAsync(DatabaseKind kind)
    {
        var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        var host = await db.StartHostWithTestAuthAsync(Ct);
        Assert.True(host.ExitCode == ExitCodes.Ok, host.Messages);
        var running = new Running(db, host);
        // Der handelnde Admin steht im Sicherheits-Audit (FK auf User), also als echte Zeile.
        await using var context = await running.ContextAsync();
        context.Users.Add(new User { Id = running.AdminId, Name = "admin", NameKey = "admin", Role = UserRole.Admin, CreatedAt = DateTimeOffset.UtcNow });
        await context.SaveChangesAsync(Ct);
        return running;
    }

    private static async Task<string> CodeAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString()!;

    [Fact]
    public async Task User_sees_only_granted_libraries()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var movies = await running.CreateAsync("Movies", running.Folder("movies"));
        var kids = await running.CreateAsync("Kids", running.Folder("kids"));
        var user = await running.AddUserAsync();

        var before = await running.SendAsync(HttpMethod.Get, "/libraries", userId: user);
        Assert.Empty((await before.Content.ReadFromJsonAsync<List<LibraryView>>(Json, Ct))!);
        Assert.Equal(HttpStatusCode.NotFound, (await running.SendAsync(HttpMethod.Get, $"/libraries/{movies.Id}", userId: user)).StatusCode);

        var grant = await running.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { kids.Id } });
        Assert.Equal(HttpStatusCode.OK, grant.StatusCode);

        var after = (await (await running.SendAsync(HttpMethod.Get, "/libraries", userId: user)).Content.ReadFromJsonAsync<List<LibraryView>>(Json, Ct))!;
        Assert.Equal([kids.Id], after.Select(l => l.Id));
        Assert.Null(after[0].DeletingAt);
        Assert.Equal(HttpStatusCode.Forbidden, (await running.SendAsync(HttpMethod.Post, "/libraries", new { name = "x" }, userId: user)).StatusCode);
        Assert.Equal(2, (await (await running.SendAsync(HttpMethod.Get, "/libraries")).Content.ReadFromJsonAsync<List<LibraryView>>(Json, Ct))!.Count);
        Assert.Equal("library.not_found", await CodeAsync(await running.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { Guid.CreateVersion7() } })));
        Assert.Equal(HttpStatusCode.NotFound, (await running.SendAsync(HttpMethod.Get, $"/users/{SystemUsers.DeletedId}/libraries")).StatusCode);

        // Jede Änderung steht im Sicherheits-Audit (D51, D66), eine unveränderte Liste nicht.
        Assert.Equal(HttpStatusCode.OK, (await running.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { kids.Id } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await running.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { movies.Id } })).StatusCode);
        await using var context = await running.ContextAsync();
        var audits = await context.SecurityAudits.AsNoTracking().Where(a => a.Kind == SecurityAuditKind.LibraryAccessChanged)
            .OrderBy(a => a.Id).ToListAsync(Ct);
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a => Assert.Equal((user, running.AdminId), (a.UserId!.Value, a.ActorId!.Value)));
        var last = JsonNode.Parse(audits[1].Detail)!;
        Assert.Equal(movies.Id.ToString(), last["added"]![0]!.GetValue<string>());
        Assert.Equal(kids.Id.ToString(), last["removed"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task Invalid_input_is_rejected_with_codes()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var root = running.Folder("all");
        await running.CreateAsync("Existing", running.Folder("all/movies"));

        async Task<string> CreateCodeAsync(object body) => await CodeAsync(await running.SendAsync(HttpMethod.Post, "/libraries", body));

        Assert.Equal(LibraryService.TypeUnknownCode, await CreateCodeAsync(new { name = "x", type = "music", folders = new[] { root } }));
        Assert.Equal(LibraryService.NameInvalidCode, await CreateCodeAsync(new { name = " ", type = "movies", folders = new[] { root } }));
        Assert.Equal(LibraryService.FoldersRequiredCode, await CreateCodeAsync(new { name = "x", type = "movies", folders = Array.Empty<string>() }));
        Assert.Equal(LibraryService.FolderInvalidCode, await CreateCodeAsync(new { name = "x", type = "movies", folders = new[] { "relative/path" } }));
        Assert.Equal(LibraryService.FolderNotFoundCode, await CreateCodeAsync(new { name = "x", type = "movies", folders = new[] { Path.Combine(Path.GetPathRoot(root)!, "snugshelf-missing", "folder") } }));
        Assert.Equal(LibraryService.FolderOverlapCode, await CreateCodeAsync(new { name = "x", type = "movies", folders = new[] { root } }));
        Assert.Equal(LibraryService.FolderOverlapCode, await CreateCodeAsync(new { name = "x", type = "shows", folders = new[] { running.Folder("a"), running.Folder("a/b") } }));
        Assert.Equal(LibraryService.RatingCountryInvalidCode, await CreateCodeAsync(new { name = "x", type = "movies", folders = new[] { running.Folder("c") }, ratingCountry = "DEU" }));
        Assert.Equal(LibraryService.ScanScheduleInvalidCode, await CreateCodeAsync(new { name = "x", type = "movies", folders = new[] { running.Folder("d") }, scanSchedule = "every day" }));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Arr_kind_follows_the_type_and_a_library_change_needs_no_cleanup_lock(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);

        async Task<JsonElement> CreateJsonAsync(string type, string folder)
        {
            var response = await running.SendAsync(HttpMethod.Post, "/libraries", new { name = type, type, folders = new[] { running.Folder(folder) } });
            var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
            Assert.True(response.StatusCode == HttpStatusCode.Created, body.ToString());
            return body;
        }

        var movies = await CreateJsonAsync(LibraryTypeNames.Movies, "movies");
        var shows = await CreateJsonAsync(LibraryTypeNames.Shows, "shows");
        var clips = await CreateJsonAsync(LibraryTypeNames.Clips, "clips");
        Assert.Equal("radarr", movies.GetProperty("arrKind").GetString());
        Assert.Equal("sonarr", shows.GetProperty("arrKind").GetString());
        Assert.Equal(JsonValueKind.Null, clips.GetProperty("arrKind").ValueKind);
        Assert.False(movies.TryGetProperty("arrInstanceId", out _));
        async Task<JsonElement> GetJsonAsync(JsonElement created)
        {
            var response = await running.SendAsync(HttpMethod.Get, $"/libraries/{created.GetProperty("id").GetGuid()}");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("arrKind");
        }
        Assert.Equal("radarr", (await GetJsonAsync(movies)).GetString());
        Assert.Equal("sonarr", (await GetJsonAsync(shows)).GetString());
        Assert.Equal(JsonValueKind.Null, (await GetJsonAsync(clips)).ValueKind);

        // Libraries no longer point to an instance (D145), so a change does not wait for a cleanup run.
        var moviesId = movies.GetProperty("id").GetGuid();
        await using (await running.Host.Services.GetRequiredService<IJobLock>().AcquireAsync(JobLockKeys.CleanupRun, Ct))
        {
            var update = await running.SendAsync(HttpMethod.Put, $"/libraries/{moviesId}",
                new { name = "Movies", folders = new[] { running.Folder("movies") } });
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            var view = (await update.Content.ReadFromJsonAsync<LibraryView>(Json, Ct))!;
            Assert.Equal(("Movies", ArrKind.Radarr), (view.Name, view.ArrKind));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Removing_a_folder_marks_its_files_missing_and_keeps_items(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var keep = running.Folder("keep");
        var drop = running.Folder("drop");
        var library = await running.CreateAsync("Movies", keep, drop);
        var dropFolder = library.Folders.Single(f => f.Path == drop).Id;
        Guid fileId;
        await using (var context = await running.ContextAsync())
        {
            var item = new Item { LibraryId = library.Id, Kind = VideoKinds.Movie, Title = "X", SortTitle = "x", AddedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            var version = new MediaVersion { ItemId = item.Id };
            var file = new MediaFile { MediaVersionId = version.Id, LibraryFolderId = dropFolder, Path = drop + "/X.mkv", MTime = DateTimeOffset.UtcNow };
            context.AddRange(item, version, file);
            await context.SaveChangesAsync(Ct);
            fileId = file.Id;
        }

        var response = await running.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}", new { name = "Movies", folders = new[] { keep } });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await using var check = await running.ContextAsync();
        var row = await check.MediaFiles.AsNoTracking().SingleAsync(f => f.Id == fileId, Ct);
        Assert.NotNull(row.MissingSince);
        Assert.Null(row.LibraryFolderId);
        Assert.Equal([keep], await check.LibraryFolders.Where(f => f.LibraryId == library.Id).Select(f => f.Path).ToListAsync(Ct));
        Assert.Equal(1, await check.Items.CountAsync(Ct));
    }

    [Fact]
    public async Task Deleting_library_is_hidden_from_users_and_blocks_changes()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var folder = running.Folder("movies");
        var library = await running.CreateAsync("Movies", folder);
        var user = await running.AddUserAsync();
        await running.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { library.Id } });
        await using (var context = await running.ContextAsync())
        {
            await context.Libraries.Where(l => l.Id == library.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.DeletingAt, DateTimeOffset.UtcNow), Ct);
        }

        Assert.Empty((await (await running.SendAsync(HttpMethod.Get, "/libraries", userId: user)).Content.ReadFromJsonAsync<List<LibraryView>>(Json, Ct))!);
        var admin = (await (await running.SendAsync(HttpMethod.Get, $"/libraries/{library.Id}")).Content.ReadFromJsonAsync<LibraryView>(Json, Ct))!;
        Assert.NotNull(admin.DeletingAt);
        Assert.Equal(LibraryService.DeletingCode, await CodeAsync(await running.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}", new { name = "New", folders = new[] { folder } })));
    }

    [Fact]
    public async Task Scan_running_blocks_library_changes()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var folder = running.Folder("movies");
        var library = await running.CreateAsync("Movies", folder);
        await using var scan = await running.Host.Services.GetRequiredService<IJobLock>().AcquireAsync(JobLockKeys.Scan(library.Id), Ct);

        var response = await running.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}", new { name = "New", folders = new[] { folder } });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(LibraryService.BusyCode, await CodeAsync(response));
    }

    [Fact]
    public async Task Invitation_grants_its_libraries_and_max_age()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var library = await running.CreateAsync("Kids", running.Folder("kids"));
        var gone = Guid.CreateVersion7();
        var admin = await running.AddUserAsync();
        var users = running.Host.Services.GetRequiredService<UserAdminService>();
        var invite = await users.InviteAsync(admin, UserRole.User, isGuest: false, maxAge: 12, [library.Id, gone], ip: null, Ct);

        var redeemed = await running.Host.Services.GetRequiredService<AccountCodeService>()
            .RedeemInviteAsync(invite.Value!.Code, "kid", "a-long-enough-password", address: null, Ct);

        Assert.NotNull(redeemed.UserId);
        await using var context = await running.ContextAsync();
        Assert.Equal(12, (await context.Users.SingleAsync(u => u.Id == redeemed.UserId, Ct)).MaxAge);
        Assert.Equal([library.Id], await context.UserLibraryAccess.Where(a => a.UserId == redeemed.UserId).Select(a => a.LibraryId).ToListAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Visible_items_follow_library_access_removal_and_deletion(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var movies = await running.CreateAsync("Movies", running.Folder("movies"));
        var kids = await running.CreateAsync("Kids", running.Folder("kids"));
        var user = await running.AddUserAsync();
        var now = DateTimeOffset.UtcNow;
        Item NewItem(Guid library, string title, DateTimeOffset? removedAt = null) =>
            new() { LibraryId = library, Kind = VideoKinds.Movie, Title = title, SortTitle = title, AddedAt = now, UpdatedAt = now, RemovedAt = removedAt };
        var film = NewItem(movies.Id, "Film");
        var gone = NewItem(movies.Id, "Gone", now);
        var cartoon = NewItem(kids.Id, "Cartoon");
        await using (var context = await running.ContextAsync())
        {
            context.Items.AddRange(film, gone, cartoon);
            context.UserLibraryAccess.Add(new UserLibraryAccess { UserId = user, LibraryId = movies.Id });
            await context.SaveChangesAsync(Ct);
        }
        var cache = running.Host.Services.GetRequiredService<IItemVisibilityCache>();

        async Task<List<string>> VisibleAsync(ItemViewer viewer)
        {
            await using var context = await running.ContextAsync();
            return await context.VisibleItemsFor(viewer).OrderBy(i => i.Title).Select(i => i.Title).ToListAsync(Ct);
        }

        var viewer = (await cache.GetViewerAsync(user, Ct))!;
        Assert.Equal(["Film"], await VisibleAsync(viewer));
        Assert.Equal(["Cartoon", "Film"], await VisibleAsync(ItemViewer.Admin(running.AdminId)));
        Assert.True(await cache.CanSeeItemAsync(user, film.Id, Ct));
        Assert.False(await cache.CanSeeItemAsync(user, gone.Id, Ct));
        Assert.False(await cache.CanSeeItemAsync(user, cartoon.Id, Ct));
        Assert.Null(await cache.GetViewerAsync(Guid.CreateVersion7(), Ct));

        // Zugriff per API: Der Cache verwirft die Sicht nach dem Commit, auch die synchrone Abfrage liest neu.
        Assert.Equal(HttpStatusCode.OK, (await running.SendAsync(HttpMethod.Put, $"/users/{user}/libraries", new { libraryIds = new[] { movies.Id, kids.Id } })).StatusCode);
        Assert.Equal(["Cartoon", "Film"], await VisibleAsync(cache.GetViewer(user)!));
        Assert.True(cache.GetViewer(user)!.CanSee(kids.Id, null));

        // Bibliothek im Löschen: ihre Items sieht niemand mehr, auch kein Admin.
        await using (var context = await running.ContextAsync())
            await context.Libraries.Where(l => l.Id == kids.Id).ExecuteUpdateAsync(u => u.SetProperty(l => l.DeletingAt, now), Ct);
        Assert.Equal(["Film"], await VisibleAsync(cache.GetViewer(user)!));
        Assert.Equal(["Film"], await VisibleAsync(ItemViewer.Admin(running.AdminId)));
    }

    [Fact]
    public async Task Rating_countries_come_from_the_age_rating_tables_and_admin_only()
    {
        await using var running = await StartAsync(DatabaseKind.Sqlite);
        var response = await running.SendAsync(HttpMethod.Get, "/libraries/rating-countries");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""[{"code":"DE"},{"code":"GB"},{"code":"US"}]""", JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("countries").GetRawText());
        Assert.Equal(HttpStatusCode.Forbidden, (await running.SendAsync(HttpMethod.Get, "/libraries/rating-countries", userId: Guid.CreateVersion7())).StatusCode);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Rating_country_needs_a_table_only_when_sent_and_changed(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var folder = running.Folder("movies");
        Assert.Equal(LibraryService.RatingCountryUnsupportedCode,
            await CodeAsync(await running.SendAsync(HttpMethod.Post, "/libraries", new { name = "x", type = "movies", folders = new[] { folder }, ratingCountry = "FR" })));
        // Ohne Land: Standard US, der eine Tabelle hat.
        var library = await running.CreateAsync("Movies", folder);
        Assert.Equal("US", library.RatingCountry);

        async Task<HttpResponseMessage> PutAsync(object body) => await running.SendAsync(HttpMethod.Put, $"/libraries/{library.Id}", body);
        Assert.Equal(LibraryService.RatingCountryUnsupportedCode, await CodeAsync(await PutAsync(new { name = "Movies", folders = new[] { folder }, ratingCountry = "IT" })));
        Assert.Equal(LibraryService.RatingCountryInvalidCode, await CodeAsync(await PutAsync(new { name = "Movies", folders = new[] { folder }, ratingCountry = "DEU" })));
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(new { name = "Movies", folders = new[] { folder }, ratingCountry = "gb" })).StatusCode);
        // Der Wechsel stellt einen metadata-refresh ein (D66 Punkt 4), der scan:{id} hält: abwarten.
        await using (var context = await running.ContextAsync())
        {
            var job = await context.Jobs.AsNoTracking().SingleAsync(j => j.Kind == JobKinds.MetadataRefresh && j.TargetId == library.Id, Ct);
            Assert.DoesNotContain("\"orderingChanged\":true", job.Parameters, StringComparison.Ordinal);
        }
        for (var wait = 0; wait < 300; wait++)
        {
            await using var context = await running.ContextAsync();
            if (!await context.Jobs.AnyAsync(j => j.State == JobState.Queued || j.State == JobState.Running, Ct))
                break;
            await Task.Delay(50, Ct);
        }

        // Ein schon gespeichertes Land ohne Tabelle (Altbestand) bleibt bearbeitbar, auch wenn es mitgesendet wird.
        await using (var context = await running.ContextAsync())
            await context.Libraries.Where(l => l.Id == library.Id).ExecuteUpdateAsync(s => s.SetProperty(l => l.RatingCountry, "FR"), Ct);
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(new { name = "Renamed", folders = new[] { folder } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(new { name = "Renamed", folders = new[] { folder }, ratingCountry = "FR" })).StatusCode);
        Assert.Equal(LibraryService.RatingCountryUnsupportedCode, await CodeAsync(await PutAsync(new { name = "Renamed", folders = new[] { folder }, ratingCountry = "IT" })));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Item_foreign_keys_follow_the_data_model(DatabaseKind kind)
    {
        await using var running = await StartAsync(kind);
        var library = await running.CreateAsync("Shows", running.Folder("shows"));
        var now = DateTimeOffset.UtcNow;
        Item NewItem(ItemKind k, Guid? parent) => new() { LibraryId = library.Id, ParentId = parent, Kind = k, Title = k.ToString(), SortTitle = k.ToString(), AddedAt = now, UpdatedAt = now };
        var show = NewItem(VideoKinds.Show, null);
        var season = NewItem(VideoKinds.Season, show.Id);
        var version = new MediaVersion { ItemId = season.Id };
        var file = new MediaFile { MediaVersionId = version.Id, Path = "/x/s01.mkv", MTime = now };
        var stream = new MediaStream { MediaFileId = file.Id, Index = 0, Type = MediaStreamType.Video };
        await using (var context = await running.ContextAsync())
        {
            context.AddRange(show, season, version, file, stream);
            context.ExternalIds.Add(new ExternalId { ItemId = season.Id, Provider = "tmdb", Value = "1" });
            context.ItemImages.Add(new ItemImage { ItemId = season.Id, Kind = ImageKind.Poster, Path = "p.jpg" });
            await context.SaveChangesAsync(Ct);
        }

        await using (var context = await running.ContextAsync())
        {
            // RESTRICT: Bibliothek mit Items und Eltern mit Kindern lassen sich nur über den Purger löschen (D53).
            await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => context.Libraries.Where(l => l.Id == library.Id).ExecuteDeleteAsync(Ct));
        }
        await using (var context = await running.ContextAsync())
        {
            await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => context.Items.Where(i => i.Id == show.Id).ExecuteDeleteAsync(Ct));
        }
        await using (var context = await running.ContextAsync())
        {
            // CASCADE: Bestandteile gehen mit dem Item.
            await context.Items.Where(i => i.Id == season.Id).ExecuteDeleteAsync(Ct);
            Assert.False(await context.MediaVersions.AnyAsync(Ct));
            Assert.False(await context.MediaFiles.AnyAsync(Ct));
            Assert.False(await context.MediaStreams.AnyAsync(Ct));
            Assert.False(await context.ExternalIds.AnyAsync(Ct));
            Assert.False(await context.ItemImages.AnyAsync(Ct));
        }
    }
}
