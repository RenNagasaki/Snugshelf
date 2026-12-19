using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Browse;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Metadata.Items;
using Snugshelf.Server.Api;
using static Snugshelf.IntegrationTests.Backup.BackupTestSupport;

namespace Snugshelf.IntegrationTests.Sync;

/// <summary>
/// Reset signal (D157 (4), work package criteria 3 and 4) on both providers: a change of the caller's visibility inputs or a
/// restore answers 410 <c>sync.reset_required</c> exactly for walks started before it; a walk started after it is accepted.
/// </summary>
public sealed class SyncResetTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Each_change_of_the_visibility_inputs_resets_walks_started_before_it_only(DatabaseKind kind)
    {
        await using var rig = await SyncRig.StartAsync(kind, postgres);
        var host = rig.Host;
        var movies = await host.CreateLibraryAsync("Movies", LibraryTypeNames.Movies, host.Folder("movies"));
        var shows = await host.CreateLibraryAsync("Shows", LibraryTypeNames.Shows, host.Folder("shows"));
        var show = (await BrowseSeed.AddAsync(host, shows.Id, new SeedItem("Show", VideoKinds.Show)))[0];
        await BrowseSeed.AddAsync(host, movies.Id, new SeedItem("Movie", AgeRating: 6));
        var anna = await BrowseSeed.UserAsync(host, movies.Id, shows.Id);
        rig.Time.Advance(TimeSpan.FromMinutes(2));

        var changes = new (string Name, Func<Task<HttpResponseMessage>> Apply)[]
        {
            ("library access", () => host.SendAsync(HttpMethod.Put, $"/users/{anna}/libraries", new { libraryIds = new[] { movies.Id } })),
            ("maxAge", () => host.SendAsync(HttpMethod.Patch, $"/users/{anna}", new { maxAge = 12 })),
            ("unratedPolicy", () => host.SendAsync(HttpMethod.Patch, $"/users/{anna}", new { unratedPolicy = "show" })),
            ("role", () => host.SendAsync(HttpMethod.Patch, $"/users/{anna}", new { role = "admin" })),
        };
        foreach (var (name, apply) in changes)
        {
            var before = await rig.SyncPointAsync(anna);
            rig.Time.Advance(TimeSpan.FromSeconds(30));
            Assert.True((await apply()).StatusCode == HttpStatusCode.OK, name);

            var reset = await rig.ItemsAsync(anna, before);
            Assert.Equal((HttpStatusCode.Gone, ItemService.SyncResetRequiredCode), (reset.Status, reset.Code));
            Assert.Equal((HttpStatusCode.Gone, ItemService.SyncResetRequiredCode),
                await StatusAsync(rig.ChildrenAsync(show.Id, anna, before)));
            Assert.Equal(HttpStatusCode.OK, (await rig.ItemsAsync(anna, null)).Status);

            rig.Time.Advance(TimeSpan.FromSeconds(1));
            var after = await rig.SyncPointAsync(anna);
            Assert.Equal(HttpStatusCode.OK, (await rig.ItemsAsync(anna, after)).Status);
            rig.Time.Advance(TimeSpan.FromMinutes(1));
        }

        // A change of something that does not decide visibility keeps the sync point valid.
        var kept = await rig.SyncPointAsync(anna);
        rig.Time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(HttpStatusCode.OK, (await host.SendAsync(HttpMethod.Patch, $"/users/{anna}", new { maxStreams = 2 })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await rig.ItemsAsync(anna, kept)).Status);
        await using var check = await host.ContextAsync();
        Assert.Equal(SyncRig.Start + TimeSpan.FromMinutes(2) + 3 * TimeSpan.FromSeconds(91) + TimeSpan.FromSeconds(30),
            (await check.Users.AsNoTracking().SingleAsync(u => u.Id == anna, Ct)).AccessChangedAt);
    }

    private static async Task<(HttpStatusCode, string?)> StatusAsync(Task<SyncAnswer> answer) => ((await answer).Status, (await answer).Code);

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_restore_resets_every_older_sync_point_and_a_walk_after_it_is_accepted(DatabaseKind kind)
    {
        using var db = await TestDatabase.CreateAsync(kind, postgres, Ct);
        DateTimeOffset before;
        await using (var host = await StartOkAsync(db, AdminSetup))
        {
            using var client = host.CreateClient();
            before = await SyncPointAsync(client, await SignInAsync(client));
        }
        var archive = await BackupAsync(db);
        await RestoreOkAsync(db, archive);

        await using (var host = await StartOkAsync(db))
        {
            using var client = host.CreateClient();
            var token = await SignInAsync(client);
            using var reset = await GetAsync(client, token, "/items?updatedSince=" + Uri.EscapeDataString(SyncRig.Format(before)));
            Assert.Equal(HttpStatusCode.Gone, reset.StatusCode);
            Assert.Equal(ItemService.SyncResetRequiredCode,
                JsonDocument.Parse(await reset.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("code").GetString());

            var after = await SyncPointAsync(client, token);
            using var accepted = await GetAsync(client, token, "/items?updatedSince=" + Uri.EscapeDataString(SyncRig.Format(after)));
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        }

        await using var context = db.CreateContexts().CreateDbContext();
        var audit = await context.SecurityAudits.AsNoTracking().SingleAsync(a => a.Kind == SecurityAuditKind.DatabaseRestored, Ct);
        var users = await context.Users.CountAsync(Ct);
        Assert.Equal(2, users);
        Assert.Equal(users, (int)JsonNode.Parse(audit.Detail)!["syncResetUsers"]!);
        Assert.All(await context.Users.AsNoTracking().Select(u => u.AccessChangedAt).ToListAsync(Ct), at => Assert.Equal(audit.At, at));
    }

    private static async Task<string> SignInAsync(HttpClient client)
    {
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { username = "root", password = "correct horse" }, Ct);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return JsonDocument.Parse(await login.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("accessToken").GetString()!;
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string token, string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1" + url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request, Ct);
    }

    private static async Task<DateTimeOffset> SyncPointAsync(HttpClient client, string token)
    {
        using var response = await GetAsync(client, token, "/items");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return DateTimeOffset.Parse(response.Headers.GetValues(ItemEndpoints.SyncPointHeader).Single(), System.Globalization.CultureInfo.InvariantCulture);
    }
}
