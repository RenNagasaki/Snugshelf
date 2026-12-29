using System.Security.Cryptography;
using System.Text;

namespace Snugshelf.Addons.YouTube;

/// <summary>Keys of the store rows and names of the secrets in store schema version 1; the host's data copy writes the same.</summary>
internal static class YouTubeStoreKeys
{
    /// <summary>User row: <see cref="YouTubeLink"/>.</summary>
    public const string Link = "link";

    /// <summary>User row: channel id to the time its bell was switched off; absent without a mute.</summary>
    public const string Mutes = "mutes";

    /// <summary>User rows <c>seen/0</c> to <c>seen/f</c>: channel id to video id to the last sighting; absent without an entry.</summary>
    public const string SeenPrefix = "seen/";

    /// <summary>Global row: <see cref="YouTubeOAuthClient"/>; absent without a client id.</summary>
    public const string OAuthClient = "oauth-client";

    /// <summary>User secret.</summary>
    public const string RefreshToken = "refresh-token";

    /// <summary>Global secret.</summary>
    public const string OAuthClientSecret = "oauth-client-secret";

    public static IReadOnlyList<string> AllSeen { get; } = [.. "0123456789abcdef".Select(digit => SeenPrefix + digit)];

    /// <summary>The row of a channel: the first hex digit of the SHA-256 of its id.</summary>
    public static string Seen(string channelId)
    {
        ArgumentException.ThrowIfNullOrEmpty(channelId);
        return SeenPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(channelId)))[0];
    }
}
