using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Http;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Http;

namespace Snugshelf.IntegrationTests.LiveTv.Play;

/// <summary>
/// <c>POST /channels/{id}/play</c> (M6 wave 0d, work package Scope 2): the fresh user and device check before any handler,
/// 404 for unknown and hidden channels with the same body, the effective mode (request, channel, server setting), the
/// handler lookup (last registered per mode, none = 501), the context a handler receives and how its result is answered.
/// Test handlers stand in for <c>m6-stitch</c> and <c>m6-livehls</c>; the handlers the modules register are removed first,
/// so the tests stay valid once real handlers exist. Wave 0e: the wire shape of a null stitch decision. Both providers.
/// </summary>
public sealed class ChannelPlayDispatchTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset ServerTime = new(2026, 12, 2, 20, 0, 0, TimeSpan.Zero);

    /// <summary>Records every context; answers <see cref="Answer"/>, by default a response that names the handler.</summary>
    private sealed class RecordingHandler(LiveTvPlayback mode, string name) : IChannelPlayHandler
    {
        public LiveTvPlayback Mode => mode;

        public string Name => name;

        public ConcurrentQueue<ChannelPlayContext> Calls { get; } = new();

        public LiveTvResult<ChannelPlayResponse>? Answer { get; set; }

        public Task<LiveTvResult<ChannelPlayResponse>> PlayAsync(ChannelPlayContext context, CancellationToken cancellationToken)
        {
            Calls.Enqueue(context);
            return Task.FromResult(Answer ?? LiveTvResult<ChannelPlayResponse>.Ok(ResponseOf(mode, name)));
        }
    }

    private static ChannelPlayResponse ResponseOf(LiveTvPlayback mode, string name)
    {
        if (mode == LiveTvPlayback.LiveHls)
            return new ChannelPlayResponse(mode, Live: new LivePlay(Guid.Parse("0193a000-0000-7000-8000-000000000001"), $"live/{name}.m3u8", "720p", ServerTime));
        var program = new ProgramView(7, Guid.Parse("0193a000-0000-7000-8000-000000000002"), name, ProgramRole.Content, ServerTime, ServerTime.AddMinutes(30), 0, 1_800_000);
        var decision = new DecideResponse(Guid.Parse("0193a000-0000-7000-8000-000000000003"), PlaybackMode.DirectPlay, [], $"files/{name}", [], 12_000,
            [], [], null, null, false);
        return new ChannelPlayResponse(mode, Stitch: new StitchPlay(new NowView(ServerTime, program, 1_200, null), decision, 10));
    }

    private sealed record Rig(AuthHost Host, AuthTokens Admin, RecordingHandler Stitch, RecordingHandler Live, RecordingHandler ShadowedLive) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Host.DisposeAsync();

        public IEnumerable<RecordingHandler> Handlers => [Stitch, Live, ShadowedLive];
    }

    /// <summary>
    /// Host with a stitching handler and two live HLS handlers, the second registered last; <paramref name="withLive"/> false
    /// registers none for live HLS. <paramref name="moduleHandler"/> stands in for a handler a module registered before.
    /// </summary>
    private async Task<Rig> StartAsync(DatabaseKind kind, bool withLive = true, IChannelPlayHandler? moduleHandler = null)
    {
        var stitch = new RecordingHandler(LiveTvPlayback.ClientStitching, "stitch");
        var shadowed = new RecordingHandler(LiveTvPlayback.LiveHls, "shadowed");
        var live = new RecordingHandler(LiveTvPlayback.LiveHls, "live");
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct, services =>
        {
            ClientAddressFilter.AddTo(services);
            if (moduleHandler is not null)
                services.AddSingleton(moduleHandler);
            services.RemoveAll<IChannelPlayHandler>();
            services.AddSingleton<IChannelPlayHandler>(stitch);
            if (withLive)
            {
                services.AddSingleton<IChannelPlayHandler>(shadowed);
                services.AddSingleton<IChannelPlayHandler>(live);
            }
        });
        return new Rig(host, admin, stitch, live, shadowed);
    }

    private static async Task<Guid> CreateChannelAsync(Rig rig, string playback, string visibility = "allUsers")
    {
        using var response = await rig.Host.SendJsonAsync(HttpMethod.Post, "/api/v1/channels", rig.Admin.AccessToken, new
        {
            name = $"Channel {playback} {Guid.CreateVersion7():N}",
            visibility,
            memberIds = Array.Empty<Guid>(),
            playback,
            profileKey = "1080p",
            subtitleRule = "off",
            timeZone = "UTC",
        }, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ChannelView>(PlaybackHarness.Json, Ct))!.Id;
    }

    private static Task<HttpResponseMessage> PlayAsync(Rig rig, AuthTokens tokens, Guid channelId, object? body = null, string? clientIp = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/channels/{channelId}/play");
        if (body is not null)
            request.Content = JsonContent.Create(body, options: AuthHost.Json);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        if (clientIp is not null)
            request.Headers.Add(ClientAddressFilter.Header, clientIp);
        return rig.Host.Client.SendAsync(request, Ct);
    }

    private static async Task<ChannelPlayResponse> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<ChannelPlayResponse>(PlaybackHarness.Json, Ct))!;
    }

    private static async Task<string> NotFoundBodyAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var node = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
        Assert.Equal(LiveTvErrors.ChannelNotFound, node[ProblemCodes.Extension]!.GetValue<string>());
        node.Remove("traceId");
        return node.ToJsonString();
    }

    private static void AssertNoCalls(Rig rig) => Assert.All(rig.Handlers, h => Assert.True(h.Calls.IsEmpty, $"handler {h.Name} was called"));

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Unknown_and_hidden_channels_answer_404_with_the_same_body_and_reach_no_handler(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var hidden = await CreateChannelAsync(rig, "clientStitching", visibility: "selected");
        var (_, viewer) = await PlaybackHarness.AddUserAsync(rig.Host, rig.Admin, "viewer", [], Ct);

        var unknownBody = await NotFoundBodyAsync(await PlayAsync(rig, viewer, Guid.CreateVersion7(), new { }));
        var hiddenBody = await NotFoundBodyAsync(await PlayAsync(rig, viewer, hidden, new { }));

        Assert.Equal(unknownBody, hiddenBody);
        AssertNoCalls(rig);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_revoked_device_answers_401_before_any_handler(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var channel = await CreateChannelAsync(rig, "clientStitching");
        rig.Host.Clock.Advance(TimeSpan.FromSeconds(1));
        using (var logout = await rig.Host.SendAsync(HttpMethod.Post, "/api/v1/auth/logout", rig.Admin.AccessToken, Ct))
            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        using var response = await PlayAsync(rig, rig.Admin, channel, new { });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("auth.token_revoked", await AuthHost.CodeAsync(response, Ct));
        AssertNoCalls(rig);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Without_a_handler_for_the_effective_mode_play_answers_501(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind, withLive: false);
        var liveChannel = await CreateChannelAsync(rig, "liveHls");
        var stitchChannel = await CreateChannelAsync(rig, "clientStitching");

        using var byChannel = await PlayAsync(rig, rig.Admin, liveChannel, new { });
        using var byRequest = await PlayAsync(rig, rig.Admin, stitchChannel, new { mode = "liveHls" });

        Assert.Equal(HttpStatusCode.NotImplemented, byChannel.StatusCode);
        Assert.Equal(ProblemCodes.NotImplemented, await AuthHost.CodeAsync(byChannel, Ct));
        Assert.Equal(HttpStatusCode.NotImplemented, byRequest.StatusCode);
        Assert.Equal(ProblemCodes.NotImplemented, await AuthHost.CodeAsync(byRequest, Ct));
        AssertNoCalls(rig);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Handlers_registered_by_modules_are_removed_before_the_test_handlers(DatabaseKind kind)
    {
        var module = new RecordingHandler(LiveTvPlayback.LiveHls, "module");
        await using var rig = await StartAsync(kind, withLive: false, moduleHandler: module);
        var channel = await CreateChannelAsync(rig, "clientStitching");

        using var response = await PlayAsync(rig, rig.Admin, channel, new { mode = "liveHls" });

        Assert.Equal(HttpStatusCode.NotImplemented, response.StatusCode);
        Assert.Equal(ProblemCodes.NotImplemented, await AuthHost.CodeAsync(response, Ct));
        Assert.True(module.Calls.IsEmpty);
        AssertNoCalls(rig);
    }

    [Theory]
    [MemberData(nameof(NullDecisionCases))]
    public async Task A_null_stitch_decision_is_answered_as_a_present_json_null_with_the_preload_lead(DatabaseKind kind, bool withItem)
    {
        await using var rig = await StartAsync(kind);
        var channel = await CreateChannelAsync(rig, "clientStitching");
        Guid? itemId = withItem ? Guid.Parse("0193a000-0000-7000-8000-000000000004") : null;
        var program = new ProgramView(41, itemId, withItem ? "Purged film" : "Dead air", ProgramRole.Content, ServerTime, ServerTime.AddMinutes(15), 0, 900_000);
        rig.Stitch.Answer = LiveTvResult<ChannelPlayResponse>.Ok(new ChannelPlayResponse(LiveTvPlayback.ClientStitching,
            Stitch: new StitchPlay(new NowView(ServerTime, program, 0, null), null, 12)));

        using var response = await PlayAsync(rig, rig.Admin, channel, new { });

        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var stitch = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("stitch");
        Assert.True(stitch.TryGetProperty("decision", out var decision));
        Assert.Equal(JsonValueKind.Null, decision.ValueKind);
        Assert.Equal(12, stitch.GetProperty("preloadLeadSeconds").GetInt32());
        var wireProgram = stitch.GetProperty("now").GetProperty("program");
        Assert.Equal(41, wireProgram.GetProperty("id").GetInt64());
        var wireItem = wireProgram.GetProperty("itemId");
        if (withItem)
            Assert.Equal(itemId, wireItem.GetGuid());
        else
            Assert.Equal(JsonValueKind.Null, wireItem.ValueKind);
        Assert.Single(rig.Stitch.Calls);
    }

    public static TheoryData<DatabaseKind, bool> NullDecisionCases => new()
    {
        { DatabaseKind.Postgres, false },
        { DatabaseKind.Postgres, true },
        { DatabaseKind.Sqlite, false },
        { DatabaseKind.Sqlite, true },
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task The_handler_of_the_mode_gets_device_address_channel_and_request_and_its_response_is_returned(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var channel = await CreateChannelAsync(rig, "clientStitching");

        var local = await OkAsync(await PlayAsync(rig, rig.Admin, channel, new { profile = "720p", maxBitrate = 4_000_000, uiLanguage = "de", deviceProfile = new { containers = new[] { "mp4" } } }));
        var remote = await OkAsync(await PlayAsync(rig, rig.Admin, channel, new { }, clientIp: "203.0.113.7"));

        Assert.Equal(LiveTvPlayback.ClientStitching, local.Mode);
        Assert.Null(local.Live);
        Assert.Equal("stitch", local.Stitch!.Now.Program.Title);
        Assert.Equal(1_200, local.Stitch.Now.OffsetMs);
        Assert.Equal(Guid.Parse("0193a000-0000-7000-8000-000000000003"), local.Stitch.Decision!.SessionId);
        Assert.Equal("files/stitch", local.Stitch.Decision!.StreamUrl);
        Assert.Equal(12_000, local.Stitch.Decision!.StartPositionTicks);
        Assert.Equal("files/stitch", remote.Stitch!.Decision!.StreamUrl);

        var calls = rig.Stitch.Calls.ToArray();
        Assert.Equal(2, calls.Length);
        Assert.All(calls, c =>
        {
            Assert.Equal(rig.Admin.DeviceId, c.DeviceId);
            Assert.Equal(rig.Admin.UserId, c.Viewer.UserId);
            Assert.True(c.Viewer.IsAdmin);
            Assert.Equal(channel, c.ChannelId);
            Assert.True(c.IssuedAtMs > 0);
        });
        Assert.False(calls[0].IsRemote);
        Assert.True(calls[1].IsRemote);
        Assert.Null(calls[0].Request.Mode);
        Assert.Equal("720p", calls[0].Request.Profile);
        Assert.Equal(4_000_000, calls[0].Request.MaxBitrate);
        Assert.Equal("de", calls[0].Request.UiLanguage);
        Assert.Equal(["mp4"], calls[0].Request.DeviceProfile!.Containers!);
        Assert.True(rig.Live.Calls.IsEmpty);
        Assert.True(rig.ShadowedLive.Calls.IsEmpty);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task An_empty_body_reaches_the_handler_with_default_values(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var channel = await CreateChannelAsync(rig, "liveHls");

        var answer = await OkAsync(await PlayAsync(rig, rig.Admin, channel));

        Assert.Equal(LiveTvPlayback.LiveHls, answer.Mode);
        Assert.Equal("live/live.m3u8", answer.Live!.Url);
        Assert.Equal(new ChannelPlayRequest(), Assert.Single(rig.Live.Calls).Request);
        Assert.True(rig.ShadowedLive.Calls.IsEmpty);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Default_playback_follows_the_server_setting_and_the_request_mode_overrides_the_channel(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var byDefault = await CreateChannelAsync(rig, "default");
        var live = await CreateChannelAsync(rig, "liveHls");

        var beforeSetting = await OkAsync(await PlayAsync(rig, rig.Admin, byDefault, new { }));
        using (var setting = await rig.Host.SendJsonAsync(HttpMethod.Put, "/api/v1/server-settings", rig.Admin.AccessToken,
            new { metadataLanguage = "en", liveTvDefaultPlayback = "liveHls" }, Ct))
            Assert.True(setting.StatusCode == HttpStatusCode.OK, await setting.Content.ReadAsStringAsync(Ct));
        var afterSetting = await OkAsync(await PlayAsync(rig, rig.Admin, byDefault, new { }));
        var overDefault = await OkAsync(await PlayAsync(rig, rig.Admin, byDefault, new { mode = "clientStitching" }));
        var overChannel = await OkAsync(await PlayAsync(rig, rig.Admin, live, new { mode = "clientStitching" }));

        Assert.Equal(
            [LiveTvPlayback.ClientStitching, LiveTvPlayback.LiveHls, LiveTvPlayback.ClientStitching, LiveTvPlayback.ClientStitching],
            [beforeSetting.Mode, afterSetting.Mode, overDefault.Mode, overChannel.Mode]);
        Assert.Equal([byDefault, byDefault, live], rig.Stitch.Calls.Select(c => c.ChannelId));
        Assert.Equal([LiveTvPlayback.ClientStitching, LiveTvPlayback.ClientStitching], rig.Stitch.Calls.Skip(1).Select(c => c.Request.Mode));
        Assert.Equal(byDefault, Assert.Single(rig.Live.Calls).ChannelId);
        Assert.True(rig.ShadowedLive.Calls.IsEmpty);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task A_handler_failure_is_answered_as_its_live_tv_problem(DatabaseKind kind)
    {
        await using var rig = await StartAsync(kind);
        var channel = await CreateChannelAsync(rig, "liveHls");
        rig.Live.Answer = LiveTvResult<ChannelPlayResponse>.Fail(503, LiveTvErrors.SchedulePending, "No program yet.");

        using var response = await PlayAsync(rig, rig.Admin, channel, new { });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var node = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
        Assert.Equal(LiveTvErrors.SchedulePending, node[ProblemCodes.Extension]!.GetValue<string>());
        Assert.Equal("No program yet.", node["title"]!.GetValue<string>());
        Assert.Single(rig.Live.Calls);
    }
}
