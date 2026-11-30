namespace Snugshelf.IntegrationTests.Playback.Transcode;

/// <summary>
/// All test classes that start FFmpeg through the transcode manager run here, one test at a time and alone: each test runs
/// at most two FFmpeg processes, parallel classes would multiply them (resource cap).
/// </summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class TranscodeCollection;
