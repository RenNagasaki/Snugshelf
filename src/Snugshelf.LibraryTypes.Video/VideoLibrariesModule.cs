using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Addons.Abstractions.LibraryTypes;
using Snugshelf.Core.Libraries;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>
/// The built-in video library types (ARCHITECTURE §3) as contract library types (contract 1.3.0, D168 (2)): identity
/// question (D48), name parser (§5 "Parse") and settings validation. The host turns every registered
/// <see cref="ILibraryType"/> into a core library type through the same adapter as addon types.
/// </summary>
public static class VideoLibrariesModule
{
    public static IServiceCollection AddSnugshelfVideoLibraries(this IServiceCollection services)
    {
        // Registration order is the order of GET /library-types and of the WebUI type choice (movies preselected).
        services.AddSingleton<ILibraryType, MoviesType>();
        services.AddSingleton<ILibraryType, ShowsType>();
        services.AddSingleton<ILibraryType, ClipsType>();
        services.AddSingleton<ILibraryType, YouTubeType>();
        return services;
    }
}

/// <summary>The default metadata provider list of movies and shows (D169 (4)): local NFO files first, then TMDB.</summary>
public static class VideoMetadataProviders
{
    public static IReadOnlyList<string> Default { get; } = ["nfo", "tmdb"];
}

/// <summary>Filme: keine Einstellung betrifft die Identität.</summary>
public sealed class MoviesType : ILibraryType
{
    public string Name => LibraryTypeNames.Movies;

    public IReadOnlyList<KindDescriptor> Kinds { get; } = [VideoKindDescriptors.Movie];

    public IReadOnlyList<string> DefaultMetadataProviders => VideoMetadataProviders.Default;

    public bool HasFolders => true;

    public bool HasItems => true;

    public ParsedPath? ParsePath(string relativePath) => MoviePathParser.Parse(relativePath);

    public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) => SettingsImpact.None;

    public SettingsProblem? ValidateLibrarySettings(JsonObject settings) => VideoSettings.Validate(Name, settings);

    public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => null;
}

/// <summary>Serien (D48): <c>EpisodeOrdering</c> braucht einen Refresh, <c>FileNumbering</c> nur einen Neuabgleich.</summary>
public sealed class ShowsType : ILibraryType
{
    public const string EpisodeOrdering = EpisodeOrderingRules.EpisodeOrderingKey;
    public const string FileNumbering = EpisodeOrderingRules.FileNumberingKey;

    /// <summary>1, wenn die Folgenummer eine Absolutnummer ist (Anime ohne Staffelangabe).</summary>
    public const string AbsoluteNumbering = "AbsoluteNumbering";

    public string Name => LibraryTypeNames.Shows;

    public IReadOnlyList<KindDescriptor> Kinds { get; } = [VideoKindDescriptors.Show, VideoKindDescriptors.Season, VideoKindDescriptors.Episode];

    public IReadOnlyList<string> DefaultMetadataProviders => VideoMetadataProviders.Default;

    public bool HasFolders => true;

    public bool HasItems => true;

    public ParsedPath? ParsePath(string relativePath) => ShowPathParser.Parse(relativePath);

    public SettingsImpact LibrarySettingsImpact(JsonObject? oldSettings, JsonObject? newSettings)
    {
        if (Changed(oldSettings, newSettings, EpisodeOrdering))
            return SettingsImpact.RefreshThenRematch;
        return Changed(oldSettings, newSettings, FileNumbering) ? SettingsImpact.Rematch : SettingsImpact.None;
    }

    public SettingsImpact ItemSettingsImpact(JsonObject? oldSettings, JsonObject? newSettings) =>
        Changed(oldSettings, newSettings, EpisodeOrdering) ? SettingsImpact.RefreshThenRematch : SettingsImpact.None;

    public SettingsProblem? ValidateLibrarySettings(JsonObject settings) => VideoSettings.Validate(Name, settings);

    public SettingsProblem? ValidateItemSettings(string kind, JsonObject settings) => null;

    private static bool Changed(JsonObject? before, JsonObject? after, string key) =>
        !JsonNode.DeepEquals(before?[key], after?[key]);
}

/// <summary>The library settings every video type checks: the clips rules first, then the anime switch.</summary>
internal static class VideoSettings
{
    private static readonly ClipSettingsValidator Clips = new();
    private static readonly AnimeSettingsValidator Anime = new();

    public static SettingsProblem? Validate(string libraryType, JsonObject settings) =>
        Clips.ValidateLibrarySettings(libraryType, settings) ?? Anime.ValidateLibrarySettings(libraryType, settings);
}
