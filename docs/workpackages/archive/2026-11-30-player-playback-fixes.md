# Player: track change, subtitle visibility, Safari stall on HEVC open-GOP remux

Implementation plan: [2026-11-30-player-playback-fixes](../plans/2026-11-30-player-playback-fixes.md)

## Goal

Fix four player defects the operator reported on 2026-11-30 ("language switch works about 1 in 10 times", "subtitles do not really appear", "seeking on the timeline does not work and loads long", "Safari has playback problems in general"), each confirmed by measurement in this session, and add an automated WebKit check so Safari regressions show up without a manual browser session.

## Starting point

Measured on the reference instance on 2026-11-30 (Chrome via the browser extension, WebKit via Playwright with a persistent profile, server log, ffprobe on the transcode folder):

1. **Track change does not reload.** `MediaUrls.SignSession` is deterministic per session, so `decide` with `sessionId` returns the same `master.m3u8` URL after an audio change; `PlaybackMachine.redecide` reloads only when `streamUrl` or `mode` differ. Observed: `decide` 200, no stream request afterwards, the old audio stays in a buffer of about 60 s. `init.mp4` and segments are served with `private, max-age=3600`, so even a reload of the same URL may be answered from the HTTP cache with the old track.
2. **Track change resets the other track.** `changeTracks` sends only the changed track; the server picks the other one from the preferences again. Observed: after switching audio to English the subtitle went back to "off". The same happens to audio on a subtitle change, a quality change and every `decide` of the recovery flow D35.
3. **Direct play ignores a non-default audio track.** `PlaybackDecider` checks only codec and channels of the chosen audio track; a browser plays the default track of the file, so choosing another language keeps direct play and changes nothing.
4. **Subtitles hidden.** The WebVTT loads within 33 ms and the cues are active (`mode=showing`), but native cue rendering sits at the bottom of the video, under the seek bar and the control bar of `PlayerControls`.
5. **Safari/WebKit stalls on HEVC open-GOP remux.** Source: a 1080p HEVC Main film in MKV (open GOP: leading pictures after a CRA keyframe with lower PTS). In the remuxed fragment `f000326.m4s` the keyframe carries PTS 1807.471 instead of 1807.596 (source 1806.596 + offset 1), the same PTS as a following picture, and PTS 1807.597 is missing. WebKit replaces samples with equal presentation time, loses the keyframe and stops at media time ~1806.5 although 35 s are buffered; the stall watchdog reloads, it stops again: the endless loop in the server log (segments 187, 190, 191 repeated, 23 `decide` in two minutes). Chrome plays through. A seek that lands on such a boundary looks like "seeking does not work".
6. `DecisionKey` (`TranscodeManager`) is the whole decision JSON, so switching a text subtitle (not burned in) stops FFmpeg and deletes the session folder although the stream does not change.

Not reproduced: a timeline click that does not seek (Chrome and WebKit, clicks forward and backward at 5 %, 10 %, 20 %, 40 % all seeked within 0.3 s), many FFmpeg restarts while dragging (15 seeks in 1.2 s: next frame after 0.2 s).

## Scope

- Stream URL carries a revision of the stream-relevant decision; a changed revision changes every HLS URL (no stale HTTP cache), an old revision is refused with 404.
- `DecisionKey` and the revision ignore the subtitle choice when the subtitle is not burned in.
- The server keeps the audio and subtitle choice of the running session when `decide` with `sessionId` names no track (quality change, recovery D35, one track changed); carried tracks never write series preferences (operator decision 2026-11-30). The player keeps the quality as today.
- No spurious recovery while a track or quality change is pending.
- Direct play only with the audio track the browser plays by itself (default disposition, otherwise the first audio track of the played file); another track leads to remux with the new reason `audio_track_not_default`. This changes the existing case "playable track of the same language before a non-playable default" from direct play to remux (operator decision 2026-11-30).
- Subtitles rendered by the player itself (track `mode=hidden`, active cues into an overlay) above the control bar while it is visible, at the usual bottom position while it is hidden.
- Remux of HEVC (and every codec) with open GOP produces fragments whose presentation times equal the source times plus `TimestampOffset`, without duplicates or holes.
- Playwright WebKit coverage of the media E2E: play across an open-GOP keyframe, click backwards on the timeline, audio change in remux.

## Out of scope

- Transcode fallback for Chromium's software decoder on open-GOP H.264 with B-pyramid (pre-existing, found by T5/T7; backlog item).

- Server-side restart ping-pong of competing segment requests and the stall watchdog during `seeking`: not observed in measurements; reopen only with evidence.
- Pre-extracting embedded subtitles (load time 33 ms measured).
- Driving the installed Safari via `safaridriver` (macOS refuses the automation session from the agent process); WebKit via Playwright is the automated stand-in.
- Transcode mode changes beyond what the open-GOP fix requires.

## Acceptance criteria

- [x] After an audio change in remux mode the player loads the new revision URL and the next appended segment carries the new audio track (E2E: `decide` response with the new `audioStreamId`, followed by requests to the new `master.m3u8`; integration test: the segment of the new revision contains the chosen audio stream).
- [x] A request to a stream URL with an outdated revision answers 404; a request with the current revision 200 (integration test).
- [x] Switching a text subtitle that is not burned in keeps the revision, the FFmpeg process and the session folder (integration test on `TranscodeManager`).
- [x] `decide` with `sessionId` and without a track keeps audio and subtitle (also "off") of the session; naming one track keeps the other; `UserShowPrefs` stay unchanged by carried tracks; a stream missing in the version falls back to the normal selection without an error (integration tests, both providers).
- [x] A 404 of the old URL while a track or quality change is pending does not start the flow D35 (Vitest).
- [x] Decision table: an MP4 with H.264/AAC where the chosen audio track is not the default one gives remux with `audio_track_not_default`; the default track gives direct play; the TrueHD-default case gives remux (`decisions.tsv` rows).
- [x] Texts for `playback.reasons.audio_track_not_default` in every locale (`PlaybackTextsTests` green).
- [x] Subtitle cues are rendered in an element of the player, above the control bar while it is shown, and nothing of the cue box overlaps `.player-bottom` (Vitest for the rendering, E2E bounding boxes with controls shown).
- [x] An HEVC open-GOP source remuxed from the start and after a restart in the middle gives fragments with strictly unique video presentation times equal to source PTS + 1 s (integration test with ffprobe, red before the fix).
- [x] WebKit and Chromium play the H.264 open-GOP E2E medium, and WebKit with HEVC support the HEVC one, across at least two open-GOP keyframes without a stall (`currentTime` advances past them); a missing codec skips with a reason.
- [x] WebKit and Chromium: a mouse click on the seek bar left of the current position seeks there (E2E, both engines); on the open-GOP H.264 medium the bundled Chromium is an expected failure (`test.fail`, pre-existing software-decoder limit, backlog item, operator decision 2026-11-30).
- [x] `node .claude/verify.js` full green.

## Post-merge checks

- After the `:edge` rollout: run a WebKit session with the operator's own sign-in against the reference instance (the HEVC film from the starting point from 29:50, clicks back on the timeline, audio change) and report whether it plays through.
- Operator check in the installed Safari: the same film plays past the former stall point and an audio change is audible within a few seconds.

## Open questions

None.
