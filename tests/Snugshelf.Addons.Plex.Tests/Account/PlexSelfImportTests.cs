using System.Net;
using System.Text.Json.Nodes;
using Snugshelf.Addons.Abstractions.Imports;
using Snugshelf.Tests.Shared.Plex;
using static Snugshelf.Addons.Plex.Tests.AccountFixture;

namespace Snugshelf.Addons.Plex.Tests;

public sealed class PlexSelfImportTests
{
    private const string PinPath = "api/v2/pins";

    private static readonly ImportConnection UserConnection = new(PlexFakeServer.Url, UserToken);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AccountFixture Plex()
    {
        var plex = new AccountFixture();
        plex.Server.On(r => r.Method == "POST" && r.Path == PinPath
            ? new PlexResponse(HttpStatusCode.Created, """{"id":4242,"code":"AB&D1234","expiresAt":"2027-01-01T00:00:00Z"}""") : null);
        return plex;
    }

    private static async Task<ImportFailureReason?> ReasonAsync(Func<Task> call) =>
        (await Assert.ThrowsAsync<ImportSourceUnavailableException>(call)).Reason;

    [Fact]
    public async Task A_pin_carries_the_stored_client_identifier_in_header_and_sign_in_url()
    {
        var plex = Plex();

        var pin = await plex.SelfImport.CreatePinAsync(Ct);

        var clientId = plex.Plex.Store["client-identifier"]!.Value.GetString()!;
        Assert.Equal(("4242", "AB&D1234", new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero)), (pin.PinId, pin.Code, pin.ExpiresAt));
        Assert.Equal($"https://app.plex.tv/auth#?clientID={clientId}&code=AB%26D1234&context%5Bdevice%5D%5Bproduct%5D=Snugshelf", pin.AuthUrl.AbsoluteUri);
        Assert.Equal(["POST plex.tv/api/v2/pins?strong=true"], plex.Calls);
        var request = Assert.Single(plex.Server.Requests);
        Assert.Equal((clientId, null, null), (request.ClientIdentifier, request.Token, request.Body));
    }

    [Fact]
    public async Task A_pin_without_an_end_ends_after_15_minutes()
    {
        var plex = new AccountFixture().Answer("plex.tv", PinPath, """{"id":"p","code":"c"}""");

        Assert.Equal(plex.Clock.GetUtcNow().AddMinutes(15), (await plex.SelfImport.CreatePinAsync(Ct)).ExpiresAt);
    }

    [Fact]
    public async Task Two_first_sign_ins_at_once_use_the_same_client_identifier()
    {
        var plex = Plex();
        var bothRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readers = 0;
        plex.Plex.Store.AfterRead = () =>
        {
            if (Interlocked.Increment(ref readers) == 2)
                bothRead.SetResult();
            return bothRead.Task;
        };

        var pins = await Task.WhenAll(plex.SelfImport.CreatePinAsync(Ct), plex.SelfImport.CreatePinAsync(Ct));

        var clientId = plex.Plex.Store["client-identifier"]!.Value.GetString();
        Assert.Equal([clientId, clientId], plex.Server.Requests.Select(r => r.ClientIdentifier));
        Assert.Equal(pins[0].AuthUrl, pins[1].AuthUrl);
        Assert.Equal(1, plex.Plex.Store.Writes);
    }

    [Theory]
    [InlineData("""{"authToken":"synthetic-user-token-0002","expiresAt":"2020-01-01T00:00:00Z"}""", HttpStatusCode.OK, UserToken, false)]
    [InlineData("""{"authToken":null,"expiresAt":"2026-12-30T12:00:01Z"}""", HttpStatusCode.OK, null, false)]
    [InlineData("""{"authToken":"","expiresAt":"2026-12-30T12:00:00Z"}""", HttpStatusCode.OK, null, true)]
    [InlineData("""{"authToken":null}""", HttpStatusCode.OK, null, false)]
    [InlineData("", HttpStatusCode.NotFound, null, true)]
    public async Task A_pin_is_confirmed_pending_or_expired(string body, HttpStatusCode status, string? token, bool expired)
    {
        var plex = new AccountFixture().Answer("plex.tv", PinPath + "/4242", body, status);

        Assert.Equal(new ImportPinCheck(token, expired), await plex.SelfImport.CheckPinAsync("4242", Ct));
        Assert.Equal(["GET plex.tv/api/v2/pins/4242"], plex.Calls);
    }

    [Theory]
    [InlineData("""{"id":1,"code":""}""")]
    [InlineData("""{"id":1,"code":"a\u0000"}""")]
    [InlineData("[]")]
    [InlineData("<html>")]
    public async Task An_answer_without_a_usable_pin_is_a_bad_response(string body)
    {
        var plex = new AccountFixture().Answer("plex.tv", PinPath, body);

        Assert.Equal(ImportFailureReason.BadResponse, await ReasonAsync(() => plex.SelfImport.CreatePinAsync(Ct)));
    }

    [Fact]
    public async Task A_token_the_host_cannot_keep_is_a_bad_response_that_does_not_name_it()
    {
        var plex = new AccountFixture().Answer("plex.tv", PinPath + "/4242", """{"authToken":"synthetic\u0007token"}""");

        var error = await Assert.ThrowsAsync<ImportSourceUnavailableException>(() => plex.SelfImport.CheckPinAsync("4242", Ct));

        Assert.Equal(ImportFailureReason.BadResponse, error.Reason);
        Assert.DoesNotContain("synthetic", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"id":77,"title":"Ada","username":"ada"}""", "Ada")]
    [InlineData("""{"id":77,"username":"a\nda"}""", "ada")]
    [InlineData("""{"id":77}""", "77")]
    public async Task The_identity_is_the_plex_tv_account(string body, string name)
    {
        var plex = new AccountFixture().Answer("plex.tv", "api/v2/user", body);

        Assert.Equal(new ImportIdentity("77", name), await plex.SelfImport.GetIdentityAsync(UserToken, Ct));
        Assert.Equal(UserToken, Assert.Single(plex.Server.Requests).Token);
    }

    [Fact]
    public async Task An_identity_without_a_usable_id_is_a_bad_response()
    {
        var plex = new AccountFixture().Answer("plex.tv", "api/v2/user", $$"""{"id":"{{new string('7', 201)}}","title":"Ada"}""");

        Assert.Equal(ImportFailureReason.BadResponse, await ReasonAsync(() => plex.SelfImport.GetIdentityAsync(UserToken, Ct)));
    }

    [Fact]
    public async Task The_servers_are_the_resources_that_provide_one_with_a_usable_key()
    {
        var plex = new AccountFixture().Answer("plex.tv", "api/v2/resources", $$"""
            [{"name":"Home","clientIdentifier":"m-1","provides":"client, server","owned":true,"accessToken":"synthetic-a"},
             {"clientIdentifier":"m-2","provides":"server","owned":1,"accessToken":""},
             {"name":"Else\u0000where","clientIdentifier":"m-3","provides":"server","owned":1e99},
             {"name":"Phone","clientIdentifier":"phone","provides":"player","owned":true},
             {"name":"Long","clientIdentifier":"{{new string('m', 257)}}","provides":"server"},
             "text"]
            """);

        var servers = await plex.SelfImport.GetServersAsync(UserToken, Ct);

        Assert.Equal(
            [new ImportServer("m-1", "Home", true, "synthetic-a"), new ImportServer("m-2", "m-2", true, null), new ImportServer("m-3", "Elsewhere", false, null)],
            servers);
        Assert.Equal(["GET plex.tv/api/v2/resources?includeHttps=1"], plex.Calls);
    }

    [Fact]
    public void The_account_key_is_1_on_an_own_server_and_the_plex_tv_id_elsewhere()
    {
        var plex = new AccountFixture();
        var identity = new ImportIdentity("77", "Ada");

        Assert.Equal("1", plex.SelfImport.AccountKeyOn(identity, new ImportServer("m", "m", true, null)));
        Assert.Equal("77", plex.SelfImport.AccountKeyOn(identity, new ImportServer("m", "m", false, null)));
    }

    [Fact]
    public async Task The_own_watchlist_is_read_with_the_token_of_the_user_and_the_client_identifier_of_the_server()
    {
        var plex = new AccountFixture()
            .Answer(Discover, "library/sections/watchlist/all", """{"MediaContainer":{"Metadata":[{"ratingKey":"w","type":"movie","title":"Moor"}]}}""");

        var read = await plex.SelfImport.ReadOwnWatchlistAsync(UserToken, Ct);

        Assert.Equal("Moor", Assert.Single(read.Entries).Title);
        var clientId = plex.Plex.Store["client-identifier"]!.Value.GetString();
        Assert.Equal([(Discover, UserToken, clientId), (Metadata, UserToken, clientId)], plex.Server.Requests.Select(r => (r.Host, r.Token, r.ClientIdentifier)));
    }

    [Fact]
    public async Task Playlists_keep_the_order_of_their_entries_over_pages_and_leave_out_what_has_no_key()
    {
        var plex = new AccountFixture();
        var entries = new JsonArray([.. Enumerable.Range(0, 501).Select(i => (JsonNode)new JsonObject
        {
            ["librarySectionID"] = 2, ["guid"] = "plex://movie/" + i, ["ratingKey"] = i.ToString(System.Globalization.CultureInfo.InvariantCulture),
        })]);
        plex.Server.On("playlists", $$"""
            {"MediaContainer":{"Metadata":[
              {"ratingKey":"900","title":"Eve\u0000ning"},{"title":"no key"},{"ratingKey":"900","title":"again"},
              {"ratingKey":"{{new string('9', 39)}}","title":"long key"},{"ratingKey":"901"}]} }
            """);
        plex.Server.On("playlists/900/items", new JsonObject { ["MediaContainer"] = new JsonObject { ["Metadata"] = entries } }.ToJsonString());
        plex.Server.On("playlists/901/items", $$"""
            {"MediaContainer":{"Metadata":[{"librarySectionID":1,"guid":"local://5","ratingKey":"5"},{"guid":"plex://movie/x"},
              {"librarySectionID":1,"guid":"plex://{{new string('g', 512)}}","ratingKey":"6"}]} }
            """);

        var playlists = await plex.SelfImport.GetPlaylistsAsync(UserConnection, Ct);

        Assert.Equal([("900", "Evening"), ("901", "901")], playlists.Select(p => (p.Key, p.Title)));
        Assert.Equal(Enumerable.Range(0, 501).Select(i => $"2:plex://movie/{i}"), playlists[0].SourceItemKeys);
        Assert.Equal(["rk:5"], playlists[1].SourceItemKeys);
        Assert.Equal(["GET plex.test/playlists?playlistType=video", "GET plex.test/playlists/900/items", "GET plex.test/playlists/900/items", "GET plex.test/playlists/901/items"],
            plex.Calls);
        Assert.Equal([null, 0, 500, 0], plex.Server.Requests.Select(r => r.Start));
        Assert.All(plex.Server.Requests, r => Assert.Equal((UserToken, "snugshelf-import"), (r.Token, r.ClientIdentifier)));
    }

    [Fact]
    public async Task The_import_key_names_server_and_playlist_and_fits_for_the_longest_keys()
    {
        var longest = new string('9', 38);
        var plex = new AccountFixture();
        plex.Server.On("playlists", $$"""{"MediaContainer":{"Metadata":[{"ratingKey":"{{longest}}","title":"x"}]} }""");
        plex.Server.On($"playlists/{longest}/items", """{"MediaContainer":{}}""");

        var playlist = Assert.Single(await plex.SelfImport.GetPlaylistsAsync(UserConnection, Ct));

        Assert.Equal("plex:machine:" + longest, plex.SelfImport.PlaylistImportKey("machine", playlist));
        Assert.True(ImportRules.IsValidPlaylistImportKey(plex.SelfImport.PlaylistImportKey(new string('m', 256), playlist)));
    }

    [Theory]
    [InlineData("pin", 14)]
    [InlineData("check", 14)]
    [InlineData("identity", 14)]
    [InlineData("servers", 14)]
    [InlineData("watchlist", 100)]
    [InlineData("playlists", 100)]
    public async Task A_plex_that_never_answers_is_an_outage_in_time(string member, int seconds)
    {
        var plex = new AccountFixture(new SilentHandler());

        var call = Call(plex.SelfImport, member);
        plex.Clock.Advance(TimeSpan.FromSeconds(seconds) - TimeSpan.FromMilliseconds(1));
        Assert.False(call.IsCompleted);
        plex.Clock.Advance(TimeSpan.FromMilliseconds(1));

        Assert.Equal(ImportFailureReason.Unreachable, await ReasonAsync(() => call));
    }

    [Theory]
    [InlineData("pin")]
    [InlineData("check")]
    [InlineData("identity")]
    [InlineData("servers")]
    [InlineData("watchlist")]
    [InlineData("playlists")]
    public async Task Every_member_reports_a_last_429_and_a_401_without_the_token(string member)
    {
        foreach (var (status, reason) in new[] { (HttpStatusCode.TooManyRequests, ImportFailureReason.RateLimited), (HttpStatusCode.Unauthorized, ImportFailureReason.Unauthorized) })
        {
            var plex = new AccountFixture();
            plex.Server.On(_ => new PlexResponse(status, ""));

            var error = await Assert.ThrowsAsync<ImportSourceUnavailableException>(() => Call(plex.SelfImport, member));

            Assert.Equal(reason, error.Reason);
            Assert.DoesNotContain(UserToken, error.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("4242", error.ToString(), StringComparison.Ordinal);
        }
    }

    private static Task Call(PlexSelfImport source, string member) => member switch
    {
        "pin" => source.CreatePinAsync(Ct),
        "check" => source.CheckPinAsync("4242", Ct),
        "identity" => source.GetIdentityAsync(UserToken, Ct),
        "servers" => source.GetServersAsync(UserToken, Ct),
        "watchlist" => source.ReadOwnWatchlistAsync(UserToken, Ct),
        "playlists" => source.GetPlaylistsAsync(UserConnection, Ct),
        _ => throw new ArgumentOutOfRangeException(nameof(member), member, null),
    };
}
