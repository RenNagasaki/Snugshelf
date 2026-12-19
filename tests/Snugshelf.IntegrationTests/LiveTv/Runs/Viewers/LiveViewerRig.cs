using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.LiveTv.Play;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.Server.Auth;
using Snugshelf.Streaming.LiveTv.Runs;

namespace Snugshelf.IntegrationTests.LiveTv.Runs.Viewers;

/// <summary>A call the fake channel runs received.</summary>
public sealed record RunCall(string Operation, Guid ChannelId, string Profile, Guid? ViewerId, bool ViewerJoining);

/// <summary>
/// <see cref="IChannelRuns"/> stand-in of the viewer tests: records every call and answers <see cref="JoinAnswer"/> (default:
/// a running run). <see cref="ViewerJoining"/> is asked at every join, so a test sees whether the viewer counted as joining.
/// With <see cref="MaxActive"/> a join that would start a run beyond that many running runs is 429 <c>livetv.capacity</c>
/// like <c>LiveTv:MaxActiveChannels</c>; a stop ends a run, a leave does not (the real run idles out later).
/// </summary>
public sealed class FakeChannelRuns : IChannelRuns
{
    private readonly ConcurrentQueue<RunCall> _calls = new();
    private readonly HashSet<(Guid ChannelId, string Profile)> _active = [];

    public int? MaxActive { get; set; }

    public IReadOnlyList<(Guid ChannelId, string Profile)> Active
    {
        get
        {
            lock (_active)
                return [.. _active];
        }
    }

    public IReadOnlyList<RunCall> Calls => [.. _calls];

    public LiveTvResult<ChannelRunInfo>? JoinAnswer { get; set; }

    public Func<Guid, bool> ViewerJoining { get; set; } = _ => false;

    public IReadOnlyList<RunCall> Of(string operation) => [.. _calls.Where(c => c.Operation == operation)];

    public Task<LiveTvResult<ChannelRunInfo>> StartAsync(Guid channelId, string profileKey, CancellationToken cancellationToken)
    {
        _calls.Enqueue(new RunCall("start", channelId, profileKey, null, false));
        return Task.FromResult(LiveTvResult<ChannelRunInfo>.Ok(new ChannelRunInfo(channelId, profileKey, DateTimeOffset.UnixEpoch, 0)));
    }

    public Task StopAsync(Guid channelId, string profileKey, CancellationToken cancellationToken)
    {
        _calls.Enqueue(new RunCall("stop", channelId, profileKey, null, false));
        lock (_active)
            _active.Remove((channelId, profileKey));
        return Task.CompletedTask;
    }

    public Task<LiveTvResult<ChannelRunInfo>> JoinAsync(Guid channelId, string profileKey, Guid viewerId, CancellationToken cancellationToken)
    {
        _calls.Enqueue(new RunCall("join", channelId, profileKey, viewerId, ViewerJoining(viewerId)));
        if (JoinAnswer is { } answer)
            return Task.FromResult(answer);
        lock (_active)
        {
            if (!_active.Contains((channelId, profileKey)) && _active.Count >= (MaxActive ?? int.MaxValue))
                return Task.FromResult(LiveTvResult<ChannelRunInfo>.Fail(429, LiveTvErrors.Capacity, "No channel run can start."));
            _active.Add((channelId, profileKey));
        }
        return Task.FromResult(LiveTvResult<ChannelRunInfo>.Ok(new ChannelRunInfo(channelId, profileKey, DateTimeOffset.UnixEpoch, 1)));
    }

    public void Leave(Guid channelId, string profileKey, Guid viewerId) => _calls.Enqueue(new RunCall("leave", channelId, profileKey, viewerId, false));
}

/// <summary>
/// <see cref="ILiveStreams"/> stand-in: a fixed playlist, one fragment file for every init and segment, the program date-time
/// of segment <c>n</c> = <see cref="Epoch"/> + n x <see cref="SegmentSeconds"/> unless <see cref="SegmentTimes"/> names it,
/// a settable <see cref="State"/> (a failed run answers 503 like the runtime) and recorded touches and timeshift calls.
/// </summary>
public sealed class FakeLiveStreams : ILiveStreams
{
    public const string PlaylistText = "#EXTM3U\n#EXT-X-VERSION:7\n#EXT-X-TARGETDURATION:6\n";

