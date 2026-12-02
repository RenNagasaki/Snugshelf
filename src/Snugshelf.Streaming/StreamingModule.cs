using Microsoft.Extensions.DependencyInjection;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Data.Playback;
using Snugshelf.Streaming.Direct;
using Snugshelf.Streaming.LiveTv.Runs;
using Snugshelf.Streaming.LiveTv.Schedule;
using Snugshelf.Streaming.LiveTv.Stitch;
using Snugshelf.Streaming.Playback;
using Snugshelf.Streaming.Progress;
using Snugshelf.Streaming.Sessions;
using Snugshelf.Streaming.Transcoding;
using Snugshelf.Streaming.Trickplay;

namespace Snugshelf.Streaming;

/// <summary>
/// DI des Moduls <c>Streaming</c> (M3, D81). Welle 0 registriert die Durchstich-Fassungen der Verträge (Decider immer
/// Direct Play, Register ohne Limits, URL-Fabrik für <c>/files</c>, kein Transcode). Die Pläne ersetzen sie in ihrer
/// eigenen Modul-Methode (Welle 0b, H-10), die hier nach den Welle-0-Registrierungen fest aufgerufen wird:
/// <c>AddSnugshelfSessions</c> (<c>m3-sessions</c>), <c>AddSnugshelfDirectPlay</c> (<c>m3-direct</c>),
/// <c>AddSnugshelfTranscoding</c> (<c>m3-transcode</c>), <c>AddSnugshelfProgress</c> (<c>m3-progress</c>, M3 Welle 0d), <c>AddSnugshelfTrickplay</c> (D126). Der zuletzt registrierte Dienst gewinnt, URL-Fabriken kommen dazu.
/// Endpunkte, Schreibpuffer und Timer liegen im Host. Live TV (M6): <c>AddSnugshelfLiveTvSchedule</c> (<c>m6-schedule</c>), then
/// <c>AddSnugshelfLiveTvStitch</c> (<c>m6-stitch</c>) and <c>AddSnugshelfLiveHls</c> (<c>m6-livehls</c>, wave 0d).
/// </summary>
public static class StreamingModule
{
    public static IServiceCollection AddSnugshelfStreaming(this IServiceCollection services)
    {
        services.AddSingleton<PlaybackSessionStore>();
        services.AddSingleton<SessionRegistry>();
        services.AddSingleton<ISessionRegistry>(sp => sp.GetRequiredService<SessionRegistry>());
        services.AddSingleton<ISessionLiveness>(sp => sp.GetRequiredService<ISessionRegistry>());
        services.AddSingleton<IActiveSessions>(sp => sp.GetRequiredService<ISessionRegistry>());
        services.AddSingleton<IPlaybackDecider, DirectPlayDecider>();
        services.AddSingleton<IStreamUrlFactory, DirectFileUrlFactory>();
        services.AddSingleton<ITranscodeCapabilities, SoftwareTranscodeCapabilities>();
        services.AddSingleton<ITranscodeManager, NoTranscodeManager>();
        services.AddSingleton<ITranscodeSpace>(sp => sp.GetRequiredService<ITranscodeManager>());
        services.AddSingleton<IShowPrefsWriter, ShowPrefsWriter>();
        services.AddSingleton<DecideFlow>();
        services.AddSingleton<IStartupStep, SessionStartupStep>();
        services.AddSingleton<IRestoreFollowUpStep, PlaybackRestoreStep>();
        services.AddSnugshelfGenerationSteps();
        services.AddSnugshelfSessions();
        services.AddSnugshelfDirectPlay();
        services.AddSnugshelfTranscoding();
        services.AddSnugshelfProgress();
        services.AddSnugshelfTrickplay();
        services.AddSnugshelfLiveTvSchedule();
        services.AddSnugshelfLiveTvStitch();
        services.AddSnugshelfLiveHls();
        return services;
    }

    /// <summary>
    /// Folgen einer neuen Generation (<see cref="IGenerationRaisedStep"/>), in Host und CLI (<c>keys rotate --now</c>).
    /// Welle 0 leer, <c>m3-sessions</c> trägt „Sessions schließen mit <c>Revoked</c>“ in
    /// <see cref="SessionsModule.AddSnugshelfSessionGenerationSteps"/> ein (nur Data-Abhängigkeiten, läuft auch im CLI).
    /// </summary>
    public static IServiceCollection AddSnugshelfGenerationSteps(this IServiceCollection services) => services.AddSnugshelfSessionGenerationSteps();
}

/// <summary>Startplatz 11 (D32, <see cref="StartupSlots.Sessions"/>): offene Sessions ins Register laden.</summary>
public sealed class SessionStartupStep(ISessionRegistry sessions) : IStartupStep
{
    public int Slot => StartupSlots.Sessions;

    public string Name => "sessions";

    public Task RunAsync(CancellationToken cancellationToken) => sessions.LoadAsync(cancellationToken);
}
