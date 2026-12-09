using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Settings;

namespace Snugshelf.IntegrationTests.Appearance;

/// <summary>
/// App-wide backdrop (D151) on both providers: server switch in <c>/server-settings</c> and <c>/playback/presentation</c>,
/// own switch <c>ambientBackdrop</c> only in <c>/users/me</c>, defaults of the migration <c>AddAmbientBackdrop</c>.
/// </summary>
public sealed class AmbientBackdropTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement;
    }

    private static async Task<bool> AmbientBackdropAsync(HttpResponseMessage response) =>
        (await JsonAsync(response)).GetProperty("ambientBackdrop").GetBoolean();

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Server_switch_defaults_on_persists_and_stays_when_left_out(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();

        Assert.True((await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Get, "/server-settings"))).AmbientBackdropEnabled);
        Assert.Equal(new PresentationSettings(true, true, 50, true, true),
            await host.ReadAsync<PresentationSettings>(await host.SendAsync(HttpMethod.Get, "/playback/presentation", userId: user)));

        var saved = await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings",
            new { metadataLanguage = "en-US", ambientBackdropEnabled = false }));
        Assert.Equal((false, true), (saved.AmbientBackdropEnabled, saved.BackdropEnabled));
        Assert.Equal(new PresentationSettings(true, true, 50, true, false),
            await host.ReadAsync<PresentationSettings>(await host.SendAsync(HttpMethod.Get, "/playback/presentation", userId: user)));

        var kept = await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings",
            new { metadataLanguage = "de", backdropEnabled = false }));
        Assert.Equal((false, false, "de"), (kept.AmbientBackdropEnabled, kept.BackdropEnabled, kept.MetadataLanguage));
        Assert.False((await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Get, "/server-settings"))).AmbientBackdropEnabled);

        var on = await host.ReadAsync<ServerSettingsView>(await host.SendAsync(HttpMethod.Put, "/server-settings",
            new { metadataLanguage = "de", ambientBackdropEnabled = true }));
        Assert.Equal((true, false), (on.AmbientBackdropEnabled, on.BackdropEnabled));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Non_admin_may_not_change_the_server_switch(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();

        var response = await host.SendAsync(HttpMethod.Put, "/server-settings", new { metadataLanguage = "en-US", ambientBackdropEnabled = false }, userId: user);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.True((await host.ReadAsync<PresentationSettings>(await host.SendAsync(HttpMethod.Get, "/playback/presentation", userId: user))).AmbientBackdropEnabled);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Own_switch_is_per_user_and_stays_when_left_out(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var (anna, ben) = (await host.AddUserAsync(), await host.AddUserAsync());

        Assert.True(await AmbientBackdropAsync(await host.SendAsync(HttpMethod.Get, "/users/me", userId: anna)));
        Assert.False(await AmbientBackdropAsync(await host.SendAsync(HttpMethod.Put, "/users/me", new { ambientBackdrop = false }, userId: anna)));
        Assert.False(await AmbientBackdropAsync(await host.SendAsync(HttpMethod.Get, "/users/me", userId: anna)));
        Assert.True(await AmbientBackdropAsync(await host.SendAsync(HttpMethod.Get, "/users/me", userId: ben)));
        await using (var context = await host.ContextAsync())
        {
            var stored = await context.Users.AsNoTracking().Where(u => u.Id == anna || u.Id == ben).ToDictionaryAsync(u => u.Id, u => u.AmbientBackdropOff, Ct);
            Assert.Equal((true, false), (stored[anna], stored[ben]));
        }

        var keptByPrefs = await JsonAsync(await host.SendAsync(HttpMethod.Put, "/users/me", new { playbackPrefs = new { }, themeMusic = false }, userId: anna));
        Assert.Equal((false, false), (keptByPrefs.GetProperty("ambientBackdrop").GetBoolean(), keptByPrefs.GetProperty("themeMusic").GetBoolean()));

        var on = await JsonAsync(await host.SendAsync(HttpMethod.Put, "/users/me", new { ambientBackdrop = true }, userId: anna));
        Assert.Equal((true, false), (on.GetProperty("ambientBackdrop").GetBoolean(), on.GetProperty("themeMusic").GetBoolean()));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Admin_user_views_do_not_carry_the_own_switch(DatabaseKind kind)
    {
        await using var host = await ItemHost.StartAsync(kind, postgres);
        var user = await host.AddUserAsync();
        Assert.False(await AmbientBackdropAsync(await host.SendAsync(HttpMethod.Put, "/users/me", new { ambientBackdrop = false }, userId: user)));

        var single = await JsonAsync(await host.SendAsync(HttpMethod.Get, $"/users/{user}"));
        var listed = (await JsonAsync(await host.SendAsync(HttpMethod.Get, "/users"))).EnumerateArray()
            .Single(u => u.GetProperty("id").GetGuid() == user);

        Assert.Equal(JsonValueKind.Null, single.GetProperty("ambientBackdrop").ValueKind);
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("ambientBackdrop").ValueKind);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Migration_switches_the_backdrop_on_for_an_existing_database(DatabaseKind kind)
    {
        using var database = await TestDatabase.CreateEmptyAsync(kind, postgres, Ct);
        var contexts = database.CreateContexts();

        await using (var db = contexts.CreateDbContext())
        {
            var migrations = db.Database.GetMigrations().ToList();
            var before = migrations[migrations.FindIndex(m => m.EndsWith("_AddAmbientBackdrop", StringComparison.Ordinal)) - 1];
            Assert.EndsWith("_AddUserSidebarOrder", before, StringComparison.Ordinal);
            await db.GetService<IMigrator>().MigrateAsync(before, cancellationToken: Ct);
            await db.GetService<IMigrator>().MigrateAsync(cancellationToken: Ct);
        }

        await using var check = contexts.CreateDbContext();
        Assert.True((await check.ServerSettings.AsNoTracking().SingleAsync(s => s.Id == ServerSettings.SingletonId, Ct)).AmbientBackdropEnabled);
        Assert.False((await check.Users.AsNoTracking().SingleAsync(u => u.Id == SystemUsers.DeletedId, Ct)).AmbientBackdropOff);
    }
}