    public const string GoodInitHash = "0123456789abcdef";

    public static readonly byte[] FragmentBytes = [0x00, 0x00, 0x00, 0x08, 0x66, 0x72, 0x65, 0x65];

    private readonly ConcurrentQueue<Guid> _touched = new();
    private readonly ConcurrentQueue<(Guid ChannelId, Guid ViewerId, DateTimeOffset At)> _shiftStarts = new();
    private readonly ConcurrentQueue<Guid> _shiftStops = new();
    private readonly ConcurrentQueue<LiveStreamKey> _playlists = new();

    public string FragmentPath { get; set; } = "";

    public DateTimeOffset Epoch { get; set; }

    public int SegmentSeconds { get; set; } = 6;

    public ConcurrentDictionary<long, DateTimeOffset> SegmentTimes { get; } = new();

    public LiveRunState State { get; set; } = LiveRunState.Running;

    public LiveTvResult<LiveShiftStarted>? ShiftAnswer { get; set; }

    public IReadOnlyList<Guid> Touched => [.. _touched];

    public IReadOnlyList<(Guid ChannelId, Guid ViewerId, DateTimeOffset At)> ShiftStarts => [.. _shiftStarts];

    public IReadOnlyList<Guid> ShiftStops => [.. _shiftStops];

    public IReadOnlyList<LiveStreamKey> Playlists => [.. _playlists];

    public Task<LiveStreamAnswer> PlaylistAsync(LiveStreamKey key, CancellationToken cancellationToken)
    {
        _playlists.Enqueue(key);
        return Task.FromResult(State == LiveRunState.Failed && key.ShiftRev is null
            ? Unavailable()
            : new LiveStreamAnswer(200, Playlist: PlaylistText));
    }

    public Task<LiveStreamAnswer> InitAsync(LiveStreamKey key, string initHash, CancellationToken cancellationToken) =>
        Task.FromResult(State == LiveRunState.Failed && key.ShiftRev is null ? Unavailable()
            : initHash == GoodInitHash ? new LiveStreamAnswer(200, Files: [FragmentPath])
            : new LiveStreamAnswer(404, LiveStreamCodes.NotFound));

    public Task<LiveStreamAnswer> SegmentAsync(LiveStreamKey key, long sequence, CancellationToken cancellationToken) =>
        Task.FromResult(State == LiveRunState.Failed && key.ShiftRev is null ? Unavailable()
            : new LiveStreamAnswer(200, Files: [FragmentPath, FragmentPath], FirstFragmentAt: TimeOf(sequence)));

    public DateTimeOffset TimeOf(long sequence) =>
        SegmentTimes.TryGetValue(sequence, out var at) ? at : Epoch.AddSeconds(sequence * SegmentSeconds);

    public Task<LiveTvResult<LiveShiftStarted>> StartShiftAsync(Guid channelId, Guid viewerId, DateTimeOffset at, CancellationToken cancellationToken)
    {
        _shiftStarts.Enqueue((channelId, viewerId, at));
        return Task.FromResult(ShiftAnswer ?? LiveTvResult<LiveShiftStarted>.Ok(new LiveShiftStarted(ShiftRevision(viewerId, at), at)));
    }

    public Task StopShiftAsync(Guid viewerId, CancellationToken cancellationToken)
    {
        _shiftStops.Enqueue(viewerId);
        return Task.CompletedTask;
    }

    public LiveRunState RunState(Guid channelId, string profile) => State;

    public void Touch(Guid viewerId) => _touched.Enqueue(viewerId);

    public static string ShiftRevision(Guid viewerId, DateTimeOffset at) => $"{viewerId:N}"[..6] + $"{at.UtcTicks % 1_000_000:D6}";

    private static LiveStreamAnswer Unavailable() => new(503, LiveStreamCodes.Unavailable);
}

