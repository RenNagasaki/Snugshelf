using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Metadata.Providers;
using Snugshelf.Core.Problems;
using Snugshelf.Metadata.Providers;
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
/// Checks the settings the metadata module reads (D48, D169 (4), (8)): <c>Language</c> as a language tag;
/// <c>MetadataProviders</c> as a list of provider ids registered at this start, without duplicates, each serving a kind
/// of the library type (400 <c>library.settings_invalid</c>); <c>EpisodeOrdering</c> (shows only) as <c>file</c> or an
/// ordering of an active provider in the effective list (400 <c>item.ordering_unavailable</c>), on the library and per
/// series; <c>FileNumbering</c> as a pair. Only new or changed values are refused: an unchanged stored list or ordering
/// passes even when its provider is missing or inactive. Activity is the provider's own <c>IsActive</c> here (the write
/// check is synchronous); an addon that is disabled right now is refused by the refresh, not by the write.
/// </summary>
public sealed class MetadataSettingsValidator(IItemKinds kinds, IMetadataProviderRegistry registry, IMetadataProviders providers) : ISettingsValidator
{
    public SettingsError? ValidateLibrarySettings(Library library, JsonObject settings)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(settings);
        var libraryType = library.Type;
        var stored = LibrarySettingKeys.Parse(library.Settings);
        if (settings[LibrarySettingKeys.Language] is { } language
            && (LibrarySettingKeys.ReadString(settings, LibrarySettingKeys.Language) is not { } text || !MetadataLanguages.IsValid(text)))
            return Refused(ItemErrors.SettingInvalid, $"Language '{language}' is not a language tag like de-DE.", LibrarySettingKeys.Language,
                ProblemText.Of("problems.item.setting_invalid.language_tag", ("value", Shown(language))));
        if (Providers(libraryType, settings, stored) is { } providersError)
            return providersError;
        var isShows = kinds.ForLibraryType(libraryType).Any(d => d.Role == ItemKindRole.Series);
        if (Ordering(libraryType, settings, settings, stored, isShows) is { } error)
            return error;
        if (settings[LibrarySettingKeys.FileNumbering] is { } numbering)
        {
            if (!isShows)
                return Refused(ItemErrors.SettingInvalid, "FileNumbering is a setting of show libraries.", LibrarySettingKeys.FileNumbering,
                    ProblemText.Of("problems.item.setting_invalid.file_numbering_shows_only"));
            if (LibrarySettingKeys.ReadString(settings, LibrarySettingKeys.FileNumbering) is not { } pair || !LibrarySettingKeys.PairPattern().IsMatch(pair))
                return Refused(ItemErrors.SettingInvalid, $"FileNumbering '{numbering}' is not a pair like tvdb.aired.", LibrarySettingKeys.FileNumbering,
                    ProblemText.Of("problems.item.setting_invalid.file_numbering_pair", ("value", Shown(numbering))));
        }
        return null;
    }

    public SettingsError? ValidateItemSettings(Library library, ItemKind kind, JsonObject extra, JsonObject? storedExtra)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(extra);
        return Ordering(library.Type, extra, LibrarySettingKeys.Parse(library.Settings), storedExtra, kinds.RoleOf(kind) == ItemKindRole.Series);
    }

    private SettingsError? Providers(string libraryType, JsonObject settings, JsonObject? stored)
    {
        if (settings[CoreLibrarySettings.MetadataProviders] is not { } node)
            return null;
        if (CoreLibrarySettings.ReadProviders(settings) is not { } ids)
            return Refused(LibrarySettingsErrors.SettingsInvalid, $"MetadataProviders '{node.ToJsonString()}' is not a list of provider ids.",
                CoreLibrarySettings.MetadataProviders, ProblemText.Of("problems.library.settings_invalid.providers_not_list"));
        if (!CoreLibrarySettings.ProvidersChanged(stored, settings))
            return null;
        var typeKinds = kinds.ForLibraryType(libraryType).Select(d => d.Kind.Value).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ids)
        {
            if (!seen.Add(id))
                return Refused(LibrarySettingsErrors.SettingsInvalid, $"MetadataProviders names '{id}' twice.", CoreLibrarySettings.MetadataProviders,
                    ProblemText.Of("problems.library.settings_invalid.provider_twice", ("provider", id)));
            if (registry.Find(id) is not { } provider)
                return Refused(LibrarySettingsErrors.SettingsInvalid, $"MetadataProviders names '{id}', which is no metadata provider of this server.",
                    CoreLibrarySettings.MetadataProviders, ProblemText.Of("problems.library.settings_invalid.provider_unknown", ("provider", id)));
            if (!provider.Kinds.Any(typeKinds.Contains))
                return Refused(LibrarySettingsErrors.SettingsInvalid, $"Metadata provider '{id}' serves no kind of library type {libraryType}.",
                    CoreLibrarySettings.MetadataProviders, ProblemText.Of("problems.library.settings_invalid.provider_wrong_type", ("provider", id)));
        }
        return null;
    }

    /// <summary><paramref name="librarySettings"/>: the settings that decide the effective provider list (the new ones on a library write).</summary>
    private SettingsError? Ordering(string libraryType, JsonObject settings, JsonObject? librarySettings, JsonObject? stored, bool allowed)
    {
        if (settings[LibrarySettingKeys.EpisodeOrdering] is not { } node)
            return null;
        if (!allowed)
            return Refused(ItemErrors.SettingInvalid, "EpisodeOrdering is a setting of shows.", LibrarySettingKeys.EpisodeOrdering,
                ProblemText.Of("problems.item.setting_invalid.episode_ordering_shows_only"));
        var value = LibrarySettingKeys.ReadString(settings, LibrarySettingKeys.EpisodeOrdering);
        if (value is not null && value == LibrarySettingKeys.ReadString(stored, LibrarySettingKeys.EpisodeOrdering))
            return null;
        var available = Available(libraryType, librarySettings);
        return value is not null && available.Contains(value, StringComparer.Ordinal)
            ? null
            : Refused(ItemErrors.OrderingUnavailable, $"Episode ordering '{node.ToJsonString()}' is not available, use one of: {string.Join(", ", available)}.",
                LibrarySettingKeys.EpisodeOrdering,
                ProblemText.Of("problems.item.ordering_unavailable.choices", ("value", Shown(node)), ("choices", string.Join(", ", available))));
    }

    private static SettingsError Refused(string code, string message, string key, ProblemText text) =>
        new(code, message, text, new ProblemField(key, text));

    /// <summary>The refused value as the client sent it: a string without its JSON quotes, anything else as JSON.</summary>
    private static string Shown(JsonNode node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : node.ToJsonString();

    /// <summary><c>file</c> and the orderings of the active providers in the effective list, in list order.</summary>
    public IReadOnlyList<string> Available(string libraryType, JsonObject? librarySettings) =>
    [
        EpisodeOrderingRules.File,
        .. registry.EffectiveList(libraryType, librarySettings).Where(p => providers.Find(p.Id)?.IsActive == true)
            .SelectMany(p => p.Orderings.Select(p.OrderingValue)),
    ];
}

/// <summary>
/// The core impact of changed library settings (D169 (4)): a changed <c>MetadataProviders</c> list refreshes the library, a
/// changed <c>EpisodeOrdering</c> refreshes then rematches, for every library type (also per series through the item settings).
/// </summary>
public sealed class CoreSettingsImpactRules : ICoreSettingsImpact
{
    public CoreSettingsImpact Of(string libraryType, JsonObject? oldSettings, JsonObject? newSettings) => new(
        LibrarySettingKeys.ReadString(oldSettings, LibrarySettingKeys.EpisodeOrdering) != LibrarySettingKeys.ReadString(newSettings, LibrarySettingKeys.EpisodeOrdering)
            ? IdentityImpact.RefreshThenRematch
            : IdentityImpact.None,
        CoreLibrarySettings.ProvidersChanged(oldSettings, newSettings));
}
