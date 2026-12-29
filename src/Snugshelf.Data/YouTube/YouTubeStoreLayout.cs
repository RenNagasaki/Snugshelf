using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Snugshelf.Core.Entities;
using Snugshelf.Data.Addons;

namespace Snugshelf.Data.YouTube;

/// <summary>
/// The <c>user</c> row <see cref="YouTubeStoreLayout.LinkKey"/>. <see cref="Id"/> is the id of the old link row for a
/// copied link and a new one for every link and relink made by the addon.
/// </summary>
public sealed record YouTubeStoredLink(
    Guid Id,
    string? ChannelId,
    string? Title,
    DateTimeOffset? TitleRefreshedAt,
    DateTimeOffset FeedBaselineAt,
    string ClientIdAtLink,
    string State,
    string? Reason,
    DateTimeOffset LinkedAt,
    DateTimeOffset? NeedsRelinkSince);

/// <summary>The <c>global</c> row <see cref="YouTubeStoreLayout.OAuthClientKey"/>; absent without a client id.</summary>
public sealed record YouTubeStoredOAuthClient(string ClientId);

/// <summary>A map row that fits the value limit and how many of the oldest entries that cost.</summary>
public sealed record YouTubeStoredMap(string Json, int Kept, int Dropped);

/// <summary>
/// Store schema version 1 of the addon <c>snugshelf.youtube</c>, as the data copy of the first load writes it. The addon
/// cannot reference this type, it reads and writes the same JSON: camelCase names, null members written, times ISO 8601
/// with the offset <c>+00:00</c> and at most microseconds.
/// <code>
/// user row "link" (state "active" or "needs-relink"; reason a youtube.* code, null while active):
/// {"id":"0193d0a0-0000-7000-8000-000000000001","channelId":"UCownownownownownownownw","title":"My channel",
///  "titleRefreshedAt":"2026-12-15T20:00:00+00:00","feedBaselineAt":"2026-12-01T08:30:00.123456+00:00",
///  "clientIdAtLink":"client-1.apps.example","state":"active","reason":null,
///  "linkedAt":"2026-12-01T08:30:00.123456+00:00","needsRelinkSince":null}
///
/// user row "mutes" (channel id to the time the bell was switched off), absent without a mute:
/// {"UCaaaaaaaaaaaaaaaaaaaaaa":"2026-12-02T10:00:00+00:00"}
///
/// user rows "seen/0" to "seen/f" (channel id to video id to the last sighting), a row absent without an entry:
/// {"UCaaaaaaaaaaaaaaaaaaaaaa":{"video000001":"2026-12-16T19:30:00+00:00"}}
///
/// global row "oauth-client", absent without a client id:
/// {"clientId":"client-1.apps.example"}
///
/// user secret "refresh-token": absent when the old token was unreadable
/// global secret "oauth-client-secret": absent when none was stored or it was unreadable
/// </code>
/// Every later schema version keeps the member <c>id</c> of <c>link</c> until the old tables are dropped, because
/// <see cref="YouTubeOldRows"/> compares it.
/// </summary>
public static class YouTubeStoreLayout
{
    public const string AddonId = "snugshelf.youtube";

    public const int Version = 1;

    public const string LinkKey = "link";

    public const string MutesKey = "mutes";

    public const string SeenKeyPrefix = "seen/";

    public const string OAuthClientKey = "oauth-client";

    public const string RefreshTokenSecret = "refresh-token";

    public const string OAuthClientSecret = "oauth-client-secret";

    public static readonly TimeSpan SeenMaxAge = TimeSpan.FromDays(30);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The <c>seen</c> row of a channel: the first lowercase hex digit of the SHA-256 of its UTF-8 id.</summary>
    public static string SeenKey(string channelId)
    {
        ArgumentException.ThrowIfNullOrEmpty(channelId);
        return SeenKeyPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(channelId)))[0];
    }

    public static string Serialize(YouTubeStoredLink link) => JsonSerializer.Serialize(link, Json);

    public static string Serialize(YouTubeStoredOAuthClient client) => JsonSerializer.Serialize(client, Json);

    /// <summary>The <c>mutes</c> row, without the oldest ones that would exceed <see cref="AddonStoreService.MaxValueBytes"/>.</summary>
    public static YouTubeStoredMap Mutes(IEnumerable<YouTubeChannelMute> mutes) =>
        Fit([.. mutes.OrderByDescending(m => m.CreatedAt).ThenBy(m => m.ChannelId, StringComparer.Ordinal)],
            kept => JsonSerializer.Serialize(Sorted(kept, m => m.ChannelId, m => m.CreatedAt), Json));

    /// <summary>One <c>seen</c> row, without the oldest entries that would exceed <see cref="AddonStoreService.MaxValueBytes"/>.</summary>
    public static YouTubeStoredMap Seen(IEnumerable<YouTubeSeenVideo> videos) =>
        Fit([.. videos.OrderByDescending(v => v.SeenAt).ThenBy(v => v.VideoId, StringComparer.Ordinal)],
            kept => JsonSerializer.Serialize(
                Sorted(kept.GroupBy(v => v.ChannelId, StringComparer.Ordinal), c => c.Key, c => Sorted(c, v => v.VideoId, v => v.SeenAt)), Json));

    /// <summary>The <c>id</c> of a stored <c>link</c> row of any schema version, <c>null</c> when it cannot be read.</summary>
    public static Guid? LinkId(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("id", out var id)
                && id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var value)
                ? value
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static SortedDictionary<string, TValue> Sorted<T, TValue>(IEnumerable<T> source, Func<T, string> key, Func<T, TValue> value) =>
        new(source.ToDictionary(key, value, StringComparer.Ordinal), StringComparer.Ordinal);

    private static YouTubeStoredMap Fit<T>(List<T> newestFirst, Func<IEnumerable<T>, string> serialize)
    {
        var json = serialize(newestFirst);
        if (Fits(json))
            return new YouTubeStoredMap(json, newestFirst.Count, 0);
        var (fits, exceeds) = (0, newestFirst.Count);
        while (exceeds - fits > 1)
        {
            var middle = fits + (exceeds - fits) / 2;
            if (Fits(serialize(newestFirst.Take(middle))))
                fits = middle;
            else
                exceeds = middle;
        }
        return new YouTubeStoredMap(serialize(newestFirst.Take(fits)), fits, newestFirst.Count - fits);
    }

    private static bool Fits(string json) => Encoding.UTF8.GetByteCount(json) <= AddonStoreService.MaxValueBytes;
}
