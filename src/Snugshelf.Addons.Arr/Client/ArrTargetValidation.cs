using System.Text.Json;

namespace Snugshelf.Addons.Arr;

/// <summary>The fields of a request target as given, before defaults: the shape of a target settings JSON with every key optional.</summary>
internal sealed record ArrTargetFields(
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
    bool? TagRequestsWithUser = null);

/// <summary>
/// A refused target or override value: the code, the English message, the variant of the text <c>problems.&lt;code&gt;.&lt;variant&gt;</c>
/// (<c>null</c> = the text of the code) with its arguments, and the body field it names, if any.
/// </summary>
internal sealed record ArrValidationError(
    string Code, string Message, string? Variant = null, IReadOnlyDictionary<string, object?>? Arguments = null, string? Field = null);

/// <summary>The answer of a validation: exactly one of the JSON to store and the refusal.</summary>
internal sealed record ArrValidation(string? NormalizedJson, ArrValidationError? Error);

/// <summary>
/// The static rules of request target settings and request overrides (D145, D146): everything that needs no call to the
/// instance. Profiles, root folders and tags are checked live by the caller that can reach the instance.
/// </summary>
internal static class ArrTargetValidation
{
    public const int MaxOverrideTags = 100;

    /// <summary>The fields of the kind, a known enum value, a profile and a root folder of at most the allowed length.</summary>
    public static ArrValidationError? CheckTarget(ArrKind kind, ArrTargetFields fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var radarr = kind == ArrKind.Radarr;
        var foreign = radarr
            ? fields.SeriesType is not null || fields.SeasonFolders is not null || fields.AnimeQualityProfileId is not null
                || fields.AnimeRootFolderPath is not null || fields.AnimeTags is { Count: > 0 }
            : fields.MinimumAvailability is not null;
        if (foreign)
        {
            return radarr
                ? new(ArrErrors.TargetFieldInvalid, "Sonarr fields do not fit a Radarr instance.", "series_fields")
                : new(ArrErrors.TargetFieldInvalid, "minimumAvailability is a Radarr field.", "movie_fields");
        }
        if ((fields.MinimumAvailability is { } availability && !Enum.IsDefined(availability)) || (fields.SeriesType is { } type && !Enum.IsDefined(type)))
            return new(ArrErrors.TargetFieldInvalid, "Unknown minimumAvailability or seriesType.", "unknown_value");
        if (fields.QualityProfileId is null)
            return new(ArrErrors.TargetProfileInvalid, "qualityProfileId is required.", "required");
        if (string.IsNullOrWhiteSpace(fields.RootFolderPath) || fields.RootFolderPath.Length > ArrTargetSettings.MaxRootFolderLength
            || fields.AnimeRootFolderPath is { Length: > ArrTargetSettings.MaxRootFolderLength })
            return new(ArrErrors.TargetRootInvalid, "rootFolderPath is required.", "required", Max(ArrTargetSettings.MaxRootFolderLength));
        return null;
    }

    /// <summary>
    /// The stored settings of checked <paramref name="fields"/> with the defaults of the kind; the root folders as the caller
    /// resolved them (the instance's spelling when it was asked).
    /// </summary>
    public static ArrTargetSettings Normalize(ArrKind kind, ArrTargetFields fields, string rootFolderPath, string? animeRootFolderPath)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var radarr = kind == ArrKind.Radarr;
        return new ArrTargetSettings
        {
            QualityProfileId = fields.QualityProfileId ?? throw new ArgumentException("The fields are not checked.", nameof(fields)),
            RootFolderPath = rootFolderPath,
            Tags = [.. (fields.Tags ?? []).Distinct().Order()],
            SearchOnAdd = fields.SearchOnAdd ?? true,
            TagRequestsWithUser = fields.TagRequestsWithUser ?? false,
            MinimumAvailability = radarr ? fields.MinimumAvailability ?? ArrMinimumAvailability.Released : null,
            SeriesType = radarr ? null : fields.SeriesType ?? ArrSeriesType.Standard,
            SeasonFolders = radarr ? null : fields.SeasonFolders ?? true,
            AnimeQualityProfileId = radarr ? null : fields.AnimeQualityProfileId,
            AnimeRootFolderPath = radarr ? null : animeRootFolderPath,
            AnimeTags = radarr ? [] : [.. (fields.AnimeTags ?? []).Distinct().Order()],
        };
    }

    /// <summary>A target settings JSON of the request backend: <see cref="CheckTarget"/>, then <see cref="Normalize"/> with the roots as given.</summary>
    public static ArrValidation ValidateSettings(ArrKind kind, string settingsJson)
    {
        if (Parse<ArrTargetFields>(settingsJson) is not { } fields)
            return Refused(new(ArrErrors.TargetFieldInvalid, "The target settings are no JSON object of request target fields."));
        return CheckTarget(kind, fields) is { } error
            ? Refused(error)
            : new ArrValidation(Normalize(kind, fields, fields.RootFolderPath!, fields.AnimeRootFolderPath).Write(), null);
    }

    /// <summary>A positive profile, a root folder of 1 to the allowed length and at most <see cref="MaxOverrideTags"/> positive tags.</summary>
    public static ArrValidationError? CheckOverrides(int? qualityProfileId, string? rootFolderPath, IReadOnlyList<int>? tags)
    {
        if (qualityProfileId is <= 0)
            return new(ArrErrors.OverridesInvalid, "qualityProfileId must be positive.", "profile", Field: "qualityProfileId");
        if (rootFolderPath is not null && (string.IsNullOrWhiteSpace(rootFolderPath) || rootFolderPath.Length > ArrTargetSettings.MaxRootFolderLength))
        {
            return new(ArrErrors.OverridesInvalid, $"rootFolderPath needs 1 to {ArrTargetSettings.MaxRootFolderLength} characters.", "root_folder",
                Max(ArrTargetSettings.MaxRootFolderLength), "rootFolderPath");
        }
        if (tags is not null && (tags.Count > MaxOverrideTags || tags.Any(t => t <= 0)))
            return new(ArrErrors.OverridesInvalid, $"tags lists at most {MaxOverrideTags} positive tag ids.", "tags", Max(MaxOverrideTags), "tags");
        return null;
    }

    /// <summary>
    /// A request's overrides JSON: <see cref="CheckOverrides"/>, then the stored form (root trimmed, tags distinct and
    /// ascending); no override gives <c>{}</c>.
    /// </summary>
    public static ArrValidation ValidateOverrides(string overridesJson)
    {
        if (Parse<ArrRequestOverrides>(overridesJson) is not { } overrides)
            return Refused(new(ArrErrors.OverridesInvalid, "The overrides are no JSON object of request fields.", "json"));
        if (CheckOverrides(overrides.QualityProfileId, overrides.RootFolderPath, overrides.Tags) is { } error)
            return Refused(error);
        return new ArrValidation(new ArrRequestOverrides
        {
            QualityProfileId = overrides.QualityProfileId,
            RootFolderPath = overrides.RootFolderPath?.Trim(),
            Tags = overrides.Tags is null ? null : [.. overrides.Tags.Distinct().Order()],
        }.Write(), null);
    }

    private static ArrValidation Refused(ArrValidationError error) => new(null, error);

    private static Dictionary<string, object?> Max(int value) => new(StringComparer.Ordinal) { ["max"] = value };

    // Unlike ArrSettingsJson.Parse a JSON value other than an object is refused too (e.g. "null" or an array).
    private static T? Parse<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Deserialize<T>(ArrSettingsJson.Options) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
