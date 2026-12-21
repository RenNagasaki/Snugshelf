using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;
using Snugshelf.Metadata.Discover;

namespace Snugshelf.Server.Views.Engine;

/// <summary>
/// Which optional areas a view offers (ADDONS.md 9.2): Discover and its library tabs only with a catalogue provider,
/// Live TV only for a user who sees a channel or may create one. Views drop their entries; the operations keep their
/// own answers.
/// </summary>
public sealed class ViewFeatures(CatalogueAccess catalogue, ILiveTvChannels channels)
{
    /// <summary>Any registered catalogue provider is active (one snapshot per call).</summary>
    public async Task<bool> CatalogueAsync(CancellationToken cancellationToken) =>
        await catalogue.FeatureAsync(cancellationToken).ConfigureAwait(false) is null;

    public async Task<bool> LiveTvAsync(ItemViewer viewer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if ((await channels.ListAsync(viewer, cancellationToken).ConfigureAwait(false)).Count > 0)
            return true;
        return (await channels.OptionsAsync(viewer, cancellationToken).ConfigureAwait(false)).CanCreateChannels;
    }
}
