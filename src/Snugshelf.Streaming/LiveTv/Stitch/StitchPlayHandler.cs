using Microsoft.AspNetCore.Http;
using Snugshelf.Core.Configuration;
using Snugshelf.Core.Entities;
using Snugshelf.Core.LiveTv;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;
using Snugshelf.Streaming.Playback;

namespace Snugshelf.Streaming.LiveTv.Stitch;

/// <summary>
/// <c>POST /channels/{id}/play</c> for client stitching (D-5): validates the device profile, reads <c>now</c> and decides its
/// item through the channel at the planned position. An item-less program and a null-decision failure of <c>decide</c>
/// answer 200 with <c>decision</c> null and open no session (null-decision rule of wave 0e).
/// </summary>
public sealed class StitchPlayHandler(ILiveTvChannels channels, DecideFlow decide, SnugshelfSettings settings) : IChannelPlayHandler
{
    private static readonly HashSet<string> NullDecisionCodes = new(StringComparer.Ordinal)
    {
        PlaybackErrors.NotPlayable, PlaybackErrors.PartsUnavailable, PlaybackErrors.PartsIncompatible,
    };

    public LiveTvPlayback Mode => LiveTvPlayback.ClientStitching;

    /// <summary>The <c>decide</c> failures that make a program a slate instead of an error.</summary>
    public static bool IsNullDecision(PlaybackFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return (failure.Status == StatusCodes.Status404NotFound && failure.Code == ItemErrors.NotFound)
            || (failure.Status == StatusCodes.Status409Conflict && NullDecisionCodes.Contains(failure.Code));
    }

    public async Task<LiveTvResult<ChannelPlayResponse>> PlayAsync(ChannelPlayContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var request = context.Request;
        if (request.DeviceProfile is null)
            return Fail(StatusCodes.Status400BadRequest, PlaybackErrors.ProfileInvalid, "deviceProfile is required.");
        if (request.DeviceProfile.Validate() is { } profileError)
            return Fail(StatusCodes.Status400BadRequest, PlaybackErrors.ProfileInvalid, profileError);

        var now = await channels.NowAsync(context.Viewer, context.ChannelId, null, cancellationToken).ConfigureAwait(false);
        if (!now.Succeeded)
            return Fail(now.Status, now.Code!, now.Message ?? "");
        var view = now.Value!;
        var lead = settings.LiveTv.PreloadLeadSeconds;
        if (view.Program.ItemId is not { } itemId)
            return Answer(view, null, lead);

        var decided = await decide.DecideAsync(
            new DecideCaller(context.Viewer.UserId, context.DeviceId, context.IssuedAtMs, context.Viewer.IsAdmin), context.IsRemote,
            new DecideRequest(itemId, request.DeviceProfile, PositionTicks: StitchRules.TuneInPositionTicks(view.Program.InPointMs, view.OffsetMs),
                MaxBitrate: request.MaxBitrate, UiLanguage: request.UiLanguage, ChannelId: context.ChannelId),
            cancellationToken).ConfigureAwait(false);
        if (decided.Value is { } decision)
            return Answer(view, decision, lead);
        var failure = decided.Failure!;
        return IsNullDecision(failure) ? Answer(view, null, lead) : Fail(failure.Status, failure.Code, failure.Message);
    }

    private static LiveTvResult<ChannelPlayResponse> Answer(NowView now, DecideResponse? decision, int lead) =>
        LiveTvResult<ChannelPlayResponse>.Ok(new ChannelPlayResponse(LiveTvPlayback.ClientStitching, Stitch: new StitchPlay(now, decision, lead)));

    private static LiveTvResult<ChannelPlayResponse> Fail(int status, string code, string message) =>
        LiveTvResult<ChannelPlayResponse>.Fail(status, code, message);
}
