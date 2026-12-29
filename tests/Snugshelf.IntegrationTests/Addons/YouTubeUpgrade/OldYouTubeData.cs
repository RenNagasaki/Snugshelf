using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Data;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.IntegrationTests.YouTube;

namespace Snugshelf.IntegrationTests.Addons.YouTubeUpgrade;

/// <summary>
/// What the image with the built-in YouTube code left in its database: a library, the OAuth client, an active link with a
/// mute, seen ids, notifications and watched states (<see cref="Linked"/>), one in <c>needs-relink</c> (<see cref="Broken"/>),
/// an active one of a user who switched the notifications off (<see cref="Second"/>), a user without a link and a queued
/// feed job. Kinds, states and purposes are literals of the stored format and must not follow renamed constants.
/// </summary>
internal sealed record OldYouTubeData(Guid Library, Guid Linked, Guid Broken, Guid Second, Guid Unlinked, Guid Job)
{
    public const string LinkedToken = "1//fake-rt";
    public const string BrokenToken = "1//fake-broken-rt";
    public const string SecondToken = "1//fake-second-rt";
    public const string OldNotification = "youtube-video";
    public const string OldJob = "youtube-feeds";

    public static readonly DateTimeOffset SeededAt = new(2026, 12, 16, 18, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Runs on the host of the old image, whose keys encrypt the token and the client secret.</summary>
    public static async Task<OldYouTubeData> SeedAsync(ItemHost old)
    {
        await using var db = await old.ContextAsync();
        var library = new Library { Name = "YouTube", Type = "youtube", CreatedAt = SeededAt };
        var (linked, broken, second, unlinked) = (User("linked"), User("broken"), User("second", """{"off":["youtube-video"]}"""), User("unlinked"));
        User[] users = [linked, broken, second, unlinked];
        db.Add(library);
        db.AddRange(users.AsEnumerable<object>());
        db.UserLibraryAccess.AddRange(users.Select(u => new UserLibraryAccess { UserId = u.Id, LibraryId = library.Id }));
        db.YouTubeAccountLinks.AddRange(
            Link(old, linked.Id, LinkedToken),
            Link(old, broken.Id, BrokenToken, l => (l.State, l.RelinkReason, l.NeedsRelinkSince) = ("needs-relink", "youtube.grant_revoked", SeededAt.AddDays(-5))),
            Link(old, second.Id, SecondToken));
        db.YouTubeChannelMutes.AddRange(Mute(linked.Id, YouTubeHosts.ChannelB), Mute(broken.Id, YouTubeHosts.ChannelA));
        db.YouTubeSeenVideos.AddRange(
            Seen(linked.Id, "AAAAAAAAAA1", YouTubeHosts.ChannelA), Seen(linked.Id, "BBBBBBBBBB1", YouTubeHosts.ChannelB), Seen(second.Id, "AAAAAAAAAA1", YouTubeHosts.ChannelA));
        db.UserNotifications.AddRange(Notification(linked.Id, library.Id, "AAAAAAAAAA1"), Notification(linked.Id, library.Id, "BBBBBBBBBB1", SeededAt.AddHours(-1)));
        db.FeedEntryStates.AddRange(State(linked.Id, "AAAAAAAAAA1", watched: true), State(linked.Id, "BBBBBBBBBB1", position: 90), State(second.Id, "AAAAAAAAAA1", watched: true));
        var job = QueuedJob();
        db.Jobs.Add(job);
        await db.SaveChangesAsync(Ct);
        var secret = Protect(old, "youtube-oauth", FakeYouTube.ClientSecret);
        await db.ServerSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.YouTubeOAuthClientId, FakeYouTube.ClientId)
            .SetProperty(s => s.YouTubeOAuthClientSecretEncrypted, secret), Ct);
        return new OldYouTubeData(library.Id, linked.Id, broken.Id, second.Id, unlinked.Id, job.Id);
    }

    /// <summary>One more linked user with a mute and a seen id.</summary>
    public static async Task<Guid> SeedLeavingAsync(ItemHost old)
    {
        await using var db = await old.ContextAsync();
        var user = User("leaving");
        db.AddRange(user, Link(old, user.Id, "1//fake-leaving-rt"), Mute(user.Id, YouTubeHosts.ChannelA), Seen(user.Id, "AAAAAAAAAA1", YouTubeHosts.ChannelA));
        await db.SaveChangesAsync(Ct);
        return user.Id;
    }

    public static YouTubeAccountLink Link(ItemHost old, Guid user, string token, Action<YouTubeAccountLink>? change = null)
    {
        var link = new YouTubeAccountLink
        {
            UserId = user, RefreshTokenEncrypted = Protect(old, "youtube-account", token), ClientIdAtLink = FakeYouTube.ClientId, State = "active",
            LinkedAt = SeededAt.AddDays(-15), FeedBaselineAt = SeededAt.AddDays(-15), GoogleChannelId = "UCownownownownownownownw", Title = "Mein Kanal",
            TitleRefreshedAt = SeededAt.AddHours(-3),
        };
        change?.Invoke(link);
        return link;
    }

    public static YouTubeChannelMute Mute(Guid user, string channel) => new() { UserId = user, ChannelId = channel, CreatedAt = SeededAt.AddDays(-2) };

    public static YouTubeSeenVideo Seen(Guid user, string video, string channel) =>
        new() { UserId = user, VideoId = video, ChannelId = channel, SeenAt = SeededAt.AddMinutes(-30) };

    public static UserNotification Notification(Guid user, Guid library, string video, DateTimeOffset? readAt = null) => new()
    {
        UserId = user, Kind = OldNotification, DedupeKey = "yt:" + video, PayloadJson = $$"""{"videoId":"{{video}}","channelId":"{{YouTubeHosts.ChannelA}}"}""",
        TargetLibraryId = library, CreatedAt = SeededAt.AddHours(-2), ReadAt = readAt,
    };

    public static FeedEntryState State(Guid user, string video, bool watched = false, int? position = null) => new()
    {
        UserId = user, SourceKind = "snugshelf.youtube", ExternalId = video, WatchedAt = watched ? SeededAt.AddDays(-1) : null, PositionSeconds = position,
        UpdatedAt = SeededAt.AddDays(-1),
    };

    public static Job QueuedJob() => new() { Kind = OldJob, State = JobState.Queued, CreatedAt = SeededAt };

    private static string Protect(ItemHost old, string purpose, string value) =>
        old.Host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector(purpose).Protect(value);

    private static User User(string name, string? prefs = null) => new()
    {
        Name = name, NameKey = Core.Entities.User.NormalizeName(name), Role = UserRole.User, CreatedAt = SeededAt, NotificationPrefs = prefs,
    };
}

