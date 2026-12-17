using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Data;
using Microsoft.EntityFrameworkCore;

namespace Snugshelf.Metadata;

/// <summary>
/// Einstellungen, die das Metadaten-Modul in <c>Library.Settings</c> und <c>Item.ExtraJson</c> auswertet (D48).
/// Die Schlüssel heißen wie im Serien-Handler (<c>EpisodeOrdering</c>, <c>FileNumbering</c>), der entscheidet, ob ein
/// Wechsel die Identität betrifft.
/// </summary>
public static partial class LibrarySettingKeys
{
    public const string EpisodeOrdering = EpisodeOrderingRules.EpisodeOrderingKey;
    public const string FileNumbering = EpisodeOrderingRules.FileNumberingKey;

    /// <summary>Sprache der Metadaten (TMDB <c>language</c>), z. B. <c>de-DE</c>. Leer = Sprache des Servers (D120).</summary>
    public const string Language = "Language";

    /// <summary>Standard der Datei-Nummerierung (D48, Sonarr nummeriert nach TVDB).</summary>
    public const string DefaultFileNumbering = EpisodeOrderingRules.DefaultFileNumbering;

    public static string? ReadString(JsonObject? settings, string key) => EpisodeOrderingRules.ReadString(settings, key);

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

    /// <summary>Sprache des Servers (D120) aus der einen Zeile <c>ServerSettings</c>.</summary>
    public static Task<string> ServerLanguageAsync(SnugshelfDbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.ServerSettings.AsNoTracking().Where(s => s.Id == ServerSettings.SingletonId).Select(s => s.MetadataLanguage)
            .SingleAsync(cancellationToken);
    }

    /// <summary>Bibliothek vor Server vor <c>en-US</c> (D120).</summary>
    public static string LanguageOf(JsonObject? librarySettings, string? serverLanguage) =>
        MetadataLanguages.Resolve(ReadString(librarySettings, Language), serverLanguage);

    [GeneratedRegex("^[a-z0-9]+\\.[a-z0-9-]+$")]
    internal static partial Regex PairPattern();
}

/// <summary>
/// Episodenordnungen, die Snugshelf ohne TVDB-Provider anbietet (D48): <c>tmdb.aired</c> (Standard) und <c>file</c>
/// (die Nummerierung der Dateien, ohne Zuordnung zu TMDB-Folgen). Ein späterer Provider meldet weitere. Regeln in
/// <see cref="EpisodeOrderingRules"/> (Core, auch für den Import, D93).
/// </summary>
public static class EpisodeOrderings
{
    public const string TmdbAired = EpisodeOrderingRules.TmdbAired;
    public const string File = EpisodeOrderingRules.File;

    public static IReadOnlyList<string> All { get; } = [TmdbAired, File];

    /// <inheritdoc cref="EpisodeOrderingRules.Effective"/>
    public static string Effective(JsonObject? librarySettings, JsonObject? showExtra) => EpisodeOrderingRules.Effective(librarySettings, showExtra);
}

/// <summary>Prüft die Einstellungen aus <see cref="LibrarySettingKeys"/> (400 <c>item.ordering_unavailable</c> bzw. <c>item.setting_invalid</c>).</summary>
public sealed class MetadataSettingsValidator(IItemKinds kinds) : ISettingsValidator
{
    private readonly IItemKinds _kinds = kinds ?? throw new ArgumentNullException(nameof(kinds));

    public SettingsError? ValidateLibrarySettings(string libraryType, JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings[LibrarySettingKeys.Language] is { } language
            && (LibrarySettingKeys.ReadString(settings, LibrarySettingKeys.Language) is not { } text || !MetadataLanguages.IsValid(text)))
            return new SettingsError(ItemErrors.SettingInvalid, $"Language '{language}' is not a language tag like de-DE.");
        var isShows = _kinds.ForLibraryType(libraryType).Any(d => d.Role == ItemKindRole.Series);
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
        return Ordering(extra, _kinds.RoleOf(kind) == ItemKindRole.Series);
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