/// <summary>
/// The viewer side of live HLS on <see cref="LivePlayRig"/> with <see cref="FakeChannelRuns"/> and <see cref="FakeLiveStreams"/>
/// in place of the runtime (plan <c>m6-livehls</c> T2). Progress positions are stored from 1 s on
/// (<c>Playback:ResumeMinSeconds</c> = 1), so tests can read exact <c>UserItemState</c> positions of the short movies.
/// Programs of the rig: movie A [0 s, 20 s), clip [20 s, 23 s), movie B [23 s, 53 s), clip [53 s, 56 s), movie C [56 s, 96 s) after the epoch.
/// </summary>
public sealed class LiveViewerRig : IAsyncDisposable
{
    private LiveViewerRig(LivePlayRig play, FakeChannelRuns runs, FakeLiveStreams streams)
    {
        Play = play;
        Runs = runs;
        Streams = streams;
    }

    public LivePlayRig Play { get; }

    public FakeChannelRuns Runs { get; }

    public FakeLiveStreams Streams { get; }

    public AuthHost Host => Play.Host;

    public Guid ChannelId => Play.ChannelId;

    public DateTimeOffset Epoch => Play.Epoch;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Task<LiveViewerRig> StartAsync(DatabaseKind kind, PostgresFixture postgres, params (string Key, string? Value)[] settings) =>
        StartAsync(kind, postgres, null, settings);

