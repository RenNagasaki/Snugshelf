using Snugshelf.Core.Entities;
using Snugshelf.Core.Metadata;

namespace Snugshelf.Metadata.Themes;

/// <summary>
/// The built-in theme source <c>snugshelf:tvthemes</c> (D125, D162): shows with a TVDB id only, one candidate without
/// language at <c>{DownloadBase}{tvdbId}.mp3</c>, cached as <c>{tvdbId}.mp3</c>. Asks nothing over the network itself.
/// </summary>
public static class TvThemesSource
{
    public static readonly Uri DownloadBase = new("https://tvthemes.plexapp.com/");

    public const string MediaType = "audio/mpeg";

    public static ThemeSourceEntry Entry { get; } = new(ItemTheme.TvThemesSourceName, FindAsync);

    public static Task<IReadOnlyList<ThemeSourceCandidate>> FindAsync(ThemeSourceQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        IReadOnlyList<ThemeSourceCandidate> candidates =
            query.ContentKind == ThemeContentKinds.Series && ThemeFiles.DownloadNameFor(query.ExternalIds.GetValueOrDefault("tvdb")) is { } name
                ? [new ThemeSourceCandidate(new Uri(DownloadBase, name), null, MediaType)]
                : [];
        return Task.FromResult(candidates);
    }
}
