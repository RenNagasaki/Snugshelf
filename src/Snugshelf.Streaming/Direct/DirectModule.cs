using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Snugshelf.Core.Playback;
using Snugshelf.Data.Lifecycle;
using Snugshelf.Streaming.Decision;
using Snugshelf.Streaming.Subtitles;

namespace Snugshelf.Streaming.Direct;

/// <summary>
/// DI des Plans <c>m3-direct</c> (Entscheidungs-Engine, Direct Play, Untertitel als WebVTT; since D134 also as ASS with the font attachments). Aufgerufen von <c>StreamingModule.AddSnugshelfStreaming</c> nach den
/// Welle-0-Registrierungen, eine spätere Registrierung ersetzt den Durchstich (Welle 0b, H-10): <see cref="PlaybackDecider"/>
/// statt <c>DirectPlayDecider</c>. Die URL-Fabrik für Direct Play bleibt die aus Welle 0 (<c>DirectFileUrlFactory</c>,
/// keine zweite für denselben Modus).
/// </summary>
public static class DirectModule
{
    public static IServiceCollection AddSnugshelfDirectPlay(this IServiceCollection services)
    {
        services.AddSingleton<IPlaybackDecider, PlaybackDecider>();
        services.AddSingleton<SubtitleCache>();
        services.AddSingleton<ISubtitleCache>(sp => sp.GetRequiredService<SubtitleCache>());
        services.AddSingleton<IPartSubtitles, PartSubtitles>();
        services.TryAddSingleton(FontAttachmentLimits.Default);
        services.AddSingleton<FontAttachments>();
        services.AddSingleton<IFontAttachments>(sp => sp.GetRequiredService<FontAttachments>());
        services.AddSingleton<IHousekeepingStep, SubtitleCacheStep>();
        return services;
    }
}
