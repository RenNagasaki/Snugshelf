using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Security;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Settings;
using Snugshelf.Server.Users;

namespace Snugshelf.IntegrationTests.LiveTv;

/// <summary>
/// Admin fields of Live TV (LIVE_TV "Settings"): <c>liveTvCreators</c> and <c>liveTvDefaultPlayback</c> in
/// <c>/server-settings</c>, <c>canCreateChannels</c> in <c>PATCH /users/{id}</c> with its audit detail. Both providers.
/// </summary>
public sealed class LiveTvSettingsTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Server_settings_round_trip_the_live_tv_fields_and_keep_them_when_left_out(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);

        var initial = await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Get, "/server-settings"));
        Assert.Equal(("admins", "clientStitching"), (initial.LiveTvCreators, initial.LiveTvDefaultPlayback));

        var saved = await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings",
            new { metadataLanguage = "en-US", liveTvCreators = "adminsAndAllowed", liveTvDefaultPlayback = "liveHls" }));
        Assert.Equal(("adminsAndAllowed", "liveHls"), (saved.LiveTvCreators, saved.LiveTvDefaultPlayback));

        var kept = await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "de" }));
        Assert.Equal(("adminsAndAllowed", "liveHls"), (kept.LiveTvCreators, kept.LiveTvDefaultPlayback));

        var onlyOne = await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings",
            new { metadataLanguage = "de", liveTvCreators = "admins" }));
        Assert.Equal(("admins", "liveHls"), (onlyOne.LiveTvCreators, onlyOne.LiveTvDefaultPlayback));

        await using (var db = await host.ContextAsync())
        {
            var row = await db.ServerSettings.AsNoTracking().SingleAsync(Ct);
            Assert.Equal((LiveTvCreators.Admins, LiveTvPlayback.LiveHls), (row.LiveTvCreators, row.LiveTvDefaultPlayback));
        }
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Server_settings_reject_unknown_live_tv_texts_and_change_nothing(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);

        foreach (var invalid in new object[]
                 {
                     new { metadataLanguage = "en-US", liveTvCreators = "everyone" },
                     new { metadataLanguage = "en-US", liveTvCreators = "AdminsAndAllowed" },
                     new { metadataLanguage = "en-US", liveTvDefaultPlayback = "LiveHls" },
                     new { metadataLanguage = "en-US", liveTvDefaultPlayback = "" },
                 })
        {
            var response = await host.SendAsync(HttpMethod.Put, "/server-settings", invalid);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("request.invalid", await ItemHost.CodeAsync(response));
        }
        var unchanged = await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Get, "/server-settings"));
        Assert.Equal(("admins", "clientStitching", "en-US"), (unchanged.LiveTvCreators, unchanged.LiveTvDefaultPlayback, unchanged.MetadataLanguage));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Patching_can_create_channels_round_trips_and_audits_from_and_to(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();

        Assert.False((await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, $"/users/{user}"))).CanCreateChannels);
        var patched = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Patch, $"/users/{user}", new { canCreateChannels = true }));
        Assert.True(patched.CanCreateChannels);
        Assert.True((await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Get, $"/users/{user}"))).CanCreateChannels);

        // The same value again changes nothing and writes no second audit row; other fields leave the right alone.
        await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Patch, $"/users/{user}", new { canCreateChannels = true }));
        Assert.True((await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Patch, $"/users/{user}", new { maxStreams = 2 }))).CanCreateChannels);
        var revoked = await host.ReadAsync<UserView>(await host.SendAsync(HttpMethod.Patch, $"/users/{user}", new { canCreateChannels = false }));
        Assert.False(revoked.CanCreateChannels);

        await using var db = await host.ContextAsync();
        var details = (await db.SecurityAudits.AsNoTracking()
                .Where(a => a.Kind == SecurityAuditKind.UserRestrictionsChanged && a.UserId == user)
                .Select(a => new { a.At, a.Detail })
                .ToListAsync(Ct))
            .OrderBy(a => a.At)
            .Select(a => JsonNode.Parse(a.Detail)!.AsObject())
            .Where(d => d.ContainsKey("canCreateChannels"))
            .Select(d => (d["canCreateChannels"]!["from"]!.GetValue<bool>(), d["canCreateChannels"]!["to"]!.GetValue<bool>()))
            .ToList();
        Assert.Equal([(false, true), (true, false)], details);
        Assert.False((await db.Users.AsNoTracking().SingleAsync(u => u.Id == user, Ct)).CanCreateChannels);
    }
}
