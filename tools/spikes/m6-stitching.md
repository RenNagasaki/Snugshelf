# Spike M6 S2: client stitching

- Date: 2026-12-01
- Machine: Apple M5 Pro, 18 cores (cap 14), 48 GB, macOS 27.2.1 (Darwin 27.2.0, arm64)
- FFmpeg: 9.0.2 from `PATH` (Homebrew; no jellyfin-ffmpeg on this machine). The server only remuxes (stream copy),
  so the FFmpeg build does not affect the numbers.
- Browsers: Playwright 1.65.1, bundled Chromium 159.0.8154.6 and WebKit 27.2 (headless); hls.js 1.7.4
- Server: .NET SDK 10.0.403, Debug build of `Snugshelf.Server`, SQLite, everything on localhost
- Script: [`m6-stitching.mjs`](m6-stitching.mjs) (setup and run commands in its header; full run 4400 s, no failed run)

## Method

The script starts a real server the way `web/e2e/serve.mjs` does (SQLite, temp data folder, free port, raised rate
limits), runs the setup, signs in twice (two devices of the same admin) and scans a movie library with generated
media: two 90 s MP4 (H.264 High/AAC, `+faststart`, decided as direct play), two 90 s MKV with the same tracks (decided
as remux) and three 5 s MP4 fillers (direct play). All video is `testsrc2` 1280x720 at 25 fps (one frame = 40 ms) with
a keyframe every 2 s, silent AAC stereo. The test page is not the WebUI: Playwright fulfills it on the server origin,
it calls the real API (`POST /playback/decide` with an H.264/AAC device profile, `GET /sessions/{id}`) with the
device's bearer token, plays direct play through `<video src>` and remux through hls.js with the WebUI's config
(`startPosition` plus the "no retry on 4xx" rule of `web/src/player/hls.ts`). Each loaded item gets its own `<video>`,
all muted; the current one is stacked on top.

- **Chain:** `decide` for item 1 at an offset, play, at the end either (a) `decide` item 2 and load and play it, or
  (b) preload: when 10 s remain, `decide` item 2, load it into a second `<video>` (direct play) or a second hls.js
  instance (remux), paused at its start, wait for `canplay`; on `ended` bring it to the front and `play()`.
- **Gap:** from the `ended` event (or the out-point pause) of item 1 to the first `playing` of item 2 (the criterion's
  metric). Two more metrics, because a preloaded element fires `playing` at once: the first newly presented frame
  (`requestVideoFrameCallback`, `expectedDisplayTime`) and the first change of `currentTime` (polled per animation
  frame). Item 1 is started 11 s before its end; item 2 plays 2 s.
- **Tune-in:** `decide` at offset 0, 17 or 61 s with `positionTicks`, start there, compare the shown position with the
  offset (planned position = offset) and with the wall-clock schedule (offset + time since the `decide` request).
