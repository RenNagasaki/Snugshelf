using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.LiveTv;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Http;
using Snugshelf.IntegrationTests.LiveTv.Schedule;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;
using Snugshelf.LibraryTypes.Video;
using Snugshelf.Server.Auth;
using Snugshelf.Server.Jobs;

namespace Snugshelf.IntegrationTests.LiveTv.Play;

/// <summary>
/// A playable channel for the wave 2 plans of M6 (wave 0d, work package Scope 6), frozen after 0d: plans add helpers in
/// their own files. A signed-in <see cref="PlaybackHarness"/> host on the <see cref="AuthHost"/> <see cref="FakeTimeProvider"/>
/// with three generated movies with real files in one movie library (<see cref="Movies"/>: 20 s MP4, 30 s MKV, 40 s MKV;
/// for a browser profile the MP4 plays direct and the MKVs remux), one generated 3 s filler clip tagged <see cref="PostRollTag"/>
/// in a clips library the second user has no access to, and a channel of the admin (all users, playback <c>default</c>,
/// UTC, epoch = <see cref="Epoch"/>) with one all-day block over the three movies in order and a channel-wide post-roll
/// preset on that tag. Programs for <c>[epoch, epoch + LiveTv:HorizonHours]</c> (6 h here) come from the real
/// <c>channel-schedule</c> handler, so the first program is <see cref="Movies"/>[0] at <see cref="Epoch"/>, followed by
/// the clip. Without ffmpeg the test is skipped (<see cref="TestMedia"/>). Requests come from loopback unless they name
/// another address in <see cref="ClientAddressFilter.Header"/>.
/// </summary>
public sealed class LivePlayRig : IAsyncDisposable
{
    public const string PostRollTag = "bumper";

    public const int HorizonHours = 6;

    private static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan JobWait = TimeSpan.FromMinutes(2);

    private LivePlayRig(AuthHost host, AuthTokens admin)
    {
        Host = host;
        Admin = admin;
    }

    public AuthHost Host { get; }

    public FakeTimeProvider Clock => Host.Clock;

    /// <summary>The admin: owner of the channel and its first device; refreshed by <see cref="AdvanceClockToAsync"/>.</summary>
    public AuthTokens Admin { get; private set; }

    /// <summary>A user with access to the movie library only, on its own device; refreshed by <see cref="AdvanceClockToAsync"/>.</summary>
    public AuthTokens Second { get; private set; } = null!;

    public Guid MovieLibraryId { get; private set; }

    public Guid ClipLibraryId { get; private set; }

    /// <summary>The three movies in schedule order (20 s MP4, 30 s MKV, 40 s MKV), each with its file on disk.</summary>
    public IReadOnlyList<PlaybackMedia> Movies { get; private set; } = [];

    /// <summary>The 3 s MP4 filler clip with its file on disk.</summary>
    public PlaybackMedia Clip { get; private set; } = null!;

    public Guid ChannelId { get; private set; }

