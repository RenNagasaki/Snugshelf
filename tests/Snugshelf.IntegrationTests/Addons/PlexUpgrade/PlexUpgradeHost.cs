using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.IntegrationTests.Addons.VideoUpgrade;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Import.Plex;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Tests.Shared.FirstParty;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.IntegrationTests.Addons.PlexUpgrade;

/// <summary>
/// One database and one fake Plex, started by a row of images: the new one with the real package of <c>snugshelf.plex</c>,
/// or one whose bundle lacks it, which is the new code without the package and also stands for the previous image. Every
/// start is an hour after the last one and its clock stands, so no schedule fires by itself; scans and metadata refreshes
/// do nothing.
/// </summary>
internal sealed class PlexUpgradeHost : IDisposable
{
    private const string Password = "correct horse";

    private static readonly TestFirstPartyBundle WithoutPlex = new(TestFirstPartyBundle.FoldersWithout(AddonFixtures.PlexId));

    private DateTimeOffset _now = OldPlexData.SeededAt;

    private PlexUpgradeHost(TestDatabase db)
    {
        Db = db;
        PlexSelfImportTests.SignedInUser(Plex);
        PlexSelfImportTests.Playlist(Plex, PlaylistEntries);
        var s = Plex.Server;
        s.On(r => r.Host == "discover.provider.plex.tv" && r.Token == PlexScenario.OwnerToken
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"totalSize":1,"Metadata":[{"ratingKey":"w-wish","type":"movie"}]}}""") : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/user" && r.Token == PlexScenario.OwnerToken
            ? new PlexResponse(HttpStatusCode.OK, """{"id":1,"uuid":"owner-uuid","title":"Besitzer"}""") : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/friends" ? new PlexResponse(HttpStatusCode.OK, "[]") : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/home/users"
            ? new PlexResponse(HttpStatusCode.OK, """<MediaContainer><User id="1001" uuid="home-uuid" title="Heim"/></MediaContainer>""", "application/xml") : null);
        s.On(r => r.Host == "community.plex.tv"
            ? new PlexResponse(HttpStatusCode.OK, """{"errors":[{"message":"private"}],"data":{"user":null}}""") : null);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public TestDatabase Db { get; }

    public PlexScenario Plex { get; } = new();

    /// <summary>The GUIDs of the owner's playlist, read at every request.</summary>
    public List<string> PlaylistEntries { get; } = ["plex://synthetic/885", "plex://synthetic/304"];

    /// <summary>A database the previous image has run on, filled with <see cref="OldPlexData"/>.</summary>
    public static async Task<PlexUpgradeHost> CreateOldAsync(DatabaseKind kind, PostgresFixture postgres)
    {
        var host = new PlexUpgradeHost(await TestDatabase.CreateAsync(kind, postgres, Ct));
        await host.StartWithoutPackageAsync(async old =>
        {
            await OldPlexData.SeedAsync(old);
            return 0;
        });
        Assert.Empty(host.Plex.Server.Requests);
        return host;
    }

    /// <summary>The new image; without <paramref name="importRuns"/> the queued import jobs end without doing anything.</summary>
    public Task<T> StartNewAsync<T>(Func<ItemHost, Task<T>> read, bool importRuns = true) =>
        StartAsync(TestFirstPartyBundle.Default, read, importRuns ? null : s => s.AddSingleton<IJobHandler>(new Cleanup.ArrDelete.NoJob(JobKinds.ImportRun)));

    public Task StartNewAsync(bool importRuns = true) => StartNewAsync(_ => Task.FromResult(0), importRuns);

    public Task<T> StartWithoutPackageAsync<T>(Func<ItemHost, Task<T>> read) => StartAsync(WithoutPlex, read, null);

    public Task StartWithoutPackageAsync() => StartWithoutPackageAsync(_ => Task.FromResult(0));

    private async Task<T> StartAsync<T>(TestFirstPartyBundle bundle, Func<ItemHost, Task<T>> read, Action<IServiceCollection>? services)
    {
        _now = _now.AddHours(1);
        var host = await AddonFixtures.StartAsync(Db, s =>
        {
            s.UseFirstPartyBundle(bundle);
            PlexSeams.Use(s, Plex.Server.CreateHandler);
            s.AddSingleton<TimeProvider>(new FakeTimeProvider(_now));
            s.AddSingleton<IJobHandler>(new Cleanup.ArrDelete.NoJob(JobKinds.Scan));
            s.AddSingleton<IJobHandler>(new Cleanup.ArrDelete.NoJob(JobKinds.MetadataRefresh));
            services?.Invoke(s);
        }, ("Library:FileWatcher", "false"));
        try
        {
            await host.WaitForIdleAsync(JobKinds.ImportRun);
            return await read(host);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    /// <summary>One more play of a film the previous image already imported.</summary>
    public void PlayAgain(string ratingKey, long historyId, long viewedAt) => Plex.ExtraHistory.Add(new JsonObject
    {
        ["historyKey"] = $"/status/sessions/history/{historyId}", ["ratingKey"] = ratingKey, ["librarySectionID"] = "1", ["type"] = "movie",
        ["viewedAt"] = viewedAt, ["accountID"] = 1,
    });

    public Task<DatabaseRows> RowsAsync() => DatabaseRows.ReadAsync(Db);

    public async Task<T> ReadAsync<T>(Func<Data.SnugshelfDbContext, Task<T>> read)
    {
        await using var context = Db.CreateContexts().CreateDbContext();
        return await read(context);
    }

    public Task SetColumnAsync(string? identifier) => ReadAsync(async db =>
    {
        Assert.Equal(1, await db.ServerSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.PlexClientIdentifier, identifier), Ct));
        return 0;
    });

    public Task<string?> ColumnAsync() => ReadAsync(db => db.ServerSettings.AsNoTracking().Select(s => s.PlexClientIdentifier).SingleAsync(Ct));

    /// <summary>The addon row as <c>status schema reason</c>, <c>no row</c> without one.</summary>
    public Task<string> AddonAsync() => ReadAsync(async db =>
        await db.AddonStates.AsNoTracking().SingleOrDefaultAsync(a => a.AddonId == AddonFixtures.PlexId, Ct) is { } row
            ? $"{row.Status} {row.StoreSchemaVersion} {row.Reason}".TrimEnd()
            : "no row");

    /// <summary>Every store row of the addon as <c>scope key=json</c>.</summary>
    public Task<List<string>> StoreAsync() => ReadAsync(async db =>
        (await db.AddonData.AsNoTracking().Where(d => d.AddonId == AddonFixtures.PlexId).ToListAsync(Ct))
            .Select(d => $"{d.Scope} {d.Key}={d.Value}").Order(StringComparer.Ordinal).ToList());

    public static string StoredIdentifier(string identifier) => $"Global client-identifier=\"{identifier}\"";

    /// <summary>The client identifiers sent since the last call, each once: <c>user</c> with a PIN or the token of the signed-in user, <c>server</c> with every other request.</summary>
    public IReadOnlyList<string> TakeIdentifiers()
    {
        var requests = Plex.Server.Requests.ToList();
        Plex.Server.Requests.Clear();
        return
        [
            .. requests.Select(r => (r.Path.StartsWith("api/v2/pins", StringComparison.Ordinal) || r.Token == PlexSelfImportTests.UserToken ? "user " : "server ")
                + r.ClientIdentifier).Distinct().Order(StringComparer.Ordinal),
        ];
    }

    /// <summary>"Delete data" of the addon as an admin confirms it.</summary>
    public static async Task<HttpResponseMessage> DeleteDataAsync(ItemHost host)
    {
        await using (var context = await host.ContextAsync())
        {
            var hash = host.Host.Services.GetRequiredService<IPasswordHasher>().Hash(Password);
            await context.Users.Where(u => u.Id == host.AdminId).ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordHash, hash), Ct);
        }
        return await host.SendAsync(HttpMethod.Post, $"/addons/{AddonFixtures.PlexId}/delete-data", new { password = Password });
    }

    public void Dispose() => Db.Dispose();
}
