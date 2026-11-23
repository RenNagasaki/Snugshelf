using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>
/// FFmpeg-Prozesse für Remux und Transcode, einer je Session (PLAYBACK „Transcoding“, Spikes M3, D81): Drossel
/// <c>Transcode:SegmentsAhead</c> auch nach Start und Seek, Löschen hinter dem Abspielpunkt nach
/// <c>Transcode:KeepBehindSeconds</c>, bei Session-Ende alles. <c>Transcode:MaxSizeGb</c> lehnt nur neue Prozesse ab
/// (429 <see cref="PlaybackErrors.TranscodeSpace"/>, H-7), gelöscht wird nie vor dem Abspielpunkt. Abonniert
/// <c>PlaybackSessionChanged</c> (H-2). Umsetzung <c>m3-transcode</c>, Welle 0 ohne Prozesse.
/// </summary>
public interface ITranscodeManager
{
    /// <summary>Vor jedem neuen Prozess: ist unter <c>/transcode</c> noch Platz?</summary>
    ValueTask<bool> HasSpaceForNewProcessAsync(CancellationToken cancellationToken);

    /// <summary>Für <c>GET /system/transcoding</c>.</summary>
    TranscodingStatus Status();
}

/// <summary>Welle 0: keine Prozesse, immer Platz.</summary>
public sealed class NoTranscodeManager(ITranscodeCapabilities capabilities) : ITranscodeManager
{
    public ValueTask<bool> HasSpaceForNewProcessAsync(CancellationToken cancellationToken) => ValueTask.FromResult(true);

    public TranscodingStatus Status()
    {
        var current = capabilities.Current;
        return new TranscodingStatus(current.Hardware, current.VideoEncoders, current.HardwareAvailable, 0, 0, null);
    }
}
