using Snugshelf.Core.Playback;

namespace Snugshelf.Streaming.Transcoding;

/// <summary>Die geprüfte Session eines <c>/stream</c>-Requests (aus dem <c>MediaSessionFilter</c>).</summary>
public sealed record HlsSessionInfo(Guid SessionId, Guid MediaVersionId, PlaybackDecision Decision);

/// <summary>Antwort auf einen <c>/stream</c>-Pfad, der Host bildet sie auf HTTP ab.</summary>
public abstract record HlsResponse
{
    /// <summary>Playlist (Text, <c>Cache-Control: no-store</c>).</summary>
    public sealed record Playlist(string Content) : HlsResponse;

    /// <summary>Init-Segment oder Segment: diese Dateien nacheinander (ein Remux-Segment besteht aus mehreren Fragmenten).</summary>
    public sealed record Files(IReadOnlyList<string> Paths) : HlsResponse;

    /// <summary>Kein solcher Pfad, keine HLS-Session oder Segment außerhalb der Playlist.</summary>
    public sealed record NotFound : HlsResponse;

    /// <summary>429 <see cref="PlaybackErrors.TranscodeSpace"/>: kein neuer Prozess (Session als blockiert markiert).</summary>
    public sealed record NoSpace : HlsResponse;

    /// <summary>FFmpeg lieferte das Segment nicht (Fehler oder Zeitüberschreitung).</summary>
    public sealed record Unavailable : HlsResponse;
}

/// <summary>
/// Auslieferung von <c>/stream/{sessionId}/{st}/{rev}/{path}</c> (<c>StreamEndpoints</c>, which checks <c>{rev}</c> against
/// <see cref="StreamRevision"/> and passes only <c>{path}</c>): <c>master.m3u8</c>,
/// <c>main.m3u8</c> (VOD mit allen Segmenten), <c>init.mp4</c>, <c>{n}.m4s</c>. Startet FFmpeg beim ersten Abruf und nach
/// einem Seek neu. Umsetzung <see cref="TranscodeManager"/>.
/// </summary>
public interface IHlsStreams
{
    Task<HlsResponse> GetAsync(HlsSessionInfo session, string path, CancellationToken cancellationToken);
}