    /// <summary>Starts the rig; <paramref name="services"/> runs after the registrations of the fakes.</summary>
    public static async Task<LiveViewerRig> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? services,
        params (string Key, string? Value)[] settings)
    {
        var runs = new FakeChannelRuns();
        var streams = new FakeLiveStreams();
        var segmentSeconds = settings.LastOrDefault(s => s.Key == "LiveTv:SegmentSeconds").Value;
        if (segmentSeconds is not null)
            streams.SegmentSeconds = int.Parse(segmentSeconds, System.Globalization.CultureInfo.InvariantCulture);
        var play = await LivePlayRig.StartAsync(kind, postgres, s =>
        {
            s.AddSingleton<IChannelRuns>(runs);
            s.AddSingleton<ILiveStreams>(streams);
            services?.Invoke(s);
        }, [("Playback:ResumeMinSeconds", "1"), .. settings]);
        streams.Epoch = play.Epoch;
        streams.FragmentPath = Path.Combine(play.Host.Database.Root, "live-fragment.m4s");
        await File.WriteAllBytesAsync(streams.FragmentPath, FakeLiveStreams.FragmentBytes, Ct);
        var rig = new LiveViewerRig(play, runs, streams);
        runs.ViewerJoining = viewer => rig.Host.Service<LiveSessions>().IsJoining(viewer);
        return rig;
    }

    public DateTimeOffset At(double seconds) => Epoch.AddSeconds(seconds);

    /// <summary><c>play</c> in live HLS mode as <paramref name="tokens"/> (default admin), expects 200.</summary>
    public async Task<LivePlay> PlayLiveAsync(AuthTokens? tokens = null, string? profile = null, string? clientIp = null)
    {
        using var response = await PlayResponseAsync(tokens, profile, clientIp);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        var answer = (await response.Content.ReadFromJsonAsync<ChannelPlayResponse>(PlaybackHarness.Json, Ct))!;
        Assert.Equal(LiveTvPlayback.LiveHls, answer.Mode);
        return answer.Live!;
    }

    public Task<HttpResponseMessage> PlayResponseAsync(AuthTokens? tokens = null, string? profile = null, string? clientIp = null) =>
        Play.PlayAsync(new { mode = "liveHls", profile }, tokens, clientIp);

    /// <summary>An anonymous GET of a URL relative to the base, like a player.</summary>
    public Task<HttpResponseMessage> GetAsync(string relative) => Host.Client.GetAsync("/" + relative, Ct);

    /// <summary>The playlist URL of a play answer with the last path part replaced (<c>live.m3u8</c> by <paramref name="tail"/>).</summary>
    public static string Sibling(LivePlay live, string tail) => live.Url[..(live.Url.LastIndexOf('/') + 1)] + tail;

    public static string Segment(LivePlay live, long sequence) => Sibling(live, $"seg/{sequence}.m4s");

    public static string Init(LivePlay live, string hash = FakeLiveStreams.GoodInitHash) => Sibling(live, $"{hash}/init.mp4");

    /// <summary>The token segment of a live URL.</summary>
    public static string TokenOf(string url) => Uri.UnescapeDataString(url.Split('/')[4]);

    public Task<HttpResponseMessage> ProgressAsync(LivePlay live, DateTimeOffset at, bool paused = false, AuthTokens? tokens = null, Guid? channelId = null) =>
        Host.SendJsonAsync(HttpMethod.Post, $"/api/v1/live/{channelId ?? ChannelId}/viewers/{live.ViewerId}/progress", (tokens ?? Play.Admin).AccessToken,
            new { at, paused }, Ct);

    public async Task<SessionView> ProgressOkAsync(LivePlay live, DateTimeOffset at, bool paused = false, AuthTokens? tokens = null)
    {
        using var response = await ProgressAsync(live, at, paused, tokens);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<SessionView>(PlaybackHarness.Json, Ct))!;
    }

    public Task<HttpResponseMessage> StartTimeshiftAsync(LivePlay live, DateTimeOffset at, AuthTokens? tokens = null) =>
        Host.SendJsonAsync(HttpMethod.Post, $"/api/v1/live/{ChannelId}/viewers/{live.ViewerId}/timeshift", (tokens ?? Play.Admin).AccessToken, new { at }, Ct);

    public Task<HttpResponseMessage> StopTimeshiftAsync(LivePlay live, AuthTokens? tokens = null) =>
        Host.SendAsync(HttpMethod.Delete, $"/api/v1/live/{ChannelId}/viewers/{live.ViewerId}/timeshift", (tokens ?? Play.Admin).AccessToken, Ct);

    public Task<HttpResponseMessage> LeaveAsync(LivePlay live, AuthTokens? tokens = null) =>
        Host.SendAsync(HttpMethod.Delete, $"/api/v1/live/{ChannelId}/viewers/{live.ViewerId}", (tokens ?? Play.Admin).AccessToken, Ct);

    /// <summary>Every session row of a viewer, oldest first.</summary>
    public async Task<List<PlaybackSession>> SessionsOfAsync(Guid viewerId)
    {
        await Host.Service<IPlaybackWriteBuffer>().FlushAsync(Ct);
        await using var db = await Host.DbAsync(Ct);
        var rows = await db.PlaybackSessions.AsNoTracking().Where(s => s.ViewerId == viewerId).ToListAsync(Ct);
        // Ids of the same millisecond have random order (v7), so on a tied start the closed session comes before the open one.
        return [.. rows.OrderBy(s => s.StartedAt).ThenBy(s => s.EndedAt is null).ThenBy(s => s.EndedAt).ThenBy(s => s.Id)];
    }

    public async Task<UserItemState?> StateOfAsync(Guid userId, Guid itemId)
    {
        await using var db = await Host.DbAsync(Ct);
        return await db.UserItemStates.AsNoTracking().SingleOrDefaultAsync(s => s.UserId == userId && s.ItemId == itemId, Ct);
    }

    /// <summary>Changes the materialized program starting at <paramref name="startsAt"/> in the database.</summary>
    public async Task EditProgramAsync(DateTimeOffset startsAt, Action<ChannelProgram> edit)
    {
        await using var db = await Host.DbAsync(Ct);
        var program = await db.ChannelPrograms.SingleAsync(p => p.ChannelId == ChannelId && p.StartsAt == startsAt, Ct);
        edit(program);
        await db.SaveChangesAsync(Ct);
    }

    public async Task EditChannelAsync(Action<Channel> edit)
    {
        await using var db = await Host.DbAsync(Ct);
        var channel = await db.Channels.SingleAsync(c => c.Id == ChannelId, Ct);
        edit(channel);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary><c>PATCH /users/{id}</c> as the admin, expects success.</summary>
    public async Task PatchUserAsync(Guid userId, object body)
    {
        using var response = await Host.SendJsonAsync(HttpMethod.Patch, $"/api/v1/users/{userId}", Play.Admin.AccessToken, body, Ct);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    public static async Task<string?> CodeAsync(HttpResponseMessage response) => await AuthHost.CodeAsync(response, Ct);

    public ValueTask DisposeAsync() => Play.DisposeAsync();
}
