using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;

namespace Snugshelf.Metadata;

/// <summary>
/// Einstellungen, die das Metadaten-Modul in <c>Library.Settings</c> und <c>Item.ExtraJson</c> auswertet (D48).
/// Die Schlüssel heißen wie im Serien-Handler (<c>EpisodeOrdering</c>, <c>FileNumbering</c>), der entscheidet, ob ein
/// Wechsel die Identität betrifft.
/// </summary>
public static partial class LibrarySettingKeys
{
    public const string EpisodeOrdering = "EpisodeOrdering";
    public const string FileNumbering = "FileNumbering";

    /// <summary>Sprache der Metadaten (TMDB <c>language</c>), z. B. <c>de-DE</c>. Standard <c>en-US</c>.</summary>
    public const string Language = "Language";

    public const string DefaultLanguage = "en-US";

    /// <summary>Standard der Datei-Nummerierung (D48, Sonarr nummeriert nach TVDB).</summary>
    public const string DefaultFileNumbering = "tvdb.aired";

    public static string? ReadString(JsonObject? settings, string key) =>
        settings?[key] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    public static JsonObject? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string LanguageOf(JsonObject? librarySettings) => ReadString(librarySettings, Language) ?? DefaultLanguage;

    [GeneratedRegex("^[a-z]{2}(-[A-Z]{2})?$")]
    internal static partial Regex LanguagePattern();

    [GeneratedRegex("^[a-z0-9]+\\.[a-z0-9-]+$")]
    internal static partial Regex PairPattern();
}

/// <summary>
/// Episodenordnungen, die Snugshelf ohne TVDB-Provider anbietet (D48): <c>tmdb.aired</c> (Standard) und <c>file</c>
/// (die Nummerierung der Dateien, ohne Zuordnung zu TMDB-Folgen). Ein späterer Provider meldet weitere.
/// </summary>
public static class EpisodeOrderings
{
    public const string TmdbAired = "tmdb.aired";
    public const string File = "file";

    public static IReadOnlyList<string> All { get; } = [TmdbAired, File];

    /// <summary>Wirksame Ordnung einer Serie: eigene in <c>Item.ExtraJson</c>, sonst die der Bibliothek, sonst <see cref="TmdbAired"/>.</summary>
    public static string Effective(JsonObject? librarySettings, JsonObject? showExtra) =>
        LibrarySettingKeys.ReadString(showExtra, LibrarySettingKeys.EpisodeOrdering)
        ?? LibrarySettingKeys.ReadString(librarySettings, LibrarySettingKeys.EpisodeOrdering)
        ?? TmdbAired;
}

/// <summary>Prüft die Einstellungen aus <see cref="LibrarySettingKeys"/> (400 <c>item.ordering_unavailable</c> bzw. <c>item.setting_invalid</c>).</summary>
public sealed class MetadataSettingsValidator : ISettingsValidator
{
    public SettingsError? ValidateLibrarySettings(string libraryType, JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings[LibrarySettingKeys.Language] is { } language
            && (LibrarySettingKeys.ReadString(settings, LibrarySettingKeys.Language) is not { } text || !LibrarySettingKeys.LanguagePattern().IsMatch(text)))
            return new SettingsError(ItemErrors.SettingInvalid, $"Language '{language}' is not a language tag like de-DE.");
        var isShows = libraryType == LibraryTypeNames.Shows;
        if (Ordering(settings, isShows) is { } error)
            return error;
        if (settings[LibrarySettingKeys.FileNumbering] is { } numbering)
        {
            if (!isShows)
                return new SettingsError(ItemErrors.SettingInvalid, "FileNumbering is a setting of show libraries.");
            if (LibrarySettingKeys.ReadString(settings, LibrarySettingKeys.FileNumbering) is not { } pair || !LibrarySettingKeys.PairPattern().IsMatch(pair))
                return new SettingsError(ItemErrors.SettingInvalid, $"FileNumbering '{numbering}' is not a pair like tvdb.aired.");
        }
        return null;
    }

    public SettingsError? ValidateItemSettings(ItemKind kind, JsonObject extra)
    {
        ArgumentNullException.ThrowIfNull(extra);
        return Ordering(extra, kind == ItemKind.Show);
    }

    private static SettingsError? Ordering(JsonObject settings, bool allowed)
    {
        if (settings[LibrarySettingKeys.EpisodeOrdering] is not { } node)
            return null;
        if (!allowed)
            return new SettingsError(ItemErrors.SettingInvalid, "EpisodeOrdering is a setting of shows.");
        return LibrarySettingKeys.ReadString(settings, LibrarySettingKeys.EpisodeOrdering) is { } value && EpisodeOrderings.All.Contains(value)
            ? null
            : new SettingsError(ItemErrors.OrderingUnavailable, $"Episode ordering '{node}' is not available, use one of: {string.Join(", ", EpisodeOrderings.All)}.");
    }
}
