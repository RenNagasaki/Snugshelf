using Snugshelf.Core.Paths;

namespace Snugshelf.IntegrationTests.Arr;

/// <summary><c>kind</c> of an instance as the API names it.</summary>
public enum ArrApp
{
    Sonarr,
    Radarr,
}

/// <summary><c>minimumAvailability</c> of a Radarr target.</summary>
internal enum ArrAvailability
{
    Announced,
    InCinemas,
    Released,
}

/// <summary><c>seriesType</c> of a Sonarr target.</summary>
internal enum ArrSeriesKind
{
    Standard,
    Daily,
    Anime,
}

internal static class ArrApps
{
    /// <summary>The stored <c>ExternalService.Kind</c>.</summary>
    public static string KindKey(this ArrApp app) => app == ArrApp.Radarr ? "radarr" : "sonarr";

    /// <summary>The stored <c>ExternalServiceTarget.ContentKind</c>.</summary>
    public static string ContentKind(this ArrApp app) => app == ArrApp.Radarr ? "movie" : "series";
}

/// <summary>A path mapping as the API takes it (<c>From</c> = *arr path, <c>To</c> = Snugshelf path).</summary>
internal sealed record ArrMapping(string From, string To);

internal sealed record ArrInstanceData(
    Guid Id,
    ArrApp Kind,
    string Name,
    string BaseUrl,
    IReadOnlyList<PathMapping> PathMappings,
    bool RemoveEntryAfterDelete,
    bool HasWebhookSecret,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ArrTargetData> Targets);

internal sealed record ArrTargetData(
    Guid Id,
    Guid InstanceId,
    ArrApp Kind,
    string Name,
    bool Is4K,
    bool IsDefault,
    int QualityProfileId,
    string RootFolderPath,
    IReadOnlyList<int> Tags,
    ArrAvailability? MinimumAvailability,
    ArrSeriesKind? SeriesType,
    bool? SeasonFolders,
    int? AnimeQualityProfileId,
    string? AnimeRootFolderPath,
    IReadOnlyList<int> AnimeTags,
    bool SearchOnAdd,
    long Version,
    IReadOnlyList<string> Warnings,
    DateTimeOffset CreatedAt,
    bool TagRequestsWithUser);

internal sealed record ArrCreatedData(ArrInstanceData Instance, string WebhookSecret);

internal sealed record ArrSecretData(string WebhookSecret);

internal sealed record ArrCoverageData(Guid LibraryId, ArrApp? Kind, IReadOnlyList<Guid> InstanceIds, bool Complete);

internal sealed record ArrWebhookData(string EventType, int Folders, int Ignored);

internal sealed record ArrTestData(
    bool Success,
    string? Code,
    string? Message,
    string? AppName,
    string? Version,
    IReadOnlyList<ArrRootData> RootFolders,
    IReadOnlyList<ArrProfileData> QualityProfiles,
    IReadOnlyList<ArrTagData> Tags,
    ArrOwnershipData? Ownership);

internal sealed record ArrRootData(string Path, bool Accessible, string? LocalPath, bool LocalExists);

internal sealed record ArrProfileData(int Id, string Name);

internal sealed record ArrTagData(int Id, string Label);

internal sealed record ArrOwnershipData(int Entries, int UnderLibraries, int Unmapped);
