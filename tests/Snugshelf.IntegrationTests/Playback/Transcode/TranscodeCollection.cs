namespace Snugshelf.IntegrationTests.Playback.Transcode;

/// <summary>
/// All test classes that start FFmpeg through the transcode manager run here, one test at a time: each test runs at most
/// two FFmpeg processes, parallel classes would multiply them (resource cap). The collection runs beside the other
/// collections and starts first (<see cref="StartFirstAttribute"/>): it is mostly waiting, run alone it was the tail of the
/// integration tests (2026-12-03, 157 s at 0.05 to 0.4 cores).
/// </summary>
[CollectionDefinition]
[StartFirst]
public sealed class TranscodeCollection
{
    /// <summary>
    /// <c>-readrate</c> for tests about segment content, not about pacing. With the product default 2 they waited for half
    /// real time after the burst (a 60-s remux about 20 s, near zero CPU). Not unlimited: without SIGSTOP (macOS) a first run
    /// must stay behind a far seek target so that the seek still restarts.
    /// </summary>
    public const double ContentReadRate = 8;
}
