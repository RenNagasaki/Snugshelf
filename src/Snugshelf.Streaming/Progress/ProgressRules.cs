using Snugshelf.Core.Configuration;

namespace Snugshelf.Streaming.Progress;

/// <summary>
/// Regeln von Fortschritt und Gesehen ohne Zustand (PLAYBACK „Fortschritt und Gesehen“, DATA_MODEL „Was ein <c>PlayEvent</c>
/// ist“, D28, Plan <c>m3-progress</c>), damit sie ohne DB testbar sind.
/// <list type="bullet">
/// <item>Schwelle = <c>Playback:WatchedPercent</c> der Laufzeit (Version, sonst Item). Ohne Laufzeit gibt es keine.</item>
/// <item>Fortsetzen-Punkt: unter <c>Playback:ResumeMinSeconds</c> und ab der Schwelle 0, sonst die Position.</item>
/// <item>Anspielen: ab <c>ResumeMinSeconds</c> (setzt <c>LastResumedAt</c>, einmal je Session).</item>
/// </list>
/// </summary>
public static class ProgressRules
{
    /// <summary>Position, ab der ein Item gesehen ist, oder <c>null</c> ohne bekannte Laufzeit.</summary>
    public static long? ThresholdTicks(PlaybackSettings settings, TimeSpan? runtime)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (runtime is not { Ticks: > 0 } known)
            return null;
        // Ganzzahlig, damit die Grenze nicht an einer Rundung kippt (wie MediaUrlSigner).
        return (long)((Int128)known.Ticks * settings.WatchedPercent / 100);
    }

    /// <summary>Hat die Position die Schwelle erreicht? Ohne Schwelle nie.</summary>
    public static bool Reached(long? thresholdTicks, long positionTicks) => thresholdTicks is { } threshold && positionTicks >= threshold;

    /// <summary>Ab hier ist die Position ein Anspielen (und ein Fortsetzen-Punkt).</summary>
    public static bool IsResume(PlaybackSettings settings, long positionTicks)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return positionTicks >= TimeSpan.FromSeconds(settings.ResumeMinSeconds).Ticks;
    }

    /// <summary>
    /// Der gespeicherte Fortsetzen-Punkt: 0 unter <c>ResumeMinSeconds</c> und ab der Schwelle (ein Item im Abspann gilt als
    /// zu Ende, sonst stünde es nach dem Gesehen-Event mit der nächsten Meldung wieder in „Weiterschauen“), sonst die Position.
    /// </summary>
    public static long StoredPosition(PlaybackSettings settings, long? thresholdTicks, long positionTicks) =>
        !IsResume(settings, positionTicks) || Reached(thresholdTicks, positionTicks) ? 0 : positionTicks;

    /// <summary>
    /// Does a channel session (stitch or live HLS) write <paramref name="positionTicks"/> over the stored resume point of an
    /// unwatched item (D155 (l))? Without a stored point as for any session, with one only forward.
    /// </summary>
    public static bool ChannelMovesPosition(long storedPositionTicks, long positionTicks) =>
        storedPositionTicks <= 0 || positionTicks > storedPositionTicks;
}
