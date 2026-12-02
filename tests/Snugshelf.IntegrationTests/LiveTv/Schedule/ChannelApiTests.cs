using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Events;
using Snugshelf.Core.Items;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Playback;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.LiveTv.Schedule;

/// <summary>
/// Host for the Live TV API tests of plan <c>m6-schedule</c> T5: test sign-in, a fixed clock, recorded schedule
/// requests and recorded <c>channel</c> events. Shared by the six API test classes of this folder.
/// </summary>
internal sealed class LiveTvApiRig : IAsyncDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly Action<IServiceCollection>? _extra;

    private LiveTvApiRig(ItemHost host, FakeTimeProvider clock, RecordingRequests requests, Action<IServiceCollection>? extra)
    {
        Host = host;
        Clock = clock;
        Requests = requests;
        _extra = extra;
        Subscribe();
    }

    public ItemHost Host { get; private set; }

    public FakeTimeProvider Clock { get; }

    public RecordingRequests Requests { get; }

    public ConcurrentQueue<ChannelClientEvent> Events { get; } = new();

    public Guid AdminId => Host.AdminId;

    public sealed class RecordingRequests : IChannelScheduleRequests
    {
        public ConcurrentQueue<ChannelScheduleRequest> Requests { get; } = new();

        public Task RequestAsync(IReadOnlyCollection<ChannelScheduleRequest> requests, CancellationToken cancellationToken)
        {
            foreach (var request in requests)
                Requests.Enqueue(request);
            return Task.CompletedTask;
        }
    }

    public static async Task<LiveTvApiRig> StartAsync(DatabaseKind kind, PostgresFixture postgres, Action<IServiceCollection>? extra = null)
    {
        var clock = new FakeTimeProvider(Now);
        var requests = new RecordingRequests();
        var host = await ItemHost.StartAsync(kind, postgres, Services(clock, requests, extra));
        return new LiveTvApiRig(host, clock, requests, extra);
    }

    /// <summary>Restarts the host on the same database (the session registry loads open sessions again).</summary>
    public async Task RestartAsync()
    {
        Host = await Host.RestartAsync(Services(Clock, Requests, _extra));
        Subscribe();
    }

    private static Action<IServiceCollection> Services(FakeTimeProvider clock, RecordingRequests requests, Action<IServiceCollection>? extra) => s =>
    {
        s.AddSingleton<TimeProvider>(clock);
        s.AddSingleton<IChannelScheduleRequests>(requests);
        extra?.Invoke(s);
    };

    private void Subscribe() => Host.Host.Services.GetRequiredService<IEventBus>().Subscribe<ChannelClientEvent>(Events.Enqueue);

    public T Service<T>() where T : notnull => Host.Host.Services.GetRequiredService<T>();

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string url, object? body = null, Guid? userId = null) =>
        Host.SendAsync(method, url, body, userId);

    public Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK) => Host.ReadAsync<T>(response, expected);

    /// <summary>Status, <c>code</c> and <c>field</c> of a problem answer.</summary>
    public static async Task<(HttpStatusCode Status, string? Code, string? Field)> ProblemAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        if (text.Length == 0)
            return (response.StatusCode, null, null);
        var root = JsonDocument.Parse(text).RootElement;
        return (response.StatusCode,
            root.TryGetProperty("code", out var code) ? code.GetString() : null,
            root.TryGetProperty("field", out var field) ? field.GetString() : null);
    }

    public async Task<SnugshelfContextLease> ContextAsync() => new(await Host.ContextAsync());

    /// <summary>A user with the given rating limits, library access, creation right, guest flag and sign-in name.</summary>
    public async Task<Guid> UserAsync(int? maxAge = null, UnratedPolicy policy = UnratedPolicy.Show, bool canCreate = false, bool disabled = false,
        bool guest = false, string? name = null, params Guid[] libraries)
    {
        var id = await Host.AddUserAsync();
        await using var db = await Host.ContextAsync();
        await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(u => u
            .SetProperty(x => x.MaxAge, maxAge)
            .SetProperty(x => x.UnratedPolicy, policy)
            .SetProperty(x => x.CanCreateChannels, canCreate)
            .SetProperty(x => x.Disabled, disabled)
            .SetProperty(x => x.IsGuest, guest), Ct);
        if (name is not null)
        {
            await db.Users.Where(u => u.Id == id).ExecuteUpdateAsync(u => u
                .SetProperty(x => x.Name, name)
                .SetProperty(x => x.NameKey, User.NormalizeName(name)), Ct);
        }
        db.UserLibraryAccess.AddRange(libraries.Select(l => new UserLibraryAccess { UserId = id, LibraryId = l }));
        await db.SaveChangesAsync(Ct);
        return id;
    }

    public async Task SetCreatorsAsync(LiveTvCreators creators)
    {
        await using var db = await Host.ContextAsync();
        await db.ServerSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.LiveTvCreators, creators), Ct);
    }

    public async Task SaveAsync(ScheduleSeed seed)
    {
        await using var db = await Host.ContextAsync();
        await seed.SaveAsync(db);
    }

    public async Task<Snugshelf.Core.Entities.Channel> ChannelAsync(Guid id)
    {
        await using var db = await Host.ContextAsync();
        return await db.Channels.AsNoTracking().SingleAsync(c => c.Id == id, Ct);
    }

    /// <summary><c>POST /channels</c> with the minimum fields, expects 201.</summary>
    public async Task<ChannelView> CreateChannelAsync(string name = "News", int? number = null, Guid? userId = null, string visibility = "allUsers",
        string timeZone = "Europe/Berlin", int? roundStartMinutes = null, Guid[]? memberIds = null)
    {
        var response = await SendAsync(HttpMethod.Post, "/channels", CreateBody(name, number, visibility, timeZone, roundStartMinutes, memberIds), userId);
        return await ReadAsync<ChannelView>(response, HttpStatusCode.Created);
    }

    public static object CreateBody(string name = "News", int? number = null, string visibility = "allUsers", string? timeZone = "Europe/Berlin",
        int? roundStartMinutes = null, Guid[]? memberIds = null, string profileKey = "1080p") => new
        {
            name,
            number,
            visibility,
            playback = "default",
            profileKey,
            subtitleRule = "off",
            timeZone,
            roundStartMinutes,
            memberIds,
        };

    public void ClearRecorded()
    {
        Requests.Requests.Clear();
        Events.Clear();
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}

