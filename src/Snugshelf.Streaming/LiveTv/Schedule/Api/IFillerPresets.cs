using Snugshelf.Core.Items;
using Snugshelf.Core.LiveTv;

namespace Snugshelf.Streaming.LiveTv.Schedule.Api;

/// <summary>
/// Filler presets for <c>FillerPresetEndpoints</c> (LIVE_TV "API", work package "Filler presets"): own presets, admins
/// all; another owner's preset is 404 <c>filler_preset.not_found</c> for a non-admin. Creating needs
/// <see cref="ChannelAccess.CanCreate"/>; editing and deleting own presets stays allowed after the right is revoked.
/// </summary>
public interface IFillerPresets
{
    Task<IReadOnlyList<FillerPresetView>> ListAsync(ItemViewer viewer, CancellationToken cancellationToken);

    Task<LiveTvResult<FillerPresetView>> GetAsync(ItemViewer viewer, Guid presetId, CancellationToken cancellationToken);

    Task<LiveTvResult<FillerPresetView>> CreateAsync(ItemViewer viewer, FillerPresetInput input, CancellationToken cancellationToken);

    /// <summary>Full replace with <see cref="FillerPresetInput.Version"/>; channels using it go stale and rebuild from now.</summary>
    Task<LiveTvResult<FillerPresetView>> ReplaceAsync(ItemViewer viewer, Guid presetId, FillerPresetInput input, CancellationToken cancellationToken);

    /// <summary>Deletes the preset and its assignments; channels using it raise their schedule version, go stale and rebuild.</summary>
    Task<LiveTvResult<bool>> DeleteAsync(ItemViewer viewer, Guid presetId, CancellationToken cancellationToken);
}
