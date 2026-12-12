namespace Snugshelf.Streaming.Transcoding;

/// <summary>
/// Dialog-preserving downmix to stereo (PLAYBACK "Downmix to stereo", D155): centre 1.0, fronts 0.707, surrounds 0.5 (side
/// and back), LFE dropped. <c>&lt;</c> renormalizes each output to a total gain of 1, so nothing clips. FFmpeg ignores the
/// terms of channels the source layout lacks (measured 2026-12-12 on mono, stereo, 2.1, quad, 5.1, 5.1(side), 7.1 and
/// an unknown 6-channel layout), so one filter fits every source: stereo stays as it is, mono goes to both sides.
/// Used by VOD transcodes with a stereo target (<see cref="HlsCommand"/>) and by every live channel run (always stereo).
/// </summary>
public static class DownmixFilter
{
    public const string Stereo = "pan=stereo|FL<FC+0.707*FL+0.5*SL+0.5*BL|FR<FC+0.707*FR+0.5*SR+0.5*BR";

    /// <summary>Does an audio encode to <paramref name="targetChannels"/> take the filter instead of <c>-ac</c>?</summary>
    public static bool Applies(int? targetChannels) => targetChannels == 2;
}