/// <summary>A context that disposes with <c>await using</c>; keeps the rig's helpers short.</summary>
internal sealed class SnugshelfContextLease(Snugshelf.Data.SnugshelfDbContext db) : IAsyncDisposable
{
    public Snugshelf.Data.SnugshelfDbContext Db => db;

    public ValueTask DisposeAsync() => db.DisposeAsync();
}

/// <summary>
/// Channel API rules (plan <c>m6-schedule</c> T5, acceptance "Channel API rules", "Event channel"): creation right, numbers,
/// validation, <c>PATCH</c> with version, owner transfer and <c>clear</c>, delete with sessions and events, reset. Both
/// providers.
/// </summary>
public sealed class ChannelApiTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Create_takes_the_next_free_number_refuses_a_taken_one_and_requests_extend(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);

        var first = await rig.CreateChannelAsync("One", roundStartMinutes: 30);
        var second = await rig.CreateChannelAsync("Two");
        var explicitFive = await rig.CreateChannelAsync("Five", number: 5);
        var next = await rig.CreateChannelAsync("Six");
        var taken = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Post, "/channels", LiveTvApiRig.CreateBody("Again", number: 5)));

        Assert.Equal([1, 2, 5, 6], new[] { first.Number, second.Number, explicitFive.Number, next.Number });
        Assert.Equal((HttpStatusCode.Conflict, LiveTvErrors.NumberTaken, (string?)null), taken);
        Assert.Equal("Europe/Berlin", first.TimeZone);
        Assert.Equal(30, first.RoundStartMinutes);
        Assert.Equal(rig.AdminId, first.OwnerUserId);
        Assert.True(first.CanEdit);
        Assert.Null(first.AgeRating);
        Assert.False(first.RatingStale);
        var stored = await rig.ChannelAsync(first.Id);
        Assert.Equal(LiveTvApiRig.Now, stored.Epoch);
        Assert.Equal(0, stored.ScheduleVersion);
        Assert.Equal(new[] { first.Id, second.Id, explicitFive.Id, next.Id }.Select(id => new ChannelScheduleRequest(id, ChannelScheduleOperation.Extend)),
            rig.Requests.Requests);
        Assert.All(rig.Events, e => Assert.Equal(ChannelChange.Updated, e.Change));
        Assert.Equal(4, rig.Events.Count);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Channel_list_says_per_caller_which_channels_are_editable(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        await rig.SetCreatorsAsync(LiveTvCreators.AdminsAndAllowed);
        var owner = await rig.UserAsync(canCreate: true);
        var other = await rig.UserAsync();
        var adminChannel = await rig.CreateChannelAsync("Admin");
        var open = await rig.CreateChannelAsync("Open", userId: owner);
        var selected = await rig.CreateChannelAsync("Selected", userId: owner, visibility: "selected", memberIds: [other]);

        async Task<IReadOnlyList<(Guid, bool)>> EditableAsync(Guid? userId) =>
            [.. (await rig.ReadAsync<List<ChannelSummary>>(await rig.SendAsync(HttpMethod.Get, "/channels", userId: userId)))
                .Select(c => (c.Id, c.CanEdit))];

        Assert.Equal([(adminChannel.Id, true), (open.Id, true), (selected.Id, true)], await EditableAsync(null));
        Assert.Equal([(adminChannel.Id, false), (open.Id, true), (selected.Id, true)], await EditableAsync(owner));
        Assert.Equal([(adminChannel.Id, false), (open.Id, false), (selected.Id, false)], await EditableAsync(other));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Concurrent_creates_without_number_get_distinct_numbers(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);

        var responses = await Task.WhenAll(
            rig.SendAsync(HttpMethod.Post, "/channels", LiveTvApiRig.CreateBody("A")),
            rig.SendAsync(HttpMethod.Post, "/channels", LiveTvApiRig.CreateBody("B")));

        var numbers = new List<int>();
        foreach (var response in responses)
            numbers.Add((await rig.ReadAsync<ChannelView>(response, HttpStatusCode.Created)).Number);
        Assert.Equal([1, 2], numbers.Order());
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Creating_needs_admins_and_allowed_plus_the_user_flag(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var allowed = await rig.UserAsync(canCreate: true);
        var plain = await rig.UserAsync();

        var adminsOnly = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Post, "/channels", LiveTvApiRig.CreateBody(), allowed));
        await rig.SetCreatorsAsync(LiveTvCreators.AdminsAndAllowed);
        var withoutFlag = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Post, "/channels", LiveTvApiRig.CreateBody(), plain));
        var created = await rig.CreateChannelAsync(userId: allowed);

        Assert.Equal((HttpStatusCode.Forbidden, LiveTvErrors.CreateForbidden, (string?)null), adminsOnly);
        Assert.Equal((HttpStatusCode.Forbidden, LiveTvErrors.CreateForbidden, (string?)null), withoutFlag);
        Assert.Equal(allowed, created.OwnerUserId);
        Assert.True(created.CanEdit);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Create_validates_fields_and_members(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var disabled = await rig.UserAsync(disabled: true);

        async Task<string?> FieldAsync(object body)
        {
            var (status, code, field) = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Post, "/channels", body));
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Equal("request.invalid", code);
            return field;
        }

        Assert.Equal("roundStartMinutes", await FieldAsync(LiveTvApiRig.CreateBody(roundStartMinutes: 7)));
        Assert.Equal("timeZone", await FieldAsync(LiveTvApiRig.CreateBody(timeZone: "Mars/Olympus")));
        Assert.Equal("profileKey", await FieldAsync(LiveTvApiRig.CreateBody(profileKey: "4k")));
        Assert.Equal("name", await FieldAsync(LiveTvApiRig.CreateBody(name: "   ")));
        Assert.Equal("memberIds", await FieldAsync(LiveTvApiRig.CreateBody(memberIds: [Guid.CreateVersion7()])));
        Assert.Equal("memberIds", await FieldAsync(LiveTvApiRig.CreateBody(memberIds: [disabled])));
        Assert.Equal("number", await FieldAsync(LiveTvApiRig.CreateBody(number: 0)));
        await using var lease = await rig.ContextAsync();
        Assert.Equal(0, await lease.Db.Channels.CountAsync(Ct));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Patch_checks_the_version_and_clear_and_requests_a_rebuild_only_for_schedule_fields(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var channel = await rig.CreateChannelAsync();
        var created = await rig.SendAsync(HttpMethod.Patch, $"/channels/{channel.Id}", new { version = channel.Version, description = "Daily news" });
        var described = await rig.ReadAsync<ChannelView>(created);
        rig.ClearRecorded();

        var stale = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Patch, $"/channels/{channel.Id}", new { version = channel.Version, name = "X" }));
        var unknownClear = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Patch, $"/channels/{channel.Id}",
            new { version = described.Version, clear = new[] { "name" } }));
        var renamed = await rig.ReadAsync<ChannelView>(await rig.SendAsync(HttpMethod.Patch, $"/channels/{channel.Id}",
            new { version = described.Version, name = "Evening news", clear = new[] { "description" } }));
        var requestsAfterRename = rig.Requests.Requests.Count;
        var moved = await rig.ReadAsync<ChannelView>(await rig.SendAsync(HttpMethod.Patch, $"/channels/{channel.Id}",
            new { version = renamed.Version, timeZone = "America/New_York", roundStartMinutes = 15 }));

        Assert.Equal((HttpStatusCode.Conflict, LiveTvErrors.VersionConflict, (string?)null), stale);
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "clear"), unknownClear);
        Assert.Equal("Daily news", described.Description);
        Assert.Equal("Evening news", renamed.Name);
        Assert.Null(renamed.Description);
        Assert.Equal(described.Version + 1, renamed.Version);
        Assert.Equal(0, requestsAfterRename);
        Assert.Equal("America/New_York", moved.TimeZone);
        Assert.Equal(15, moved.RoundStartMinutes);
        Assert.Equal([new ChannelScheduleRequest(channel.Id, ChannelScheduleOperation.RebuildFrom, LiveTvApiRig.Now)], rig.Requests.Requests);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Owner_transfer_is_admin_only_checks_the_user_and_marks_the_rating_stale(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        await rig.SetCreatorsAsync(LiveTvCreators.AdminsAndAllowed);
        var owner = await rig.UserAsync(canCreate: true);
        var other = await rig.UserAsync();
        var disabled = await rig.UserAsync(disabled: true);
        var channel = await rig.CreateChannelAsync(userId: owner);
        rig.ClearRecorded();

        var byOwner = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Patch, $"/channels/{channel.Id}",
            new { version = channel.Version, ownerUserId = other }, owner));
        var unknown = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Patch, $"/channels/{channel.Id}",
            new { version = channel.Version, ownerUserId = Guid.CreateVersion7() }));
        var toDisabled = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Patch, $"/channels/{channel.Id}",
            new { version = channel.Version, ownerUserId = disabled }));
        var transferred = await rig.ReadAsync<ChannelView>(await rig.SendAsync(HttpMethod.Patch, $"/channels/{channel.Id}",
            new { version = channel.Version, ownerUserId = other }));

        Assert.Equal((HttpStatusCode.Forbidden, LiveTvErrors.EditForbidden, (string?)null), byOwner);
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "ownerUserId"), unknown);
        Assert.Equal((HttpStatusCode.BadRequest, "request.invalid", "ownerUserId"), toDisabled);
        Assert.Equal(other, transferred.OwnerUserId);
        Assert.True(transferred.RatingStale);
        Assert.Equal([new ChannelScheduleRequest(channel.Id, ChannelScheduleOperation.RebuildFrom, LiveTvApiRig.Now)], rig.Requests.Requests);
        var previousOwner = await LiveTvApiRig.ProblemAsync(await rig.SendAsync(HttpMethod.Get, $"/channels/{channel.Id}", userId: owner));
        Assert.Equal((HttpStatusCode.NotFound, LiveTvErrors.ChannelNotFound, (string?)null), previousOwner);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Narrowing_patch_publishes_updated_then_removed_and_delete_publishes_removed_without_audience(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var channel = await rig.CreateChannelAsync();
        rig.ClearRecorded();

        await rig.ReadAsync<ChannelView>(await rig.SendAsync(HttpMethod.Patch, $"/channels/{channel.Id}", new { version = channel.Version, visibility = "private" }));
        var patchEvents = rig.Events.ToList();
        rig.ClearRecorded();
        var deleted = await rig.SendAsync(HttpMethod.Delete, $"/channels/{channel.Id}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(2, patchEvents.Count);
        Assert.Equal(ChannelChange.Updated, patchEvents[0].Change);
        Assert.Equal(ChannelVisibility.Private, patchEvents[0].Audience!.Visibility);
        Assert.Equal(ChannelChange.Removed, patchEvents[1].Change);
        Assert.Equal(ChannelVisibility.Private, patchEvents[1].Audience!.Visibility);
        Assert.Equal(ChannelVisibility.AllUsers, patchEvents[1].Before!.Visibility);
        var removed = Assert.Single(rig.Events);
        Assert.Equal(ChannelChange.Removed, removed.Change);
        Assert.Null(removed.Audience);
        Assert.Equal(ChannelVisibility.Private, removed.Before!.Visibility);
        Assert.Equal(channel.Id, removed.ChannelId);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Delete_ends_open_channel_sessions_revoked_and_the_registry_reports_it(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var seed = new ScheduleSeed();
        var movies = seed.Library("movies");
        var movie = seed.Item(movies, ItemKind.Movie, "Movie");
        var version = seed.Version(movie);
        var channel = seed.Channel(rig.AdminId, 1);
        seed.Entry(channel, ScheduleSourceKind.Movie, movie.Id);
        await rig.SaveAsync(seed);
        var sessionId = Guid.CreateVersion7();
        var otherSession = Guid.CreateVersion7();
        await using (var lease = await rig.ContextAsync())
        {
            var device = new Device { UserId = rig.AdminId, Name = "TV", Platform = "web", CreatedAt = LiveTvApiRig.Now, LastSeenAt = LiveTvApiRig.Now };
            var other = new Device { UserId = rig.AdminId, Name = "Phone", Platform = "web", CreatedAt = LiveTvApiRig.Now, LastSeenAt = LiveTvApiRig.Now };
            lease.Db.Devices.AddRange(device, other);
            lease.Db.PlaybackSessions.AddRange(
                Session(sessionId, rig.AdminId, device.Id, movie.Id, version.Id, channel.Id),
                Session(otherSession, rig.AdminId, other.Id, movie.Id, version.Id, null));
            await lease.Db.SaveChangesAsync(Ct);
        }
        await rig.RestartAsync();
        var open = await rig.ReadAsync<SessionView>(await rig.SendAsync(HttpMethod.Get, $"/sessions/{sessionId}"));

        var deleted = await rig.SendAsync(HttpMethod.Delete, $"/channels/{channel.Id}");

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Null(open.EndReason);
        var ended = await rig.ReadAsync<SessionView>(await rig.SendAsync(HttpMethod.Get, $"/sessions/{sessionId}"));
        Assert.Equal(SessionEndReason.Revoked, ended.EndReason);
        var untouched = await rig.ReadAsync<SessionView>(await rig.SendAsync(HttpMethod.Get, $"/sessions/{otherSession}"));
        Assert.Null(untouched.EndReason);
        await using var check = await rig.ContextAsync();
        var row = await check.Db.PlaybackSessions.AsNoTracking().SingleAsync(s => s.Id == sessionId, Ct);
        Assert.Equal(SessionEndReason.Revoked, row.EndReason);
        Assert.Null(row.ChannelId);
        Assert.False(await check.Db.Channels.AnyAsync(c => c.Id == channel.Id, Ct));
        Assert.False(await check.Db.ScheduleBlocks.AnyAsync(b => b.ChannelId == channel.Id, Ct));
    }

    private static PlaybackSession Session(Guid id, Guid userId, Guid deviceId, Guid itemId, Guid versionId, Guid? channelId) => new()
    {
        Id = id, UserId = userId, DeviceId = deviceId, ItemId = itemId, MediaVersionId = versionId, Mode = PlaybackMode.DirectPlay,
        StartedAt = LiveTvApiRig.Now, LastStreamedAt = LiveTvApiRig.Now, ChannelId = channelId,
        Role = channelId is null ? PlaybackSessionRole.Normal : PlaybackSessionRole.Live,
    };

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Reset_enqueues_a_channel_schedule_job_with_operation_reset(DatabaseKind kind)
    {
        await using var rig = await LiveTvApiRig.StartAsync(kind, postgres);
        var channel = await rig.CreateChannelAsync();

        var accepted = await rig.ReadAsync<JobAcceptedBody>(await rig.SendAsync(HttpMethod.Post, $"/channels/{channel.Id}/reset"), HttpStatusCode.Accepted);

        await using var lease = await rig.ContextAsync();
        var job = await lease.Db.Jobs.AsNoTracking().SingleAsync(j => j.Id == accepted.JobId, Ct);
        Assert.Equal(JobKinds.ChannelSchedule, job.Kind);
        Assert.Equal(JobTargetTypes.Channel, job.TargetType);
        Assert.Equal(channel.Id, job.TargetId);
        var parameters = JsonSerializer.Deserialize<ChannelScheduleJobParameters>(job.Parameters, JobJson.Options)!;
        Assert.Equal(new ChannelScheduleJobParameters(ChannelScheduleOperation.Reset), parameters);
    }

    private sealed record JobAcceptedBody(Guid JobId);
}
