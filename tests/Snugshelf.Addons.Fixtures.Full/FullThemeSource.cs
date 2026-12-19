using Snugshelf.Addons.Abstractions.Store;
using Snugshelf.Addons.Abstractions.Themes;

namespace Snugshelf.Addons.Fixtures.Full;

/// <summary>
/// Theme source <c>themes</c> (contract 1.1.0) for movies and shows: counts <c>count:themes</c>, throws while the switch
/// <see cref="FixtureState.ThemeThrows"/> is on, otherwise offers three candidates below <see cref="Base"/>: German
/// (<c>&lt;kind&gt;-&lt;tmdb&gt;.de.mp3</c>), a second German one the host drops, and French
/// (<c>&lt;kind&gt;-&lt;tmdb&gt;.fr.ogg</c>), kept only when French is the original language.
/// </summary>
internal sealed class FullThemeSource(IAddonStore store) : IThemeSource
{
    public static readonly Uri Base = new("https://themes.example.org/full/");

    public async Task<IReadOnlyList<ThemeCandidate>> FindAsync(ThemeQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await FixtureState.IncrementAsync(store, "themes", cancellationToken);
        if (await FixtureState.IsOnAsync(store, FixtureState.ThemeThrows, cancellationToken))
            throw new InvalidOperationException("The theme source is switched to fail.");
        var stem = query.ContentKind + "-" + (query.ExternalIds.TryGetValue("tmdb", out var tmdb) ? tmdb : "none");
        return
        [
            new ThemeCandidate(new Uri(Base, stem + ".de.mp3"), "DE", "audio/mpeg"),
            new ThemeCandidate(new Uri(Base, stem + "-second.de.mp3"), "de", "audio/mpeg"),
            new ThemeCandidate(new Uri(Base, stem + ".fr.ogg"), "fr", "audio/ogg"),
        ];
    }
}