- **Mid-roll:** item 1 plays from 9.3 s to the out-point 13.3 s (between keyframes 12 and 14 s and between two
  frames), stopped either by `timeupdate` (pause once `currentTime >= out`) or by an rVFC timer (from the presented
  frame's `mediaTime`, wait the remaining media time, then pause); then filler 1; then item 1 again with
  `decide` at the in-point 13.3 s. Overlap = end of the last presented frame before the cut minus the first frame
  presented after `play()` of the resumed item (+ repeated, - skipped); also by `currentTime` (paused position minus
  resume position).
- **Sessions:** the same chain direct play -> direct play and remux -> remux with `decide` for item 2 at 10 s and at
  45 s before the end on the same device, at 45 s on the second device, and "delayed" (same device, only once item 1
  is buffered to its end, at the latest 2 s before it); item 1 starts 50 s before its end. Recorded: the state of item 1's
  session right after the second `decide`, how far item 1 was buffered, whether it played to its end.

Medians of 5 runs per case (sessions: 3 runs per variant, all values listed). Ranges in brackets are min..max.

## Raw values: gap per transition (ms, median of 5)

| Transition | Browser | No preload: `playing` | No preload: first frame / first `currentTime` advance | Preload: `playing` | Preload: first frame / first `currentTime` advance |
|---|---|---|---|---|---|
| direct play -> direct play | Chromium | 22 (21..27) | 20 / 34 | 1 (0..1) | 82 / 0 |
| remux -> remux | Chromium | 163 (160..310) | 158 / 172 | 1 (1..1) | 151 / 0 |
| direct play -> remux | Chromium | 175 (172..181) | 170 / 183 | 0 (0..1) | 150 / 1 |
| remux -> direct play | Chromium | 22 (18..24) | 19 / 26 | 1 (1..1) | 82 / 0 |
| direct play -> direct play | WebKit | 97 (86..99) | 99 / 112 | 1 (0..1) | 50 / 17 |
| remux -> remux | WebKit | 1210 (186..1224) | not measured (rVFC silent) / 1347 | 1 (1..2) | not measured (rVFC silent) / 201 |
| direct play -> remux | WebKit | 203 (193..217) | not measured (rVFC silent) / 321 | 3 (2..4) | not measured (rVFC silent) / 126 |
| remux -> direct play | WebKit | 102 (87..113) | 104 / 116 | 3 (0..5) | 56 / 25 |

No item 1 ended early in these 80 runs (all reached `ended` at their duration, no errors), although with preloading
the second `decide` ran on the same device and ended item 1's session (`ended/replaced` in every run).

"rVFC silent": WebKit 27.2 never called `requestVideoFrameCallback` for a `<video>` fed by MSE (hls.js) in the tune-in
and gap runs, and only sporadically in the mid-roll runs; it works for `<video src>`. WebKit numbers for remux use the
`currentTime` advance.

## Raw values: filler chain

Item A (direct play, last 11 s) -> filler 1 -> filler 2 -> filler 3 (5 s each, direct play) -> item C (remux).
With preloading the next item is decided and loaded as soon as fewer than 10 s remain, so for 5 s fillers right after
the previous swap.

| Browser | Preload | A->F1 | F1->F2 | F2->F3 | F3->C | Sum of 4 gaps | Fillers cut short | Next item ready before the current ended |
|---|---|---|---|---|---|---|---|---|
| Chromium | no | 22 | 24 | 21 | 175 | 240 (236..246) | 0/15 | - |
| Chromium | yes | 1 | 1 | 0 | 1 | 2 (2..2) | 0/15 | 4950 ms (4784..9963) |
| WebKit | no | 80 | 76 | 78 | 207 | 407 (382..481) | 0/15 | - |
| WebKit | yes | 6 | 5 | 5 | 8 | 24 (19..28) | 0/15 | 4868 ms (4731..9918) |

(gaps in ms to `playing`, median of 5 per boundary.) A 5 s filler is shorter than the 10 s preload lead; that is not a
problem: the decide-load-buffer of the next 5 s filler took about 50 to 250 ms and was done ~4.9 s before the
current filler ended. Each filler `decide` replaced the previous filler's session on the same device without
cutting any filler short.

## Raw values: tune-in, planned versus real position

Planned position = the requested offset. Real = position at `playing` and the first presented frame (rVFC
`mediaTime`; a frame at 25 fps covers 40 ms). "Behind schedule" = (offset + time from the `decide` request to that
frame) minus the frame's media time, i.e. how far the picture is behind a wall-clock schedule that started the item
at the moment of the request.

| Mode | Browser | Offset s | `decide` -> `playing` ms | Position at `playing` s | First frame s (minus offset) | Behind schedule s | `decide` -> first `currentTime` advance ms |
|---|---|---|---|---|---|---|---|
| direct play | Chromium | 0 | 22 (20..895) | 0.000 | 0.000 (0.000) | 0.018 (0.017..0.891) | 31 |
| direct play | Chromium | 17 | 39 (38..40) | 17.000 | 17.040 (+0.040) | 0.082 (0.076..0.088) | 51 |
| direct play | Chromium | 61 | 40 (36..41) | 61.000 | 61.040 (+0.040) | 0.081 (0.076..0.089) | 50 |
| remux | Chromium | 0 | 173 (172..307) | 0.000 | 0.080 (+0.080) | 0.088 (0.086..0.222) | 185 |
| remux | Chromium | 17 | 188 (186..189) | 17.000 | 16.960 (-0.040) | 0.228 (0.226..0.229) | 166 |
| remux | Chromium | 61 | 188 (187..189) | 61.000 | 60.960 (-0.040) | 0.228 (0.227..0.229) | 163 |
| direct play | WebKit | 0 | 97 (81..1033) | 0.000 | 0.000 (0.000) | 0.098 (0.082..1.033) | 112 |
| direct play | WebKit | 17 | 94 (94..100) | 17.000 | 17.000 (0.000) | 0.101 (0.100..0.107) | 109 |
| direct play | WebKit | 61 | 94 (65..109) | 61.000 | 61.000 (0.000) | 0.099 (0.071..0.114) | 113 |
| remux | WebKit | 0 | 193 (162..196) | 0.000 | not measured (rVFC silent) | ~0.32 (from `currentTime` advance) | 316 |
| remux | WebKit | 17 | 194 (187..213) | 17.000 | not measured (rVFC silent) | ~0.18 (from `currentTime` advance) | 179 |
| remux | WebKit | 61 | 192 (185..199) | 61.000 | not measured (rVFC silent) | ~0.18 (from `currentTime` advance) | 175 |

The single slow first run per browser (895 ms, 1033 ms) is the first `decide` and file open after the server and the
browser started (cold).

## Raw values: mid-roll out-point and in-point (seconds, median of 5)

Out-point = in-point = 13.3 s; keyframes at 12 and 14 s.

| Mode | Browser | Stop by | Paused at (`currentTime`) | Last presented frame | Resumed: position at `playing` | Resumed: first new frame | Overlap by frames (+ repeat, - skip) | Overlap by `currentTime` | Gap out-point -> filler ms | Gap filler -> resume ms |
|---|---|---|---|---|---|---|---|---|---|---|
| direct play | Chromium | `timeupdate` | 13.507 (13.503..13.510) | 13.480 | 13.300 | 13.320 | +0.200 (0.200..0.240) | +0.207 | 174 | 43 |
| direct play | Chromium | rVFC timer | 13.292 (13.285..13.321) | 13.280 | 13.300 | 13.320 | 0.000 (0.000..0.040) | -0.008 (-0.016..0.020) | 172 | 43 |
| remux | Chromium | `timeupdate` | 13.507 (13.493..13.508) | 13.480 | 13.300 | 13.280 | +0.240 | +0.207 | 174 | 201 |
| remux | Chromium | rVFC timer | 13.314 (13.306..13.317) | 13.280 | 13.300 | 13.280 | +0.040 (0.040..0.080) | +0.014 | 174 | 201 |
| direct play | WebKit | `timeupdate` | 13.546 (13.303..13.550) | 13.520 | 13.300 | 13.300 | +0.260 (0.020..0.260) | +0.246 | 222 | 92 |
| direct play | WebKit | rVFC timer | 13.079 (13.068..13.301) | 13.280 (stale) | 13.300 | 13.300 | +0.020 | -0.221 (-0.232..0.001) | 220 | 88 |
| remux | WebKit | `timeupdate` | 13.389 (13.341..13.407) | 13.360 | 13.300 | not measured (rVFC silent) | not measured | +0.089 (0.041..0.107) | 227 | 210 |
| remux | WebKit | rVFC timer | 12.763 (12.760..12.775) | 12.800 (sporadic) | 13.300 | not measured (rVFC silent) | not measured | -0.537 (-0.540..-0.525) | 215 | 212 |

## Raw values: preloading under one open session per device

`decide` for item 2 while item 1 still plays (3 runs per row, identical outcome in every run unless listed).

| Transition | Browser | Variant | Remain at `decide` s | Item 1 buffered ahead s | Item 1 session after `decide` | Item 1 end | Item 1 errors |
|---|---|---|---|---|---|---|---|
| direct play -> direct play | Chromium | same device, lead 10 s | 10.0 | 10.0 | ended/replaced | `ended` at 90.0 of 90.0 | none |
| direct play -> direct play | Chromium | same device, lead 45 s | 45.0 | 14.4 | ended/replaced | `ended` at 90.0 of 90.0 | none |
| direct play -> direct play | Chromium | second device, lead 45 s | 45.0 | 14.4 | active | `ended` at 90.0 of 90.0 | none |
| direct play -> direct play | Chromium | same device, delayed | 17.5 (buffered to end) | 17.5 | ended/replaced | `ended` at 90.0 of 90.0 | none |
| remux -> remux | Chromium | same device, lead 10 s | 10.0 | 10.0 | ended/replaced | `ended` at 90.1 of 90.1 | none |
| remux -> remux | Chromium | same device, lead 45 s | 45.0 | 26.9..27.0 | ended/replaced | **fatal `fragLoadError` at 72.0 of 90.0** | `fragLoadError` 404, then 401 (x5), `bufferStalledError`, `fragLoadError` 401 fatal |
| remux -> remux | Chromium | second device, lead 45 s | 45.0 | 27.0 | active | `ended` at 90.1 of 90.1 | none |
| remux -> remux | Chromium | same device, delayed | 37.7 (buffered to end) | 37.7 | ended/replaced | `ended` at 90.1 of 90.1 | none |
| direct play -> direct play | WebKit | same device, lead 10 s | 10.0 | 10.0 | ended/replaced | `ended` at 90.0 of 90.0 | none |
| direct play -> direct play | WebKit | same device, lead 45 s | 45.0 | 45.0 | ended/replaced | `ended` at 90.0 of 90.0 | none |
| direct play -> direct play | WebKit | second device, lead 45 s | 45.0 | 45.0 | active | `ended` at 90.0 of 90.0 | none |
| direct play -> direct play | WebKit | same device, delayed | 50.0 (buffered to end) | 50.0 | ended/replaced | `ended` at 90.0 of 90.0 | none |
| remux -> remux | WebKit | same device, lead 10 s | 8.5 | 8.5 | ended/replaced | `ended` at 90.1 of 90.1 | none |
| remux -> remux | WebKit | same device, lead 45 s | 45.0 | 27.0 | ended/replaced | **fatal `fragLoadError` at 72.0 of 90.0** | same sequence as Chromium |
| remux -> remux | WebKit | second device, lead 45 s | 44.9..45.0 | 26.9..27.0 | active | `ended` at 90.1 of 90.1 | none |
| remux -> remux | WebKit | same device, delayed | 37.8 (buffered to end) | 37.8 | ended/replaced | `ended` at 90.1 of 90.1 | none |

Gaps in these runs (to `playing` / to the first `currentTime` advance, ms): Chromium 0..1 / 0..31, WebKit 1..22 /
31..198, in line with the preloaded gaps above; the run cut short at 72 s switched to the preloaded item at once.
"Remain 8.5" in WebKit remux: the lead check fired late because hls.js had not started yet when 10 s remained.

## Conclusions

1. **Gap without preloading** (decide-load-play after `ended`): direct play 22 ms in Chromium and ~100 ms in WebKit;
   remux 160 to 175 ms in Chromium and 200 ms (from direct play) to 1.2 s (remux -> remux) in WebKit, the decide plus
   the FFmpeg start plus hls.js manifest, init and first segment. Visible as a black or frozen picture between items;
   a filler chain without preloading adds it per boundary (240 ms over 4 boundaries in Chromium, 407 ms in WebKit).
2. **With preloading** the switch fires `playing` within 0 to 5 ms in both browsers for every transition, and the
   filler chain is seamless (2 ms total in Chromium, 24 ms in WebKit). The first new frame still takes 50 to 150 ms
   after the swap (Chromium 82 ms direct play, ~150 ms remux; WebKit 50 ms direct play, ~125 to 200 ms remux by
   `currentTime`), but the preloaded element already shows the item's first frame, so the viewer sees a hold of one
   picture, not a black gap. Preloading is the default for client stitching; a 10 s lead is enough for every case
   here (preload ready ~5 s or more before the switch, also for 5 s fillers, which are fully buffered at once).
3. **Planned versus real position after a tune-in:** the shown position equals the requested offset within one frame
   in both modes and browsers (direct play exact; remux -40 ms in Chromium: hls.js shows the frame before the
   offset). Against a wall-clock schedule the picture is behind by the start latency: ~0.08 to 0.10 s for direct
   play, ~0.18 to 0.32 s for remux (first cold run ~0.9 to 1.0 s). A client that adds its measured start latency
   (or a fixed 0.25 s) to the offset lands within one frame to ~0.1 s of the schedule; the M6 "tune-in within 1 s"
   criterion holds for client stitching even without that correction.
4. **Out-point not on a keyframe:** the in-point is frame-accurate in both modes (direct play seeks to 13.300,
   remux via hls.js `startPosition` inside the 12 to 18 s segment shows the frame containing 13.3), so what repeats or
   is skipped comes from the stop:
   - `timeupdate` fires only every ~250 ms: the stop overshoots by 0.2 to 0.26 s (Chromium and WebKit direct play)
     or ~0.09 s (WebKit remux), and that part repeats after the resume (+0.20 to +0.26 s of content shown twice).
   - The rVFC timer is frame-accurate in Chromium: 0 to 1 frame (direct play) and 1 to 2 frames (remux) repeat.
   - In WebKit the rVFC timer is unusable: for MSE it does not fire (or only sporadically, with stale `mediaTime`),
     for direct play the stale metadata made it pause early, so 0.22 s (direct play) and 0.54 s (remux) were skipped.
   - Proposal for the player (not measured): stop with rVFC where it reports frames for that element, otherwise with
     a timer from `currentTime` armed at the last `timeupdate` before the out-point (remaining / `playbackRate`),
     and treat a repeat of up to one `timeupdate` interval (~0.25 s) as acceptable for WebKit with MSE.
   - The out-point -> filler gap is the normal no-preload gap (~170 to 220 ms here because the filler was not
     preloaded); with preloading it would be the preloaded gap.
5. **Preloading versus one open session per device (D30):** a `decide` for item 2 on the same device ends item 1's
   session at once with `Replaced` (every run). Whether item 1 survives depends only on what it already has:
   - Remux: hls.js keeps ~27 s buffered ahead (default `maxBufferLength` 30 s). A lead up to that is safe; with a
     45 s lead item 1 died at 72 s of 90 s in both browsers (one segment 404, presumably because the remux folder of the
     replaced session was removed, then 401 from the ended session, fatal). So the 10 s lead used above works today only because the remaining
     segments are already loaded; a seek, a smaller buffer, a slow server or a transcode that is not ahead yet breaks
     it.
   - Direct play: item 1 always played to its end, even when Chromium had only 14.4 s buffered at the replace. The
     open-ended range response started before the replace keeps streaming, because `MediaSessionFilter` checks the
     session only when a request starts (inference from the code, not traced). Any new range request after the
     replace (seek, reconnect, browser cache eviction) would get 401.
   - **Second device id:** item 1's session stays `active`, nothing breaks, gap as above. Cost: a second login per
     player (a fake device), and during the overlap two open sessions count against `MaxStreams` (and
     `MaxTranscodes` for a transcode) of the user, so a user at the limit cannot preload.
   - **Delayed decide** (same device, only when item 1 is buffered to its end): safe in every run (decide at 37.7 s
     before the end for remux, 17.5 s/50 s for direct play), but it depends on the browser's buffer policy and on the
     server having produced the rest; with a long item in remux/transcode it degrades to "decide in the last ~30 s",
     still enough for a 10 s preload lead.
6. **What the API would need (described, not implemented):** a way to open the next item's session without ending
   the current one, for example `decide` with `preloadFor: <current sessionId>` (or `queue: true`) that creates a
   session in a "preloaded" role for the same device: it may serve media at once, does not end the current session,
   and does not count against `MaxStreams`/`MaxTranscodes` until the current one ends or the new one reports its
   first progress; then the server ends the current one with a new reason (for example `Advanced`) instead of
   `Replaced`. That needs the partial unique index `IX_PlaybackSession_OpenPerDevice` to allow one open session plus
   one preloaded session per device (role column in the index), a rule that a third `decide` replaces the preloaded
   one, and a timeout for a preloaded session that never starts. Alternatives for T5 to weigh: one channel-level
   session per viewer that switches its item server-side (progress attributed per item), or allowing two open
   sessions per device only for channel playback.

## Not measured

- First presented frame for MSE (hls.js) playback in WebKit: `requestVideoFrameCallback` does not report frames there;
  the `currentTime` advance is given instead.
- Frame-exact overlap for WebKit remux mid-roll: same reason; given by `currentTime` only.
- Transcode mode: not part of S2 (the session collision would be worse, since the server produces segments only
  `SegmentsAhead` ahead).
- Safari itself (native HLS without MSE is not the WebUI path on macOS; WebKit here is Playwright WebKit with hls.js).
- The `currentTime`-timer stop proposed in conclusion 4.
- Linux: not run. The script has no platform branch (cores from `os.cpus()`), but it is untested on Linux.
