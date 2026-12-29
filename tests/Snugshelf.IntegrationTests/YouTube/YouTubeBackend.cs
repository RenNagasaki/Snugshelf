using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Snugshelf.Core.Data;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Jobs;
using Snugshelf.Core.Security;
using Snugshelf.Data.Addons;
using Snugshelf.Data.YouTube;
using Snugshelf.IntegrationTests.Metadata;
using Snugshelf.Server.Addons.Hosting;

namespace Snugshelf.IntegrationTests.YouTube;

/// <summary>A stored account link. <see cref="RefreshToken"/> is decrypted (null when unreadable), <see cref="RefreshTokenStored"/> as it lies in the database.</summary>
internal sealed record StoredLink(string State, string? Reason, string? ChannelId, string? Title, string ClientId, DateTimeOffset LinkedAt, DateTimeOffset FeedBaselineAt,
    DateTimeOffset? NeedsRelinkSince, string? RefreshToken, string RefreshTokenStored);

internal sealed record StoredMute(Guid UserId, string ChannelId);

internal sealed record StoredSeen(Guid UserId, string VideoId, string ChannelId, DateTimeOffset SeenAt);

internal enum AccountEvent
{
    Linked,
    Relinked,
    Unlinked,
}

internal sealed record AccountAudit(AccountEvent Event, Guid? UserId, string Detail);

/// <summary>
/// The one place that knows how the server implements YouTube: names of its HTTP client, jobs, lock, audit and notification
/// kinds, and where links, mutes and seen ids lie. The tests of this folder use only HTTP, core tables and these members.
/// </summary>
internal static class YouTubeBackend
{
    public const string HttpClientName = "addon:" + YouTubeStoreLayout.AddonId + ":youtube";

    /// <summary>The <see cref="FeedEntryState.SourceKind"/> of the watched states.</summary>
    public const string SourceKind = YouTubeStoreLayout.AddonId;

    public const string FeedsJobKind = YouTubeStoreLayout.AddonId + ":feeds";

    public const string NotificationKind = YouTubeStoreLayout.AddonId + ":video";

    private const string NotificationCheckJobKind = YouTubeStoreLayout.AddonId + ":notification-check";

    /// <summary>The housekeeping counter that adds up the steps of all addons.</summary>
    private const string RetentionStep = "addons";

    private const string TokenRow = AddonSecretStore.KeyPrefix + YouTubeStoreLayout.RefreshTokenSecret;

