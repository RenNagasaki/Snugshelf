namespace Snugshelf.Addons.Arr;

// Names and order of the members are the public API: the host declares the same shapes in Api/Arr/ArrSchemas.cs.

internal sealed record ArrInstanceView(
    Guid Id,
    ArrKind Kind,
    string Name,
    string BaseUrl,
    IReadOnlyList<PathMapping> PathMappings,
    bool RemoveEntryAfterDelete,
    bool HasWebhookSecret,
    DateTimeOffset CreatedAt,
    IReadOnlyList<ArrRequestTargetView> Targets);

/// <summary>
/// Radarr fields are <c>null</c> on Sonarr targets and the other way round. <see cref="Warnings"/> holds codes such as
/// <see cref="ArrErrors.TargetRootOutsideLibraries"/>.
/// </summary>
internal sealed record ArrRequestTargetView(
    Guid Id,
    Guid InstanceId,
    ArrKind Kind,
    string Name,
    bool Is4K,
    bool IsDefault,
    int QualityProfileId,
    string RootFolderPath,
    IReadOnlyList<int> Tags,
    ArrMinimumAvailability? MinimumAvailability,
    ArrSeriesType? SeriesType,
    bool? SeasonFolders,
    int? AnimeQualityProfileId,
    string? AnimeRootFolderPath,
    IReadOnlyList<int> AnimeTags,
    bool SearchOnAdd,
    long Version,
    IReadOnlyList<string> Warnings,
    DateTimeOffset CreatedAt,
    bool TagRequestsWithUser);

/// <summary>A target as sent; an omitted value takes its default, <see cref="Version"/> is required on change.</summary>
internal sealed record ArrRequestTargetInput(
    string? Name = null,
    bool? Is4K = null,
    bool? IsDefault = null,
    int? QualityProfileId = null,
    string? RootFolderPath = null,
    IReadOnlyList<int>? Tags = null,
    ArrMinimumAvailability? MinimumAvailability = null,
    ArrSeriesType? SeriesType = null,
    bool? SeasonFolders = null,
    int? AnimeQualityProfileId = null,
    string? AnimeRootFolderPath = null,
    IReadOnlyList<int>? AnimeTags = null,
    bool? SearchOnAdd = null,
    long? Version = null,
    bool? TagRequestsWithUser = null)
{
    public ArrTargetFields ToFields() => new(QualityProfileId, RootFolderPath, Tags, MinimumAvailability, SeriesType, SeasonFolders, AnimeQualityProfileId,
        AnimeRootFolderPath, AnimeTags, SearchOnAdd, TagRequestsWithUser);
}

internal sealed record ArrLibraryCoverageView(Guid LibraryId, ArrKind? Kind, IReadOnlyList<Guid> InstanceIds, bool Complete);

/// <summary>
/// An instance as sent. <see cref="Kind"/> is fixed after creation, an empty <see cref="ApiKey"/> on change keeps the stored one,
/// <see cref="PathMappings"/> is the complete list.
/// </summary>
internal sealed record ArrInstanceInput(
    ArrKind? Kind = null,
    string? Name = null,
    string? BaseUrl = null,
    string? ApiKey = null,
    IReadOnlyList<PathMapping?>? PathMappings = null,
    bool? RemoveEntryAfterDelete = null);

internal sealed record ArrInstanceCreated(ArrInstanceView Instance, string WebhookSecret);

internal sealed record ArrWebhookSecret(string WebhookSecret);

/// <summary>A problem of the instance is no error of the request: <see cref="Success"/> is <c>false</c> and <see cref="Code"/> says why.</summary>
internal sealed record ArrTestResult(
    bool Success,
    string? Code,
    string? Message,
    string? AppName,
    string? Version,
    IReadOnlyList<ArrTestRootFolder> RootFolders,
    IReadOnlyList<ArrTestQualityProfile> QualityProfiles,
    IReadOnlyList<ArrTestTag> Tags,
    ArrOwnershipSummary? Ownership);

internal sealed record ArrTestQualityProfile(int Id, string Name);

internal sealed record ArrTestTag(int Id, string Label);

/// <summary>All entries of the instance, those under a library folder of its kind and those without a fitting path mapping.</summary>
internal sealed record ArrOwnershipSummary(int Entries, int UnderLibraries, int Unmapped);

/// <summary>A root folder of the instance; <see cref="LocalExists"/> tells whether its mapping is right.</summary>
internal sealed record ArrTestRootFolder(string Path, bool Accessible, string? LocalPath, bool LocalExists);

/// <summary>Folders noted for a partial scan and ignored paths (outside every library folder of the kind).</summary>
internal sealed record ArrWebhookOutcome(string EventType, int Folders, int Ignored);
