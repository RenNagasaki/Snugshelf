using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// Editor reads of M6 wave 0e (work package Scope 5): <c>GET /livetv/options</c> (profiles, default time zone, create
/// right) and the editor user directory <c>GET /livetv/users</c> (access rule, content, order, shape, no-store). Both
/// providers.
/// </summary>
public sealed class LiveTvOptionsApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static LiveTvSettings Settings(LiveTvApiRig rig) => rig.Service<SnugshelfSettings>().LiveTv;

    private static async Task<LiveTvOptionsView> OptionsAsync(LiveTvApiRig rig, Guid? userId = null) =>
        await rig.ReadAsync<LiveTvOptionsView>(await rig.SendAsync(HttpMethod.Get, "/livetv/options", userId: userId));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Options_list_the_configured_profiles_in_order_with_every_field(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        Settings(rig).Profiles =
        [
            new() { Key = "sd", Width = 640, Height = 360, Fps = 25, VideoBitrate = 1_000_000 },
            new() { Key = "hd", Width = 1280, Height = 720, Fps = 50, VideoBitrate = 4_000_000 },
        ];

        var options = await OptionsAsync(rig);

        Assert.Equal([new LiveTvProfileView("sd", 640, 360, 25, 1_000_000), new LiveTvProfileView("hd", 1280, 720, 50, 4_000_000)], options.Profiles);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Default_time_zone_is_the_setting_or_the_zone_a_channel_without_one_gets(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);

        Settings(rig).DefaultTimeZone = "Europe/Berlin";
        var configured = (await OptionsAsync(rig)).DefaultTimeZone;
        Settings(rig).DefaultTimeZone = null;
        var unset = (await OptionsAsync(rig)).DefaultTimeZone;
        var storedUnset = await StoredZoneAsync(rig, "Unset");
        Settings(rig).DefaultTimeZone = "   ";
        var blank = (await OptionsAsync(rig)).DefaultTimeZone;
        var storedBlank = await StoredZoneAsync(rig, "Blank");

        Assert.Equal("Europe/Berlin", configured);
        Assert.Equal(storedUnset, unset);
        Assert.Equal(storedBlank, blank);
        Assert.False(string.IsNullOrWhiteSpace(unset));
    }

    private static async Task<string> StoredZoneAsync(LiveTvApiRig rig, string name)
    {
        var created = await rig.ReadAsync<ChannelView>(
            await rig.SendAsync(HttpMethod.Post, "/channels", LiveTvApiRig.CreateBody(name, timeZone: null)), HttpStatusCode.Created);
        return (await rig.ChannelAsync(created.Id)).TimeZone;
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Can_create_channels_follows_the_creators_setting_and_the_user_flag(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var flagged = await rig.UserAsync(canCreate: true);
        var plain = await rig.UserAsync();

        var adminUnderAdmins = (await OptionsAsync(rig)).CanCreateChannels;
        var flaggedUnderAdmins = (await OptionsAsync(rig, flagged)).CanCreateChannels;
        await rig.SetCreatorsAsync(LiveTvCreators.AdminsAndAllowed);
        var flaggedUnderAllowed = (await OptionsAsync(rig, flagged)).CanCreateChannels;
        var plainUnderAllowed = (await OptionsAsync(rig, plain)).CanCreateChannels;

        Assert.Equal([true, false, true, false], new[] { adminUnderAdmins, flaggedUnderAdmins, flaggedUnderAllowed, plainUnderAllowed });
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task User_directory_is_open_to_admins_creators_and_channel_owners_only(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        await rig.SetCreatorsAsync(LiveTvCreators.AdminsAndAllowed);
        var creator = await rig.UserAsync(canCreate: true);
        var revokedOwner = await rig.UserAsync(canCreate: true);
        var guestCreator = await rig.UserAsync(canCreate: true, guest: true);
        var plain = await rig.UserAsync();
        await rig.CreateChannelAsync("Owned", userId: revokedOwner);
        await using (var lease = await rig.ContextAsync())
            await lease.Db.Users.Where(u => u.Id == revokedOwner).ExecuteUpdateAsync(u => u.SetProperty(x => x.CanCreateChannels, false), Ct);

        var statuses = new List<HttpStatusCode>();
        foreach (var user in new Guid?[] { null, creator, revokedOwner, guestCreator })
            statuses.Add((await rig.SendAsync(HttpMethod.Get, "/livetv/users", userId: user)).StatusCode);
        var refused = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, "/livetv/users", userId: plain));

        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK], statuses);
        Assert.Equal((HttpStatusCode.Forbidden, LiveTvErrors.EditForbidden, (string?)null), refused);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task User_directory_lists_active_users_by_name_key_with_id_and_name_only_and_no_store(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        await rig.SetCreatorsAsync(LiveTvCreators.AdminsAndAllowed);
        // The host seeds the admin with a NameKey that is not normalized; the providers would order it differently.
        await using (var lease = await rig.ContextAsync())
        {
            await lease.Db.Users.Where(u => u.Id == rig.AdminId)
                .ExecuteUpdateAsync(u => u.SetProperty(x => x.NameKey, User.NormalizeName("admin")), Ct);
        }
        var carl = await rig.UserAsync(name: "carl");
        var bert = await rig.UserAsync(canCreate: true, name: "Bert");
        var anna = await rig.UserAsync(name: "anna");
        var guest = await rig.UserAsync(guest: true, name: "dora");
        var disabled = await rig.UserAsync(disabled: true, name: "berta");

        var adminResponse = await rig.SendAsync(HttpMethod.Get, "/livetv/users");
        var adminText = await adminResponse.Content.ReadAsStringAsync(Ct);
        var creatorText = await (await rig.SendAsync(HttpMethod.Get, "/livetv/users", userId: bert)).Content.ReadAsStringAsync(Ct);

        Assert.Equal(HttpStatusCode.OK, adminResponse.StatusCode);
        Assert.Equal("private, no-store", adminResponse.Headers.NonValidated["Cache-Control"].ToString());
        var entries = JsonDocument.Parse(adminText).RootElement.EnumerateArray().ToList();
        Assert.All(entries, e => Assert.Equal(new[] { "id", "name" }, e.EnumerateObject().Select(p => p.Name)));
        Assert.Equal(
            new[] { (rig.AdminId, "admin"), (anna, "anna"), (bert, "Bert"), (carl, "carl"), (guest, "dora") },
            entries.Select(e => (e.GetProperty("id").GetGuid(), e.GetProperty("name").GetString()!)));
        Assert.DoesNotContain(entries, e => e.GetProperty("id").GetGuid() == disabled || e.GetProperty("id").GetGuid() == SystemUsers.DeletedId);
        await using (var lease = await rig.ContextAsync())
            Assert.True(await lease.Db.Users.AnyAsync(u => u.Id == SystemUsers.DeletedId && u.IsSystem, Ct));
        Assert.Equal(adminText, creatorText);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Both_routes_answer_401_without_sign_in(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);

        var options = await rig.Host.Client.GetAsync("/api/v1/livetv/options", Ct);
        var users = await rig.Host.Client.GetAsync("/api/v1/livetv/users", Ct);

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized], new[] { options.StatusCode, users.StatusCode });
    }
}
