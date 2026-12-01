using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Playback;
using Snugshelf.Data;
using Snugshelf.Data.Playback;
using Snugshelf.IntegrationTests.Auth;
using Snugshelf.IntegrationTests.Database;
using Snugshelf.IntegrationTests.Playback;
using Snugshelf.IntegrationTests.Postgres;

namespace Snugshelf.IntegrationTests.LiveTv;

/// <summary>
/// Per-device session indexes (D136): a normal start without <c>preloadFor</c> replaces every open session of the device,
/// a <c>Live</c> and a <c>Preloaded</c> one included, through <see cref="PlaybackSessionStore.StartAsync"/> and through
/// <c>decide</c>. Both providers.
/// </summary>
public sealed class LiveTvSessionIndexTests(PostgresFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Open(Guid Live, Guid Preloaded);

    /// <summary>An open <c>Live</c> and an open <c>Preloaded</c> session of a channel on the device, inserted directly.</summary>
    private static async Task<Open> AddOpenSessionsAsync(AuthHost host, Guid userId, Guid deviceId, PlaybackMedia media)
    {
        var now = host.Clock.GetUtcNow();
        await using var db = await host.DbAsync(Ct);
        var channel = new Channel
        {
            Number = 1, Name = "One", OwnerUserId = userId, Visibility = ChannelVisibility.AllUsers, Epoch = now, TimeZone = "UTC",
            ProfileKey = "1080p", CreatedAt = now, UpdatedAt = now,
        };
        db.Channels.Add(channel);
        PlaybackSession Session(PlaybackSessionRole role, PlaybackMode mode) => new()
        {
            UserId = userId, DeviceId = deviceId, ItemId = media.ItemId, MediaVersionId = media.VersionId, Mode = mode, Role = role,
            ChannelId = channel.Id, StartedAt = now, LastStreamedAt = now,
        };
        var live = Session(PlaybackSessionRole.Live, PlaybackMode.Live);
        var preloaded = Session(PlaybackSessionRole.Preloaded, PlaybackMode.DirectPlay);
        db.PlaybackSessions.AddRange(live, preloaded);
        await db.SaveChangesAsync(Ct);
        return new Open(live.Id, preloaded.Id);
    }

    private static async Task AssertOnlyOpenAsync(AuthHost host, Guid deviceId, Guid expected, Open replaced)
    {
        await using var db = await host.DbAsync(Ct);
        var open = await db.PlaybackSessions.Where(s => s.DeviceId == deviceId && s.EndedAt == null).Select(s => s.Id).ToListAsync(Ct);
        Assert.Equal([expected], open);
        var ended = await db.PlaybackSessions.Where(s => s.Id == replaced.Live || s.Id == replaced.Preloaded)
            .Select(s => new { s.EndReason, s.EndedAt }).ToListAsync(Ct);
        Assert.Equal(2, ended.Count);
        Assert.All(ended, s => Assert.Equal(SessionEndReason.Replaced, s.EndReason));
        Assert.All(ended, s => Assert.NotNull(s.EndedAt));
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Store_start_replaces_the_live_and_the_preloaded_session_of_the_device(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var open = await AddOpenSessionsAsync(host, admin.UserId, admin.DeviceId, media);
        var decision = new PlaybackDecision(PlaybackMode.DirectPlay, [], null, null, null, false);

        var started = await host.Service<PlaybackSessionStore>().StartAsync(
            new PlaybackStart(admin.UserId, admin.DeviceId, media.ItemId, media.VersionId, decision, false, null, null), Ct);

        var stored = started.Value!;
        Assert.Equal(new[] { open.Live, open.Preloaded }.Order(), stored.Replaced.Order());
        Assert.Equal(PlaybackSessionChangeKind.Replaced, stored.Kind);
        Assert.Equal((PlaybackSessionRole.Normal, (Guid?)null), (stored.Session.Role, stored.Session.ChannelId));
        await AssertOnlyOpenAsync(host, admin.DeviceId, stored.Session.Id, open);
    }

    [Theory]
    [ClassData(typeof(AllDatabaseKinds))]
    public async Task Decide_replaces_the_live_and_the_preloaded_session_of_the_device(DatabaseKind kind)
    {
        var (host, admin) = await PlaybackHarness.StartAsync(kind, postgres, Ct);
        await using var _ = host;
        var media = await PlaybackHarness.AddMovieAsync(host, admin, Ct);
        var open = await AddOpenSessionsAsync(host, admin.UserId, admin.DeviceId, media);

        var decided = await PlaybackHarness.DecideAsync(host, admin, media.ItemId, Ct);

        await AssertOnlyOpenAsync(host, admin.DeviceId, decided.SessionId, open);
        await using var db = await host.DbAsync(Ct);
        var session = await db.PlaybackSessions.SingleAsync(s => s.Id == decided.SessionId, Ct);
        Assert.Equal(PlaybackSessionRole.Normal, session.Role);
    }
}
