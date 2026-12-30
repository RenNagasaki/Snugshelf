using Snugshelf.Core.Paths;

namespace Snugshelf.Server.Api.Arr;

// The addon answers with types of its own; these are the shapes of the public API it has to match.

/// <summary>The *arr product of an instance.</summary>
public enum ArrKind
{
    Sonarr,
    Radarr,
}

/// <summary>Radarr <c>minimumAvailability</c> values a target may send.</summary>
public enum ArrMinimumAvailability
{
    Announced,
    InCinemas,
    Released,
}

/// <summary>Sonarr <c>seriesType</c> values.</summary>
public enum ArrSeriesType
{
    Standard,
    Daily,
    Anime,
}

/// <summary>An instance as <c>/integrations/arr</c> shows it. The API key never leaves the server, the webhook secret only when it is issued.</summary>
public sealed record ArrInstanceView(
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
/// A request target (D145). Radarr fields are <c>null</c> on Sonarr targets and the other way round.
/// <see cref="Warnings"/> holds codes such as <see cref="ArrProblemCodes.TargetRootOutsideLibraries"/>.
/// </summary>
public sealed record ArrRequestTargetView(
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
    bool TagRequestsWithUser = false);

/// <summary>
/// Input for creating and changing a request target. Omitted Radarr/Sonarr fields take their defaults (<c>released</c>,
/// <c>standard</c>, season folders and search on add on). <see cref="Version"/> is required on change.
/// </summary>
public sealed record ArrRequestTargetInput(
    string? Name,
    bool? Is4K,
    bool? IsDefault,
    int? QualityProfileId,
    string? RootFolderPath,
    IReadOnlyList<int>? Tags,
    ArrMinimumAvailability? MinimumAvailability,
    ArrSeriesType? SeriesType,
    bool? SeasonFolders,
    int? AnimeQualityProfileId,
    string? AnimeRootFolderPath,
    IReadOnlyList<int>? AnimeTags,
    bool? SearchOnAdd,
    long? Version,
    bool? TagRequestsWithUser = null);

/// <summary>The instances that cover a library (D145); <see cref="Kind"/> is <c>null</c> for a library type without *arr kind.</summary>
public sealed record ArrLibraryCoverageView(Guid LibraryId, ArrKind? Kind, IReadOnlyList<Guid> InstanceIds, bool Complete);

/// <summary>
/// Input for creating and changing an instance. <see cref="Kind"/> is fixed after creation, an empty <see cref="ApiKey"/> on
/// change keeps the stored one, <see cref="PathMappings"/> is the complete list (<c>From</c> = *arr path, <c>To</c> = Snugshelf path).
/// </summary>
public sealed record ArrInstanceInput(
    ArrKind? Kind,
    string? Name,
    string? BaseUrl,
    string? ApiKey,
    IReadOnlyList<PathMapping>? PathMappings,
    bool? RemoveEntryAfterDelete);

/// <summary>A created instance with its webhook secret in plain text, only in this answer.</summary>
public sealed record ArrInstanceCreated(ArrInstanceView Instance, string WebhookSecret);

/// <summary>A renewed webhook secret in plain text, only in this answer.</summary>
public sealed record ArrWebhookSecret(string WebhookSecret);

/// <summary>Result of the connection test. An error of the instance is no error of the request (200 with <see cref="Code"/>).</summary>
public sealed record ArrTestResult(
    bool Success,
    string? Code,
    string? Message,
    string? AppName,
    string? Version,
    IReadOnlyList<ArrTestRootFolder> RootFolders,
    IReadOnlyList<ArrTestQualityProfile> QualityProfiles,
    IReadOnlyList<ArrTestTag> Tags,
    ArrOwnershipSummary? Ownership);

public sealed record ArrTestQualityProfile(int Id, string Name);

public sealed record ArrTestTag(int Id, string Label);

/// <summary>All entries of the instance, those under a library folder of its kind and those without a fitting path mapping.</summary>
public sealed record ArrOwnershipSummary(int Entries, int UnderLibraries, int Unmapped);

/// <summary>A root folder of the instance; <see cref="LocalExists"/> tells whether its mapping is right.</summary>
public sealed record ArrTestRootFolder(string Path, bool Accessible, string? LocalPath, bool LocalExists);

/// <summary>What a webhook call caused: folders noted for a partial scan and ignored paths (outside every library folder).</summary>
public sealed record ArrWebhookOutcome(string EventType, int Folders, int Ignored);
