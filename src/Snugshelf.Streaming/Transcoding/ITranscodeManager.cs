using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>
/// FFmpeg-Prozesse für Remux und Transcode, einer je Session (PLAYBACK „Transcoding“, Spikes M3, D81): Drossel
/// <c>Transcode:SegmentsAhead</c> auch nach Start und Seek, Löschen hinter dem Abspielpunkt nach
/// <c>Transcode:KeepBehindSeconds</c>, bei Session-Ende alles. <c>Transcode:MaxSizeGb</c> lehnt nur neue Prozesse ab
/// (429 <see cref="PlaybackErrors.TranscodeSpace"/>, H-7), gelöscht wird nie vor dem Abspielpunkt. Abonniert
/// <c>PlaybackSessionChanged</c> (H-2). Umsetzung <c>m3-transcode</c>, Welle 0 ohne Prozesse.
/// </summary>
public interface ITranscodeManager : ITranscodeSpace
{
    /// <summary>Für <c>GET /system/transcoding</c>.</summary>
    TranscodingStatus Status();

    /// <summary>Encoder des laufenden Prozesses einer Session (<c>GET /activity</c>), sonst <c>null</c> (Welle 0b, B-8).</summary>
    string? EncoderOf(Guid sessionId);

    /// <summary>Prozess-IDs der laufenden FFmpeg-Prozesse, für CPU und RAM im Admin-Dashboard.</summary>
    IReadOnlyList<int> ProcessIds();

    /// <summary><c>POST /system/transcoding/selftest</c>: Encoder prüfen, Ergebnis in <see cref="TranscodingStatus.SelfTest"/>.</summary>
    Task<TranscodingStatus> SelfTestAsync(CancellationToken cancellationToken);
}

/// <summary>Welle 0: keine Prozesse, immer Platz, kein Selbsttest.</summary>
public sealed class NoTranscodeManager(ITranscodeCapabilities capabilities) : ITranscodeManager
{
    public ValueTask<bool> HasSpaceAsync(CancellationToken cancellationToken) => ValueTask.FromResult(true);

    public string? EncoderOf(Guid sessionId) => null;

    public IReadOnlyList<int> ProcessIds() => [];

    public Task<TranscodingStatus> SelfTestAsync(CancellationToken cancellationToken) => Task.FromResult(Status());

    public TranscodingStatus Status()
    {
        var current = capabilities.Current;
        return new TranscodingStatus(current.Hardware, current.VideoEncoders, current.HardwareAvailable, 0, 0, null);
    }
}
