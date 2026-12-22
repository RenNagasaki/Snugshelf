using Snugshelf.Core.Metadata;
using Snugshelf.Core.Notifications;
using Snugshelf.Data.Notifications;
using Snugshelf.Data.Social;
using Snugshelf.Integrations.Feeds.Fetch;
using Snugshelf.Integrations.YouTube;
using Snugshelf.Server.Addons.Registries;

namespace Snugshelf.Server.Localization;

/// <summary>
/// The texts of a notification kind (D168): its label for the switches and the line of one entry (the raw list's
/// <c>text</c>, VIEWS.md 9.2 <c>labels.text</c>). Core kinds from the server texts; an addon kind <c>&lt;addonId&gt;:&lt;name&gt;</c>
/// takes its label from the addon's <c>notificationKinds.&lt;name&gt;</c> (else the kind itself) and its line from its
/// details source (else the generic line).
/// </summary>
public interface INotificationTexts : INotificationLines
{
    string Label(string kind, string language);
}

public sealed class NotificationTexts(IServerTexts texts, AddonRegistry addons) : INotificationTexts
{
    public const string AddonLabelPrefix = "notificationKinds.";

    private static readonly IReadOnlyDictionary<string, string> CoreLabels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [NotificationKinds.Recommendation] = TextKeys.OtherNotificationsKindRecommendation,
        [NotificationKinds.RequestAvailable] = TextKeys.OtherNotificationsKindRequestAvailable,
        [NotificationKinds.EpisodeOnShelf] = TextKeys.OtherNotificationsKindEpisodeOnShelf,
        [NotificationKinds.EpisodeAired] = TextKeys.OtherNotificationsKindEpisodeAired,
        [NotificationKinds.FeedEntry] = TextKeys.OtherNotificationsKindFeedEntry,
        [NotificationKinds.YouTubeVideo] = TextKeys.OtherNotificationsKindYouTubeVideo,
    };

    public string Label(string kind, string language)
    {
        ArgumentNullException.ThrowIfNull(kind);
        if (CoreLabels.TryGetValue(kind, out var key))
            return texts.Format(language, key);
        var colon = kind.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || addons.Find(kind[..colon]) is not { } addon)
            return kind;
        var label = AddonLabelPrefix + kind[(colon + 1)..];
        return addon.Texts.Contains(language, label) || addon.Texts.Contains(UiLanguages.Default, label) ? addon.Texts.Format(language, label) : kind;
    }

    public string Line(string kind, string? title, IReadOnlyDictionary<string, string> details, string? sourceText, string language)
    {
        ArgumentNullException.ThrowIfNull(kind);
        ArgumentNullException.ThrowIfNull(details);
        if (!string.IsNullOrWhiteSpace(sourceText))
            return sourceText;
        var shown = title ?? texts.Format(language, TextKeys.LabelsUnknownTitle);
        string Detail(string name) => details.TryGetValue(name, out var value) ? value : string.Empty;
        Dictionary<string, object?> Episode() => new()
        {
            ["show"] = shown,
            ["season"] = Detail(NotificationDetailKeys.Season),
            ["episode"] = Detail(NotificationDetailKeys.Episode),
        };
        return kind switch
        {
            NotificationKinds.YouTubeVideo when title is null => texts.Format(language, TextKeys.LabelsTextYouTubeVideoGeneric),
            NotificationKinds.RequestAvailable => texts.Format(language,
                Detail(NotificationDetailKeys.Quality) == "4k" ? TextKeys.LabelsTextRequestAvailableUhd : TextKeys.LabelsTextRequestAvailable,
                new Dictionary<string, object?> { ["title"] = shown }),
            NotificationKinds.EpisodeOnShelf => texts.Format(language, TextKeys.LabelsTextEpisodeOnShelf, Episode()),
            NotificationKinds.EpisodeAired => texts.Format(language, TextKeys.LabelsTextEpisodeAired, Episode()),
            NotificationKinds.FeedEntry when Detail(FeedEntryDetails.SourceTitle) is { Length: > 0 } source =>
                texts.Format(language, TextKeys.LabelsTextFeedEntry, new Dictionary<string, object?> { ["source"] = source, ["title"] = shown }),
            NotificationKinds.YouTubeVideo when Detail(YouTubeVideoDetails.ChannelTitle) is { Length: > 0 } channel =>
                texts.Format(language, TextKeys.LabelsTextYouTubeVideo, new Dictionary<string, object?> { ["channel"] = channel, ["title"] = shown }),
            NotificationKinds.Recommendation => texts.Format(language, TextKeys.LabelsTextRecommendation, new Dictionary<string, object?>
            {
                ["from"] = Detail(RecommendationDetailKeys.FromName) is { Length: > 0 } from && !string.IsNullOrWhiteSpace(from)
                    ? from
                    : texts.Format(language, TextKeys.LabelsUnknownSender),
                ["title"] = shown,
            }),
            _ => texts.Format(language, TextKeys.LabelsTextOther, new Dictionary<string, object?> { ["title"] = shown }),
        };
    }
}
