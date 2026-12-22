using Snugshelf.Addons.Abstractions.Feeds;
using Snugshelf.Integrations.Feeds.Registries;
using Snugshelf.Server.Addons.Hosting;
using Snugshelf.Server.Addons.Loading;

namespace Snugshelf.Server.Addons.Registries;

/// <summary>
/// An addon's feed source through <see cref="AddonServiceCalls"/> (decision 13): a resolve within <see cref="ResolveTimeout"/>,
/// a fetch within <see cref="FetchTimeout"/>, a play target within <see cref="PlayTimeout"/>, each checked by
/// <see cref="FeedRules"/>; a play engine must be one of the manifest's <c>contributes.engines</c>. A failure is reported
/// and throws <see cref="FeedSourceFailedException"/>; an <see cref="FeedResolution.Invalid"/> code comes back as
/// <c>&lt;addonId&gt;.&lt;code&gt;</c>. The library types are the ones read at load.
/// </summary>
internal sealed class GuardedFeedSource(LoadedAddon addon, AddonFeedSource source, AddonServiceCalls calls) : IFeedSource
{
    public static readonly TimeSpan ResolveTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan PlayTimeout = TimeSpan.FromSeconds(5);

    private readonly HashSet<string> _engines = addon.Manifest.Contributed(AddonContributes.Engines).ToHashSet(StringComparer.Ordinal);

    public IReadOnlyList<string> LibraryTypes => source.LibraryTypes;

    public async Task<FeedResolution> ResolveAsync(FeedResolveQuery query, CancellationToken cancellationToken)
    {
        var resolution = await Call("resolve", ResolveTimeout, (s, ct) => s.ResolveAsync(query, ct),
            r => r is null ? "no resolution." : FeedRules.Problem(r), cancellationToken).ConfigureAwait(false);
        return resolution.Status == FeedResolutionStatus.Invalid ? FeedResolution.Invalid(addon.Id + "." + resolution.Code) : resolution;
    }

    public Task<FeedFetchResult> FetchAsync(FeedFetchContext context, CancellationToken cancellationToken) =>
        Call("fetch", FetchTimeout, (s, ct) => s.FetchAsync(context, ct), r => r is null ? "no fetch result." : FeedRules.Problem(r),
            cancellationToken);

    public Task<FeedPlayTarget?> GetPlayTargetAsync(FeedPlayQuery query, CancellationToken cancellationToken) =>
        Call("play target", PlayTimeout, (s, ct) => s.GetPlayTargetAsync(query, ct), PlayTargetProblem, cancellationToken);

    private string? PlayTargetProblem(FeedPlayTarget? target)
    {
        if (target is null)
            return null;
        return FeedRules.Problem(target)
            ?? (_engines.Contains(target.Engine) ? null : $"the engine '{target.Engine}' is not listed in contributes.{AddonContributes.Engines}.");
    }

    private Task<T> Call<T>(string member, TimeSpan timeout, Func<IFeedSource, CancellationToken, Task<T>> call, Func<T, string?> check,
        CancellationToken cancellationToken)
    {
        var what = $"{member} of feed source '{source.Name}'";
        return calls.CallAsync(addon, source.SourceType, what, timeout, call, check,
            () => throw new FeedSourceFailedException(addon.Id, $"The feed source of addon {addon.Id} failed in {what}."), cancellationToken);
    }
}
