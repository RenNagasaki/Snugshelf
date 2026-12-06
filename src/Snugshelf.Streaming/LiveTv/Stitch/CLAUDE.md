# CLAUDE.md: Live TV client stitching (`Snugshelf.Streaming/LiveTv/Stitch`), owned by plan `m6-stitch` (LIVE_TV "Wave 0d additions").

Part of `src/Snugshelf.Streaming/CLAUDE.md`. Plan `docs/plans/2026-12-02-m6-stitch.md` (decisions D-2 to D-5, D-13).

## Files
- `StitchModule.AddSnugshelfLiveTvStitch` (called by `AddSnugshelfStreaming` after `AddSnugshelfLiveTvSchedule`): registers `IChannelProgramItems` -> `ChannelProgramItems`, `IPreloadSessions` -> `PreloadSessions`, `IChannelPlayHandler` -> `StitchPlayHandler`, singletons, plain `Add` (no `TryAdd`): the play dispatch takes the last handler per mode, so a test handler registered later still wins.
- `StitchRules` (pure): `InDecideWindow`/`DecideWindow`, `TuneInPositionTicks`, `ChannelTracks`, `ChannelAudio` (delegates to Core `ChannelAudioRule.Choose`, D143), `ChannelSubtitle`.
- `ChannelProgramItems` (`IChannelProgramItems`, `ChannelProgramItem`): the one direct item reader that answers a user (row in `ItemVisibilityTests`). `DecideFlow` adds no direct item read.
- `PreloadSessions` (`IPreloadSessions`), `StitchPlayHandler` (`IChannelPlayHandler`, `Mode = ClientStitching`).

## Decide window and reader (D-2)
- `ChannelProgramItems.FindAsync(viewer, channelId, itemId)`: channel visibility and the channel's track fields through `ILiveTvChannels.GetAsync` (failure passed on as is: 404 `channel.not_found`, the body of every live TV route); then the programs of the channel with `ItemId = itemId` in the window `StartsAt <= now + LiveTv:PreloadLeadSeconds + 30 s` and `EndsAt > now - Playback:StreamIdleHours`; among several, the one covering now, else the earliest starting at or after now, else the latest before. Then the channel's audio pin of the item (`ChannelAudioPinRows.ForItemsAsync`, one query) into `ChannelProgramItem.AudioPin`. The item row is read without `VisibleItemsFor`; a removed item (`RemovedAt`) answers 404 `item.not_found` like a missing program. Settings from `SnugshelfSettings`, clock = injected `TimeProvider`.
- Cost: `GetAsync` signs a logo URL on every channel decide (one call per program); accepted.

## Decide with `channelId`/`preloadFor` (D-3, D-13, in `Playback/DecideFlow.cs`)
- `DecideRequest.ChannelId`/`PreloadFor` (positional after `UiLanguage`, XML doc and `[property: Description]`; the exporter emits the descriptions into `openapi.json`).
- Order: request checks; `PreloadFor` with `ChannelId` null or `SessionId` set -> 409 `playback.preload_invalid`; caller check; item through `IChannelProgramItems` (else `VisibleItemsFor`); version: request's, else the program's `MediaVersionId` when it is a non-removed version of the item, else `MediaParts.DefaultVersion`.
- Tracks: a track the request names wins; otherwise `StitchRules.ChannelTracks` with the program's pin (the one place of the rule; a named audio track is passed as `requestedAudio` and decides the `Forced` language), set as carried (`AudioCarried`/`SubtitleCarried`, no subtitle = `SubtitleOff`), so they never become series preferences. The context keeps only `MaxQuality` of the viewer's prefs; series prefs are neither read nor written. D133 carry-over on re-decide applies afterwards unchanged.
- Rule (exactly the live HLS rule, `ChannelAudioRule` in Core): candidates are the embedded audio tracks (`ExternalPath` null) of the selectable streams (= the primary file); the pin of (channel, item) when it resolves; else audio of the channel language, default flag first, then index; else the default track, then the lowest index. A pin applies to the next decide without `sessionId` (tune-in, preload); a re-decide with `sessionId` keeps its track (D133). Subtitles: `Off` none; `Forced` the forced track in the chosen audio's language; `Language` a track of `SubtitleLanguage`, non-forced before forced; then text before image, default flag, index; tracks of unknown format never; empty or missing language none. The audio tie-break differs from the decider's (which prefers a device-playable track); a non-default track remuxes (`audio_track_not_default`).
- Session: `PreloadFor` -> `IPreloadSessions.StartPreloadedAsync`; `ChannelId` without `SessionId` -> `ISessionTransitions.OpenAsync(Normal, Device, ChannelId)`; otherwise `StartOrReplaceAsync` (keeps role and channel). Without `ChannelId` the old path.

## Preloads (D-4)
- `StartPreloadedAsync` reads the anchor without tracking: open, same user and device, `Role == Normal`, same `ChannelId`, else 409 `playback.preload_invalid`; then `OpenAsync(Preloaded, PreloadedOfDevice, channelId)`. `PromoteAsync` delegates to `ISessionTransitions.PromoteAsync`.
- Accepted race: the anchor ends between the check and the open; the preload then opens without a current session and its first progress promotes it.

## Play handler (D-5)
- `DeviceProfile` null or invalid -> 400 `playback.profile_invalid` before `now` (also for item-less programs). `NowAsync` failures pass through (404, 503). Item-less program -> 200 with `decision` null. Otherwise `DecideFlow` with `channelId`, `positionTicks = (inPointMs + offsetMs) x 10,000`, the request's profile, `maxBitrate`, `uiLanguage`. Null-decision failures (`StitchPlayHandler.IsNullDecision`: 404 `item.not_found`, 409 `playback.not_playable`, `parts_unavailable`, `parts_incompatible`) -> 200 with `decision` null and no session; every other failure keeps status, code and message. Every answer carries `preloadLeadSeconds` = `LiveTv:PreloadLeadSeconds`.

## Tests
- Unit: `tests/Snugshelf.Streaming.Tests/LiveTv/Stitch/StitchRulesTests` (window bounds 1 ms inside and outside, tune-in ticks, every track case).
- Integration (both providers, `tests/Snugshelf.IntegrationTests/LiveTv/Stitch/`, helpers in `StitchKit` on `LivePlayRig`/`PlaybackHarness`): `ChannelDecideTests`, `ChannelTrackTests`, `AudioPinDecideTests` (pins: pinned movie, playlist entry, re-decide keeps, tune-in takes), `PreloadDecideTests`, `StitchPlayTests` (rig lead 12), `StitchProgressTests` (rig `ResumeMinSeconds` 5).
- `StitchKit`: item-less channels through the API (`now` asked again after each ended `channel-schedule` job, clock untouched), programs written through the DB next to dead air, a higher-ranked clone version (`Height` + 360; the file is copied because `MediaFile.Path` is unique), removed items, missing files, extra stream rows, prefs.
