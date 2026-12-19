using Snugshelf.Addons.Abstractions.Themes;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Themes;
using Snugshelf.Metadata.Themes;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// The theme sources of the refresh (D162) as the core contract <see cref="IThemeSourceProvider"/>: the built-in
/// <see cref="TvThemesSource"/> first, then the sources of the loaded addons by addon id and registration order, mapped
/// 1:1 from the contract types so <c>Snugshelf.Metadata</c> never sees the addon assembly. Only addons that
/// <see cref="IAddonAvailability"/> counts for <c>themeSources</c> take part (a disabled addon is out before the restart). An addon source runs inside
/// <see cref="AddonFailureGuard"/> with <see cref="Timeout"/>; a failure or timeout throws
/// <see cref="ThemeSourceFailedException"/>, which keeps the source's rows.
/// </summary>
public sealed class AddonThemeSources(AddonRegistry registry, IAddonAvailability availability, AddonFailureGuard guard, TimeProvider time)
    : IThemeSourceProvider
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public async Task<IReadOnlyList<ThemeSourceEntry>> SourcesAsync(CancellationToken cancellationToken)
    {
        var available = (await availability.ForAsync(AddonContributes.ThemeSources, cancellationToken).ConfigureAwait(false))
            .ToHashSet(StringComparer.Ordinal);
        return
        [
            TvThemesSource.Entry,
            .. registry.Addons.Where(addon => available.Contains(addon.Id)).OrderBy(addon => addon.Id, StringComparer.Ordinal)
                .SelectMany(addon => addon.Contributions.ThemeSources.Select(source =>
                    new ThemeSourceEntry(addon.Prefixed(source.Name), (query, ct) => FindAsync(addon, source, query, ct)))),
        ];
    }

    private async Task<IReadOnlyList<ThemeSourceCandidate>> FindAsync(
        LoadedAddon addon, AddonThemeSourceRegistration source, ThemeSourceQuery query, CancellationToken cancellationToken)
    {
        IReadOnlyList<ThemeSourceCandidate> found = [];
        var ok = await guard.RunAsync(addon.Id, $"theme source {source.Name}", async () =>
        {
            using var limit = new CancellationTokenSource(Timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
            await using var scope = addon.Services.CreateAsyncScope();
            var instance = (IThemeSource)scope.ServiceProvider.GetRequiredService(source.SourceType);
            var addonQuery = new ThemeQuery(query.ContentKind, query.Title, query.Year, query.ExternalIds, query.OriginalLanguage);
            // WaitAsync also ends a source that ignores its token.
            var candidates = await instance.FindAsync(addonQuery, linked.Token).WaitAsync(Timeout, time, cancellationToken).ConfigureAwait(false);
            found = [.. (candidates ?? []).Where(c => c?.Url is not null && c.MediaType is not null)
                .Select(c => new ThemeSourceCandidate(c.Url, c.Language, c.MediaType))];
        }, cancellationToken).ConfigureAwait(false);
        return ok ? found : throw new ThemeSourceFailedException(addon.Prefixed(source.Name));
    }
}