/// <summary>The old link of a user as the previous image reads it, with the token it decrypts.</summary>
internal sealed record OldLink(Guid UserId, string State, string? Reason, string? Title, string ClientId, string Token);

/// <summary>Everything the previous image reads of YouTube: tables, the OAuth client and its secret, rows in id order.</summary>
internal sealed record OldImageView(string? ClientId, string? ClientSecret, IReadOnlyList<OldLink> Links, IReadOnlyList<StoredMute> Mutes,
    IReadOnlyList<(Guid UserId, string VideoId)> Seen, int Notifications)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<OldImageView> ReadAsync(ItemHost old)
    {
        var protection = old.Host.Services.GetRequiredService<IDataProtectionProvider>();
        await using var db = await old.ContextAsync();
        var settings = await db.ServerSettings.AsNoTracking().SingleAsync(Ct);
        var links = await db.YouTubeAccountLinks.AsNoTracking().OrderBy(l => l.UserId).ToListAsync(Ct);
        var mutes = await db.YouTubeChannelMutes.AsNoTracking().OrderBy(m => m.UserId).ThenBy(m => m.ChannelId).ToListAsync(Ct);
        var seen = await db.YouTubeSeenVideos.AsNoTracking().OrderBy(v => v.UserId).ThenBy(v => v.VideoId).ToListAsync(Ct);
        return new OldImageView(settings.YouTubeOAuthClientId, protection.CreateProtector("youtube-oauth").Unprotect(settings.YouTubeOAuthClientSecretEncrypted!),
            [.. links.Select(l => new OldLink(l.UserId, l.State, l.RelinkReason, l.Title, l.ClientIdAtLink,
                protection.CreateProtector("youtube-account").Unprotect(l.RefreshTokenEncrypted)))],
            [.. mutes.Select(m => new StoredMute(m.UserId, m.ChannelId))], [.. seen.Select(v => (v.UserId, v.VideoId))],
            await db.UserNotifications.CountAsync(n => n.Kind == OldYouTubeData.OldNotification, Ct));
    }
}
