using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Libraries;
using Snugshelf.Core.Metadata;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>Typ-Handler für Filme und Serien (ARCHITECTURE §3): Identitätsfrage (D48) und Namens-Parser (§5 „Parse“).</summary>
public static class VideoLibrariesModule
{
    public static IServiceCollection AddSnugshelfVideoLibraries(this IServiceCollection services)
    {
        services.AddSingleton<ILibraryTypeHandler, ClipsHandler>();
        services.AddSingleton<ILibraryTypeHandler, MoviesHandler>();
        services.AddSingleton<ILibraryTypeHandler, ShowsHandler>();
        services.AddSingleton<ILibraryTypeHandler, YouTubeHandler>();
        services.AddSingleton<ISettingsValidator, ClipSettingsValidator>();
        services.AddSingleton<ISettingsValidator, AnimeSettingsValidator>();
        return services;
    }
}

/// <summary>Filme: keine Einstellung betrifft die Identität.</summary>
public sealed class MoviesHandler : ILibraryTypeHandler
{
    public string LibraryType => LibraryTypeNames.Movies;

    public ArrKind? ArrKind => Core.Entities.ArrKind.Radarr;

    public IReadOnlyList<ItemKindDescriptor> Kinds { get; } = [VideoKindDescriptors.Movie];

    public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings) => IdentityImpact.None;

    public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) => IdentityImpact.None;

    public ParsedMediaPath? ParsePath(string relativePath) => MoviePathParser.Parse(relativePath);
}

/// <summary>Serien (D48): <c>EpisodeOrdering</c> braucht einen Refresh, <c>FileNumbering</c> nur einen Neuabgleich.</summary>
public sealed class ShowsHandler : ILibraryTypeHandler
{
    public const string EpisodeOrdering = EpisodeOrderingRules.EpisodeOrderingKey;
    public const string FileNumbering = EpisodeOrderingRules.FileNumberingKey;

    /// <summary>Folgenummer-Ende einer Doppelfolge (<c>S01E01-E02</c>) in <c>Item.ExtraJson</c>.</summary>
    public const string IndexNumberEnd = "IndexNumberEnd";

    /// <summary>1, wenn die Folgenummer eine Absolutnummer ist (Anime ohne Staffelangabe).</summary>
    public const string AbsoluteNumbering = "AbsoluteNumbering";

    public string LibraryType => LibraryTypeNames.Shows;

    public ArrKind? ArrKind => Core.Entities.ArrKind.Sonarr;

    public IReadOnlyList<ItemKindDescriptor> Kinds { get; } = [VideoKindDescriptors.Show, VideoKindDescriptors.Season, VideoKindDescriptors.Episode];

    public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings)
    {
        if (Changed(oldSettings, newSettings, EpisodeOrdering))
            return IdentityImpact.RefreshThenRematch;
        return Changed(oldSettings, newSettings, FileNumbering) ? IdentityImpact.Rematch : IdentityImpact.None;
    }

    public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) =>
        Changed(oldExtra, newExtra, EpisodeOrdering) ? IdentityImpact.RefreshThenRematch : IdentityImpact.None;

    public ParsedMediaPath? ParsePath(string relativePath) => ShowPathParser.Parse(relativePath);

    private static bool Changed(JsonObject? before, JsonObject? after, string key) =>
        !JsonNode.DeepEquals(before?[key], after?[key]);
}
