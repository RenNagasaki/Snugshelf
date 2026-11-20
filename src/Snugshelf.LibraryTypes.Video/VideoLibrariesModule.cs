using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Libraries;

namespace Snugshelf.LibraryTypes.Video;

/// <summary>Typ-Handler für Filme und Serien (ARCHITECTURE §3). Parser und Hierarchie ergänzt der Plan <c>m1-scan</c>.</summary>
public static class VideoLibrariesModule
{
    public static IServiceCollection AddSnugshelfVideoLibraries(this IServiceCollection services)
    {
        services.AddSingleton<ILibraryTypeHandler, MoviesHandler>();
        services.AddSingleton<ILibraryTypeHandler, ShowsHandler>();
        return services;
    }
}

/// <summary>Filme: keine Einstellung betrifft die Identität.</summary>
public sealed class MoviesHandler : ILibraryTypeHandler
{
    public string LibraryType => LibraryTypeNames.Movies;

    public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings) => IdentityImpact.None;

    public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) => IdentityImpact.None;
}

/// <summary>Serien (D48): <c>EpisodeOrdering</c> braucht einen Refresh, <c>FileNumbering</c> nur einen Neuabgleich.</summary>
public sealed class ShowsHandler : ILibraryTypeHandler
{
    public const string EpisodeOrdering = "EpisodeOrdering";
    public const string FileNumbering = "FileNumbering";

    public string LibraryType => LibraryTypeNames.Shows;

    public IdentityImpact SettingsAffectIdentity(JsonObject? oldSettings, JsonObject? newSettings)
    {
        if (Changed(oldSettings, newSettings, EpisodeOrdering))
            return IdentityImpact.RefreshThenRematch;
        return Changed(oldSettings, newSettings, FileNumbering) ? IdentityImpact.Rematch : IdentityImpact.None;
    }

    public IdentityImpact ItemSettingsAffectIdentity(JsonObject? oldExtra, JsonObject? newExtra) =>
        Changed(oldExtra, newExtra, EpisodeOrdering) ? IdentityImpact.RefreshThenRematch : IdentityImpact.None;

    private static bool Changed(JsonObject? before, JsonObject? after, string key) =>
        !JsonNode.DeepEquals(before?[key], after?[key]);
}
