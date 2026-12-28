using System.Text.RegularExpressions;
using Snugshelf.Addons.Abstractions.Themes;

namespace Snugshelf.Addons.Video;

/// <summary>Shows with a numeric TVDB id: one candidate without language (D125, D162); asks nothing over the network itself.</summary>
internal sealed partial class TvThemesSource : IThemeSource
{
    public const string Name = "tvthemes";

    private const string MediaType = "audio/mpeg";

    private static readonly Uri DownloadBase = new("https://tvthemes.plexapp.com/");

    [GeneratedRegex(@"^[0-9]{1,12}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TvdbId();

    public Task<IReadOnlyList<ThemeCandidate>> FindAsync(ThemeQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        IReadOnlyList<ThemeCandidate> candidates =
            query.ContentKind == ThemeContentKind.Series && query.ExternalIds.GetValueOrDefault("tvdb") is { } id && TvdbId().IsMatch(id)
                ? [new ThemeCandidate(new Uri(DownloadBase, id + ".mp3"), null, MediaType)]
                : [];
        return Task.FromResult(candidates);
    }
}