    /// <summary>Start of the first program and the clock after <see cref="StartAsync"/>: the rig moves the clock to the next whole second.</summary>
    public DateTimeOffset Epoch { get; private set; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Starts the rig. <paramref name="services"/> runs after the rig's own registrations (e.g. a play handler);
    /// <paramref name="settings"/> come after the rig's <c>LiveTv:HorizonHours</c>, so a plan may override it.
    /// </summary>
    public static async Task<LivePlayRig> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? services = null,
        params (string Key, string? Value)[] settings)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct, s =>
        {
            ClientAddressFilter.AddTo(s);
            services?.Invoke(s);
        }, [("LiveTv:HorizonHours", HorizonHours.ToString(System.Globalization.CultureInfo.InvariantCulture)), .. settings]);
        var rig = new LivePlayRig(host, admin);
        try
        {
            await rig.SeedAsync();
            return rig;
        }
        catch
        {
            await rig.DisposeAsync();
            throw;
        }
    }

    /// <summary><c>GET /channels/{id}/now</c> as <paramref name="tokens"/> (default <see cref="Admin"/>), expects 200.</summary>
    public async Task<NowView> NowAsync(AuthTokens? tokens = null)
    {
        using var response = await Host.SendAsync(HttpMethod.Get, $"/api/v1/channels/{ChannelId}/now", (tokens ?? Admin).AccessToken, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<NowView>(PlaybackHarness.Json, Ct))!;
    }

    /// <summary>
    /// <c>POST /channels/{id}/play</c> as <paramref name="tokens"/> (default <see cref="Admin"/>); <paramref name="request"/>
    /// null sends no body. The answer is not checked.
    /// </summary>
    public Task<HttpResponseMessage> PlayAsync(object? request, AuthTokens? tokens = null, string? clientIp = null)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/channels/{ChannelId}/play");
        if (request is not null)
            message.Content = JsonContent.Create(request, options: AuthHost.Json);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (tokens ?? Admin).AccessToken);
        if (clientIp is not null)
            message.Headers.Add(ClientAddressFilter.Header, clientIp);
        return Host.Client.SendAsync(message, Ct);
    }

    /// <summary>The materialized program of the channel covering <paramref name="at"/> (start inclusive, end exclusive), or null.</summary>
    public async Task<ChannelProgram?> ProgramAtAsync(DateTimeOffset at) =>
        (await ProgramsAsync()).SingleOrDefault(p => p.StartsAt <= at && p.EndsAt > at);

    /// <summary>Every materialized program of the channel by start.</summary>
    public async Task<List<ChannelProgram>> ProgramsAsync()
    {
        await using var db = await Host.DbAsync(Ct);
        var rows = await db.ChannelPrograms.AsNoTracking().Where(p => p.ChannelId == ChannelId).ToListAsync(Ct);
        return [.. rows.OrderBy(p => p.StartsAt)];
    }

    /// <summary>
    /// Moves the clock forward to <paramref name="to"/> (never back: timers of the host already fired). A sign-in whose
    /// access token (15 min) would expire within <see cref="RefreshMargin"/> of <paramref name="to"/> is refreshed, so the
    /// next request is not refused.
    /// </summary>
    public async Task AdvanceClockToAsync(DateTimeOffset to)
    {
        var now = Clock.GetUtcNow();
        if (to < now)
            throw new ArgumentOutOfRangeException(nameof(to), to, $"The clock only moves forward; it is at {now:O}.");
        Clock.Advance(to - now);
        Admin = await FreshAsync(Admin, to);
        Second = await FreshAsync(Second, to);
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();

    private async Task<AuthTokens> FreshAsync(AuthTokens tokens, DateTimeOffset now) =>
        tokens.AccessTokenExpiresAt - RefreshMargin > now ? tokens : await Host.RefreshAsync(tokens.RefreshToken, Ct);

    private async Task SeedAsync()
    {
        // The first build starts at the later of epoch and now: a whole-second clock makes both the same instant.
        var start = Clock.GetUtcNow();
        Epoch = new DateTimeOffset(start.UtcTicks - (start.UtcTicks % TimeSpan.TicksPerSecond), TimeSpan.Zero).AddSeconds(1);
        Clock.Advance(Epoch - start);
        var now = Epoch;
        var created = now.AddDays(-1);

        var (movieLibrary, movieFolder) = await PlaybackHarness.AddMovieLibraryAsync(Host, Admin, Ct);
        MovieLibraryId = movieLibrary;
        Movies =
        [
            await AddMediaAsync(movieLibrary, movieFolder, VideoKinds.Movie, "Movie A", new TestMediaSpec(Container: "mp4", Seconds: 20), created),
            await AddMediaAsync(movieLibrary, movieFolder, VideoKinds.Movie, "Movie B", new TestMediaSpec(Container: "mkv", Seconds: 30), created),
            await AddMediaAsync(movieLibrary, movieFolder, VideoKinds.Movie, "Movie C", new TestMediaSpec(Container: "mkv", Seconds: 40), created),
        ];
        var (clipLibrary, clipFolder) = await AddClipLibraryAsync();
        ClipLibraryId = clipLibrary;
        Clip = await AddMediaAsync(clipLibrary, clipFolder, VideoKinds.Clip, "Bumper", new TestMediaSpec(Container: "mp4", Seconds: 3), created);
        await using (var db = await Host.DbAsync(Ct))
        {
            db.ClipTags.Add(new ClipTag { ItemId = Clip.ItemId, Tag = PostRollTag, Source = ClipTagSource.Manual });
            await db.SaveChangesAsync(Ct);
        }
        (_, Second) = await PlaybackHarness.AddUserAsync(Host, Admin, "second", [movieLibrary], Ct);

        var scene = new ScheduleScene();
        var channel = scene.Channel(Admin.UserId, Epoch);
        var block = scene.Block(channel, ScheduleScene.EveryDay, 0);
        foreach (var movie in Movies)
            scene.Entry(block, ScheduleSourceKind.Movie, movie.ItemId);
        scene.Filler(channel, scene.Preset(Admin.UserId, FillerRole.PostRoll, PostRollTag));
        await using (var db = await Host.DbAsync(Ct))
            await scene.SaveAsync(db);
        ChannelId = channel.Id;
        await RunScheduleAsync();
    }

    private async Task<PlaybackMedia> AddMediaAsync(Guid libraryId, string folder, ItemKind kind, string title, TestMediaSpec spec, DateTimeOffset created)
    {
        var generated = await TestMedia.CreateAsync(folder, spec, Ct);
        var item = new Item { LibraryId = libraryId, Kind = kind, Title = title, SortTitle = title, AddedAt = created, CreatedAt = created, UpdatedAt = created };
        var version = new MediaVersion
        {
            ItemId = item.Id, Container = spec.Container, Height = spec.Height, Width = spec.Width, VideoRange = "SDR", Runtime = TimeSpan.FromSeconds(spec.Seconds),
        };
        var info = new FileInfo(generated.Path);
        await using var db = await Host.DbAsync(Ct);
        var folderId = await db.LibraryFolders.Where(f => f.LibraryId == libraryId).Select(f => (Guid?)f.Id).FirstOrDefaultAsync(Ct);
        var file = new MediaFile
        {
            MediaVersionId = version.Id, Path = generated.Path, MTime = info.LastWriteTimeUtc, Size = info.Length, LibraryFolderId = folderId,
        };
        var streams = generated.Streams.Select(s => new MediaStream
        {
            MediaFileId = file.Id, Index = s.Index, Type = s.Type, Codec = s.Codec, Language = s.Language, Channels = s.Channels,
            IsDefault = s.IsDefault, IsForced = s.IsForced, ExternalPath = s.ExternalPath, Profile = s.Profile, BitDepth = s.BitDepth,
            Width = s.Width, Height = s.Height, SampleRate = s.SampleRate,
        }).ToList();
        db.AddRange(item, version, file);
        db.AddRange(streams);
        await db.SaveChangesAsync(Ct);
        Guid StreamOf(MediaStreamType type) => streams.FirstOrDefault(s => s.Type == type)?.Id ?? Guid.Empty;
        return new PlaybackMedia(item.Id, version.Id, file.Id, Guid.Empty, StreamOf(MediaStreamType.Audio), StreamOf(MediaStreamType.Subtitle), generated.Path);
    }

    private async Task<(Guid LibraryId, string Folder)> AddClipLibraryAsync()
    {
        var folder = Path.Combine(Host.Database.Root, "media", "clips");
        Directory.CreateDirectory(folder);
        using var created = await Host.SendJsonAsync(HttpMethod.Post, "/api/v1/libraries", Admin.AccessToken,
            new { name = "Clips", type = LibraryTypeNames.Clips, folders = new[] { folder } }, Ct);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync(Ct));
        return (JsonDocument.Parse(await created.Content.ReadAsStringAsync(Ct)).RootElement.GetProperty("id").GetGuid(), folder);
    }

    /// <summary>One <c>Extend</c> through the job scheduler and the real handler; waits for the job's end event, not by polling.</summary>
    private async Task RunScheduleAsync()
    {
        var ended = new TaskCompletionSource<JobView>(TaskCreationOptions.RunContinuationsAsynchronously);
        var channelId = ChannelId;
        using var subscription = Host.Service<IEventBus>().Subscribe<JobChanged>(e =>
        {
            if (e.Job.Kind == JobKinds.ChannelSchedule && e.Job.TargetId == channelId
                && e.Job.State is JobState.Succeeded or JobState.Failed or JobState.Interrupted)
                ended.TrySetResult(e.Job);
        });
        await Host.Service<IJobScheduler>().EnqueueAsync(
            ChannelScheduleJobParameters.For(new ChannelScheduleRequest(channelId, ChannelScheduleOperation.Extend)), Ct);
        var job = await ended.Task.WaitAsync(JobWait, Ct);
        Assert.True(job.State == JobState.Succeeded, $"channel-schedule ended {job.State}: {job.Error}");
    }
}
