using Microsoft.EntityFrameworkCore;
using Snugshelf.Core.Entities;
using Snugshelf.Core.Items;
using Snugshelf.Core.Items.Kinds;
using Snugshelf.Core.Metadata;
using Snugshelf.Core.Playback;
using Snugshelf.Core.Problems;
using Snugshelf.Core.Security;
using Snugshelf.Data;
using Snugshelf.Data.Items;
using Snugshelf.Streaming.LiveTv.Runs;
using Snugshelf.Streaming.LiveTv.Stitch;
using Snugshelf.Streaming.Sessions;

namespace Snugshelf.Streaming.Playback;

/// <summary>
/// Ablauf von <c>POST /playback/decide</c> mit drei Verträgen (D81, Review H-3, B-8): lädt vollständig den
/// <see cref="PlaybackContext"/> (User und Device frisch, Präferenzen, Spurwahl der Serie, Fähigkeiten), prüft Item
/// (über <c>VisibleItemsFor</c>), Version und gewünschte Spuren, fragt <see cref="IPlaybackDecider"/>, startet oder ersetzt
/// die Session über <see cref="ISessionRegistry"/>, signiert und baut die URLs über <see cref="IStreamUrlFactory"/>.
/// Eine ausdrückliche Spurwahl einer Episode geht über <see cref="IShowPrefsWriter"/> an die Serie. Pläne ändern diesen
/// Ablauf nicht, sie liefern Umsetzungen der Verträge.
/// With <see cref="DecideRequest.ChannelId"/> (client stitching, <c>m6-stitch</c>) the item comes from
/// <see cref="IChannelProgramItems"/>, the version defaults to the program's, the channel decides the tracks
/// (<see cref="StitchRules.ChannelTracks"/>) and the session opens through <see cref="ISessionTransitions"/> or, with
/// <see cref="DecideRequest.PreloadFor"/>, through <see cref="IPreloadSessions"/>; series preferences are never read or written.
/// With <see cref="DecideRequest.Fallback"/> (D157 (10)) the session's version is decided as a forced transcode; the marker
/// <see cref="PlaybackDecision.Fallback"/> in the stored decision keeps every later <c>decide</c> with <c>sessionId</c> on that
/// version a transcode.
/// </summary>
public sealed class DecideFlow(
    IDbContextFactory<SnugshelfDbContext> contexts,
    IItemVisibilityCache visibility,
    IItemKinds kinds,
    IPlaybackDecider decider,
    ISessionRegistry sessions,
    IEnumerable<IStreamUrlFactory> urlFactories,
    ITranscodeCapabilities capabilities,
    IShowPrefsWriter showPrefs,
    ITranscodeSpace transcodeSpace,
    IMediaUrlSigner signer,
    IChannelProgramItems channelItems,
    IPreloadSessions preloads,
    ISessionTransitions transitions)
{
    private readonly IReadOnlyList<IStreamUrlFactory> _factories = [.. urlFactories];

    /// <summary>Ein Aufruf: <paramref name="isRemote"/> bestimmt der Host über <c>Http/NetworkPolicy</c>.</summary>
    public async Task<PlaybackResult<DecideResponse>> DecideAsync(DecideCaller caller, bool isRemote, DecideRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(request);
        var (userId, deviceId, issuedAtMs, isAdmin) = caller;
        if (request.DeviceProfile is null)
            return Fail(400, PlaybackErrors.ProfileInvalid, "deviceProfile is required.", ProblemText.Of("problems.playback.profile_invalid.missing"));
        if (request.DeviceProfile.Problem() is { } profileProblem)
            return PlaybackResult<DecideResponse>.Fail(profileProblem);
        if (request.MaxBitrate is < 0 || request.PositionTicks is < 0)
            return Fail(400, PlaybackErrors.ProfileInvalid, "maxBitrate and positionTicks must not be negative.", ProblemText.Of("problems.playback.profile_invalid.negative"));
        if (request.SubtitleOff && request.SubtitleStreamId is not null)
            return Fail(400, PlaybackErrors.ProfileInvalid, "Send either subtitleStreamId or subtitleOff.", ProblemText.Of("problems.playback.profile_invalid.subtitle_choice"));
        if (request.Fallback is { } fallback
            && (!Enum.IsDefined(fallback) || request.SessionId is null || request.ChannelId is not null || request.PreloadFor is not null))
            return Fail(400, PlaybackErrors.FallbackInvalid, "fallback requires sessionId and neither channelId nor preloadFor.");
        if (request.PreloadFor is not null && (request.ChannelId is null || request.SessionId is not null))
            return Fail(409, PlaybackErrors.PreloadInvalid, "preloadFor requires channelId and no sessionId.");

        await using var db = await contexts.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var fresh = await PlaybackCaller.CheckAsync(db, userId, deviceId, issuedAtMs, cancellationToken).ConfigureAwait(false);
        if (fresh.Value is not { } known)
            return PlaybackResult<DecideResponse>.Fail(fresh.Failure!);
        var (user, device) = known;

        var viewer = isAdmin ? ItemViewer.Admin(userId) : await visibility.GetViewerAsync(userId, allowAdmin: false, cancellationToken).ConfigureAwait(false);
        if (viewer is null)
            return PlaybackResult<DecideResponse>.Fail(PlaybackCaller.Revoked);
        ChannelProgramItem? program = null;
        if (request.ChannelId is { } channelId)
        {
            var found = await channelItems.FindAsync(viewer, channelId, request.ItemId, cancellationToken).ConfigureAwait(false);
            if (found.Value is null)
                return PlaybackResult<DecideResponse>.Fail(found.Failure!);
            program = found.Value;
        }
        var item = program is not null
            ? new { Id = program.ItemId, program.Kind, program.ParentId }
            : await db.VisibleItemsFor(viewer).Where(i => i.Id == request.ItemId)
                .Select(i => new { i.Id, i.Kind, i.ParentId }).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (item is null)
            return Fail(404, ItemErrors.NotFound, "Item not found.");
        var role = kinds.RoleOf(item.Kind);
        if (role?.IsPlayable() != true)
            return Fail(409, PlaybackErrors.NotPlayable, "Only movies, episodes and clips can be played.", ProblemText.Of("problems.playback.not_playable.kind"));

        var requestedVersionId = request.MediaVersionId;
        if (request is { Fallback: not null, SessionId: { } fallbackSession })
        {
            // A forced transcode continues the session's own version (D157 (10)); another version is another file.
            var sessionVersion = await OpenSessionVersionAsync(db, fallbackSession, userId, deviceId, item.Id, cancellationToken).ConfigureAwait(false);
            if (sessionVersion is null || (requestedVersionId is { } named && named != sessionVersion))
                return Fail(409, PlaybackErrors.SessionNotReplaceable, "This session cannot be changed. Start a new playback without sessionId.");
            requestedVersionId = sessionVersion;
        }

        var versions = db.MediaVersions.AsNoTracking().Include(v => v.Files).ThenInclude(f => f.Streams)
            .Where(v => v.ItemId == item.Id && v.RemovedAt == null);
        MediaVersion? version;
        if (requestedVersionId is { } versionId)
        {
            version = await versions.SingleOrDefaultAsync(v => v.Id == versionId, cancellationToken).ConfigureAwait(false);
            if (version is null)
                return Fail(404, PlaybackErrors.VersionNotFound, "The version does not belong to this item.");
        }
        else
        {
            var candidates = await versions.ToListAsync(cancellationToken).ConfigureAwait(false);
            version = candidates.FirstOrDefault(v => v.Id == program?.MediaVersionId) ?? MediaParts.DefaultVersion(candidates);
        }
        if (version is null || !version.Files.Any(f => f.MissingSince is null))
            return Fail(409, PlaybackErrors.NotPlayable, "The item has no playable file.", ProblemText.Of("problems.playback.not_playable.no_file"));
        if (MediaParts.Problem(version) is { } partsProblem)
        {
            return Fail(409, partsProblem, partsProblem == PlaybackErrors.PartsUnavailable
                ? "A part of this version is missing." : "The parts of this version have different tracks.");
        }

        var streams = MediaParts.SelectableStreams(version).ToList();
        var audio = request.AudioStreamId is { } audioId ? streams.FirstOrDefault(s => s.Id == audioId && s.Type == MediaStreamType.Audio) : null;
        var subtitle = request.SubtitleStreamId is { } subtitleId ? streams.FirstOrDefault(s => s.Id == subtitleId && s.Type == MediaStreamType.Subtitle) : null;
        if ((request.AudioStreamId is not null && audio is null) || (request.SubtitleStreamId is not null && subtitle is null))
            return Fail(400, PlaybackErrors.StreamNotFound, "The requested track does not belong to this version.");

        var showId = role == ItemKindRole.SeriesEntry && program is null ? await ShowIdAsync(db, item.ParentId, cancellationToken).ConfigureAwait(false) : null;
        ShowPlaybackPrefs? show = null;
        if (showId is { } sid)
        {
            show = await db.UserShowPrefs.AsNoTracking().Where(p => p.UserId == userId && p.ShowId == sid)
                .Select(p => new ShowPlaybackPrefs(p.ShowId, p.AudioLang, p.SubtitleMode, p.SubtitleLang)).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        }

        var maxBitrate = PlaybackLimits.Min(request.MaxBitrate, request.DeviceProfile.MaxBitrate);
        var uiLanguage = PlaybackLanguages.Normalize(request.UiLanguage)
            ?? PlaybackLanguages.Normalize(UiLanguages.Effective(user.Locale, await ServerLanguageAsync(db, cancellationToken).ConfigureAwait(false)));
        var prefs = PlaybackJson.ReadPrefs(user.PlaybackPrefs);
        if (program is not null)
            prefs = new PlaybackPrefs(MaxQuality: prefs.MaxQuality);
        var context = new PlaybackContext(user, device, isRemote, maxBitrate, prefs, show, capabilities.Current, uiLanguage);
        var input = new PlaybackDecisionInput(context, version, request.DeviceProfile, audio?.Id, subtitle?.Id, request.SubtitleOff);
        if (program is not null)
            input = WithChannelTracks(input, request, program, streams, audio);
        if (request.SessionId is { } sessionId)
        {
            var running = await SessionDecisionAsync(db, sessionId, userId, deviceId, item.Id, version.Id, cancellationToken).ConfigureAwait(false);
            input = WithSessionTracks(input, request, running, streams);
            if ((request.Fallback ?? running?.Fallback) is { } forced)
                input = input with { Fallback = forced };
        }
        var decision = decider.Decide(input);
        if (_factories.FirstOrDefault(f => f.Modes.Contains(decision.Mode)) is not { } factory)
            return Fail(501, LiveStreamCodes.NotImplemented, $"Playback mode {decision.Mode} is not available yet.", ProblemText.Of("problems.request.not_implemented.playback_mode"));
        // Platz unter /transcode vor jeder Remux- oder Transcode-Session (Welle 0b, B-6). Laufende Sessions bleiben (H-7).
        if (decision.Mode != PlaybackMode.DirectPlay && !await transcodeSpace.HasSpaceAsync(cancellationToken).ConfigureAwait(false))
            return Fail(429, PlaybackErrors.TranscodeSpace, "There is not enough space for a new transcode.");

        var start = new PlaybackStart(userId, deviceId, item.Id, version.Id, decision, isRemote, request.PositionTicks, request.SessionId,
            user.MaxStreams, user.MaxTranscodes);
        var started = request switch
        {
            { PreloadFor: { } anchor, ChannelId: { } preloadChannel } =>
                await preloads.StartPreloadedAsync(start, preloadChannel, anchor, cancellationToken).ConfigureAwait(false),
            { ChannelId: { } tuneChannel, SessionId: null } => await transitions.OpenAsync(
                new SessionOpen(start, PlaybackSessionRole.Normal, SessionReplacement.Device, tuneChannel), cancellationToken).ConfigureAwait(false),
            _ => await sessions.StartOrReplaceAsync(start, cancellationToken).ConfigureAwait(false),
        };
        if (started.Value is not { } session)
            return PlaybackResult<DecideResponse>.Fail(started.Failure!);

        if (showId is { } target && decider.ShowPrefsFor(input.Requested(), decision) is { } change)
            await showPrefs.WriteAsync(userId, target, change, cancellationToken).ConfigureAwait(false);

        var token = signer.SignSession(session.SessionId, userId);
        var url = factory.CreateUrl(new StreamUrlRequest(session.SessionId, token, decision, version));
        var subtitles = streams
            .Where(s => s.Type == MediaStreamType.Subtitle && !IsImageSubtitle(s))
            .OrderBy(s => s.Index)
            .Select(s => new SubtitleTrack(s.Id, PlaybackLanguages.ToBcp47(s.Language), MediaPaths.Subtitle(s.Id, token), s.IsForced,
                MediaPaths.SubtitleAss(s.Id, token), MediaPaths.SubtitleInfo(s.Id, token)))
            .ToList();
        // Spuren der abgespielten Datei (die mit der gewählten Videospur, sonst alle), für den Spurwechsel (Welle 0d, B-2).
        var played = decision.VideoStreamId is { } videoId && streams.FirstOrDefault(s => s.Id == videoId) is { } video
            ? streams.Where(s => s.MediaFileId == video.MediaFileId).ToList()
            : streams;
        var audioTracks = played.Where(s => s.Type == MediaStreamType.Audio).OrderBy(s => s.Index).Select(s => Track(s, image: false)).ToList();
        var subtitleTracks = played.Where(s => s.Type == MediaStreamType.Subtitle).OrderBy(s => s.Index)
            .Select(s => Track(s, IsImageSubtitle(s))).ToList();
        return PlaybackResult<DecideResponse>.Ok(new DecideResponse(session.SessionId, decision.Mode, decision.Reasons, url, subtitles,
            session.StartPositionTicks, audioTracks, subtitleTracks, decision.AudioStreamId, decision.SubtitleStreamId,
            decision.Burn && decision.SubtitleStreamId is not null));
    }

    /// <summary>
    /// Current decision of the open session <paramref name="sessionId"/> of this user, device and item on the chosen version,
    /// otherwise <c>null</c> (another version has other streams; the session check itself stays in the registry).
    /// </summary>
    private static async Task<PlaybackDecision?> SessionDecisionAsync(SnugshelfDbContext db, Guid sessionId, Guid userId, Guid deviceId,
        Guid itemId, Guid versionId, CancellationToken cancellationToken)
    {
        var json = await db.PlaybackSessions.AsNoTracking()
            .Where(s => s.Id == sessionId && s.EndedAt == null && s.UserId == userId && s.DeviceId == deviceId && s.ItemId == itemId
                && s.MediaVersionId == versionId)
            .Select(s => s.Decision).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return PlaybackJson.ReadDecision(json);
    }

    /// <summary>Version of the open normal session <paramref name="sessionId"/> of this user, device and item, otherwise <c>null</c>.</summary>
    private static Task<Guid?> OpenSessionVersionAsync(SnugshelfDbContext db, Guid sessionId, Guid userId, Guid deviceId, Guid itemId,
        CancellationToken cancellationToken) =>
        db.PlaybackSessions.AsNoTracking()
            .Where(s => s.Id == sessionId && s.EndedAt == null && s.UserId == userId && s.DeviceId == deviceId && s.ItemId == itemId
                && s.Role == PlaybackSessionRole.Normal)
            .Select(s => (Guid?)s.MediaVersionId).SingleOrDefaultAsync(cancellationToken);

    /// <summary>
    /// Channel track rules (D-13 of <c>m6-stitch</c>, D143): a track the request names wins, every other one comes from the
    /// channel (audio: the channel's pin of the item, else the channel language), marked carried so it never becomes a series preference; no channel subtitle means subtitles off.
    /// </summary>
    private static PlaybackDecisionInput WithChannelTracks(PlaybackDecisionInput input, DecideRequest request, ChannelProgramItem program,
        List<MediaStream> streams, MediaStream? requestedAudio)
    {
        var choice = StitchRules.ChannelTracks(streams, program.ChannelAudioLanguage, program.ChannelSubtitleRule,
            program.ChannelSubtitleLanguage, requestedAudio, program.AudioPin);
        if (request.AudioStreamId is null && choice.AudioStreamId is { } audioId)
            input = input with { AudioStreamId = audioId, AudioCarried = true };
        if (request.SubtitleStreamId is null && !request.SubtitleOff)
        {
            input = choice.SubtitleStreamId is { } subtitleId
                ? input with { SubtitleStreamId = subtitleId, SubtitleCarried = true }
                : input with { SubtitleOff = true, SubtitleCarried = true };
        }
        return input;
    }

    /// <summary>
    /// Session tracks (D133): a track the request does not name keeps the session's value as long as the stream still belongs
    /// to the version; a session without subtitle keeps them off. Carried values never become series preferences.
    /// </summary>
    private static PlaybackDecisionInput WithSessionTracks(PlaybackDecisionInput input, DecideRequest request, PlaybackDecision? running,
        List<MediaStream> streams)
    {
        if (running is null)
            return input;
        bool Present(Guid id, MediaStreamType type) => streams.Any(s => s.Id == id && s.Type == type);
        if (request.AudioStreamId is null && running.AudioStreamId is { } audioId && Present(audioId, MediaStreamType.Audio))
            input = input with { AudioStreamId = audioId, AudioCarried = true };
        if (request.SubtitleStreamId is null && !request.SubtitleOff)
        {
            if (running.SubtitleStreamId is null)
                input = input with { SubtitleOff = true, SubtitleCarried = true };
            else if (Present(running.SubtitleStreamId.Value, MediaStreamType.Subtitle))
                input = input with { SubtitleStreamId = running.SubtitleStreamId, SubtitleCarried = true };
        }
        return input;
    }

    private static bool IsImageSubtitle(MediaStream stream) => SubtitleFormats.IsImage(MediaCodecNames.FromProbe(MediaStreamType.Subtitle, stream.Codec));

    private static TrackOption Track(MediaStream stream, bool image) =>
        new(stream.Id, PlaybackLanguages.ToBcp47(stream.Language), stream.Title, MediaCodecNames.FromProbe(stream.Type, stream.Codec),
            stream.Channels, stream.IsForced, stream.IsDefault, image);

    private static Task<string> ServerLanguageAsync(SnugshelfDbContext db, CancellationToken cancellationToken) =>
        db.ServerSettings.AsNoTracking().Where(s => s.Id == ServerSettings.SingletonId).Select(s => s.MetadataLanguage).SingleAsync(cancellationToken);

    /// <summary>
    /// Entry → group → series (ARCHITECTURE §1, roles of D165), ohne Sichtbarkeitsprüfung: das Episoden-Item war sichtbar.
    /// </summary>
    private async Task<Guid?> ShowIdAsync(SnugshelfDbContext db, Guid? seasonId, CancellationToken cancellationToken)
    {
        if (seasonId is null)
            return null;
        var parent = await db.Items.AsNoTracking().Where(i => i.Id == seasonId).Select(i => new { i.Kind, i.ParentId })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return (parent is null ? null : kinds.RoleOf(parent.Kind)) switch
        {
            ItemKindRole.Series => seasonId,
            ItemKindRole.SeriesGroup => parent!.ParentId,
            _ => null,
        };
    }

    private static PlaybackResult<DecideResponse> Fail(int status, string code, string message) => PlaybackResult<DecideResponse>.Fail(status, code, message);

    private static PlaybackResult<DecideResponse> Fail(int status, string code, string message, ProblemText text) =>
        PlaybackResult<DecideResponse>.Fail(status, code, message, text);
}

/// <summary>Wer <c>decide</c> aufruft, aus dem Access-Token. <paramref name="IssuedAtMs"/> = <c>iatms</c> (D56).</summary>
public sealed record DecideCaller(Guid UserId, Guid DeviceId, long IssuedAtMs, bool IsAdmin);