    private static readonly Dictionary<SecurityAuditKind, AccountEvent> AuditKinds = new()
    {
        [SecurityAuditKind.From(YouTubeStoreLayout.AddonId + ":account-linked")] = AccountEvent.Linked,
        [SecurityAuditKind.From(YouTubeStoreLayout.AddonId + ":account-relinked")] = AccountEvent.Relinked,
        [SecurityAuditKind.From(YouTubeStoreLayout.AddonId + ":account-unlinked")] = AccountEvent.Unlinked,
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The key of the lock that link, unlink and the feed job of a user share.</summary>
    public static string LinkLockKey(Guid user) => JobLockKeys.Addon(JobLockKeys.AddonRankMin, YouTubeStoreLayout.AddonId, "account", user.ToString("D"));

    /// <summary>Moves the clock without firing timers, so no timer starts a job next to the ones a test starts.</summary>
    public static void MoveClock(FakeTimeProvider clock, DateTimeOffset to) => clock.AdjustTime(to);

    public static void MoveClock(FakeTimeProvider clock, TimeSpan by) => clock.AdjustTime(clock.GetUtcNow() + by);

    public static Task<Guid> StartFeedsAsync(ItemHost host) => EnqueueAsync(host, FeedsJobKind);

    /// <summary>One run of the feed job over all links; returns its counters.</summary>
    public static async Task<IReadOnlyDictionary<string, long>> RunFeedsAsync(ItemHost host) => await CountersAsync(host, await StartFeedsAsync(host));

    /// <summary>The nightly retention; returns how many YouTube rows it deleted.</summary>
    public static async Task<long> RunRetentionAsync(ItemHost host) =>
        (await CountersAsync(host, await EnqueueAsync(host, JobKinds.Housekeeping)))[RetentionStep];

    /// <summary>The daily check for notifications of vanished videos; returns how many it deleted.</summary>
    public static async Task<long> RunNotificationCheckAsync(ItemHost host) =>
        (await CountersAsync(host, await EnqueueAsync(host, NotificationCheckJobKind)))["deleted"];

    public static async Task<IReadOnlyDictionary<string, long>> CountersAsync(ItemHost host, Guid job) =>
        JsonSerializer.Deserialize<Dictionary<string, long>>((await host.WaitForJobAsync(job)).Result!)!;

    private static async Task<Guid> EnqueueAsync(ItemHost host, string kind) =>
        (await host.Host.Services.GetRequiredService<IJobScheduler>().EnqueueAsync(new JobRequest(kind), Ct)).JobId;

    public static async Task<StoredLink?> StoredLinkAsync(ItemHost host, Guid user)
    {
        var rows = (await RowsAsync(host)).Where(d => d.UserId == user).ToDictionary(d => d.Name, d => d.Value);
        if (!rows.TryGetValue(YouTubeStoreLayout.LinkKey, out var stored))
            return null;
        var link = JsonSerializer.Deserialize<YouTubeStoredLink>(stored, JsonSerializerOptions.Web)!;
        var token = JsonSerializer.Deserialize<string>(rows[TokenRow])!;
        return new StoredLink(link.State, link.Reason, link.ChannelId, link.Title, link.ClientIdAtLink, link.LinkedAt, link.FeedBaselineAt, link.NeedsRelinkSince,
            Decrypt(host, token), token);
    }

    /// <summary>The users with a stored link, in id order.</summary>
    public static async Task<List<Guid>> LinkedUsersAsync(ItemHost host) =>
        [.. (await RowsAsync(host)).Where(d => d.Name == YouTubeStoreLayout.LinkKey).Select(d => d.UserId).Order()];

    public static async Task<List<StoredMute>> MutesAsync(ItemHost host) =>
        [.. (await RowsAsync(host)).Where(d => d.Name == YouTubeStoreLayout.MutesKey)
            .SelectMany(d => JsonNode.Parse(d.Value)!.AsObject().Select(mute => new StoredMute(d.UserId, mute.Key)))
            .OrderBy(m => m.UserId).ThenBy(m => m.ChannelId, StringComparer.Ordinal)];

    public static async Task<List<StoredSeen>> SeenAsync(ItemHost host) =>
        [.. (await RowsAsync(host)).Where(d => d.Name.StartsWith(YouTubeStoreLayout.SeenKeyPrefix, StringComparison.Ordinal))
            .SelectMany(d => JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, DateTimeOffset>>>(d.Value)!
                .SelectMany(channel => channel.Value.Select(video => new StoredSeen(d.UserId, video.Key, channel.Key, video.Value))))
            .OrderBy(v => v.UserId).ThenBy(v => v.VideoId, StringComparer.Ordinal)];

    /// <summary>Replaces the stored refresh token with text the key ring cannot decrypt.</summary>
    public static async Task BreakStoredTokenAsync(ItemHost host, Guid user)
    {
        await using var db = await host.ContextAsync();
        Assert.Equal(1, await db.AddonData.Where(d => d.AddonId == YouTubeStoreLayout.AddonId && d.UserId == user && d.Key == TokenRow)
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.Value, "\"CfDJ8garbage\""), Ct));
    }

    /// <summary>The audit entries of account links, oldest first.</summary>
    public static async Task<List<AccountAudit>> AuditAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        var rows = await db.SecurityAudits.AsNoTracking().ToListAsync(Ct);
        return [.. rows.Where(a => AuditKinds.ContainsKey(a.Kind)).OrderBy(a => a.At).ThenBy(a => AuditKinds[a.Kind])
            .Select(a => new AccountAudit(AuditKinds[a.Kind], a.UserId, a.Detail))];
    }

    /// <summary>The user's YouTube states in the export as <c>{ videoId, watchedAt, positionSeconds, updatedAt }</c>.</summary>
    public static JsonArray ExportedStates(JsonNode export) =>
        [.. export["feeds"]!["states"]!.AsArray().Where(s => s!["sourceKind"]!.GetValue<string>() == SourceKind).Select(s => new JsonObject
        {
            ["videoId"] = s!["externalId"]!.DeepClone(),
            ["watchedAt"] = s["watchedAt"]?.DeepClone(),
            ["positionSeconds"] = s["positionSeconds"]?.DeepClone(),
            ["updatedAt"] = s["updatedAt"]!.DeepClone(),
        })];

    /// <summary>
    /// Stores an active link with the token of <see cref="FakeYouTube"/> without the consent round trip and without a feed job,
    /// for view tests whose clock already stands after the link date.
    /// </summary>
    public static async Task StoreLinkAsync(ItemHost host, Guid user, DateTimeOffset linkedAt)
    {
        var link = new YouTubeStoredLink(Guid.CreateVersion7(), null, "Mein Kanal", linkedAt, linkedAt, FakeYouTube.ClientId, YouTubeAccountLink.Active, null, linkedAt, null);
        await using var db = await host.ContextAsync();
        db.AddonData.Add(AddonData.Create(YouTubeStoreLayout.AddonId, AddonDataScope.User, YouTubeStoreLayout.LinkKey, YouTubeStoreLayout.Serialize(link), linkedAt,
            userId: user));
        await db.SaveChangesAsync(Ct);
        await host.Host.Services.GetRequiredService<AddonSecretStore>()
            .SetForUserAsync(YouTubeStoreLayout.AddonId, user, YouTubeStoreLayout.RefreshTokenSecret, "1//fake-rt", Cipher(host), Ct);
    }

    /// <summary>What the copy leaves behind for a linked user: the old link with the id of the stored one, a mute and a seen id.</summary>
    public static async Task SeedOldRowsAsync(ItemHost host, Guid user)
    {
        await using var db = await host.ContextAsync();
        var stored = await db.AddonData.Where(d => d.AddonId == YouTubeStoreLayout.AddonId && d.UserId == user && d.Key == YouTubeStoreLayout.LinkKey)
            .Select(d => d.Value).SingleAsync(Ct);
        var link = new YouTubeAccountLink
        {
            UserId = user, RefreshTokenEncrypted = "old", ClientIdAtLink = FakeYouTube.ClientId, State = YouTubeAccountLink.Active, LinkedAt = YouTubeHosts.Start,
            FeedBaselineAt = YouTubeHosts.Start,
        };
        db.Add(link);
        db.Entry(link).Property(l => l.Id).CurrentValue = YouTubeStoreLayout.LinkId(stored)!.Value;
        db.Add(new YouTubeChannelMute { UserId = user, ChannelId = YouTubeHosts.ChannelA, CreatedAt = YouTubeHosts.Start });
        db.Add(new YouTubeSeenVideo { UserId = user, VideoId = YouTubeHosts.Video(1), ChannelId = YouTubeHosts.ChannelA, SeenAt = YouTubeHosts.Start });
        await db.SaveChangesAsync(Ct);
    }

    private sealed record UserRow(Guid UserId, string Name, string Value);

    private static async Task<List<UserRow>> RowsAsync(ItemHost host)
    {
        await using var db = await host.ContextAsync();
        return await db.AddonData.AsNoTracking().Where(d => d.AddonId == YouTubeStoreLayout.AddonId && d.Scope == AddonDataScope.User)
            .Select(d => new UserRow(d.UserId!.Value, d.Key, d.Value)).ToListAsync(Ct);
    }

    private static string? Decrypt(ItemHost host, string stored)
    {
        try
        {
            return Cipher(host).Unprotect(stored);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static AddonSecretCipher Cipher(ItemHost host) =>
        AddonSecrets.Cipher(host.Host.Services.GetRequiredService<IDataProtectionProvider>(), YouTubeStoreLayout.AddonId);
}
