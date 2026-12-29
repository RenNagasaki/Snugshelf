using System.Text.Json.Serialization;

namespace Snugshelf.Addons.YouTube;

/// <summary>
/// A user's account link. <see cref="Id"/> is new for every link and relink; the host compares it with the rows of earlier
/// images, so the member stays in every schema version until those are dropped.
/// </summary>
internal sealed record YouTubeLink(
    Guid Id,
    string? ChannelId,
    string? Title,
    DateTimeOffset? TitleRefreshedAt,
    DateTimeOffset FeedBaselineAt,
    string ClientIdAtLink,
    string State,
    string? Reason,
    DateTimeOffset LinkedAt,
    DateTimeOffset? NeedsRelinkSince)
{
    public const string Active = "active";

    public const string NeedsRelink = "needs-relink";

    [JsonIgnore]
    public bool IsActive => State == Active;
}

/// <summary>The stored Google OAuth client; its client secret is a secret of the addon.</summary>
internal sealed record YouTubeOAuthClient(string ClientId);
