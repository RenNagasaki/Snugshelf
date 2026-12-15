# Playback and transcoding

> Part of [../ARCHITECTURE.md](../ARCHITECTURE.md) section 6.

## Decision engine (`IPlaybackDecider`)

**Input:** `MediaVersion` with streams, **device profile**, user preferences (audio and subtitle language, maximum quality), requested tracks and server limits (maximum transcodes, HW available).

**Device profile** (sent along by the client, for browsers via feature detection through `MediaSource.isTypeSupported` / `canPlayType`):

```json
{
  "containers": ["mp4", "webm", "hls-fmp4"],
  "video": [{"codec": "h264", "maxLevel": "5.1", "profiles": ["Main", "High"], "maxBitDepth": 8}, {"codec": "hevc", "hdr": ["hdr10"], "profiles": ["Main", "Main 10"], "maxBitDepth": 10}, {"codec": "av1"}],
  "audio": [{"codec": "aac", "maxChannels": 6}, {"codec": "eac3", "maxChannels": 8}, {"codec": "opus", "maxChannels": 8}],
  "subtitles": {"text": ["webvtt"], "image": false},
  "maxBitrate": 20000000,
  "maxResolution": "2160p"
}
```

**Rules in order**

1. If container, video, audio, bitrate and the chosen subtitle fit -> **direct play**.
2. If the codecs fit but not the container (e.g. MKV in the browser) -> **remux** to HLS-fMP4 (`-c copy`, only audio re-encoded if needed). Direct play also needs the chosen audio track to be the one a browser plays from the plain file (default disposition, otherwise the first audio track of the primary part): any other track, chosen explicitly, by preference or kept from the session, gives remux with that track, reason `audio_track_not_default`, audio copied if the codec fits (D133). A `<video>` element cannot switch the audio track of a file.
3. Otherwise -> **transcode**. Video is converted if codec, resolution or bitrate do not fit or an image subtitle has to be burned in. HDR->SDR is done by tone mapping if the client cannot do HDR.

The response contains mode, reason (for the admin dashboard: "transcode because: audio TrueHD not supported"), stream URLs and subtitle URLs. All URLs are signed with the session token and are valid as long as the session lives (D17, [../ARCHITECTURE.md](../ARCHITECTURE.md) section 7). All URIs in generated playlists carry the token as a path segment so that relative resolution works.

**Switch during playback** (quality, audio or subtitle track): The client calls `/playback/decide` with the `sessionId` of the running session. The server replaces mode and URLs of this session (same `SessionId`, transcode restarts FFmpeg). No new session and no second PlayEvent arises (D30). Allowed only for a session that has not ended, of the same user, the same device and the same item, otherwise 409 `playback.session_not_replaceable`, and the client starts without `sessionId` ("Next up" is a new session). A switch to mode transcode checks `MaxTranscodes` and `Playback:ServerMaxTranscodes` like a new start, the own session is not counted twice. Over the limit -> 429, the session stays in the old mode. A `decide` with `sessionId` makes a dormant session active only if the limit allows it (like progress, below), otherwise 429 `playback.limit_reached`. A switch of the `MediaVersion` moves `PlaybackSession.MediaVersionId`, `/files` of the old version then answers 403. Stream URLs have the form `/stream/{sessionId}/{token}/{rev}/{file}` (D133): `rev` is the first 12 lowercase hex characters of SHA-256 over the stream-relevant part of the decision (`StreamRevision.DecisionKey`: the serialized decision, the subtitle cleared when it is not burned in). An audio, quality, mode or burned-in subtitle change therefore gives a new playlist URL and the player reloads; a subtitle beside the stream (WebVTT) keeps the URL and FFmpeg. A request with another revision than the current decision answers 404 `request.not_found` before any FFmpeg start, so a stale player never gets segments of the new decision under the old URL. Playlists still carry `Cache-Control: no-store`.
**Session tracks (D133):** With `sessionId` of an open session of the same user, device and item on the chosen version, every track the request does not name is kept from that session's decision (a session without subtitle keeps them off). So a quality change keeps the audio and subtitle track, and the player never has to remember or resend them. A kept stream that no longer belongs to the version falls back to the normal selection (no 400), on another version nothing is carried. Kept values decide like named tracks but never write series preferences (`PlaybackDecisionInput.Requested()` into `ShowPrefsFor`). The same call without a track change delivers freshly signed URLs, e.g. after a key rotation (D35, [../ARCHITECTURE.md](../ARCHITECTURE.md) section 7).

**Live TV channels (`m6-stitch`, M6):** `decide` takes `channelId` (decide the item of a program of a channel the caller sees, inside the program's decide window; the item is read without the library filter, the version defaults to the program's, the channel's audio and subtitle rules choose the tracks and series preferences are never written; 404 `channel.not_found` or `item.not_found`) and `preloadFor` (open the session of the next program as `Preloaded` next to the device's current channel session; requires `channelId` and no `sessionId`, otherwise 409 `playback.preload_invalid`). The OpenAPI descriptions of both fields name the rules and codes; the full rules are in [LIVE_TV.md](LIVE_TV.md) "Wave 2: client stitching (`m6-stitch`)". Without `channelId` nothing changes.

### Decode error after a seek (D157 (10))

