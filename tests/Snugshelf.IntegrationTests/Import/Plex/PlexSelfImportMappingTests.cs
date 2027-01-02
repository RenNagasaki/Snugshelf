using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Import;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Tests.Shared.Plex;

namespace Snugshelf.IntegrationTests.Import.Plex;

/// <summary>
/// The account map of a self-import (D155 (p)): an unmapped signed-in account is mapped to the signed-in user, so admin
/// runs import it for that user; a stored row is never changed, and a skip, another user or a server that does not list the
/// account refuses the job before it writes.
/// </summary>
public sealed class PlexSelfImportMappingTests(PostgresFixture postgres)
{
    private const string UserToken = "synthetic-self-map-token-31";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void SignedInOwner(PlexScenario scenario)
    {
        var s = scenario.Server;
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/pins" && r.Method == "POST"
            ? new PlexResponse(HttpStatusCode.Created, """{"id":5151,"code":"MAPS5151","expiresAt":"2099-01-01T00:00:00Z"}""") : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/pins/5151"
            ? new PlexResponse(HttpStatusCode.OK, $$"""{"id":5151,"code":"MAPS5151","authToken":"{{UserToken}}","expiresAt":"2099-01-01T00:00:00Z"}""") : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/user" && r.Token == UserToken
            ? new PlexResponse(HttpStatusCode.OK, """{"id":1,"uuid":"owner-uuid","title":"Besitzer"}""") : null);
        s.On(r => r.Host == PlexFakeServer.PlexTvHost && r.Path == "api/v2/resources" && r.Token == UserToken
            ? new PlexResponse(HttpStatusCode.OK, $$"""
                [{"name":"Wohnzimmer","clientIdentifier":"{{PlexScenario.MachineIdentifier}}","provides":"server","owned":true,"accessToken":"{{PlexScenario.OwnerToken}}"}]
                """) : null);
        s.On(r => r.Host == "discover.provider.plex.tv" && r.Path == "library/sections/watchlist/all" && r.Token == UserToken
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"totalSize":1,"Metadata":[{"ratingKey":"w-wish","type":"movie"}]}}""") : null);
        s.On(r => r.Host == "metadata.provider.plex.tv" && r.Path == "library/metadata/w-wish"
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"Metadata":[{"type":"movie","title":"Fernweh","year":2024,"Guid":[{"id":"tmdb://5502"}]}]}}""") : null);
    }

    private static async Task<(ItemHost Host, Guid SourceId)> StartAsync(DatabaseKind kind, PostgresFixture postgres, PlexScenario? plex = null)
    {
        var scenario = plex ?? new PlexScenario(realLibrary: true);
        SignedInOwner(scenario);
        var (host, source) = await PlexExitCriterionTests.StartAsync(kind, postgres, scenario, scenario.Server.CreateHandler);
        return (host, source.Id);
    }

    private static async Task SetMapAsync(ItemHost host, Guid sourceId, bool exists, Guid? userId)
    {
        await using var db = await host.ContextAsync();
        var map = await db.ImportAccountMaps.SingleAsync(m => m.ImportSourceId == sourceId && m.SourceAccountKey == PlexScenario.OwnerAccountKey, Ct);
        if (exists)
            map.UserId = userId;
        else
            db.ImportAccountMaps.Remove(map);
        await db.SaveChangesAsync(Ct);
    }

    private static async Task<List<(string Key, Guid? UserId)>> MapsAsync(ItemHost host, Guid sourceId)
    {
        await using var db = await host.ContextAsync();
        return (await db.ImportAccountMaps.AsNoTracking().Where(m => m.ImportSourceId == sourceId).ToListAsync(Ct))
            .Select(m => (m.SourceAccountKey, m.UserId)).ToList();
    }

    private static async Task<(JobState State, string? Error)> SelfImportAsync(ItemHost host, Guid userId, string[]? parts = null)
    {
        var pin = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/self-import/plex/pins", null, userId));
        var status = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Get, $"/self-import/plex/pins/{pin["pinId"]}", null, userId));
        var accepted = await host.ReadAsync<JsonObject>(await host.SendAsync(HttpMethod.Post, "/self-import/plex/jobs",
            new { session = (string)status["session"]!, parts = parts ?? ["watched"], machineIdentifier = PlexScenario.MachineIdentifier }, userId), HttpStatusCode.Accepted);
        var jobId = Guid.Parse((string)accepted["jobId"]!);
        var job = await host.WaitForJobAsync(jobId, JobState.Succeeded, JobState.Failed);
        return (job.State, job.Error);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_unmapped_account_is_mapped_to_the_signed_in_user_and_admin_runs_import_it_for_that_user(DatabaseKind kind)
    {
        var (host, sourceId) = await StartAsync(kind, postgres);
        await using var _ = host;
        await SetMapAsync(host, sourceId, exists: false, null);
        var user = await host.AddUserAsync();

        var job = await SelfImportAsync(host, user);

        Assert.Equal((JobState.Succeeded, (string?)null), job);
        Assert.Equal([(PlexScenario.OwnerAccountKey, (Guid?)user)], await MapsAsync(host, sourceId));
        var run = await PlexExitCriterionTests.RunAsync(host, sourceId);
        var reported = Assert.Single(run.Report!.Users);
        Assert.Equal((PlexScenario.OwnerAccountKey, user), (reported.SourceAccountKey, reported.UserId));
        Assert.True(reported.Imported + reported.Unchanged > 0, $"unchanged {reported.Unchanged}, imported {reported.Imported}");
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_mapping_to_the_same_user_stays_unchanged(DatabaseKind kind)
    {
        var (host, sourceId) = await StartAsync(kind, postgres);
        await using var _ = host;

        var same = await SelfImportAsync(host, host.AdminId);

        Assert.Equal((JobState.Succeeded, (string?)null), same);
        Assert.Equal([(PlexScenario.OwnerAccountKey, (Guid?)host.AdminId)], await MapsAsync(host, sourceId));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_skipped_account_is_refused_writes_nothing_and_stays_skipped(DatabaseKind kind)
    {
        var (host, sourceId) = await StartAsync(kind, postgres);
        await using var _ = host;
        await SetMapAsync(host, sourceId, exists: true, null);
        var user = await host.AddUserAsync();

        var job = await SelfImportAsync(host, user, ["watchlist", "watched", "ratings"]);

        Assert.Equal((JobState.Failed, PlexSeams.AccountSkipped), job);
        Assert.Equal([(PlexScenario.OwnerAccountKey, (Guid?)null)], await MapsAsync(host, sourceId));
        await using var db = await host.ContextAsync();
        Assert.False(await db.UserItemStates.AnyAsync(s => s.UserId == user, Ct));
        Assert.False(await db.WatchlistWishes.AnyAsync(w => w.UserId == user, Ct));
        Assert.False(await db.PlayEvents.AnyAsync(e => e.UserId == user, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_account_mapped_to_another_user_is_refused_and_stays_mapped(DatabaseKind kind)
    {
        var (host, sourceId) = await StartAsync(kind, postgres);
        await using var _ = host;
        var user = await host.AddUserAsync();

        var job = await SelfImportAsync(host, user);

        Assert.Equal((JobState.Failed, PlexSeams.AccountMappedElsewhere), job);
        Assert.Equal([(PlexScenario.OwnerAccountKey, (Guid?)host.AdminId)], await MapsAsync(host, sourceId));
        await using var db = await host.ContextAsync();
        Assert.False(await db.UserItemStates.AnyAsync(s => s.UserId == user, Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_account_the_server_does_not_list_is_refused_and_gets_no_mapping(DatabaseKind kind)
    {
        var scenario = new PlexScenario(realLibrary: true);
        var (host, sourceId) = await StartAsync(kind, postgres, scenario);
        await using var _ = host;
        await SetMapAsync(host, sourceId, exists: false, null);
        scenario.Server.On(r => r.Host == PlexFakeServer.Url.Host && r.Path == "accounts" && r.Token == PlexScenario.OwnerToken
            ? new PlexResponse(HttpStatusCode.OK, """{"MediaContainer":{"size":1,"Account":[{"id":1002,"name":"Friend"}]}}""") : null);
        var user = await host.AddUserAsync();

        var job = await SelfImportAsync(host, user, ["watched", "ratings"]);

        Assert.Equal((JobState.Failed, PlexSeams.AccountNotOnServer), job);
        Assert.Empty(await MapsAsync(host, sourceId));
        await using var db = await host.ContextAsync();
        Assert.False(await db.UserItemStates.AnyAsync(s => s.UserId == user, Ct));
        Assert.False(await db.PlayEvents.AnyAsync(e => e.UserId == user, Ct));
    }
}
