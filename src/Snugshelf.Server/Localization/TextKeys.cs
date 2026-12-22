namespace Snugshelf.Server.Localization;

/// <summary>
/// Keys of the server texts (<c>Localization/Texts/&lt;lang&gt;/*.json</c>). Partial: each area adds its own file
/// (<c>TextKeys.Browse.cs</c> next to <c>view.browse.json</c>); a test demands a constant per catalogue key and the
/// reverse, in both languages.
/// </summary>
public static partial class TextKeys
{
    public const string CommonEmptyShelf = "common.empty_shelf";

    public const string LabelsMinutes = "labels.runtime.minutes";
    public const string LabelsHours = "labels.runtime.hours";
    public const string LabelsHoursMinutes = "labels.runtime.hours_minutes";
    public const string LabelsSeconds = "labels.duration.seconds";
    public const string LabelsRemaining = "labels.remaining";
    public const string LabelsEpisodeCode = "labels.episode_code";

    public const string LabelsCountEpisodes = "labels.count.episodes";
    public const string LabelsCountSeasons = "labels.count.seasons";
    public const string LabelsCountTitles = "labels.count.titles";
    public const string LabelsCountMinutes = "labels.count.minutes";

    public const string LabelsDeleteAt = "labels.delete_at";
    public const string LabelsRelativeNow = "labels.relative.now";
    public const string LabelsRelativeMinutesAgo = "labels.relative.minutes_ago";
    public const string LabelsRelativeHoursAgo = "labels.relative.hours_ago";
    public const string LabelsRelativeDaysAgo = "labels.relative.days_ago";
    public const string LabelsRelativeInMinutes = "labels.relative.in_minutes";
    public const string LabelsRelativeInHours = "labels.relative.in_hours";
    public const string LabelsRelativeInDays = "labels.relative.in_days";

    public const string LabelsAvailabilityAvailable = "labels.availability.available";
    public const string LabelsAvailabilityPartial = "labels.availability.partial";
    public const string LabelsAvailabilityRequested = "labels.availability.requested";
    public const string LabelsAvailabilityAdding = "labels.availability.adding";
    public const string LabelsAvailabilityAvailableUhd = "labels.availability.available_uhd";
    public const string LabelsAvailabilityPartialUhd = "labels.availability.partial_uhd";
    public const string LabelsAvailabilityRequestedUhd = "labels.availability.requested_uhd";
    public const string LabelsAvailabilityAddingUhd = "labels.availability.adding_uhd";

    public const string LabelsQualityStandard = "labels.quality.standard";
    public const string LabelsQualityUhd = "labels.quality.uhd";
    public const string LabelsAgeRating = "labels.age_rating";

    public const string LabelsStatusPending = "labels.status.pending";
    public const string LabelsStatusApproved = "labels.status.approved";
    public const string LabelsStatusSent = "labels.status.sent";
    public const string LabelsStatusAvailable = "labels.status.available";
    public const string LabelsStatusDeclined = "labels.status.declined";
    public const string LabelsStatusFailed = "labels.status.failed";
    public const string LabelsStatusRequested = "labels.status.requested";
    public const string LabelsStatusFailedGeneric = "labels.status.failed_generic";

    public const string LabelsUnknownTitle = "labels.unknown_title";
    public const string LabelsUnknownSender = "labels.unknown_sender";
    public const string LabelsDeviceCurrent = "labels.device.current";
    public const string LabelsDeviceLastSeen = "labels.device.last_seen";
    public const string LabelsDeviceRevoked = "labels.device.revoked";
    public const string LabelsApiKeyValid = "labels.api_key.valid";
    public const string LabelsApiKeyInvalid = "labels.api_key.invalid";
    public const string LabelsApiKeyLastUsed = "labels.api_key.last_used";
    public const string LabelsTextRequestAvailable = "labels.text.request_available";
    public const string LabelsTextRequestAvailableUhd = "labels.text.request_available_uhd";
    public const string LabelsTextEpisodeOnShelf = "labels.text.episode_on_shelf";
    public const string LabelsTextEpisodeAired = "labels.text.episode_aired";
    public const string LabelsTextFeedEntry = "labels.text.feed_entry";
    public const string LabelsTextYouTubeVideo = "labels.text.youtube_video";
    public const string LabelsTextYouTubeVideoGeneric = "labels.text.youtube_video_generic";
    public const string LabelsTextRecommendation = "labels.text.recommendation";
    public const string LabelsTextOther = "labels.text.other";

    public const string ProblemViewCatalogueRequired = "problems.view.catalogue_required";
    public const string ProblemViewNotFound = "problems.view.not_found";
    public const string ProblemViewFormatUnsupported = "problems.view.format_unsupported";
    public const string ProblemCatalogueUnknown = "problems.catalogue.unknown";
    public const string ProblemCataloguePrimitivesMissing = "problems.catalogue.primitives_missing";
    public const string ProblemSocialReportOwn = "problems.social.report_own";
    public const string ProblemSocialBlockSelf = "problems.social.block_self";
    public const string ProblemSocialBlockUnknownUser = "problems.social.block_unknown_user";
}