A **forced transcode** is a transcode the client asked for although the decision engine would remux or play directly: `decide`
with the `sessionId` of the running session and `fallback: "decodeError"`. It exists for players that cannot decode a stream the
device profile claims to play, today the open-GOP seek above (Chromium's software H.264 decoder, WebKit on Linux).

**Server rules:**
- Only with `sessionId` of the caller's open normal session on the same device and item; without `sessionId`, with `channelId` or with
  `preloadFor` 400 `playback.fallback_invalid` (live TV has no fallback). A foreign or ended session: 409 `playback.session_not_replaceable`.
- The version is the session's `MediaVersionId`; a different `mediaVersionId` in the same request: the same 409.
- The decision is mode transcode with video re-encoded, from `positionTicks`, with the tracks of the session kept (D133) and the caps of
  the request (`maxBitrate`, `deviceProfile.maxResolution`, `MaxRemoteBitrate`, `maxQuality`) applied; reason `client_decode_error`
  is added to the other reasons. Limits as for every switch to transcode (429 `playback.limit_reached` or `playback.transcode_space`,
  D30); on 429 the session keeps its old mode.
- The stored decision carries the marker `"fallback": "decodeError"` (`PlaybackDecision.Fallback`). Decisions that are not forced never
  carry it (`PlaybackJson` omits nulls), so their serialized form and stream revision are unchanged, also for sessions restored after a
  restart (D32). Every later `decide` with that `sessionId` for the same version (quality, track or output change, fresh URLs, also
  after a restart) stays a forced transcode. A switch to another version inside the session decides normally (another file), and a new
  session without `sessionId` starts normally; nothing is remembered beyond the session (per device or version, rejected in D157).

**Client flow:** On a decode error while the session plays in remux or direct play, and only the first time per session, the client
skips the session check and the same-URL retry of D35 and sends the fallback `decide` with its current position, then loads the new
stream URL at that position and keeps playing. In transcode, or after the fallback was already used in this session, a decode error is
handled like any other media error (D35: `GET /sessions/{id}`, same-URL retry, `decide` for fresh URLs). A 429 on the fallback shows the
limit message; its retry sends the fallback again.
- **WebUI:** the media engine reports `cause: 'decode'` for `MediaError.MEDIA_ERR_DECODE` of `<video>` and for a fatal hls.js error of
  type `mediaError`; with hls.js it first runs one `recoverMediaError()` per loaded source and reports only the next one. The playback
  machine sends the fallback; a decode error during a pending track or quality change is held back and replayed like other failures.
- **ExoPlayer (Android app, later, D158):** treat `PlaybackException.ERROR_CODE_DECODING_FAILED` and the related decoder errors
  (`ERROR_CODE_DECODER_INIT_FAILED`, `ERROR_CODE_DECODER_QUERY_FAILED`, `ERROR_CODE_DECODING_FORMAT_EXCEEDS_CAPABILITIES`,
  `ERROR_CODE_DECODING_FORMAT_UNSUPPORTED`) as a decode error; position from `player.currentPosition`.
- **AVPlayer (Apple app, D158):** an `AVPlayerItem` whose `status` becomes `.failed` with a decode error (`AVError.decodeFailed`, or
  `AVFoundationErrorDomain` with an underlying VideoToolbox decode error) is a decode error; position from `currentTime()` before the
  item failed.

## Transcoding

- FFmpeg processes are managed by the `TranscodeManager`. There is one process per session. It writes HLS-fMP4 segments (6 s) to `/transcode/{sessionId}/`.
- **Segment boundaries (H-5, `m3-transcode`):** FFmpeg writes one fragment per keyframe (`-hls_time 0`). Remux: keyframe list of the source, for Matroska/WebM from the cues (only head and index read, checked for completeness by an ffprobe sample at the start and middle), otherwise via ffprobe over all packets (cache `/cache/keyframes/`), segment boundary = first keyframe at least 6 s after the previous one, a segment = its fragments one after another (6 s with a 2 s GOP, 10 s with a 10 s GOP). Transcode: boundaries fixed every 6 s, keyframes exactly there (`-force_key_frames`, none otherwise). Every restart begins at a boundary, all runs with `-copyts`, a fixed time offset of 1 s and the muxer options `HlsCommand.SegmentOptions` (`movflags=+frag_discont+skip_sidx:use_editlist=0:avoid_negative_ts=disabled`, open GOP below). This way the VOD playlist is fixed in advance, and segments of different runs join without gaps (test with 2 s and 10 s GOP: video without a jump, audio at most one to two AAC frames of overlap at a restart boundary).
- **Open GOP (D133, measured 2026-11-30, H.264 and HEVC, MKV and MP4):** Remuxed sources with open GOPs stalled in WebKit at the first keyframe after the start. Causes and fixes:
  - hlsenc adds `+frag_custom+dash+delay_moov`; with `dash` and a sidx, movenc sets the PTS of each later fragment's first sample to the end of the previous fragment, which with an open GOP hides the keyframe's own time. `skip_sidx` keeps the source times. Without an edit list (`use_editlist=0`): it held the CTS of a run's first packet, which differs between a start at 0 and a restart at an open-GOP keyframe, so fragments of two runs no longer fit one `init.mp4`. `avoid_negative_ts=disabled` keeps the 1 s offset.
  - fftools seeks one GOP early for B-frame sources whose demuxer cannot seek by PTS (Matroska `-ss 20.02` -> keyframe 18.018). The input seek of every copy run therefore aims halfway to the next keyframe (before only for concat), transcode seeks exactly.
  - **Pre-roll:** Matroska stores no DTS; after a seek libavformat guesses the DTS of the first reordered packets, and fftools then shifts the PTS of one leading picture in the run's first fragment. A copy run that starts at fragment k > 0 therefore writes from k-1 (`HlsCommand.FirstWrittenFragment`). FFmpeg writes into `/transcode/{sessionId}/run/` (emptied on every start), the monitor moves each finished fragment from k on into the session folder and deletes the pre-roll fragment, so it is never served and never replaces a correct fragment of an earlier run. Transcode needs no pre-roll.
  - **Known limit (Chromium):** Chromium's software H.264 decoder fails after a seek to a non-IDR keyframe of open-GOP sources with B-pyramid (`PIPELINE_ERROR_DECODE`: the first P-frame refers to pictures before the keyframe). No container option or bitstream filter fixes it; Chrome with hardware decoding and WebKit play. Check: decode `init.mp4` plus one fragment with `ffmpeg -err_detect explode -xerror`. The client then continues the session as a forced transcode, see "Decode error after a seek (D157 (10))" above.
- **Throttle implemented:** `-readrate 2` with an initial burst of `SegmentsAhead` segments, above that `SIGSTOP`/`SIGCONT` depending on the distance to the playback point (highest requested segment, without pause at least the reported position). Measured: a remux of a 40 s file is done after 0.03 s unthrottled, with a burst of 12 s there are 12 s ahead after 0.5 s, then 2 s of media time per second until the throttle stops it.
- **Seek:** If the target is outside the finished range, FFmpeg is restarted with `-ss` and the segment number set accordingly. The master playlist format stays the same (VOD playlist with all segments, the segments arise on demand).
- **Throttling:** If FFmpeg runs more than N segments ahead of the playback point, it is paused so that it does not produce load for nothing.
- **Cleanup:** No request for 60 s -> end the process. Delete segments behind the playback point after `Transcode:KeepBehindSeconds` and at session end. The size limit `Transcode:MaxSizeGb` deletes nothing: once it is reached, no new process starts (429 `playback.transcode_space`), running sessions stay (D81, H-7). It is checked already at `decide` before remux or transcode (`ITranscodeSpace`), if the manager rejects a process later, `GET /sessions/{id}` delivers `blockedBy=transcode_space` (D82). The end of a session is reported by the register as the domain event `PlaybackSessionChanged`, the `TranscodeManager` then ends FFmpeg and deletes `/transcode/{sessionId}` (H-2).
- **Hardware:** Configurable via `Transcode:Hardware` are `none | nvenc | vaapi | qsv` (device for VAAPI/QSV: `Transcode:VaapiDevice`). For NVENC/NVDEC the container needs the NVIDIA container runtime (Docker: `--gpus`, Kubernetes: `nvidia.com/gpu`), for VAAPI/QSV `/dev/dri`. The admin page shows detected encoders by a self-test (`GET /system/transcoding`, `POST /system/transcoding/selftest`). If there is no GPU, it automatically falls back to software, with an admin notice. If the hardware encoder fails at the start of a session (e.g. at the NVENC session limit of consumer GPUs, which two servers share in parallel operation), **this session** automatically falls back to software, likewise with an admin notice (deduplicated via code and encoder, no flood with many sessions).
- **Limit:** concurrent transcodes configurable, server-wide (`Playback:ServerMaxTranscodes`) and per user (`MaxStreams`, `MaxTranscodes`). Remote clients (detected via `Http:TrustedProxies` + `Http:LocalNetworks`) are additionally limited to `MaxRemoteBitrate`. When exceeded, the client gets a clear error (429 with `code`) instead of stutter. Only **active** sessions are counted (D30, see progress). The transcode limit too counts active sessions in mode transcode, not FFmpeg processes: a pause keeps its slot although FFmpeg ends after 60 s without a request, as long as the client reports progress (WebUI, apps in the foreground), at most `Playback:PausedActiveMinutes` (60) long. Apps in the background lose it after `Playback:ActiveStreamSeconds` and get it back on resuming if the limit allows it. **Remux** deliberately does not count toward the transcode limit and has no server-wide limit: it costs hardly any CPU, the I/O load resembles direct play (likewise unlimited), and the size limit protects `/transcode`. Per user it is limited by `MaxStreams`. Unlike direct play, remux writes segments to `/transcode`: without throttle and without deleting behind the playback point, the size limit does not hold it (measured values and consequences in "Spikes M3" below).
- **Shutdown:** see graceful shutdown in [../ARCHITECTURE.md](../ARCHITECTURE.md) section 9.

### Output device and downmix to stereo (Feedback I, D155)

- **Output device (WebUI, `web/src/player/audioOutput.ts`, `AudioOutputMenu.tsx`):** a control in the player panel
  "Audio & Untertitel" ("Audio & subtitles"). Where `navigator.mediaDevices.selectAudioOutput` exists, the button
  "Gerät wählen" ("Choose device") opens the browser's own picker; otherwise, where `HTMLMediaElement.setSinkId` exists, a
  list of the labelled `enumerateDevices` audio outputs (plus "Standard"/"Default") switches the `<video>` with
  `setSinkId`. Safari offers AirPlay instead: the `AirPlay` button appears while the video fires
  `webkitplaybacktargetavailabilitychanged` with `availability = available` and opens `webkitShowPlaybackTargetPicker()`.
  Without any of these (also on `http://<LAN-IP>`, where `navigator.mediaDevices` is missing) the control is hidden. The
  choice is kept per browser in `localStorage` (`snugshelf.player.audioOutput`), reapplied before the first `decide`, and
  dropped (default output) when `setSinkId` refuses it or `devicechange` lists the outputs without it. The Live TV
  engines put their `<video>` elements on the remembered output too; the live page has no tracks panel, so the choice
  is made in the normal player.
- **Channel count (detection):** `AudioContext.destination.maxChannelCount` of the chosen output, with
  `AudioContext.setSinkId(sinkId)` where it exists, else of the default output. Unknown, 0 or a failure counts as 2
  (decision (d)). The device profile reports `maxChannels = min(codec limit, detected)` for every audio codec (AAC and
  AC-3 at most 6, the others the detected count). A device change sets the sink, detects the channels and calls
  `decide` with `sessionId` and the current position, like the quality menu; the decider then copies, re-encodes or
  downmixes for the new count.
- **Downmix formula (server, `Transcoding/DownmixFilter.cs`):**
  `pan=stereo|FL<FC+0.707*FL+0.5*SL+0.5*BL|FR<FC+0.707*FR+0.5*SR+0.5*BR`: centre 1.0, fronts 0.707, surrounds 0.5
  (side and back), LFE dropped; `<` renormalizes each side to a total gain of 1, so nothing clips (a centre tone lands at
  0.453 on 5.1, 0.369 on 7.1). FFmpeg ignores the terms of channels the source layout lacks (measured 2026-12-12 with
  FFmpeg 8 on mono, stereo, 2.1, quad, 5.1, 5.1(side), 7.1 and an unknown 6-channel layout), so one filter fits every
  source: stereo passes unchanged, mono goes to both sides. `HlsCommand` uses it (`-af`) whenever audio is re-encoded to
  a stereo target, other targets keep `-ac N` (the scanner stores only the channel count of a track, not its layout, so
  the rule does not depend on the source). Live channel runs (always stereo) put it in front of their audio chain
  (`ProgramCommand`). Tests `Streaming.Tests/Transcoding/DownmixFilterTests` (gains measured through ffmpeg),
  `HlsCommandTests`, `ProgramCommandTests`.
- **Browser support (Playwright browsers on macOS, `localhost`, 2026-12-12):**

  | API | Chromium 159 | Firefox 159 | WebKit 27.2 |
  |---|---|---|---|
  | `navigator.mediaDevices.selectAudioOutput` | no | yes | no |
  | `HTMLMediaElement.setSinkId` | yes | yes | yes |
  | `AudioContext.setSinkId` | yes | no | no |
  | `AudioContext.destination.maxChannelCount` | yes (6) | yes (6) | yes (6) |
  | `WebKitPlaybackTargetAvailabilityEvent` (AirPlay) | no | no | yes |
  | labelled `audiooutput` entries without a permission | no (one entry, empty id and label) | none | none |

  So Chromium shows the output list only after the site got a media permission (labels), Firefox always shows its
  picker, Safari shows AirPlay when a target is around. Firefox and Safari detect the channels of the default output
  only. The real devices (Chrome, Firefox, Safari incl. AirPlay, and the downmix listening test) are in TESTPLAN
  section 24.

### Transcode start with NVENC (M3 follow-up, 2026-11-23)

Exit criterion M3 "transcode start < 3 s with NVENC on the reference hardware". Script `tools/spikes/m3-transcode-start.sh` (`88c52cc`, `bench-results/2026-11-23-m3-transcode-start-nvenc-4c8g.txt`): wall time from the start of FFmpeg to the first finished segment (6 s, one fragment for transcode, D86), command line like `HlsCommand.Build` (software decoding, `-copyts`, `-readrate 2` with burst, `force_key_frames`, HLS-fMP4). Not included is the part in the server before it (`decide`, ffprobe of the source, process start from .NET). Reference environment: Kubernetes pod with CPU limit 4 cores and 8 GB, NVIDIA GeForce RTX 3060 (Ampere, so Turing or newer like the reference hardware, driver 620, 0 foreign encoder sessions before and after the run), `mcr.microsoft.com/dotnet/aspnet:10.0` with `tools/install-jellyfin-ffmpeg.sh` (jellyfin-ffmpeg 8.1.3), synthetic sources of 60 s, 5 runs each (median, range under 0.15 s).

| Case | Start | libx264 | h264_nvenc |
|---|---|---|---|
| A: 1080p H.264 8 Mbit/s -> H.264 1080p 4 Mbit/s, AAC stereo | from 0 | 1.41 s | **0.52 s** |
| A | seek to 30 s | 1.40 s | **0.53 s** |
| B: 2160p HEVC Main10 HDR10 40 Mbit/s, E-AC-3 5.1 -> H.264 1080p SDR (`tonemapx`) 8 Mbit/s, AAC stereo | from 0 | 6.59 s | **4.99 s** |
| B | seek to 30 s | 6.96 s | **5.41 s** |

- **Case A meets the criterion** by a wide margin, even in software the start stays under 3 s.
- **Case B misses it with NVENC.** The GPU relieves the encoder, the bottleneck is decoding and tone mapping in 4K on the CPU. Broken down per 6 s of media time (`bench-results/2026-11-23-m3-transcode-start-diag-4k-hdr.txt`, output to `null`, 3 runs): decoding only on the CPU 2.0 s, plus `tonemapx` before scaling 4.3 s, with NVENC as in the server 4.5 s. Scaling before `tonemapx` 3.1 s. Hardware decoding (NVDEC, `-hwaccel cuda`) with download, scaling and `tonemapx` on the CPU 1.5 s. Everything on the GPU (NVDEC, `tonemap_cuda`, `scale_cuda`, NVENC) 0.65 s, but the first run in a fresh container 5.5 s (presumably compiling the CUDA kernels on first call, which the driver caches under `$HOME/.nv/ComputeCache`, unchecked).
- **Consequence:** The start of a 4K HDR source reaches 3 s only with hardware decoding at NVENC. Candidates are NVDEC plus scaling before `tonemapx` (1.5 s, stays with the existing filter) or the whole chain on the GPU (0.65 s, needs a writable cache for the CUDA kernels because the image runs as `1000:1000`). Both change `HlsCommand` and the software fallback (NVDEC can fail on the profile of the source), open as a task in ROADMAP M3. Independent of NVENC, scaling before `tonemapx` also saves about a third in the software path.
- **Implemented (2026-11-24): NVDEC with NVENC and scaling first.** Measured with the same script (variants `:scalefirst` and `:nvdec`, new case C), same reference environment, `bench-results/2026-11-24-m3-transcode-start-nvdec-4c8g.txt`. The node was under heavier load this time, the CPU paths scatter more than the day before (B with NVENC 6.46 s instead of 4.99 s). 5 runs each, median:

  | Case | Start | libx264 | libx264, scaling first | h264_nvenc (before) | **h264_nvenc + NVDEC, scaling first** |
  |---|---|---|---|---|---|
  | A: 1080p H.264 -> 1080p 4 Mbit/s | from 0 | 1.77 s | 1.72 s | 0.61 s | **0.55 s** |
  | A | seek to 30 s | 1.76 s | 1.78 s | 0.59 s | **0.58 s** |
  | B: 2160p HEVC Main10 HDR10 -> 1080p SDR (`tonemapx`) | from 0 | 10.76 s | 5.10 s | 6.46 s | **1.69 s** |
  | B | seek to 30 s | 8.34 s | 6.20 s | 7.16 s | **1.86 s** |
  | C: 1080p H.264 High 10 -> 1080p 8 bit | from 0 | 2.01 s | 2.08 s | 0.86 s | **0.73 s** |
  | C | seek to 30 s | 2.09 s | 2.14 s | 0.87 s | **0.76 s** |

  So 4K HDR -> SDR also meets the criterion < 3 s (highest single value 2.28 s). With NVENC, `HlsCommand` puts `-hwaccel cuda` before the source, without `-hwaccel_output_format`: the frames come back to memory, scaling, `tonemapx` and subtitles stay on the CPU as before. So it needs no CUDA kernel cache and no second filter chain. Scaling now happens for every encoder before tone mapping and text subtitles (image subtitles are before that, in source size). If NVDEC cannot handle the profile (case C, H.264 High 10), FFmpeg keeps decoding in software itself ("Failed setup for format cuda", exit 0). If NVDEC fails hard before the first fragment (e.g. driver without CUDA), the same session restarts with software decoding and NVENC, notice `playback.decoder_fallback` (scope `cuda`, deduplicated). If NVENC fails afterwards too, `playback.encoder_fallback` follows as before. NVDEC counts as available if NVENC is available and `ffmpeg -hwaccels` names `cuda` (`TranscodeCapabilities.HardwareDecode`, `smoke:image` checks it for amd64).

- **Multi-part versions (D88):** A version of several files (`cd1`/`cd2`) never runs as direct play (`multi_part`), but via the concat demuxer (`parts.ffconcat` in the folder of the session, `duration` per part). Keyframes and lengths of the parts lie on one time axis from 0 with an offset, the segment boundaries (D86) apply to it unchanged. Tracks from part 1, the other parts need the same embedded tracks, otherwise 409 `playback.parts_incompatible`, a missing part 409 `playback.parts_unavailable`. Subtitles per part shifted and merged into one WebVTT file (and one ASS file when the part headers match, D134). If the video of the parts differs in width, height, profile or bit depth (`MediaStream.Width`/`Height`, unknown = same), there is transcode instead of remux (`parts_differ`) with a fixed output size of part 1 (scaled, border). If the audio differs in channels or sample rate (`MediaStream.SampleRate`), only the audio is re-encoded (`parts_differ`, `-ac`/`-ar` of part 1); this works only for AC3, E-AC3, DTS, MP3 and MP2, otherwise 409 `playback.parts_incompatible`. External image subtitles (VobSub `.idx` or `.sub` without `.idx`, PGS `.sup`) run along as a second ffconcat list when burning in, if every part has a counterpart (`inpoint` = start time of the video part, not for `.idx`), otherwise only part 1.

## Subtitles

| Source | Target |
|---|---|
| SRT, ASS, MicroDVD/SubViewer (`.sub` with text, D89), embedded text subs | on the fly to **WebVTT** (`/subtitles/{streamId}.vtt`) and **ASS** (`/subtitles/{streamId}.ass`) in one ffmpeg run (D134), drawn by the WebUI player itself (below). `/subtitles/{streamId}/info` says whether the track is typeset and lists the font attachments of the version (`/subtitles/{streamId}/fonts/{sha256}`). External files that are not UTF-8 are read with the code page of the track language. MicroDVD counts in frames: frame rate from the header line of the file, otherwise that of the video (`MediaStream.FrameRate`), otherwise 23.976 |
| PGS, VobSub (image) | **burn in** (forces transcode), notice in the UI |
| Forced subs | on automatically if the audio language matches the UI language (UI language = `uiLanguage` from `decide`, otherwise the effective user language `UiLanguages.Effective` of `User.Locale` and the server `MetadataLanguage`, D82, D162) |

**Rendering in the WebUI (D133):** The player draws text subtitles in its own overlay above the control bar instead of the browser's native rendering, so they never sit under the controls. The chosen track is `hidden` (cues still arrive via `cuechange`), all others `disabled`; only in picture-in-picture and native iOS fullscreen, where the overlay is not visible, the chosen track is `showing`. Font size scales with the player width.

**Typeset subtitles (D134):** A track that `/info` reports as typeset (ASS/SSA source, or SRT with positions or colors; not when non-Latin text has no attached font) is drawn by libass in the browser (JASSUB, WebAssembly) on a canvas over the video picture, with the authored fonts, colors, positions, rotation and karaoke; it is not raised above the control bar. Fonts come from the MKV attachments (named fonts loaded when libass needs them). Until JASSUB is ready, and on any failure, the overlay above draws the WebVTT cues. `deviceProfile.subtitles.text` has no effect on the ASS delivery; native apps can use `assUrl`/`infoUrl` from `decide` with their own libass, and the Apple app does (D158).

## Track selection

Default per user: preferred audio language, otherwise original, and subtitle mode `aus | nur forced | immer | wenn Audio fremdsprachig` (off | forced only | always | when audio is foreign) (`SubtitleMode` `off|forced|always|foreignAudio`, `User.PlaybackPrefs` with `audioLang`, `subtitleLang`, `subtitleMode`, `maxQuality`, D81). Languages are given as ISO 639-2/B like in `MediaStream.Language`, the mapping to BCP 47 (UI language, `srclang`) lives only in `PlaybackLanguages`. The choice per series is remembered: an explicit audio or subtitle track or `subtitleOff` at `decide` for an episode writes `UserShowPrefs` (`IShowPrefsWriter`, the rule "when" is `IPlaybackDecider.ShowPrefsFor`, D82), a normal subtitle track also its language (`SubtitleLang`, D83). It can also be set directly via `GET/PUT /items/{id}/playback-prefs` (series only, `null` = preference of the user, everything `null` removes the row). This covers the functionality of `plexautolanguages`. Order (m3-direct): explicit track > `subtitleOff` > series > user > default track. Without a subtitle mode, `forced` applies (normal subtitles off, forced subs per the rule above), `off` also switches off forced subs. `always` and `foreignAudio` take subtitles in the language of the series, otherwise in `subtitleLang`, without a setting in the UI language. The server checks profile and bit depth of the video against `profiles` and `maxBitDepth` of the device profile (spelling of ffprobe, vocabulary `VideoProfiles.Known`, D87), if they are missing, the fixed table applies (H.264 only 8 bit, HEVC Main/Main 10, AV1 Main, VP9 profile 0/2).

**Selection in the player (M3 wave 0d, D84):** The tracks for the track switch come from `decide` (`audioTracks`, `subtitleTracks` of the file being played including image subtitles, chosen `audioStreamId`/`subtitleStreamId`, `subtitleBurned`), not from the item API. A switch is `decide` with `sessionId` and the new track, the other tracks are kept by the server (session tracks above).

**Tombstone during playback (D81, N-4):** If the version of a running session becomes a tombstone, `/files` and `/subtitles` answer 404. The client then asks `GET /sessions/{id}`: if the session is active, it calls `decide` without `mediaVersionId` and plays another version, otherwise it shows "no longer available".

## Progress and "watched"

- `POST /sessions/{id}/progress` with `{positionTicks, paused}` every 10 s and at pause and seek. At stop the client sends a last progress and then `DELETE /sessions/{id}` (`EndReason=Stopped`).
- >= 90 % = watched (`Playback:WatchedPercent`). Under 2 min (`Playback:ResumeMinSeconds`, 120) does not count as a resume point.
- **Session without stop** (tab closed, app crash, network gone): Nothing is lost. The progress is in the buffer with every report, and the PlayEvent arises as soon as the threshold is crossed. Without activity for `Playback:StreamIdleHours` (6, the same limit as for the session token) the timer `session-timeout` (no `Job`, D54) closes the session (`EndedAt`, `EndReason=Timeout`). Timer, `GET`/`DELETE /sessions/{id}` and a revocation (D41) can close the same session at the same time: it is closed only by a conditional update `WHERE EndedAt IS NULL`, the first `EndReason` wins. Until then even a paused session stays valid in an app that cannot send progress in the background. The FFmpeg process ends independently after 60 s without a request and restarts on resuming like on a seek.
- **Active or dormant (D30):** A session is **active** as long as a progress or a segment/range request came in the last `Playback:ActiveStreamSeconds` (default 120), otherwise **dormant**. A paused session that keeps reporting progress stays active, but at most `Playback:PausedActiveMinutes` (default 60) from the start of the pause (`PlaybackSession.PausedSince`, set with the first progress `paused: true`, cleared with `paused: false`, survives restart and `decide` with `sessionId`). Media requests during the pause do not count as activity. After that, progress with `paused: true` no longer counts as activity (the position is still saved), the session becomes dormant and ends after `Playback:StreamIdleHours` with `Timeout`. The longest pause until `Timeout` is thus `Playback:PausedActiveMinutes` + `Playback:StreamIdleHours` (default 7 h), a pause without progress ends after `Playback:StreamIdleHours`. Otherwise a forgotten tab would hold `MaxStreams` and "Active in playback" forever. Dormant sessions keep their token until `Playback:StreamIdleHours`, but do not count for `MaxStreams`, `MaxTranscodes`, the server-wide limit, the admin page "Activity" and the exception "Active in playback". If a dormant session becomes active again and a limit would be exceeded: progress is always accepted and saved, but makes the session active only if the limit allows it. Media requests get 429 `playback.limit_reached`. After every playback error the client asks `GET /sessions/{id}` ([../ARCHITECTURE.md](../ARCHITECTURE.md) section 7), because `<video>` does not see the HTTP status (`MediaError` has only `code` and `message`). It gets `state=dormant`, `blockedBy=limit` (D35) and shows the limit message. SSE reports both transitions. This way a tab closed without stop blocks a limit for at most `Playback:ActiveStreamSeconds` (the limits compute the state live, the timer `session-timeout` reports the transitions every 30 s via SSE).
- **One session per device (D30):** If a device starts a new session, its previous one ends (`EndedAt`, `EndReason=Replaced`, D35). All tabs of a browser are one device. The displaced tab does not restart itself after the 401, but shows "Playback continued on another device or tab" (flow in [../ARCHITECTURE.md](../ARCHITECTURE.md) section 7). The same user may play the same item on two devices. Then the last writer wins for progress, and every session may create its PlayEvent.
- **Restart:** The server loads open sessions from the DB at start (D32, [../ARCHITECTURE.md](../ARCHITECTURE.md) section 9).
- From this arise `UserItemState` and the hub "Continue watching". A watched item that is played again past `Playback:ResumeMinSeconds` appears with its position in "Continue watching" again (like Plex), from the watched threshold on the resume point is 0 again. "Next up" = first unwatched episode after the last watched one.
- If a session crosses the watched threshold (also by seek), a `PlayEvent` arises immediately (`Origin=Session`, D22/D28), at most one per session. Event and `Watched` bypass the progress buffer and go directly to the DB. The sink writes the position in `UserItemState` directly with every report in a short transaction, without its own buffer (M3 wave 0d, D84). After saving it sends `progress` (with `watched`), at the watched transition additionally `item-state` for item, season and series. Starting to play from `Playback:ResumeMinSeconds` (2 min) sets `UserItemState.LastResumedAt` and through it `LastPlayedAt`. Exact rules: [DATA_MODEL.md](DATA_MODEL.md). The watch history (who, what, when; own via `GET /users/me/history`) and the sessions (mode, device) offer the evaluations for which one otherwise needs Tautulli, and feed the deletion rules ("last watched").

### Progress under write load (B1-p, M3 follow-up, 2026-11-23)

Benchmark B1 from M1 (`ScanWritersBenchmark`, full scan of 50,000 files, then `metadata-refresh` against a slow fake TMDB) with 10 real playback sessions instead of the synthetic writers: each reports `POST /sessions/{id}/progress` per second over HTTP (session register with write buffer, `ProgressSink`, sign-in). A player reports every 10 s, so the load corresponds to 100 viewers. Reference environment: container with 4 CPU/8 GB on NVMe, SQLite, release build, in the same run B1 with the synthetic writers for comparison (27 min for both).

| | Scan (s) | Writes p95 / max / > 1 s | Refresh (s) | Writes p95 / max / > 1 s |
|---|---|---|---|---|
| B1-p (real reports) | 218.7 | 2,147: 7 ms / 4,106 ms / 1 | 605.0 | 6,050: 3 ms / 230 ms / 0 |
| B1 (synthetic) | 199.9 | 1,999: 4 ms / 34 ms / 0 | 602.6 | 6,024: 2 ms / 180 ms / 0 |

In both variants no `SQLITE_BUSY` (neither in the responses nor in the logs), no failed report, scan and both refresh jobs successful. The first report per session (loading the runtime, starting to play with a rebuild of `PlayCount`) took at most 101 ms. One report during the scan waited 4.1 s once for the write lock (limit 30 s, DATABASE "Wait time for the write lock"). A player reports again 10 s later, nothing is lost. **Consequence for D84:** A separate buffer for `UserItemState` is not needed. Test: `ScanWritersBenchmark.Full_scan_of_50000_files_with_10_playback_sessions` (`tools/bench.sh`).

## Spikes M3 (2026-11-22)

Before wave 0 of M3 (rule "research first"). Measured on a developer machine (macOS, 18 cores, NVMe), not on the reference hardware: the remux numbers there are preliminary values, the reference run in the container with 4 CPU/8 GB (M3 follow-up, 2026-11-23) is under "Throughput of direct play and 4K remux". Statements about third-party players are checked against the vendors' documentation and source code (as of 2026-11-22), the browser behavior additionally in our own test.

### Throughput of direct play and 4K remux

Script `tools/spikes/m3-throughput.sh`, synthetic source: HEVC Main10 3840x2160 with 80 Mbit/s (about a UHD Blu-ray remux), E-AC-3 5.1, MKV, 90 s, 880 MiB.

- **Direct play:** Kestrel (`Results.File(…, enableRangeProcessing: true)`, container with 2 CPUs) serves the file to 1/4/8 parallel clients at 2.0/4.6/5.3 GiB/s in total, behind Caddy 2.10 (1 CPU) at 3.3/3.8/5.7 GiB/s, behind nginx 1.29 with default buffering (1 CPU) at 1.7/1.7/2.0 GiB/s. The file was in the page cache. A stream of 80 Mbit/s needs 10 MB/s. Server and proxy are thus no bottleneck by orders of magnitude. What will limit are the media disk (an HDD delivers 150 to 250 MB/s sequentially, roughly 15 to 25 such streams without seeks) and the upload. **Consequence:** Direct play stays without a server-wide limit. nginx with default buffering was about half as fast as Caddy (cause not investigated). DEPLOYMENT "Remote access" therefore recommends `proxy_buffering off` for the media paths, as already for SSE.
- **Remux** (`-c copy` to HLS-fMP4, 6 s segments) with real-time throttle (`-readrate 1`, the way a playing client requests): 4/8/16 parallel sessions need 0.03/0.1/0.2 cores in total (0.008 to 0.013 cores per session) and write 39/78/155 MiB/s to `/transcode`, i.e. the bitrate of the source per session (~ 35 GB per hour at 80 Mbit/s). **Unthrottled** (start or seek without request pace) a single remux writes 2.3 GiB/s (243 times real time, into the page cache): the 90 s were done after 0.4 s, a two-hour movie would be on `/transcode` after about 30 s with 72 GB.
- **Reference run remux** (2026-11-23, `6acc24e`, `bench-results/2026-11-23-m3-throughput-4c8g.txt`): reference environment, container on a Docker host (x86_64) with `--cpus 4 --memory 8g --memory-swap 8g`, working folder on NVMe (ext4, Docker volume), image `mcr.microsoft.com/dotnet/sdk:10.0` with `tools/install-jellyfin-ffmpeg.sh` (jellyfin-ffmpeg 8.1.3), same script and same source. The header line of the script names 8 cores (the VM, `getconf` does not see the cgroup limit), so the percentages there refer to 8 instead of 4. Duration 11 min, most of it generating the source.
  - With real-time throttle: 4/8/16 sessions need 0.06/0.17/0.37 cores in total (0.016 to 0.023 cores per session, about twice as much as on the developer machine) and write 38.9/77.7/154.9 MiB/s, 1.0 times real time per session.
  - Unthrottled: 1/2/4/8 parallel remuxes write 1.2/1.9/2.1/1.6 GiB/s in total (127/99/55/21 times real time per session). A single unthrottled remux occupies a good core, from 4 parallel on the **whole CPU limit** of the container is used up (8 remuxes: 17.4 s CPU in 4.4 s = 4 cores). A two-hour movie would be on `/transcode` after about 60 s with 72 GB.
  - The consequences below apply unchanged. New is only one more reason for consequence 1: unthrottled remuxes take the CPU from a simultaneous transcode on 4 cores, so the throttle protects not only `/transcode`.
- **Assumption D30 confirmed:** Remux costs hardly any CPU, it needs no server-wide limit, `MaxStreams` per user suffices. **Not met by itself** is "the size limit protects `/transcode`": without throttle a remux fills the disk in seconds, with throttle `/transcode` grows per session with the bitrate. **Consequences for the contracts (wave 0):**
  1. Throttling ("more than N segments ahead of the playback point -> pause") applies to remux just like transcode, also directly after start and seek. The `TranscodeManager` treats both modes alike.
  2. It deletes segments **behind** the playback point continuously, not only at session end. A window backwards (proposal 2 min) covers short jumps back, a further jump back restarts like a seek. Per session `/transcode` thus occupies at most bitrate x (window ahead + window behind), at 80 Mbit/s with 2 + 2 min about 2.4 GB.
  3. The size limit (`Transcode:MaxSizeGb`, empty = 80 % of the file system) is now only the net. Once it is reached, a **new** remux or transcode gets 429 with its own code (proposal `playback.transcode_space`, not `playback.limit_reached`, because no user limit is to blame), running sessions stay.
  4. The write rate on `/transcode` is the sum of the bitrates (16 sessions with 80 Mbit/s ~ 160 MB/s, plus reading the same segments when serving). `/transcode` therefore belongs on an SSD, also for remux (DEPLOYMENT).

### Does the player see the HTTP status?

Test `tools/spikes/m3-player-status.mjs`: own server, scenarios 401/403/404/429/500/503 on a segment, the init segment, the manifest or in the middle of range playback; hls.js 1.7.4, Playwright with Google Chrome, Firefox and WebKit. For the apps from documentation and source code.

| Player | Status visible | Behavior on 4xx (default) |
|---|---|---|
| **hls.js** (the same in Chrome, Firefox and WebKit) | yes, `Hls.Events.ERROR` with `data.response.code` for manifest, level playlist, fragment and init segment, plus `data.networkDetails` | Manifest: fatal immediately. Fragment and init segment: 4 attempts (after 0, 1, 3, 7 s) with non-fatal `fragLoadError`, afterwards **no** fatal error, but a stall (`bufferStalledError`, non-fatal). The same for 401, 403, 404, 429 and 5xx. A one-time 429 is healed by the second attempt. According to the source code (`retryForHttpStatus`) 4xx would not be retried, measured it is retried (falling back to another variant, with only one variant the same) and never fatal. |
| **`<video>` progressive** | no: `MediaError` has only `code` and `message` (MDN), `message` is inconsistent (Firefox at start "401: Unauthorized", Chrome "Format error", WebKit empty) | Start with 401: code 4 everywhere. In the middle of playback: Chrome and Firefox code 2 after 3 requests. **WebKit reports no error** and keeps asking in a circle (around 12,500 requests in 12 s), the picture stands still. |
| **`<video>` with native HLS** (Chrome, WebKit) | no | Chrome: code 4 (`DEMUXER_ERROR_COULD_NOT_PARSE`). WebKit: on 401 code 3, on 429 **no error**, stall. |
| **AVPlayer** (iOS/tvOS) | according to the documentation in the error log (`AVPlayerItemErrorLogEvent.errorStatusCode`, notification `newErrorLogEntryNotification`). Apple does not say explicitly that the HTTP status is there | not evidenced, check with the Apple app (D158) |
| **ExoPlayer/Media3** | yes, `HttpDataSource.InvalidResponseCodeException.responseCode` as the cause of the `PlaybackException` (`ERROR_CODE_IO_BAD_HTTP_STATUS`), every attempt already via `onLoadError` | `DefaultLoadErrorHandlingPolicy` retries every status (interval up to 3 s), fatal after the 4th failure (~ 6 s). Falling back to another track only on 403/404/410/416/500/503 |

**Consequences for the flow after a playback error (ARCHITECTURE section 7, D35):**
1. **hls.js:** The WebUI reacts to the **first** `fragLoadError`/`levelLoadError`/`manifestLoadError` with `response.code` 401, 403, 404 or 429, not only to a fatal error (which never comes for segments): `hls.stopLoad()`, then `GET /sessions/{id}`. The load policies (`fragLoadPolicy`, `playlistLoadPolicy`) get a `shouldRetry` that does not retry 4xx (otherwise 3 pointless requests in 7 s). 5xx and network errors keep the default retry.
2. **Stall guard for every player:** Because WebKit (progressive and native HLS) reports no error at all on 401/429, a playback error is also: not paused, but `currentTime` has stood still for 10 s. Then the same flow (`GET /sessions/{id}`).
3. **Safari/iOS take hls.js instead of native HLS,** where `ManagedMediaSource` or `MediaSource` exists (iOS from 17.1), so that the status is visible. Native HLS only as a fallback without MSE, then only the guard applies.
4. **Server:** A rejected media request costs only the check in memory (`ISessionLiveness`), no DB access and no log per request (WebKit makes thousands per second). The server logs rejected media requests of a session at most once per minute.
5. **Apps (D158):** ExoPlayer gets its own `LoadErrorHandlingPolicy` that makes 401, 403 and 429 fatal immediately, AVPlayer observes the error log. Check both on real devices.

### Progress while paused and screen awake

From documentation and source code of the browsers (Chromium, Gecko, WebKit). Checked on a device so far is only Safari iOS (below "Device spike iOS"), the Android rows are not.

| Platform | Progress every 10 s, tab hidden, playing | ... hidden, paused | Background (mobile) | a playing `<video>` keeps the screen awake |
|---|---|---|---|---|
| Chrome desktop | ~10 s (audible, only 1 s grid) | first 5 min ~10 s, afterwards at most 1x/min (intensive wake up throttling, a paused video is not audible) | - | yes, if it is playing, the page is visible and it has video and audio or is more than 75 % visible, or in picture-in-picture |
| Firefox desktop | ~10 s (audible media = active) | ~10 s (at least 1 s, budget throttling at most 15 s delay) | - | yes, with video and audio, only in the foreground |
| Safari macOS | ~10 s (1 s grid) | 1 s grid, further throttling not evidenced | - | yes, with audio, not with `loop` |
| Chrome Android | ~10 s (audible is not frozen) | frozen 1 min after hiding, afterwards nothing | like hidden | yes, like desktop |
| Safari iOS | Video with audio is stopped in the background and on lock, then like paused (device). Play via lock screen or control center resumes it in the background, progress keeps coming about every 10 s (device) | in the foreground every 10 s, in the background, locked and when the screen goes off nothing comes any more (device, also as a web app) | stopped, resumable like on the left | yes, in native fullscreen also **while paused**, inline only while playing, inline paused it goes off after the auto-lock (device), not with `loop` |
| Firefox Android | not evidenced | inactive tabs at most every 15 min | like hidden | yes, with video and audio, only in the foreground |

`navigator.wakeLock` exists only in a secure context (specification `[SecureContext]`, MDN).

**Consequences:**
1. **Assumption ARCHITECTURE section 8 confirmed:** A playing `<video>` with audio keeps the screen awake everywhere, also without a secure context. Conditions for the player: no `loop`, audio not muted, video visible. While paused nothing keeps the screen awake, that is intended. The WebUI therefore does not use `navigator.wakeLock` at all, not even in a secure context.
2. **Progress pace fits D30:** Desktop hidden and paused reports at least 1x/min, so within `Playback:ActiveStreamSeconds` (120), the pause stays active until `Playback:PausedActiveMinutes`. Mobile in the background (Chrome Android after 1 min, Firefox Android, iOS) no progress comes any more, the session becomes dormant after 120 s, as already planned for apps in the background. No web worker and no other trick against freezing.
3. **Additional reports besides the pace:** The WebUI sends progress also on `visibilitychange` to `hidden`, on `pagehide` (`fetch` with `keepalive: true`) and when becoming visible again. This way position and start of the pause are in the DB before freezing, and a dormant session becomes active again immediately.
4. **Open, by hand on devices:** Chrome Android with playing video in the background, Firefox Android. A different result changes only the table, not the contract (dormant after 120 s is the unfavorable case, and that is provided for).

### Device spike iOS (2026-11-24)

iPhone 16 Pro Max, Safari (iOS version not noted), WebUI via `http://<LAN-IP>:8420` without a secure context (D36), server with SQLite, test media via lavfi (1280x720, 10 min: H.264/AAC in MP4 and MKV, MPEG-4 Part 2 in MKV, plus HEVC/AAC in MP4 with `hvc1`, 3 min). Evaluated via `PlaybackSession.Decision` and the request log. Android devices were not available.

- **Signing in without a secure context:** works (D36, Web Locks fallback).
- **Modes:** H.264/MP4 -> direct play, HEVC/MP4 -> direct play (Safari reports HEVC in the device profile, `/files` with 206), H.264/MKV -> remux (`container_unsupported`), MPEG-4/MKV -> transcode (`container_unsupported`, `video_codec_unsupported`). Picture, audio, seeks and fullscreen fine in all four cases.
- **hls.js on iOS:** Remux and transcode ran via hls.js with MSE (`hls-*.js` loaded, segments individually), not via native HLS. Consequence 3 from "Does the player see the HTTP status?" thus applies on the device.
- **Throttle:** Remux delivered four segments every 24 s after the initial burst (6 s per segment), i.e. real time, as provided for in consequence 1 of the throughput spikes.
- **Screen:** In fullscreen (native player of `<video controls playsInline>`) the screen stays on **even while paused**, unlike the assumption "while paused nothing keeps it awake". Nothing follows for the server (no progress difference). Inline not checked.
- **Background, playing:** iOS stops the video on switching to the background. Play on the lock screen or in the control center resumes it in the background. Round 2: progress keeps coming about every 10 s (2 min locked, direct play as a web app), the session stays active, and the position is correct after unlocking. Consequence 4 ("changes only the table") thus applies here too.
- **Pause:** In the foreground progress paused comes exactly every 10 s (round 1, 6 min). Round 2 with a time log: paused in the background (Safari and web app) and locked nothing comes any more (gaps of 208 s and 176 s), likewise as soon as the screen goes off inline paused after the auto-lock (34 s). The session then becomes dormant after `Playback:ActiveStreamSeconds`, as provided for in consequence 2. On returning a report comes immediately (consequence 3), playback continues with the same session.
- **Screen inline:** While playing it stays on beyond the auto-lock time, paused it goes off after the auto-lock.
- **Resuming:** Back from the background and as a web app from the home screen (without manifest, starts without the Safari bar) playback continues cleanly (`GET /sessions/{id}`, same session).
- **Side finding, fixed:** When scrubbing, hls.js aborts waiting and running segment requests. The request log wrote every abort as an error with 500 (26 in two minutes, most from waiting in the `TranscodeManager`). Since 2026-11-24 `RequestLogging.IgnoreClientAbortAsync` catches the abort by the client: 499 at information level as long as the response has not begun (`RequestLoggingTests`).
- **Evaluation round 2:** Phases assigned via the gaps in the progress pace and the sessions in the DB (one session in Safari, one as a web app, both direct play). The cases "locked paused" and "playing after play on the lock screen" ran one after the other in the same lock phase.
- **Wish (open):** Playback should keep running on lock or in the background without play on the lock screen. iOS itself stops that (video element in the background). Whether picture-in-picture on leaving the page or an audio-only continuation change that in Safari is not checked (WORKLOG).

## Live TV sessions (M6 wave 0, D135, D136)

Session model for Live TV, binding details in [LIVE_TV.md](LIVE_TV.md) "Sessions and history (S5)" and "Contracts for wave 0".

- **Columns (`AddLiveTv`):** `PlaybackSession.ChannelId?` (FK `SET NULL`), `ViewerId?` (live HLS viewer of the `l1` token, survives a restart), `Role` = `Normal` (existing rows), `Live` (live HLS viewer, advanced per program boundary) or `Preloaded` (next program of client stitching), `Mode=Live`, `EndReason=Advanced` (ended at a program boundary, the next session opens in the same transaction).
- **One open session per device stays (D30):** `IX_PlaybackSession_OpenPerDevice` is unique on `DeviceId` where `EndedAt IS NULL AND Role <> 'Preloaded'`; `IX_PlaybackSession_PreloadPerDevice` allows at most one open `Preloaded` session per device. A normal `decide` (and `PlaybackSessionStore.StartAsync`) still ends every open session of the device, the preloaded one included, with `Replaced` (`LiveTvSessionIndexTests`).
- **Limits by role:** `SessionSlot` carries the role (filled by `SessionRegistry`), `SessionRules.Allows(candidate, others, limits, serverMax)` takes the candidate slot. A `Preloaded` session counts against no limit and is never refused; a `Live` session of a shared-stream viewer (`Mode = Live`) counts against `MaxStreams` only (the shared channel run counts separately in `m6-livehls`); a timeshift stream is the viewer's `Live` session with `Mode = Transcode` and also counts against `MaxTranscodes` and `ServerMaxTranscodes` (transcodes are counted by `Mode == Transcode` for every slot that is not `Preloaded`). In exhaustive switches over `PlaybackMode`, `Live` behaves like `Remux`.
- **Hard deletion:** an open session with `ChannelId` does not refuse an item purge or the route check of `DELETE /libraries/{id}`; the participant `streaming` revokes and deletes it like any session. Sessions without `ChannelId` still refuse with 409 `item.in_use`.
- **Transitions (wave 0d, `ISessionTransitions`, details LIVE_TV "Wave 0d additions"):** a preload is promoted by its first progress report (before the report applies) or when the current session ends `Stopped` by its own user or `Timeout`; the current session then ends `Advanced`. A promotion is never refused by a limit: the promoted session takes the current session's `LastStreamedAt` when that one was dormant; without an open current session `CanActivate` decides and a refused promotion lands dormant (`blockedBy=limit`). An admin stop of the current session ends the preload `Stopped`; `Replaced`, `Revoked` and `Advanced` never promote. A preload strictly older than `LiveTv:PreloadTimeoutSeconds` ends `Timeout` with `EndedAt = LastStreamedAt` (timer round or next liveness check). Re-deciding a session keeps its role. A live mode change to `Transcode` checks `MaxTranscodes` and `ServerMaxTranscodes` (429), back to `Live` always passes. Each held run slot counts as one server transcode.
- **Later waves:** `decide` with `channelId`/`preloadFor` and error 409 `playback.preload_invalid` (`PlaybackErrors.PreloadInvalid`, text in `player.json` since wave 0) are implemented by `m6-stitch` (`IPreloadSessions`, next bullet), live sessions and the `l1` token by `m6-livehls` (`ILiveSessions`, "Live sessions" below); both build on `ISessionTransitions` (wave 0d), never editing `SessionRegistry` or `PlaybackSessionStore`. A channel session that ends `Revoked` makes the live player ask `now` again, never the sign-in view.
- **Client stitching (`m6-stitch`):** each program is a normal session opened by `decide` with `channelId` (`Normal`, `ChannelId` set, replacing the device's open sessions); the next one opens with `preloadFor` as `Preloaded` and is promoted by its first progress report. Channel track rules: the channel's `AudioLanguage` (default flag first, then index; else the source default audio) and `SubtitleRule`/`SubtitleLanguage` decide unless the request names a track; the user's playback prefs, show preferences and UI language never decide a channel track, and nothing is written to `UserShowPrefs`. A tune-in past the watched threshold writes no `PlayEvent`. Details: [LIVE_TV.md](LIVE_TV.md) "Wave 2: client stitching (`m6-stitch`)".
- **Live sessions (`m6-livehls`, implemented 2026-12-03, details LIVE_TV "Decision: live HLS viewer" and "Live HLS (`m6-livehls`)"):** `ILiveSessions` (`Streaming/LiveTv/Runs/Viewers/LiveSessions`) opens a viewer's `Live` session with `Mode = Live`, `ChannelId` and `ViewerId` for the item of its program and advances it at each program boundary a requested segment passes (`Advanced`, next session in the same transaction). `PositionTicks` is always an item position (`InPoint` + offset into the program), so the start-past-threshold rule applies per item. A timeshift switches the mode to `Transcode` (or opens a session for the last content program) and counts as a transcode; "Back to live" switches back to `Live`. `MediaSessionFilter` accepts the `l1` viewer token (route value `lt`): MAC for the viewer's user, route channel equal to the viewer's, liveness of the open session as for `s1`, then the register's `Touch` and the run's activity `Touch`. Restart rule: the startup step `live-sessions` (before `sessions`) ends every open `Live` session `Timeout` with `EndedAt` = now, so no live session survives a restart and the player re-plays once.

## Trickplay (D126)

Preview images for the tiles (slideshow on hover), not for the timeline of the player: job `trickplay` takes, per movie and episode, from the first existing file of the best version (like the default choice when playing) 10 images at 5 %, 15 %, ..., 95 % of the runtime, 480 px wide, JPEG (`-q:v 5`), one FFmpeg per image with `-ss` before `-i`, one thread and low priority. Stored at `{Paths:Cache}/trickplay/{mediaVersionId}/{n}.jpg`, state on the version (`TrickplayCount`, `TrickplaySource`). Without a runtime or failed, `0` stays remembered, new only on a changed file, emptied cache or `POST /libraries/{id}/trickplay`. Served via `GET /items/{id}/previews` (signed URLs, image window) and `GET /items/{id}/previews/{n}?st=`. A timeline preview (BIF/sprites with many images) stays open.

## Later

Trickplay for the timeline (BIF/sprites via background job), intro and credits detection (audio fingerprint across the episodes of a season), download for apps (offline copy, if needed transcoded in advance), Chromecast/AirPlay, SyncPlay (watching together).
