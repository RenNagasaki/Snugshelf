# Live TV (M6)

Simulated 24/7 channels built from movies, series, seasons, episodes and playlists, with fillers (ads, idents)
between and inside items. Something only plays while somebody watches. This document holds the spike results
(plan `2026-12-01-m6-spikes`, 2026-12-01), the session and history model, and the contracts that wave 0 implements.
Product decisions: D135 in [../OPEN_QUESTIONS.md](../OPEN_QUESTIONS.md); milestone and waves: ROADMAP M6.

## Overview (D135 in short)

- **Permission:** a server setting decides whether only admins or also users with `User.CanCreateChannels` may
  create channels. The creator chooses the visibility: private, all users, or selected users.
- **Rating:** a channel carries the highest age rating of everything it can play, clips included. A viewer who may
  not see it gets 404 everywhere. Every viewer sees the same program.
- **Schedule:** ErsatzTV-style semantics. Blocks per weekday and time of day hold ordered entries. Each entry has a
  source, an order and a play mode. Positions per source persist across rounds. Round start times are optional.
  The schedule is deterministic for a channel seed.
- **Fillers:** come from the new library type `clips` (since D159 part of the first-party addon `snugshelf.video`;
  Live TV asks the capability "filler-capable kinds", and while that addon is disabled channels run without fillers
  with an admin notice, [ADDONS.md](ADDONS.md) section 9.2; as built, D168: the clip filter takes only filler-capable
  kinds of library types registered at this start, and the start step `livetv-fillers` (slot 12) raises
  `livetv.fillers_unavailable` with the channel id as scope for each channel whose every filler preset draws from a
  library of an unregistered type or names only a clip tag while no registered type has a filler-capable kind). The guide, the channel list and the editors for channel
  owners are server-driven views ([VIEWS.md](VIEWS.md) section 8.2). Filler roles are pre-, mid- and post-roll, tail padding,
  fallback and channel ident. A channel can also have a logo overlay.
- **Playback:** two modes, chosen per server default and overridable per channel. Client stitching plays normal
  sessions one after another. Live HLS is one shared FFmpeg stream per channel and profile.
- **History:** watching counts like normal playback; clips never write history.
- **Extras:** EPG grid, channel switching in the player (no now/next overlay since D142, the programs list shows the schedule), and M3U/XMLTV once the M5 API keys exist.

## Glossary (binding from wave 0 on)

| Term | Meaning |
|---|---|
| Channel | A named, numbered schedule with visibility, seed, time zone, playback mode and output rules. |
| Schedule | The editable definition of a channel: its blocks, the entries in each block, and the channel's filler assignments. |
| Block | A time window on chosen weekdays, in the channel time zone, holding ordered entries. |
| Entry | One line of a block: source, order, play mode, optional fixed start and custom title. Fillers attach per channel or block (`ChannelFiller`). |
| Source | What an entry draws items from: a movie, episode, season, series or playlist. |
| Source position | The persisted state of an entry: round, index and round seed. |
| Program | One materialized row of the channel timeline: an item with an in-point and an out-point, a role, a start and an end in UTC. |
| Content program | A program with role `Content`, cut from an item of a source. |
| Filler role | Why a filler program is there: `PreRoll`, `MidRoll`, `PostRoll`, `Tail`, `Fallback` or `Ident`. |
| Clip item | An item of kind `Clip` from a `clips` library. Clips are the only items a filler program plays. |
| Filler preset | A reusable rule that picks clips (by tag or library) for one filler role. |
| Horizon | How far ahead programs are materialized (`LiveTv:HorizonHours`). |
| Epoch | A fixed UTC instant per channel. Media sequence numbers and program times count from it. |
| Live HLS | Playback mode: the server stitches programs into one shared fMP4 HLS live stream per channel and profile. |
| Client stitching | Playback mode: the client asks `now`, then plays each program as a normal playback session, preloading the next one. |
| Channel run | The FFmpeg pipeline that produces one channel's live HLS stream for one profile. |
| Timeshift stream | A per-viewer live HLS stream that resumes a long pause from the paused position. |
| Timeshift (client stitching) | Playing behind the planned position through normal sessions (wave 0e). |
| Shift stream | The per-viewer live HLS transcode of a timeshift (wave 0e). |
| Planned position | The schedule position at wall time t: the program and its offset at t. |

## Spikes M6

Each spike has a script and a result file in `tools/spikes/`. Each result file starts with the machine and the
tool versions. Two machines took part:

- Developer machine: an 18-core arm64 laptop running macOS 27.2.1 with Homebrew FFmpeg 9.0.2, Playwright 1.65.1,
  Chromium 159 and WebKit 27.2.
- Linux container on the reference Docker host: 4 CPUs and 8 GB, jellyfin-ffmpeg 8.1.3, Playwright 1.65.1 image.

### Shared live HLS (S1)

Script `tools/spikes/m6-livehls.mjs`, results `tools/spikes/m6-livehls.md`.

**Method:** a Node spike server plays a channel of 11 programs.
- Sources:
  - frame rates 23.976, 25 and 29.97; 720p, 1080p and one anamorphic source
  - audio stereo, 5.1, 44.1 kHz and none; MKV and MP4
  - one real-content clip (pinned URL and SHA-256)
  - one HEVC 10-bit HDR source
- Encoding: one FFmpeg per program into one fMP4 profile, H.264/AAC stereo at a fixed size and frame rate, paced
  to the wall clock.
- Playlist: a sliding window of 6 segments of 6 s with `EXT-X-PROGRAM-DATE-TIME`.
- Two variants: (a) a continuous timeline with one `init.mp4`, (b) `EXT-X-DISCONTINUITY` per program with its own
  init.
- Browsers: Playwright Chromium (hls.js) and WebKit on macOS, WebKit on Linux, plus Safari (native HLS) by hand.

**Values:**

| Measure | Variant A | Variant B |
|---|---|---|
| Stalls within +-10 s of 6 boundaries (incl. a mid-roll out and in) | 0 in Chromium, WebKit macOS (2 runs), WebKit Linux | Chromium: 6 stalls of 85 to 114 ms (one per boundary, about 0.6 s in total) plus an 80 ms buffer hole; WebKit macOS froze for good in 3 of 4 windows (97 to 121 s, the rest of the run; AAC priming audio 21 ms before the video); WebKit Linux 0 |
| A/V at the end of each program | audio starts -21 ms before video (AAC priming), ends at 0 ms, no drift; 0 ms with the audio shift | same |
| Tune-in, time to first frame | cold 2.0 to 2.6 s (macOS), 8.0 to 8.3 s (Linux, 1 thread), both with the correction seek; warm 0.16 to 0.8 s | same range |
| Shown minus planned at tune-in, hls.js defaults, no encode-ahead | -22 to -25 s (Linux up to -28 s) | same |
| ... with `liveSyncDuration` 7 | -12 to -19 s | same |
| ... server encodes 18 s ahead | -3 to -6 s | same |
| ... 18 s ahead plus one seek by the PDT difference after the first frame | -0.14 to -0.49 s (macOS), -0.09 to -0.29 s (Linux) | same |
| After a 30 s pause | resumes where it paused, 30 s further behind (hls.js and Safari) | same |
| Init identity | byte-identical over all 11 programs with a fixed profile, pinned color tags and `+bitexact`; differs between FFmpeg builds | one init per program |
| Media sequence after a cold restart | 24 = derived from the epoch | same, plus discontinuity sequence = programs since the epoch |

- **Start lead of the next program's FFmpeg:** with a start 18 s ahead plus 3 s before the program, the first
  segment of each next program was ready 5 to 7 s early. No segment was ever late. The first segment is ready 1.8 s
  (macOS) or 2.9 to 3.6 s (Linux) after FFmpeg starts with a 6 s burst.
- **Sharing:** two viewers read the same segments from one FFmpeg run per program. FFmpeg stopped 60 s after the
  last request.
- **Disk:** 26 to 38 MB resident per channel at 5 Mbit/s (window 6 plus 2 kept segments). Without deletion a
  channel writes about 2.3 GB per hour.
- **CPU seconds per output second** (Linux, 4 vCPU, 3 threads):

  | Source kind | CPU s per output s |
  |---|---|
  | Synthetic H.264 sources | 0.46 to 0.67 |
  | Real content | 0.82 to 0.86 |
  | HEVC 10-bit with tone mapping | 1.02 to 1.06 |
  | Logo overlay | +0.03 to +0.05 |
  | Text subtitle burn-in (libass) | +0.01 |
  | Image subtitle burn-in (full-frame overlay proxy, upper bound) | +0.31 |
  | Loudness normalization (`loudnorm`) | up to +0.04 |
  | Audio language selection | 0 |

  macOS needs about half of these values.
- **Loudness:** the sources range from -29.8 to -12.8 LUFS (real content: LRA 14.6, peak +1.2 dBFS). Normalization
  is worth its cost on the live path.
- **Safari (developer, 2026-12-01, Safari 27.2 on macOS 27.2.1, Mac, native HLS against the spike server):**

  | Measure | Channel A | Channel B |
  |---|---|---|
  | First picture, cold | 2.0 s, and 1.7 s after 4 min with no tab open | 2.3 s |
  | First picture, warm | 0.09 s | not measured |
  | Shown minus planned at tune-in | -2.4 to -3.3 s | -5.9 s |
  | Program boundaries | no stall, freeze or audio gap | no stall or freeze over about 2 boundaries |
  | Anamorphic, real-content and HDR programs | correct (HDR without tone mapping on the Homebrew build, as expected) | not checked |
  | 30 s pause | resumes at the paused position, no jump to live | not checked |

  Every waiting event fell at the start.
- **Not measured:**
  - HDR tone mapping and libass burn-in on macOS (the Homebrew FFmpeg lacks the filters; both measured on Linux).
  - A real bitmap subtitle (proxy used).
  - Chromium on Linux.

**Conclusion:** wave 0 uses **variant A**: a continuous timeline with one shared init per channel and profile. It
plays every boundary without a stall in every browser measured, survives a cold restart with the same numbering,
and needs one init per viewer. Conditions:

- One fixed output profile per channel: size, frame rate, codec profile and level, pinned color tags, audio rate
  and layout, `+bitexact`.
- Output `-t` equal to the program length. Without it the run leaves a 1-frame tail segment and a 2.3 s stall.
- Audio shifted by the AAC priming by default.
- The init hash checked for every program. On a mismatch, that one boundary becomes a discontinuity with its own
  `EXT-X-MAP` and the shifted audio.
- The init hash (from FFmpeg version and profile) in the init URL.
- Anamorphic sources scaled to square pixels before fitting.
- `loudnorm` followed by a resample to 48 kHz.

**Planned position (M6 exit criterion):**
- The planned position at wall time t is the schedule position at t.
- The shown position is the program date-time of the frame on screen:
  - hls.js: `playingDate`
  - Safari: `getStartDate() + currentTime`
  - client stitching: program start plus the item position minus the in-point
- The criterion is |shown - planned| <= 1 s, measured 2 to 5 s after the first frame.
- Live HLS reaches it with 18 s of encode-ahead plus one correction seek after the first frame (start order: hls.js
  starts on the fragment boundary, `play()` after `canplay`; "Engine (WebUI)" in the m6-livehls section). Client stitching
  starts each session at the planned position (S2) and corrects with at most two seeks within 5 s after the first
  frame of a tune-in and of every program swap (rules in "Wave 2: client stitching (`m6-stitch`)").
- The cold-start time is not part of the criterion. On slow software encoders it is 2 to 8 s.

**Default capacity:** at most 2 active channel runs per 4 cores in software encoding. Setting
`LiveTv:MaxActiveChannels`, derived as floor(cores / 2) when 0. Each run also counts as one transcode against
`ServerMaxTranscodes`. A channel without viewers costs nothing after the idle time.

### Client stitching (S2)

Script `tools/spikes/m6-stitching.mjs`, results `tools/spikes/m6-stitching.md`.

**Method:** the real server (SQLite, generated media) and a minimal page that uses `decide` and the session API.
Gaps are measured from `ended` or the out-point to the next `playing`, median of 5 runs, in Playwright Chromium 159
and WebKit 27.2 on macOS.

| Transition | Chromium, no preload | WebKit, no preload | With preload (both) |
|---|---|---|---|
| direct play -> direct play | 22 ms | 97 ms | 0 to 5 ms |
| remux -> remux | 163 ms | 1210 ms | 0 to 5 ms |
| direct play -> remux | 175 ms | 203 ms | 0 to 5 ms |
| remux -> direct play | 22 ms | 102 ms | 0 to 5 ms |

- **With preloading:** the first new frame comes 50 to 150 ms after the swap. The preloaded first frame stays on
  screen, so the viewer sees one held picture, not black.
- **Filler chain:** three 5 s fillers between two items (4 boundaries) cost 240 ms (Chromium) and 407 ms (WebKit)
  without preload, and 2 ms and 24 ms with preload. Each filler was fully buffered at once, about 4.9 s before the
  switch.
- **Tune-in at 0, 17 and 61 s:**
  - The shown position equals the requested offset within one frame (remux in Chromium: -40 ms).
  - Against the wall clock the picture is behind by the start latency: 0.08 to 0.10 s for direct play, 0.18 to
    0.32 s for remux, about 1 s on the first cold run.
- **Mid-roll at an out-point that is not on a keyframe (13.3 s):**
  - The in-point is frame-accurate in both modes.
  - Stopping by `timeupdate` overshoots by 0.2 to 0.26 s, and that part is shown again after the filler.
  - `requestVideoFrameCallback` is frame-accurate in Chromium, but unusable in WebKit: for MSE it does not fire, and
    it stopped early and skipped 0.22 s (direct play) and 0.54 s (remux).
- **Preloading under one open session per device:**
  - A `decide` for the next item on the same device ends the running session at once with `Replaced`.
  - Remux survives only while hls.js has the rest buffered (about 27 s ahead). With a 45 s lead it died at 72 s of
    90 s.
  - A running direct-play range response kept streaming in every run. Inferred from the code: `MediaSessionFilter`
    checks the session only when a request starts, so a seek after the replace would get 401 (not traced).
  - A second device id avoids the conflict, but counts twice against `MaxStreams` during the overlap.
- **Not measured:**
  - Linux.
  - Transcode mode.
  - Safari native HLS on this path (the WebUI uses hls.js where MSE exists).
  - The first presented frame for MSE in WebKit.

**Conclusion:** client stitching preloads by default with a 10 s lead. It needs `decide` with a preload role (see
"Sessions and history"). The player stops at out-points with `requestVideoFrameCallback` where the element reports
frames, otherwise with a timer from `currentTime`. A repeat of up to 0.25 s is accepted on WebKit with MSE.

### ErsatzTV semantics (S3)

Full table with what ErsatzTV does and the reasoning: `tools/spikes/m6-ersatztv.md`.
- **License:** ErsatzTV is licensed under the Zlib license. No code or assets were taken; only documented behavior
  is used. Four rows clarify behavior from the source and are marked so in the full file.
- **Sources:** all retrieved 2026-12-01.

  | Id | URL |
  |---|---|
  | S-items | https://ersatztv.org/docs/scheduling/classic/items |
  | S-classic | https://ersatztv.org/docs/scheduling/classic/ |
  | S-sample | https://ersatztv.org/docs/scheduling/classic/sample |
  | S-block | https://ersatztv.org/docs/scheduling/block/ |
  | S-playouts | https://ersatztv.org/docs/scheduling/playouts |
  | S-seq | https://ersatztv.org/docs/scheduling/sequential/ |
  | S-script | https://ersatztv.org/docs/scheduling/scripted/ |
  | S-filler | https://ersatztv.org/docs/lists/filler/ |
  | S-playlist | https://ersatztv.org/docs/lists/playlist |
  | S-channels | https://ersatztv.org/docs/channels/ |
  | S-gfx | https://ersatztv.org/docs/advanced/graphics-engine/ |
  | S-changelog | https://raw.githubusercontent.com/ErsatzTV/legacy/main/CHANGELOG.md |
  | S-src-filler, S-src-state, S-src-wm | source files of `ErsatzTV/legacy` (FillerPreset, FillerExpression, PlayoutAnchor, CollectionEnumeratorState, ChannelWatermark) |

- **Verdicts:** "Own rule" means ErsatzTV documents no usable behavior; Snugshelf defines its own rule (see
  "Contracts for wave 0").
- **Snugshelf column:** uses the contract names. Where the full file proposes other names, the contracts apply.

| Area | ErsatzTV concept | Verdict | Snugshelf | Source |
|---|---|---|---|---|
| Schedule items and collection types | Schedule (classic) | Adapt | `Channel` + `ScheduleBlock` list | S-classic, S-playouts |
| Schedule items and collection types | Schedule item | Adapt | `ScheduleEntry` | S-items |
| Schedule items and collection types | Collection types: Collection (manual), Television Show, Television Season, Artist, Multi Collection, Smart Collection (saved search), Playlist | Adapt | `ScheduleEntry.SourceKind` (`Movie`, `Episode`, `Season`, `Show`, `Playlist`, later `Collection`, `Tag`) | S-items |
| Schedule items and collection types | Playlist | Adopt | `Playlist` source in `ScheduleEntry` | S-playlist |
| Schedule items and collection types | Marathon (sequential content source) | Reject | none | S-seq `/content` |
| Schedule items and collection types | Random Start Point (schedule option) | Adapt | none (decision Q3: start at index 0) | S-classic, S-changelog |
| Schedule items and collection types | Keep Multi-Part Episodes Together, Treat Collections As Shows | Adapt | `ScheduleEntry.KeepMultiPartTogether` | S-classic |
| Schedule items and collection types | Shuffle Schedule Items | Reject | none | S-classic |
| Playback orders | Chronological | Adopt | `Order.Chronological` | S-items |
| Playback orders | Random | Adapt | `Order.Random` | S-items |
| Playback orders | Shuffle | Adopt | `Order.Shuffle` | S-items, S-changelog |
| Playback orders | Shuffle In Order | Adapt | none in wave 0 (a later `Order` value) | S-items |
| Playback orders | Season, Episode | Reject | none | S-items |
| Playback orders | Custom playback order (collection) | Reject | none | S-changelog |
| Playback orders | Multi-episode group size, Fill With Group Mode (Ordered Groups, Shuffled Groups) | Reject | `PlayMode.Count` (unit item or group) | S-items |
| Play modes | One | Adopt | `PlayMode.One` | S-items |
| Play modes | Multiple (Count) | Adopt | `PlayMode.Count` | S-items |
| Play modes | Duration | Adopt | `PlayMode.Duration`; the rest of the window is filled by the `Tail` filler role | S-items, S-changelog (26.13.0: duration with discard attempts stops at its duration) |
| Play modes | Flood | Adopt | `PlayMode.Flood` | S-items |
| Play modes | Trim (YAML sequential only) | Reject | none | S-seq `/playout` |
| Fixed start times, overruns, block and template scheduling | Start type Dynamic / Fixed | Adapt | `ScheduleBlock.StartLocal`, `ScheduleEntry.FixedStartLocal`, `Channel.RoundStartMinutes` | S-items |
| Fixed start times, overruns, block and template scheduling | Overrun of a fixed start: Strict vs Flexible | Adapt | fixed rule, no column (contracts "Schedule build rules") | S-items, S-changelog |
| Fixed start times, overruns, block and template scheduling | Block | Adapt | `ScheduleBlock` | S-block |
| Fixed start times, overruns, block and template scheduling | Block item | Adapt | `ScheduleEntry` | S-block |
| Fixed start times, overruns, block and template scheduling | Template | Adopt | weekday field on `ScheduleBlock` | S-block |
| Fixed start times, overruns, block and template scheduling | Playout template | Reject | none | S-block |
| Fixed start times, overruns, block and template scheduling | Deco | Adapt | `Channel.LogoHash`, `ChannelFiller` (roles `Tail`, `Fallback`) | S-block |
| Fixed start times, overruns, block and template scheduling | Default filler | Adopt | filler role `Tail` (padding to round start times) | S-block |
| Fixed start times, overruns, block and template scheduling | Dead air fallback | Adopt | filler role `Fallback` | S-block, S-filler |
| Fixed start times, overruns, block and template scheduling | Sequential and scripted schedules | Reject | none | S-seq, S-script |
| Time zones and daylight-saving changes | Time zone and DST handling | Own rule | `Channel.TimeZone` (IANA id), tests for both transitions | S-changelog (25.8.0, 25.9.0, 26.7.0) |
| Fillers | Filler preset | Adopt | `FillerPreset` | S-filler, S-src-filler |
| Fillers | Pre-roll | Adopt | filler role `PreRoll` + `FillerPreset.Condition` | S-filler |
| Fillers | Mid-roll | Adapt | filler role `MidRoll` + `FillerPreset.MinSpacingMinutes`, `IntervalMinutes` | S-filler, S-src-filler, S-changelog (25.4.0, 26.2.0, 26.13.0) |
| Fillers | Post-roll | Adopt | filler role `PostRoll` | S-filler |
| Fillers | Tail | Adopt | filler role `Tail` | S-filler |
| Fillers | Fallback | Adopt | filler role `Fallback` | S-filler |
| Fillers | Filler modes Count, Duration | Adopt | `FillerPreset.ClipCount` (count only; filling a duration is the `Tail` role) | S-filler, S-changelog (26.13.0) |
| Fillers | Filler mode Pad (pad to nearest minute) | Adopt | `Channel.RoundStartMinutes` + filler role `Tail` | S-filler, S-sample (sample 4) |
| Fillers | Filler through playlist and chapters-as-items | Reject | none | S-changelog (25.4.0, 26.1.0) |
| Fillers | Loop of one filler when none fits | Adopt | filler role `Fallback` | S-block |
| Guide, grouping, titles | Custom Title | Adopt | `ScheduleEntry.CustomTitle` | S-items |
| Guide, grouping, titles | Guide Mode Normal / Filler | Adapt | `ChannelProgram.Role`; fillers are folded into their content program by `GroupId` in the guide | S-items |
| Guide, grouping, titles | Show In EPG (block and playlist item) | Adapt | none in wave 0 (the guide shows content programs, fillers folded) | S-block, S-playlist |
| Guide, grouping, titles | `epg_group` (sequential) | Reject | none | S-seq `/playout` |
| Watermarks and graphics | Watermark object | Adapt | `Channel.LogoPosition`, `Channel.LogoMode` | S-src-wm, S-changelog, S-block (deco watermark), S-channels (logo upload) |
| Watermarks and graphics | Graphics engine (image, text, subtitle, motion elements) | Reject | none | S-gfx |
| Watermarks and graphics | Channel logo | Adopt | `Channel.LogoHash` (upload endpoint) | S-channels |
| Playout build, extend, reset and kept state | Playout (assigns a schedule to a channel and tracks progress) | Adopt | `SourcePosition` | S-playouts |
| Playout build, extend, reset and kept state | Build modes | Adapt | job `channel-schedule` (`Extend`, `RebuildFrom`, `Reset`) | S-script, S-changelog (25.9.0, 26.6.0, 26.7.0, 26.12.0) |
| Playout build, extend, reset and kept state | Kept state (source) | Adopt | `SourcePosition` (`Round`, `Index`, `RoundSeed`) | S-src-state, S-changelog (26.7.0, 26.9.0) |
| Playout build, extend, reset and kept state | Seeds and determinism | Adopt | `Channel.Seed` | S-changelog (26.3.0, 26.13.0) |
| Playout build, extend, reset and kept state | Removed or missing media | Own rule | contracts "Removed media, edits and access changes" (supersedes the spike file's row) | S-changelog |
| Playout build, extend, reset and kept state | Playout items and history | Adapt | `ChannelProgram` | S-changelog (26.2.0, 26.7.1) |
| Playout build, extend, reset and kept state | On-demand channels | Adopt | wall-clock timeline | S-changelog (26.8.0) |
| Loudness and streaming | Loudness normalization | Adapt | server setting `LiveTv:Loudnorm` (on by default, live HLS only) | S-changelog (26.1.0, 26.11.0) |
| Loudness and streaming | FFmpeg profile | Adopt | `Channel.ProfileKey`, `Channel.LowProfileKey` (from `LiveTv:Profiles`) | S-channels |
| Loudness and streaming | Stream selector mode (default, custom) | Adapt | `Channel.AudioLanguage`, `Channel.SubtitleRule`, `Channel.SubtitleLanguage` | S-channels |
| Loudness and streaming | Streaming modes | Background | none | S-channels |
| Loudness and streaming | Channel number | Adapt | `Channel.Number` | S-channels |

### Chapters (S4)

Script `tools/spikes/m6-chapters.sh`, results `tools/spikes/m6-chapters.md`.

- **Probe cost** (median of 10, warm cache, ffprobe 9.0.2):
  - The current scan probe, the same plus `-show_chapters`, and a separate `-show_chapters` call all take 23.3 to
    26.2 ms per file: the process start.
  - The extra cost of `-show_chapters` is within +-0.5 ms (below 2 %), for MKV and MP4, for 30 s and 60 min, and
    for 0 to 100 chapters.
  - 100 chapters add about 26 KB of JSON.
- **Coverage on the reference library** (developer-approved run, 2026-12-01):
  - Sample: up to 150 files per content kind and disk, 2130 files in total, read-only, totals only.
  - Counted inside the server container with the bundled ffprobe. The image has no `perl`, so the script's timing
    was not used.

  | Content kind | Files (MKV / MP4) | With chapters | Chapters | 1 to 4 | 5 to 12 | 13+ |
  |---|---|---|---|---|---|---|
  | Movie files | 480 (479 / 1) | 321 (67 %) | 6123 | 9 | 101 | 211 |
  | Series episode files | 900 (893 / 7) | 220 (24 %) | 2872 | 34 | 74 | 112 |
  | Anime episode files | 750 (750 / 0) | 410 (55 %) | 1859 | 160 | 250 | 0 |
- **Conclusion:**
  - Add `-show_chapters` to the existing scan probe; no separate call.
  - Mid-roll at chapters covers most movies, but only a quarter of series files. The interval mode ("every N
    minutes") is the necessary fallback, and a mid-roll preset uses it automatically for an item without chapters.
  - Table shape: `MediaChapter` per `MediaFile` (see the contracts), times part-local. The file is the unit ffprobe
    reads and the scan replaces, so a changed part never touches its siblings.
  - Multi-part versions (D88): a chapter's position on the version axis is the sum of `MediaFile.Runtime` of the
    parts with a smaller `PartNumber` plus its `StartTicks` (and `EndTicks`). That is the same basis as the
    `ffconcat` durations. A version with a missing or incompatible part offers no chapters.
  - D131: `MediaMarker` (version-level) becomes a projection of `MediaChapter`. It is recomputed for the whole
    version when a part's chapters change, so the title list can change without re-probing.
- **Not measured:**
  - Cold-cache cost.
  - Linux run of the script itself; the container count covers jellyfin-ffprobe.
- **Implementation (`m6-chapters`):**
  - The scan probe reads `-show_chapters` and stores `MediaChapter` rows per file with `ChaptersProbedAt`; a
    changed file's rows are replaced, a failed scan probe leaves no rows and `ChaptersProbedAt = null`.
  - Existing files are backfilled inside the `stream-details` job (phase 2, under `scan:{libraryId}`), no own job
    kind or lock key; the start recovery enqueues it while files without `ChaptersProbedAt` exist. Details and
    counters: `src/Snugshelf.Scanning/CLAUDE.md` "Chapters".
  - D131 step (1) (store chapters) is done. The D131 projection to `MediaMarker`, the version-axis projection
    (`m6-schedule`) and any chapter API are out of scope.
  - Backfill writes raise no event: programs pick chapters up when their window is next materialized.

## Sessions and history (S5)

Desk study over the code as of 2026-12-01. Code places are relative to `src/`.

### What exists

- **Sessions:**
  - `PlaybackSession` holds exactly one `ItemId` and `MediaVersionId` (`Snugshelf.Core/Entities/Playback.cs`).
  - End reasons are `Stopped`, `Timeout`, `Replaced` and `Revoked`.
  - The partial unique index `IX_PlaybackSession_OpenPerDevice` on `DeviceId` with `EndedAt IS NULL`
    (`Snugshelf.Data/Configurations/PlaybackConfigurations.cs`) allows one open session per device (before D136).
  - `SessionRegistry.StartOrReplaceAsync` and `PlaybackSessionStore.StartAsync` end every open session of the
    device as `Replaced` before the insert.
- **Media requests:**
  - Every request passes `MediaSessionFilter` (`Snugshelf.Server/Playback/MediaSessionFilter.cs`), which checks
    the `st` token and the session's liveness.
  - Token `s1.{sessionId}.{kid}.{mac}`, no expiry (`Snugshelf.Core/Security/MediaUrls.cs`).
  - A running direct-play range response is not aborted when the session ends (S2 observed it streaming on).
- **Limits:**
  - `SessionRules.Allows` counts active open sessions (`Snugshelf.Streaming/Sessions/SessionRules.cs`):
    - `MaxStreams` counts all modes.
    - `MaxTranscodes` and `ServerMaxTranscodes` count `Mode == Transcode` only.
  - Error 429 `playback.limit_reached`.
  - `MaxRemoteBitrate` never refuses. Above it the decider transcodes down to the limit (`remote_bitrate_limit`,
    `Snugshelf.Streaming/Decision/PlaybackDecider.cs`).
- **Progress:**
  - `POST /sessions/{id}/progress` feeds `IPlaybackProgressSink` with the session's item
    (`Snugshelf.Server/Api/ProgressEndpoints.cs`).
  - `ProgressSink` writes `UserItemState` and at most one `PlayEvent` per session (unique index
    `IX_PlayEvent_PerSession`).
  - A session whose start position is already past `Playback:WatchedPercent` never writes an event
    (`Snugshelf.Streaming/Progress/ProgressSink.cs`, start-past-threshold rule). As built since wave 0e and D140: the
    start position is `PlaybackSession.PositionTicks`, read once at the first report the sink sees for the session; the
    stored `UserItemState` position does not count (D140). `PlaybackSession.PositionTicks` is the decide's `positionTicks ?? 0` until the write
    buffer flushes the first report; when the sink sees the session for the first time after a host restart or a prune
    of its memory (`Playback:StreamIdleHours`), it is the last flushed position. So a session that starts past the
    threshold (channel tune-in, or a resume past it) never writes a `PlayEvent`, while a restart from 0 (whatever the
    stored position, also one past the threshold from the history import), a resume below the threshold, a seek over
    the threshold and a track change still count. Clients pass the resume point as `positionTicks` on `decide` (the
    WebUI does); `decide` without it starts at 0 and counts like a restart.
  - Accepted limitation: a watched write that failed before a host restart is not caught up, because the session row
    then holds the last flushed position at or above the threshold.
- **Transcoding:** `TranscodeManager` runs one FFmpeg per session, keyed by `sessionId` with folder
  `/transcode/{sessionId}`, idle stop after 60 s, VOD playlists only. Nothing shares a run between viewers.

### Decision: live HLS viewer

- **Session:** a viewer holds a normal `PlaybackSession` with the new columns `ChannelId` and `Role = Live`. Its
  `ItemId` and `MediaVersionId` are those of the program on screen.
- **Boundaries:** the server advances the session at every program boundary the viewer passes, judged by the
  segment the viewer requests.
  - It ends the session with the new reason `Advanced` and opens the next one for the same device in the same
    transaction (index rule below), reusing the viewer's media token.
  - The token carries a channel viewer id instead of a session id (`l1.{viewerId}.{kid}.{mac}`). `MediaSessionFilter`
    resolves the viewer to its current session, so the URL never changes at a boundary.
  - The existing progress sink then works per item with no change. Fillers are clip items, and the sink skips item
    kind `Clip`.
- **Progress:**
  - The player reports progress with the viewer id. The server maps the reported program date-time to program and
    offset and writes it to the session of that program.
  - The start position of a program session is the offset at which the viewer entered it, so the
    start-past-threshold rule of D28 applies unchanged.
  - A tune-in after the watched threshold does not count as watched (same as resuming a nearly finished item).
  - Watching counts like normal playback (D135 (6)): resume position and watched state of the item are written as
    for any session, with the channel rule of D155 below.
  - **Channel rule (D155 (l), Feedback I, amends D135 (6) and D140):** Live TV never turns a watched item into a partly
    watched one. For a session with `ChannelId` (live HLS and client stitching alike) `ProgressSink` leaves a watched
    item's `UserItemState` untouched (no position, no un-watch, no `LastResumedAt`); a started item (not watched,
    stored position > 0) gets a reported position only when it is greater than the stored one
    (`ProgressRules.ChannelMovesPosition`); an unwatched item without a stored position is written as before. The
    `PlayEvent` rule of D140 is unchanged: a channel session that crosses the threshold still writes its one event
    (on a watched item that only raises the play count; the started item becomes watched as usual). Tests
    `LiveTv/Stitch/StitchProgressTests`, `LiveTv/Runs/Viewers/LiveProgressTests`, `Streaming.Tests/Progress/ProgressRulesTests`.
- **Limits:**
  - The viewer's session counts once against the user's `MaxStreams`, with `Mode = Live`. It does not count
    against `MaxTranscodes`, because the transcode is shared.
  - Each channel run counts as one transcode against `ServerMaxTranscodes` and against `LiveTv:MaxActiveChannels`.
  - The first viewer of a channel whose run cannot start gets 429 `livetv.capacity`.
  - A timeshift stream (below) is a per-viewer transcode. It counts against the user's `MaxTranscodes` and against
    `ServerMaxTranscodes`.
- **Above `MaxRemoteBitrate`:**
  - Each channel has a primary profile and may have a lower one.
  - A remote viewer whose limit is below the primary bitrate gets the highest channel profile that fits, which
    starts its own channel run.
  - If none fits: 409 `livetv.bitrate_limit`. There is no per-viewer transcode of a shared stream.
- **Pause** (developer decision 2026-12-01):
  - A resume within the kept segment window continues from the shared segments where the viewer paused.
  - A resume beyond the window starts a **timeshift stream** for this viewer. Because the schedule is
    deterministic, the server re-encodes the program at the paused position. The stream then runs at a fixed
    offset behind the channel, with its own folder keyed by viewer id plus `rev` (wave 0e).
  - Nothing runs while paused. "Back to live" ends the timeshift stream and rejoins the shared one.
  - Safari and hls.js both resume at the paused position on their own (S1, Safari check). The player only handles
    the case beyond the window.
- **As implemented (`m6-livehls`, 2026-12-03; runtime in "Live HLS (`m6-livehls`)"):**
  - **Boundary advance:** after a segment request answered 200, the server takes the program covering the start of
    the segment's first fragment. A later program with an item advances the session directly to it (programs skipped
    over get no session); a program without item, the same or an earlier one changes nothing. When the program left
    behind is a content program it becomes the viewer's last content program (fillers never). An advance failure is
    logged and never fails the segment.
  - **Item positions:** `PositionTicks` of every live session is an item position: at play `InPoint + (now -
    StartsAt)`, at an advance `InPoint + (first fragment - StartsAt)`, clamped to the program, so the start-position
    rule of the progress sink works unchanged.
  - **Progress:** `at` in the current content program goes through the register and the sinks; `at` in the last
    content program only reaches the sinks with its ended session; a filler program or anything older writes nothing.
    The answer is the open session's `SessionView`, else the newest one (ended, with reason).
  - **Viewer activity:** a viewer counts for its run while its last stream request or progress report is within
    `IdleSeconds`, its session is open and its mode is `Live` (or it is joining back from a timeshift). The engine
    sends the last progress and the leave `DELETE` on `pagehide` with `keepalive`.
  - **Timeshift:** `at` in the current program switches the session to `Mode = Transcode` (429 refuses); `at` from
    the start of the last content program up to the current program opens a session for the program covering `at`
    (policy `Device`, role `Live`, same viewer); anything else is 404 `request.not_found`. The viewer leaves the run only
    once the shift stream started. "Back to live" joins the run first (429 `livetv.capacity` keeps the timeshift), then
    stops the shift stream and switches the mode back to `Live`.

### Decision: client-stitching viewer

- **Sessions:** each program is a normal `decide` session for its item, at the planned offset, with `ChannelId`
  set.
- **Preloading:**
  - The new `decide` field `preloadFor: <sessionId>` creates the next session with `Role = Preloaded` for the same
    device. It may serve media at once and does not end the current session.
  - It counts against no limit until it is promoted: by its first progress report, or by the end of the current
    session.
  - On promotion the current session ends with `Advanced`.
  - A second preload replaces the first.
  - A preloaded session that is never promoted ends with `Timeout` after `LiveTv:PreloadTimeoutSeconds` (default
    120).
- **Index** (as built, D136): `IX_PlaybackSession_OpenPerDevice` becomes unique on `DeviceId` where `EndedAt IS NULL` and
  `Role <> 'Preloaded'`, plus `IX_PlaybackSession_PreloadPerDevice` unique on `DeviceId` where
  `EndedAt IS NULL AND Role = 'Preloaded'`. A normal `decide` without `preloadFor` still replaces every open
  session of the device, the preloaded one included.
- **Progress and limits:** exactly as for normal playback, per item, with the channel rule of D155 (live HLS above):
  a watched item stays untouched, a started one only moves forward. A tune-in at an offset past the threshold
  does not count as watched. `MaxRemoteBitrate` is applied by the decider as today.
- **Pause, unplayable programs and track rules:** see "Wave 0e additions" (client stitching pause with the re-tune
  fallback, null-decision rule, channel track rules over the user's track preferences).
- **Rejected:**
  - A second device id per player: fakes a device and counts double against `MaxStreams`.
  - A delayed `decide`: depends on the browser's buffer policy and breaks with transcodes.
  - One channel-level session that switches items server-side: direct play file tokens are per session and file.

## Contracts for wave 0

Wave 0 implemented this section (plan `2026-12-01-m6-wave0`, 2026-12-01). Names are binding unless a review finds
a conflict with existing names (D5). The subsection "Wave 0 decisions (D136)" refines the text below; where they
differ, it wins. Waves 1 to 3 build on this section and never change the schema, the Core contracts, the catalogs or
the host wiring.

### Wave 0 decisions (D136)

**Jobs and rebuilds**
- `channel-schedule` is `MergeWhileQueued` only, not `OnePerTarget`: the scheduler treats both as exclusive, and
  `OnePerTarget` would swallow a `RebuildFrom` that arrives during a run. At most one job runs per channel; further
  requests fold into one queued job. Not in the filter of `IX_Job_ActivePerTarget`.
- Parameters `ChannelScheduleJobParameters(Operation, At?)` (`ChannelScheduleJobParameters.For(request)` builds the
  `JobRequest`, target `JobTargetTypes.Channel`). Every operation ends with the window extended to the horizon. Merge:
  `Reset` beats everything; otherwise the earliest `RebuildFrom(at)`; otherwise `Extend`; `Recompute` only when both are
  `Recompute`.
- `IChannelScheduleRequests.RequestAsync(IReadOnlyCollection<ChannelScheduleRequest>)` with
  `ChannelScheduleRequest(ChannelId, Operation, At?)`. Purge participants record requests in the rebuild collector
  `db.ChannelRebuilds` (earliest `at` per channel); `ItemPurger` drains it after every commit with
  `CancellationToken.None`, logs failures and never throws; nothing on a rollback. The wave 0 implementation
  (`Data/LiveTv/ChannelScheduleRequests`) resolves `IJobScheduler` lazily and enqueues only when
  `IJobScheduler.CanRun("channel-schedule")` is true, so wave 0 produces no failing jobs.
- User deletion runs under `admin-set` (rank 80) and cannot take `channel:{id}` (rank 25). The schedule job therefore
  treats a channel that vanished during its run (missing row or FK failure on insert) as done, not as a failure.
- Domain event `ClipTagsChanged(ItemIds)`: published by `m6-clips`, consumed by `m6-schedule` (rating recompute).

**Hard deletion, merge, user deletion** (participants in `src/Snugshelf.Data/LiveTv/`)
- An open session with `ChannelId` does not refuse an item purge nor the route check of `DELETE /libraries/{id}`:
  `PlaybackPurgeParticipant` ignores it in `CheckAsync`, its `ApplyAsync` (registered first) revokes and deletes it.
  A session without `ChannelId` still refuses with 409 `item.in_use`. The Live TV participant does not touch sessions.
- Affected channel of a purge = a channel with a `ScheduleEntry.SourceItemId` in the batch or a `ChannelProgram` with
  `ItemId` in the batch and `EndsAt > now`. Per affected channel: the running program's `ItemId`/`MediaVersionId` are
  nulled only when it plays a purged item; every program with `StartsAt > now` is deleted (no holes); entries and clip
  tags of the purged items are deleted; `RebuildFrom(now)` is recorded. Lock keys: `channel:{id}` of every channel with
  an entry or program on an item of the library, a `ChannelLibrary` row on it or a preset using it as clip library.
  Counters `livetv.entries`, `livetv.programs`, `livetv.channels`.
- Final `library-delete` batch: every channel with a `ChannelLibrary` row on the library or a `ChannelFiller` whose
  preset uses it as clip library gets `RatingStale = true` (`ExecuteUpdate`, no version raise) and a recorded rebuild.
- Merge: `ScheduleEntry.SourceItemId` and every `ChannelProgram.ItemId` (past and future) of a pair move to the target
  (the merge core deletes the source items in the same transaction); clip tags are the union (target wins on a
  duplicate, counter `livetv.clipTags`); lock keys `channel:{id}` of every channel with an entry or program on a
  source item.
- User deletion step `livetv` (order 15, after the playback step 10, before devices 20): open sessions of the user's
  channels end `Revoked` (through `db.SessionEndings`); presets used by another owner's channel move to the owner of
  the earliest-created such channel (ties by channel id), even without access to the preset's clip library (the
  editor warns); then the user's channels (cascades) and remaining presets are deleted; the user's `ChannelMember`
  rows go by cascade without an event.
- Deleting a playlist cascades its `ScheduleEntry` rows without an immediate rebuild (materialized programs still play
  existing items). A schedule may only use the owner's own playlists (validated by `m6-schedule`).

**Schema** (as built; the entity table below is otherwise exact)
- `Channel.Version` (`IVersioned`) backs `PATCH /channels/{id}`; `Channel.ScheduleVersion` (long, raised only by
  schedule and filler writes) backs `ScheduleView.version`; the job writes rating fields with `ExecuteUpdate` without
  raising either. `FillerPreset` has `Version`, `CreatedAt`, `UpdatedAt`, `Name` max 200; `ScheduleBlock.Name` max 200.
- `PlaybackSession.ViewerId?` (indexed): the live HLS viewer id of the `l1` token, persisted with the session row; a restart ends every open `Live` session `Timeout` (D-14), so no viewer id stays valid across a restart and the client plays again.
- Per-device indexes: `IX_PlaybackSession_OpenPerDevice` unique on `DeviceId` where
  `EndedAt IS NULL AND Role <> 'Preloaded'` (not `(DeviceId, Role)`: no flow needs `Normal` and `Live` open at once),
  `IX_PlaybackSession_PreloadPerDevice` unique on `DeviceId` where `EndedAt IS NULL AND Role = 'Preloaded'`.
- `ChannelFiller` partial uniques are named `IX_ChannelFiller_ChannelWide` and `IX_ChannelFiller_PerBlock`;
  `ChannelFiller.Role` must equal the preset's role (validated by `m6-schedule`).
- `ChannelProgram.Id`, `MediaChapter.Id`: `long` identity (DATABASE exception). `GroupId` is assigned by the engine per
  channel, equal for a content program and its fillers. Programs have `EndsAt > StartsAt` (engine invariant, no DB
  check). `ProgramView.id` stays below 2^53.
- `ScheduleEntry.MinRepeatDistance` (int): other content programs of the same entry that must play before an item of a
  `Random` entry repeats (1 to 1000, validated by `m6-schedule`). `WeekDays` is a flags enum with `None = 0`.
- Enums are stored as text. The entity `Channel` collides with `System.Threading.Channels.Channel`: qualify one of
  them where both are in scope.
- Switches over the new enum values (for `m6-clips` and the wave 2 plans). Only `web/src/player/mediaEngine.ts` changed
  (`live` added to `PlaybackMode`, handled like `remux`). These handle the new values through their default arm,
  unchanged: `Cleanup/Runs/CleanupRunner.cs:759` (`Clip` like `Movie`), `Cleanup/Actions/DeleteViaArr/DeleteViaArrAction.cs:299`
  and `:306` (`Clip` gives no unmonitor kind), `Cleanup/Rules/CleanupMatcher.cs:414` (`Clip` is unmonitored),
  `Streaming/Decision/PlaybackDecider.cs:169` (`Live` in the transcode default, never produced), and
  `Data/Items/UserItemStateService.cs` (`WatchTargetsAsync`: since `m6-clips` an explicit `Clip` arm with no targets;
  `PUT /items/{id}/state` answers 404 for a clip before it, so a clip is never watched). In exhaustive
  switches over `PlaybackMode`, `Live` behaves like `Remux` (no own transcode).

**API and contracts** (`src/Snugshelf.Core/LiveTv/`: `LiveTvContracts.cs`, `LiveTvViews.cs`, `ChannelAccess.cs`)
- OpenAPI schema names: `ChannelSummary`, `ChannelView` (the API table's `Channel`), `ChannelCreate`, `ChannelPatch`,
  `ScheduleView` (`Schedule`), `ScheduleBlockView`, `ScheduleEntryView`, `ChannelFillerView`, `ProgramView`, `NowView`,
  `GuideChannel`, `ChannelPlayRequest`, `ChannelPlayResponse` (`mode` plus `live: LivePlay` or `stitch: StitchPlay` with
  `now: NowView` and `decision: DecideResponse`; since wave 0e `decision` is nullable and `preloadLeadSeconds` is added), `FillerPresetView` (`FillerPreset`), `FillerPresetInput`, `LogoResult`.
- `ChannelCreate`/`ChannelPatch` also carry `description`, `lowProfileKey`, `logoPosition`, `logoMode` (every column is
  settable through the API); `ChannelPatch.clear` names nullable fields to empty (`ChannelClearableFields`).
- Schedule shape: per-block fillers sit in `ScheduleBlockView.fillers`, `ScheduleView.fillers` holds only channel-wide
  ones (no block ids to reference on `PUT`); days are `DayOfWeek[]`, not the bit mask; `ScheduleEntryView` has
  read-only `sourceTitle` and `sourceForbidden` for the editor warning.
- Play: `POST /channels/{id}/play` lives in `ChannelPlayEndpoints.cs` and delegates to `IChannelPlayHandler`, chosen by
  the effective mode typed `LiveTvPlayback` (`ClientStitching`, `LiveHls`; `ChannelPlayback.Default` resolves to
  `ServerSettings.LiveTvDefaultPlayback`). The device comes from the token (`did`), not the request;
  `ChannelPlayRequest` carries `mode?`, `profile?`, `deviceProfile?`, `maxBitrate?`, `uiLanguage?` (what client
  stitching passes on to `decide`). `m6-stitch` and `m6-livehls` each register one handler in their own files.
- `PUT /clips/{itemId}/tags` lives in `ClipEndpoints.cs` (`m6-clips`).
- `GET /channels/{id}/logo` is anonymous with a signed image URL (time window, like `/images`); `logoUrl` in DTOs is
  signed per viewer; `Cache-Control: private, max-age=31536000, immutable`; an invalid signature or a channel the signer
  may not see gives 404. Stream routes are anonymous too; both use the rate-limit policy `Media`.
- All other `livetv` routes require a signed-in user through the group default; owner and admin checks come with the
  implementing plans. In wave 0 every route answers 501 `request.not_implemented` (`LiveTvApiTests` compares the route
  table with every endpoint tagged `livetv`). `POST /playback/decide` (`channelId`, `preloadFor`) is changed by
  `m6-stitch`.
- Error codes (`LiveTvErrors.All`): the codes of the API table plus `filler_preset.not_found` (404) and
  `filler_preset.version_conflict` (409). `playback.preload_invalid` is `PlaybackErrors.PreloadInvalid`.
- Session contracts in own files: `Core/Playback/ILiveSessions.cs` (start, `AdvanceAsync` ends the current session with
  `Advanced` and opens the next in one transaction, resolve a viewer; `m6-livehls`) and `IPreloadSessions.cs` (start
  preloaded with 409 `playback.preload_invalid`, promote; `m6-stitch`), implemented in new files on top of
  `ISessionTransitions` (wave 0d, see "Wave 0d additions"), never by editing `SessionRegistry` or `PlaybackSessionStore`. Sessions count by role from wave 0 on: `SessionSlot.Role`, `SessionRules.Allows(candidate,
  others, limits, serverMax)`; `Preloaded` counts against no limit, `Live` against `MaxStreams` only.
- Timeshift counting: a timeshift stream is the viewer's `Live` session with `Mode = Transcode` and counts against
  `MaxStreams`, `MaxTranscodes` and `ServerMaxTranscodes`; a shared-stream viewer has `Mode = Live` and counts against
  `MaxStreams` only. `SessionRules` counts a transcode by `Mode == Transcode` for every slot that is not `Preloaded`.
  The switch goes through `ILiveSessions.SetModeAsync(LiveSessionMode)` (checks `MaxTranscodes` and
  `ServerMaxTranscodes` when entering a timeshift); `AdvanceAsync` keeps the mode; `m6-livehls` implements it.
- A channel session that ends `Revoked` makes the live player ask `now` again (404 = channel gone), never the sign-in
  view; `Advanced` handling in `web/src/player/playbackMachine.ts` belongs to `m6-stitch`.
- `ChannelAccess.CanSee(ItemViewer, ChannelAudience)`: admins and the owner always (also while stale, without library
  access or above their age limit); otherwise not while `RatingStale`; then visibility (`AllUsers`, or member of
  `Selected`); then rating (no `MaxAge` = no limit, else `AgeRating <= MaxAge`; `HasUnrated` needs
  `UnratedPolicy.Show`); then access to every non-clip library.
- Client event `channel`: `ChannelClientEvent(ChannelId, Change, Audience?, Before?)`, payload
  `{ type, channelId, change }`. `updated`/`programs` go to whoever passes `Audience`; `removed` to whoever passes
  `Before` and not `Audience` (a null `Audience` passes nobody). A change that narrows the audience is published as
  `updated` plus `removed` by `m6-schedule`, so the hub sends one payload to every recipient.
- Settings: `LiveTv:DefaultTimeZone` empty = the zone of `SettingsLoadResult` (`Server:TimeZone`, then `TZ`, then UTC),
  checked through `CronPlan.ResolveZone`; profile keys 1 to 32 characters `[A-Za-z0-9_-]`, not `shift`; a configured
  `Profiles` list replaces the defaults. A channel whose `ProfileKey` no longer exists uses the first profile
  (`m6-livehls`). The runtime image carries IANA zone data (`tzdata` in the base image).
- Admin fields as camelCase text: `liveTvCreators` (`admins`, `adminsAndAllowed`), `liveTvDefaultPlayback`
  (`clientStitching`, `liveHls`) in `/server-settings`; `canCreateChannels` in `PATCH /users/{id}` and `UserView`
  (audit `UserRestrictionsChanged`).
- Direct item readers pre-registered in `ItemVisibilityTests` (binding class names): `Snugshelf.Data.LiveTv.LiveTvRows`,
  `Snugshelf.Streaming.LiveTv.Schedule.ChannelScheduleBuilder` and `...ChannelRatingCalculator` (`m6-schedule`),
  `Snugshelf.Scanning.Clips.ClipTagService` (`m6-clips`), `Snugshelf.Scanning.Chapters.ChapterBackfillJob`
  (`m6-chapters`). Unused rows are struck by the M6 follow-up.
- Known residual overlap: resolved by wave 0d (see "Wave 0d additions"): both plans build on `ISessionTransitions`,
  neither adds an `ISessionRegistry` member or a store write path.

**German terms:** the glossary in `docs/sprache.md` fixes the words for Live TV, channel, program, guide, schedule
and filler; every UI text uses them.

### Wave 0b additions (2026-12-02)

A serial step on `main` before wave 1 (`m6-clips`, `m6-schedule`, `m6-chapters`); it adds contracts, it changes none
of wave 0.
- **Clip read API:** `GET /clips` (`ClipPage` with `ClipView` and `ClipTagView`, `nextCursor` like the other keyset
  pages) and `GET /clips/tags` (`ClipTagCount[]`) in `ClipEndpoints.cs`, implemented by `m6-clips`; access like
  `PUT /clips/{itemId}/tags`. `source` of a tag is text (`folder`, `manual`).
  The PUT body is optional and nullable in OpenAPI (an empty body reaches the service, which answers 400
  `request.invalid`); clients always send a string array.
- **Creation right:** `ChannelAccess.CanCreate(isAdmin, canCreateChannels, LiveTvCreators)`: admins always, everyone
  else only with `AdminsAndAllowed` and `CanCreateChannels`. It guards `POST /channels`, filler presets and the clip
  routes (403 `channel.create_forbidden`).
- **Tag normal form:** `ClipTags.Normalize` (Core): trim, Unicode NFC, every whitespace run to one space, lower case
  invariant; null when empty or longer than `ClipTags.MaxLength` (100, `ClipTag.MaxTagLength`). Folder tags, manual
  tags, the `tag` filter and `FillerPreset.ClipTag` all go through it.
- **Round start:** `SourcePosition.RoundStartedAt` (UTC, migration `AddSourcePositionRoundStart`, existing rows get
  their `UpdatedAt`): see "Removed media, edits and access changes".
- **Default version (wave 0c):** `MediaParts.DefaultVersion` (Core) is the one rule for the version playback takes
  when none is named (highest present, playable preferred); `DecideFlow` and the schedule engine both use it.
- **Clip filter (wave 0c):** `Snugshelf.Data.LiveTv.ClipQueries.Matching(items, tags, libraryId?, normalizedTag?)`
  filters an item source the caller already scoped by visibility (not removed clips, library, exact tag); the clip read
  API and filler picks and the channel rating use it, nobody writes their own clip query.
- **Route table (wave 0c):** `LiveTvApiTests` rows carry `Implemented`; a plan flips only its own rows and tests their
  behavior in its own classes.

### Wave 0d additions (2026-12-02)

A serial plan (`m6-wave0d`) after wave 1 and before wave 2 (`m6-stitch`, `m6-livehls`, `m6-web`). It builds what both
playback plans would otherwise change in the same files. Terms: the **current session** of a device is its open
session that is not `Preloaded`; a **run slot** is one shared channel run counted as a server transcode.

- **Session transitions:** `ISessionTransitions` (`src/Snugshelf.Streaming/Sessions/ISessionTransitions.cs`,
  Streaming-internal, the same singleton as `SessionRegistry`) is the only way `IPreloadSessions` (`m6-stitch`) and
  `ILiveSessions` (`m6-livehls`) open, advance, promote and re-mode sessions:
  - `OpenAsync(SessionOpen)` with `SessionReplacement`: `Device` (ends every open session of the device `Replaced`,
    limits by role), `PreloadedOfDevice` (role `Preloaded` only; keeps the current session, replaces an earlier
    preload, counts against no limit), `Advance` (role `Live` or `Normal` with `AdvanceFrom`; ends that session
    `Advanced` and inserts the successor in one transaction, so a viewer is never without a session; a second advance
    from the same ended session with the same `ViewerId` returns the successor without a write; a foreign or
    preloaded source gives 409 `session_not_replaceable`, an ended one without a successor 404). Invalid combinations
    throw (`SessionOpenRules.Validate`). The others in every limit check exclude the sessions the call ends.
  - `PromoteAsync(sessionId)`: a preload becomes the current session, the current one ends `Advanced`. Never refused
    by a limit: when the current session was dormant the promoted one takes its `LastStreamedAt`; without an open
    current session `CanActivate` decides, and on a refusal the session is promoted dormant (`LastStreamedAt` at most
    `now - ActiveStreamSeconds - 1 s`), so `blockedBy=limit` and `Blocked` apply until a slot frees. It never becomes
    active above a limit. False for a normal, ended or unknown session.
  - `SetModeAsync(sessionId, mode, maxTranscodes?)`: only for `Live` sessions (others throw), under the user lock
    with a reservation; `Transcode` checks `MaxTranscodes` and `ServerMaxTranscodes` (429), back to `Live` always
    passes. A restart ends the session `Timeout` (D-14, startup step `live-sessions`); a mode change afterwards gives
    404 `session_not_found`.
  - `FindByViewer(viewerId)`: the open session of an `l1` viewer; null after its end and after a restart (a restart
    ends every open `Live` session `Timeout`, D-14). Normal and stitch sessions (`Normal` with `ChannelId`) and
    preloads survive a restart; only `Live` sessions end.
  - `TryAcquireRunSlot(key)`/`ReleaseRunSlot(key)`, `SessionRegistry.HeldRunSlots`: each held slot counts as one
    server transcode in every limit check; unlimited without `ServerMaxTranscodes`.
  - Promotion triggers (register): the first progress report of a preload (before the report applies), the current
    session ending `Stopped` by its own user or `Timeout`. An admin stop of the current session ends the preload
    `Stopped`; `Replaced`, `Revoked` and `Advanced` never promote. A preload strictly older than
    `LiveTv:PreloadTimeoutSeconds` ends `Timeout` (`EndedAt = LastStreamedAt`) in the `session-timeout` round or at its
    next liveness check. Re-deciding a session keeps its role (a preload is never refused).
  - Events: `Advanced` and promotion ends publish `PlaybackSessionChanged` (kind `Replaced`); promotion and mode change
    publish `DecisionChanged` and a `SessionClientEvent` with the session's actual state.
- **Play dispatch:** `POST /channels/{id}/play` (`ChannelPlayEndpoints`) checks the caller with
  `PlaybackCaller.CheckAsync` (shared with `decide`, D56: 401 `auth.token_revoked` before any handler), answers 404
  identically for unknown and hidden channels, takes the mode from `request.mode` ?? the channel's `Playback`
  (`Default` follows `ServerSettings.LiveTvDefaultPlayback`) and calls the last registered `IChannelPlayHandler` of
  that mode; none gives 501 `request.not_implemented`. The body is optional; 503 is declared. Plans register their
  handler in `StitchModule.AddSnugshelfLiveTvStitch` (`LiveTv/Stitch/`) or `LiveHlsModule.AddSnugshelfLiveHls`
  (`LiveTv/Runs/`), both called right after `AddSnugshelfLiveTvSchedule`.
- **Direct item readers** pre-registered in `ItemVisibilityTests`: `Snugshelf.Streaming.LiveTv.Runs.ChannelRunSources`
  (`m6-livehls`: files of a channel's programs for the shared run, independent of any viewer) and
  `Snugshelf.Streaming.LiveTv.Stitch.ChannelProgramItems` (`m6-stitch`: the item of a program, filler clips included,
  for `decide` with `channelId`). **Decision (wave 0d):** `ChannelProgramItems` is the one direct reader that answers a
  user: an item reached through a channel the viewer may see. `ChannelAccess.CanSee` covers the clips through the
  channel rating and only the program's own item is reachable. `m6-stitch` needs it because the viewer usually has no
  access to the clips library.
- **Test rig:** `tests/Snugshelf.IntegrationTests/LiveTv/Play/LivePlayRig.cs` on the `AuthHost` `FakeTimeProvider`:
  signed-in admin and a second user (movie library only, tokens refreshed), three generated movies (20 s MP4, 30 s and
  40 s MKV), a clips library with a 3 s clip tagged `bumper`, a channel with one all-day block and a channel-wide
  post-roll preset, extended through the real `channel-schedule` job (program 0 = movie A from `Epoch`). Helpers
  `NowAsync`, `PlayAsync` (optional body, client address via header `X-Test-Client-Ip`, loopback by default),
  `ProgramAtAsync`, `ProgramsAsync`, `AdvanceClockToAsync` (forward only); a service callback registers a plan's play
  handler.
- **Player page and engine contract:** `web/src/pages/livetv-player.tsx` calls `play`, mounts the engine of the
  response mode through `LiveEngineFactory` (`web/src/livetv-player/engine.ts`) and shows every state; it owns re-play
  on `revoked`, the end states, pause/resume and "Back to live" (shown in `timeshift` with `canGoLive`). Since D141
  (plan `unified-player`) the page uses the shared controls of the normal player (section "Unified player"); `LiveChrome`
  keeps the logo overlay, the stitch subtitles and the auto-mute notice and renders no buttons.
  Measurement attributes for the exit criterion: `data-shown-at`, `data-sampled-at`, `data-first-frame-at`,
  `data-play-requested-at`, updated together.
- **E2E:** projects `<run>-livetv-setup` (after `<run>-cleanup`, one library on a sibling media folder),
  `<run>-livetv` and `<run>-livetv-webkit`; helper `web/e2e/livetv.ts` (`createChannel`, `expectShownNearPlanned`,
  `coldStartMs`); each plan owns its spec (`livetv-stitch.spec.ts`, `livetv-livehls.spec.ts`).

**Ownership in wave 2:** superseded by the table in "Wave 0e additions".

### Wave 0e additions (2026-12-02)

A serial plan (`m6-wave0e`) after wave 0d and before wave 2 (`m6-stitch`, `m6-livehls`, `m6-web`). It closes the gaps
the wave 2 drafts found in files and Core contracts that wave 0d froze and in the watched rule of the progress sink. It
adds contracts, wire shapes, the editor read APIs and the start-position fix; the behaviour of both playback modes and
the editors stays with wave 2. Settings are always named in full (`LiveTv:PreloadLeadSeconds`, `LiveTv:LeadSeconds`).

- **Engine host** (`web/src/livetv-player/engine.ts`): `LiveEngineHost` gains the read-only members `channelId` (the
  page's channel; the play answer carries no channel id), `services: AppServices` (API client, auth session, base URL
  and event hub of the app) and `playRequest: ChannelPlayRequest` (the body the page sent to `play` in this round, for
  re-decide and re-play with the same device profile and language). `engine.ts` exports `ChannelPlayRequest` as the
  generated schema type. Callbacks, `LiveEngine`, `LiveEngineFactory = (play, host) => LiveEngine` and
  `LiveEngineUnavailable` are unchanged. The page takes `services` from `useServices()`, builds the body once per round,
  sends exactly that object and hands it to the host.
- **`StitchPlay(NowView Now, DecideResponse? Decision, int PreloadLeadSeconds)`**, `PreloadLeadSeconds` =
  `LiveTv:PreloadLeadSeconds`, required without a default. **Null-decision rule:** null when the program at the server
  time has no item (dead air, the running program of a purged item), or when `decide` through the channel refuses its
  item as not playable at all: 404 `item.not_found` (removed, outside the decide window), 409 `playback.not_playable`,
  `playback.parts_unavailable` or `playback.parts_incompatible` (the item exists but has no playable file or parts). No
  session is opened then, the answer is 200 and the client shows the slate until `Now.Program.EndsAt`. A null decision
  is never an error, also when `Now.Program.ItemId` is set. Every other decide failure (limits, transcode space,
  bitrate, profile) keeps its status and code; the play handler never answers 404 except `channel.not_found`.
  - While the engine plays at the planned position (not time-shifted), a later `decide` of the stitch engine refused
    with the same not-playable set shows the slate for that program, then the next one. Time-shifted, the pause
    fallback below re-tunes instead.
  - `m6-stitch` implements the mapping and tests its behaviour; `ChannelPlayDispatchTests` pins the wire shape (a
    present JSON `null`, for a program without and with an item).
- **Live HLS viewer DTOs** (`LiveTvViews.cs`, no route yet): `LiveProgressRequest(DateTimeOffset At, bool Paused)`
  (`At` = program date-time on screen), `LiveTimeshiftRequest(DateTimeOffset At)` (`At` <= now and at or after the
  start of the viewer's last content program, i.e. within the current content program or the last content program
  before it; filler programs never count; otherwise 404 `request.not_found`), `LiveTimeshiftView(string Url, string
  Rev, DateTimeOffset StartsAt)` (signed shift playlist URL; `Rev` identifies one shift stream of the viewer;
  `StartsAt` = program date-time of the first shift segment). Until `m6-livehls` maps the routes they are not in
  `openapi.json`.
- **Viewer route contract (binding for `m6-livehls`)**, under `/live/{channelId}/viewers/{viewerId}`, signed in, tag
  `livetv`, in `LiveStreamEndpoints.cs` (owned by `m6-livehls`, which also flips the `LiveTvApiTests` rows):
  - `POST .../progress` (`reportLiveProgress`, body `LiveProgressRequest`) -> `SessionView`;
  - `POST .../timeshift` (`startLiveTimeshift`, body `LiveTimeshiftRequest`) -> `LiveTimeshiftView`; 404
    `request.not_found` (`At` outside the range), 429 `playback.limit_reached`;
  - `DELETE .../timeshift` (`stopLiveTimeshift`) -> 204, or 429 `livetv.capacity`;
  - `DELETE` on the viewer itself (`leaveLiveChannel`) -> 204;
  - a foreign, unknown or other-channel viewer gives 404 `playback.session_not_found` on every route.
  - Shift streams are keyed by viewer id plus `rev` (developer decision 2026-12-02; "Stream URL forms" is corrected).
- **Editor APIs** (`ILiveTvChannels.OptionsAsync` and `EditorUsersAsync`, implemented in
  `LiveTvChannelService.Editor.cs`; routes in a second group `/livetv` inside `ChannelEndpoints.MapChannelEndpoints`,
  signed in, 401 otherwise):
  - `GET /livetv/options` (`getLiveTvOptions`): `LiveTvOptionsView(Profiles, DefaultTimeZone, CanCreateChannels)`
    with `LiveTvProfileView(Key, Width, Height, Fps, VideoBitrate)` in configured order, the default time zone
    resolved exactly like `POST /channels` without `timeZone`, and the caller's effective create right
    (`CreatorRights.CanCreateAsync`). Profiles and the default time zone are visible to every signed-in user, guests
    included (low risk; the zone hints at the operator's region).
  - `GET /livetv/users` (`listLiveTvEditorUsers`): the editor user directory, see "Rating, access and visibility".
    `LiveTvUserView(Id, Name)`, `Name` = the sign-in name (there is no separate display name).
  - `GET /channels`: `ChannelSummary.canEdit` (admin or owner, the rule of `ChannelView.canEdit`; a member of a
    `selected` channel sees it but cannot edit it).
  - Disabled members: a stored member id missing from the editor user directory (disabled since) must be dropped by
    the client before a `PATCH` with `memberIds`; the server refuses it with 400 `request.invalid`, field `memberIds`.
- **Generated integers:** integer members of these DTOs (`width`, `height`, `fps`, `videoBitrate`,
  `preloadLeadSeconds`) generate as `number | string` in `schema.gen.ts`, like every integer of the API; clients
  coerce with `Number(...)`.
- **Session start position for the watched rule** (`ProgressSink`): see "Sessions and history (S5)". A channel tune-in
  past the threshold never writes a `PlayEvent`; both playback plans rely on it instead of changing `ProgressSink`.
- **Developer decisions of 2026-12-02, implemented by wave 2:**
  - **Client stitching pause:** resume continues time-shifted from the paused position (programs keep following in
    order, state `timeshift`, `canGoLive` true); "Back to live" re-tunes to the planned position. When `decide` for the
    resumed or the next time-shifted program refuses it with the not-playable set of the null-decision rule (outside
    its decide window, removed, no playable file), the engine re-tunes to the planned live position like `goLive()`,
    reports state `playing` and shows no error. A time-shifted program without an item shows the slate for its length.
    While playing at the planned position (not time-shifted), a later `decide` refused with the same set shows the
    slate for that program, then the next one.
  - **Live HLS segment numbering:** media sequence numbers on a fixed `LiveTv:SegmentSeconds` grid counted from
    `Channel.Epoch` (segment `n` covers `[Epoch + n x SegmentSeconds, Epoch + (n + 1) x SegmentSeconds)`), keyframes
    forced at every grid point, `EXT-X-DISCONTINUITY` only where the init differs from the previous segment's.
    `EXT-X-PROGRAM-DATE-TIME` of a segment = the start of its first fragment: equal to the cell start, except in a cell
    whose leading fragments were dropped because the init changed, where it is the new program's start; `#EXTINF` =
    the actual duration.
  - **Shift stream key:** viewer id plus `rev`.
  - **Track rules in client stitching:** `decide` with `channelId` applies the channel's audio language
    (`AudioLanguage`) and subtitle rule (`SubtitleRule`, `SubtitleLanguage`) like the live HLS run does; the user's
    track preferences (playback prefs, show preferences) do not override them (implemented by `m6-stitch`). Since
    D143 an audio pin of (channel, item) comes before the language rule; a track named in the request still wins.
  - **Logo `Intermittent`:** one shared paragraph in "API" (Logo), so neither wave 2 plan edits it; wave 2 plans add
    only their mode note inside their own sections.
  - **Late progress and timeshift range (live HLS):** a late progress report (for a program before the viewer's
    current one) and the allowed range of `LiveTimeshiftRequest.At` refer to the viewer's last content program;
    filler programs never count.
    Live HLS as implemented (`m6-livehls`): the last content program is kept per viewer in memory (lost on a restart,
    which ends every live session anyway); a late report for it reaches only the sinks with its ended session, and a
    timeshift `at` before its start is 404 `request.not_found`.
  - **E2E channel numbers:** `m6-web` 7000-7099, `m6-livehls` 8000-8099, `m6-stitch` 9000-9099, with offset +0, +10,
    +20, +30 per Playwright project (`prefix-livetv`, `prefix-livetv-webkit`, `lan-livetv`, `lan-livetv-webkit`),
    through `createChannel({ number })` (`web/e2e/livetv.ts`; a 409 `channel.number_taken` throws).
  - **Common wave 2 rule** (binding for `m6-stitch`, `m6-livehls` and `m6-web`): before `plan-cli merge` each plan
    merges the current `main` into its plan branch, keeps both sides in shared docs (LIVE_TV, ROADMAP,
    `web/CLAUDE.md`, `web/e2e/CLAUDE.md`, `docs/release/TESTPLAN.md`, rewriting a shared line so it states both
    plans; prefer new bullets per plan over editing shared single-line bullets), regenerates `docs/api/openapi.json`
    and `web/src/api/schema.gen.ts` on the merged tree, runs `npm run api:check` and a quick verify on exactly that
    tree. Every build and test command uses at most 2 cores (`--max-threads 2`, `-m:2`, vitest `--maxWorkers=2`,
    Playwright `--workers=2`, FFmpeg in tests `-threads 1`); at most 7 agents across wave 2 at once.
- **Glossary** (rows added to the table at the top): "timeshift (client stitching)" = playing behind the planned
  position through normal sessions; "shift stream" = the per-viewer live HLS transcode of a timeshift.

**Ownership in wave 2** (rows built from the `claims:` of the three wave 2 plans; replaces the table of wave 0d):

| Owner | Files |
|---|---|
| Frozen (ended with the M6 acceptance, 2026-12-04; D143) | `ISessionTransitions.cs`, `SessionRegistry.cs`, `SessionRules.cs`, `PlaybackSessionStore.cs`, `PlaybackCaller.cs`, `ChannelPlayEndpoints.cs`, `ItemVisibilityTests.cs`, `LivePlayRig.cs`, `ClientAddressFilter.cs`, `SessionStoreHook.cs`, `PlaybackHarness*`, `web/src/livetv-player/engine.ts`, the page (`web/src/pages/livetv-player.tsx`), `page.css` and `page.test.tsx`, `web/e2e/livetv.ts`, `web/e2e/livetv.setup.ts`, `web/playwright.config.ts`; since wave 0e also `src/Snugshelf.Core/LiveTv/LiveTvViews.cs`, `src/Snugshelf.Core/LiveTv/LiveTvContracts.cs`, `src/Snugshelf.Server/Api/ChannelEndpoints.cs`, `src/Snugshelf.Streaming/LiveTv/Schedule/Api/LiveTvChannelService.*.cs`, `ChannelApiTests.cs`, `LiveTvOptionsApiTests.cs`, `ChannelPlayDispatchTests.cs`, `src/Snugshelf.Streaming/Progress/ProgressSink.cs`, `ProgressTests.cs` |
| `m6-stitch` | `src/Snugshelf.Streaming/LiveTv/Stitch/**`, `src/Snugshelf.Streaming/Playback/DecideFlow.cs`, `src/Snugshelf.Core/Playback/PlaybackApi.cs`, `tests/Snugshelf.IntegrationTests/LiveTv/Stitch/**`, `tests/Snugshelf.Streaming.Tests/LiveTv/Stitch/**`, `web/src/livetv-player/stitch.ts`, `stitch.test.ts`, `stitch.css`, `LiveChrome.tsx`, `LiveChrome.test.tsx`, `web/src/i18n/locales/{de,en}/livetv-player.json`, `web/e2e/livetv-stitch.spec.ts`, every file of `web/src/player/` except `hls.ts` (listed one by one in its `claims:`, including `CLAUDE.md` and `controls.CLAUDE.md`) |
| `m6-livehls` (also the section "Live HLS (`m6-livehls`)" of this file) | `src/Snugshelf.Streaming/LiveTv/Runs/**`, `src/Snugshelf.Server/Api/LiveStreamEndpoints.cs`, `src/Snugshelf.Server/Playback/MediaSessionFilter.cs`, `src/Snugshelf.Core/Security/MediaUrls.cs` (`l1`), `tests/Snugshelf.IntegrationTests/LiveTv/Runs/**`, `tests/Snugshelf.Streaming.Tests/LiveTv/Runs/**`, `tests/Snugshelf.IntegrationTests/LiveTv/LiveTvApiTests.cs` (moved from wave 0e), `tests/Snugshelf.Core.Tests/MediaUrlViewerTokenTests.cs`, `src/Snugshelf.Server/Logging/LogMasking.cs`, `tests/Snugshelf.Server.Tests/LogMaskingTests.cs`, `web/src/livetv-player/liveHls.ts`, `liveHls.test.ts`, `liveHls.css`, `web/src/player/hls.ts` (a separate `LiveHlsLike`/`loadLiveHls`, `HlsLike` unchanged), `web/src/i18n/locales/{de,en}/livetv-live.json`, `web/e2e/livetv-livehls.spec.ts`, `web/e2e/serve.mjs`, `.gitlab-ci.yml` |
| `m6-web` | `web/src/livetv/**`, `web/src/pages/livetv.tsx`, `livetv.test.tsx`, `web/src/routes/livetv.tsx`, `web/src/routes/CLAUDE.md`, `web/src/i18n/locales/{de,en}/livetv.json` and `livetv-filler.json`, `web/src/pages/settings.tsx`, `settings.test.tsx`, `users.tsx`, `users.test.tsx`, `web/src/i18n/locales/{de,en}/settings.json` and `users.json`, `web/e2e/livetv-web.spec.ts`, `web/e2e/a11y.spec.ts` |
| Shared (all three, per the common wave 2 rule) | `docs/features/LIVE_TV.md`, `docs/features/PLAYBACK.md`, `docs/ROADMAP.md`, `docs/api/openapi.json`, `web/src/api/schema.gen.ts`, `web/CLAUDE.md`, `web/e2e/CLAUDE.md`, `src/Snugshelf.Server/Api/CLAUDE.md`, `src/Snugshelf.Streaming/CLAUDE.md`; also `docs/release/TESTPLAN.md` (`m6-livehls`) and `docs/sprache.md` (`m6-web`) |

**End of the freeze (D141, 2026-12-05):** all three wave 2 plans are merged, so plan `unified-player` lifted the freeze
of the web player files of the "Frozen" row: `web/src/livetv-player/engine.ts`, the page
(`web/src/pages/livetv-player.tsx`), `page.css`, `page.test.tsx`, `web/e2e/livetv.ts` and `web/playwright.config.ts`
change like any other file from now on (section "Unified player").

New test helpers go into each plan's own files.

### Wave 2: client stitching (`m6-stitch`)

Plan `m6-stitch` (2026-12-02), server in `src/Snugshelf.Streaming/LiveTv/Stitch/` (module notes in its `CLAUDE.md`),
web in `web/src/livetv-player/stitch.ts` and `LiveChrome.tsx`. It builds on "Decision: client-stitching viewer" and
"Wave 0e additions".

- **Decide window (`decide` with `channelId`):** the channel must be visible to the caller (404 `channel.not_found`,
  the body of every live TV route). The item must be the item of a program of that channel with
  `startsAt <= now + LiveTv:PreloadLeadSeconds + 30 s` and `endsAt > now - Playback:StreamIdleHours` (both strict),
  otherwise 404 `item.not_found`; a removed item answers the same. Among several airings of the same item (a bumper
  after every movie) the one covering `now` wins, else the earliest starting at or after `now`, else the latest before.
  The item is read without the library filter (`ChannelProgramItems`), so a filler clip plays for a viewer without
  access to the clip library; without `channelId` the same clip answers 404.
- **Version:** a `mediaVersionId` in the request wins; else the program's `MediaVersionId` when it is an existing,
  not removed version of the item; else the default version (`MediaParts.DefaultVersion`).
- **Track rules (D-13 of the plan, the live HLS rule):** a track the request names wins. Otherwise the channel decides,
  never the viewer's playback prefs, show preferences or UI language:
  - audio: the first track of `AudioLanguage`, default flag first, then index; none of that language or no
    `AudioLanguage` -> the source default audio (default flag, else the first). This tie-break is the live HLS one,
    not the decider's (which prefers a device-playable track of the language); a chosen track that is not the file's
    browser default remuxes like any chosen track (reason `audio_track_not_default`);
  - subtitles: `Off` -> none; `Forced` -> the forced track in the language of the chosen audio track (a requested
    audio track decides that language); `Language` -> a track of `SubtitleLanguage`, non-forced before forced; then
    text before image, default flag, index; a track of unknown format is never chosen; empty or missing
    `SubtitleLanguage` -> none.
  - The choice is marked carried, so a channel `decide` never writes series preferences; the session-track carry-over
    on re-decide (D133) applies unchanged.
- **Preloads (`preloadFor`):** requires `channelId` and no `sessionId`. The anchor (read without tracking) must be open,
  of the same user and device, `Role = Normal` and of the same channel, otherwise 409 `playback.preload_invalid`; then
  the session opens `Preloaded` (a second preload of the device ends the first `Replaced`). Accepted race: the anchor
  ends between the check and the open; the preload then opens without a current session and its first progress
  promotes it.
- **Session of a channel `decide`:** without `sessionId` it opens a `Normal` session with `ChannelId` that replaces
  the device's open sessions (`Device` replacement); with `sessionId` the old re-decide path keeps role and channel.
  Without `channelId` nothing changed.
- **Play handler (`StitchPlayHandler`):** a missing or invalid `deviceProfile` answers 400 `playback.profile_invalid`
  before `now`, also for an item-less program. `now` failures pass through (404, 503). An item-less program answers 200
  with `decision` null; otherwise `decide` with `channelId` at `positionTicks = (inPointMs + offsetMs) x 10,000`,
  the request's profile, `maxBitrate` and `uiLanguage`. The null-decision failures of "Wave 0e additions" answer 200
  with `decision` null and open no session; every other failure keeps status, code and message. Every answer carries
  `preloadLeadSeconds`.
- **Engine (`createStitchEngine`):**
  - Two `video.stitch-video` elements (the visible one and the standby one holding the preloaded next program),
    `div.stitch-slate`, `div.stitch-overlay` (children belong to React portals). Server clock offset from
    `stitch.now.serverTime` at creation.
  - **Preload point:** `max(outPoint - preloadLeadSeconds, becameCurrentAt)` on the element position;
    `becameCurrentAt` = the moment the first progress of that session answered 200, so a short program's preload
    waits for its own promotion. Preload = `now?at=` the next program's start, then `decide` with `preloadFor`,
    loaded paused. A failure other than a null-decision failure (a 401 included) is retried once after 1 s; a
    null-decision failure makes that program a slate (time-shifted: re-tune). Only a missing preload at the out-point
    re-tunes.
  - **Out-point:** a 50 ms timer on the element position. The swap happens at once (standby shown and played,
    nothing awaited); then the old session's final progress (`outPointMs x 10,000`) is sent and settled (failure
    ignored), then the new session's first progress, then the old reporter stops. `ended` before the out-point holds
    the last frame.
  - **Session tracking:** current `replaced`/`stopped` -> `onEnded(reason)`; `revoked` -> re-tune; `timeout` ->
    re-tune (while paused: remembered, on resume `decide` with `channelId` at the paused position, re-tune to live on a
    null-decision failure); `advanced` -> ignored when the preload just became current, else re-tune; a preload that
    ends for any reason is dropped and preloaded again at the next preload point (at once inside the lead), never a
    re-tune or `onEnded`.
  - **Slate:** an item-less program, or one `decide` refused with a null-decision failure, shows the slate until its
    `endsAt`; a re-tune never runs twice for the same program. The slate re-checks `now` on a `channel` event with
    `change = programs` of its own channel and every 60 s.
  - **Re-tune:** final progress of the current session (when still tracked), then `now` and `decide` with `channelId`
    at the planned position. `now` 404 is retried once after `stallSeconds` (a schedule edit sets the rating stale
    until its job ran), a second 404 ends `gone`; 401 `auth.token_revoked` -> `revoked`; 429
    `playback.limit_reached`/`livetv.capacity` -> `limit`; 429 `playback.transcode_space` and other refused codes ->
    `onError(code)`. A media error of the visible element re-tunes once per program; the second one ends that session
    (`DELETE`, once) and shows the slate, and the program is never tuned again (also not by the slate re-check).
    Never `POST play`.
  - **Pause and timeshift (D-12 of the plan):** `pause()` pauses the visible element and reports `paused`; resume
    plays on from the paused position and reports `timeshift` while the planned position minus `shownAt()` exceeds
    1 s, else `playing`; following programs are preloaded and swapped by the element position; `goLive()` re-tunes.
  - **Correction seeks:** after the first frame of a tune-in and after every program swap, at most two seeks within 5 s,
    only when |shown - planned| > 500 ms and the program has more than 2 s left, never while time-shifted. Target =
    planned + the expected seek latency. First correction: in direct play (after a tune-in, a re-tune or a swap) the
    measured seek latency of the engine's last correction seek, 0 before the first measurement; in remux/transcode
    the load-to-first-frame latency after a tune-in or re-tune and the engine's last measured seek latency after a swap
    (the swap-to-first-frame time before the first measurement; developer decision 2026-12-03). Second correction: the
    measured seek latency of the first. Capped at 2 s. `shownAt()` keeps the value from before a seek while `seeking`.
  - **Autoplay:** when `play()` is refused with `NotAllowedError`, the engine mutes itself, fires `stitch-muted` on
    the overlay and retries once; any other failure is not retried.
  - **Start order:** a tune-in (also after channel up or a re-tune) calls `play()` only on the first `canplay` outside
    a seek, else on the next `seeked`, like live HLS: on Linux WebKit a `play()` overlapping the hls.js start seek was
    refused with `NotSupportedError` and the page closed (E2E, 2026-12-05). Resume keeps its direct `play()` (user gesture).
- **Chrome (`LiveChrome.tsx`):** live badge, channel up/down by number with wrap (`ArrowUp`/`PageUp`,
  `ArrowDown`/`PageDown`), `m` mute, no seek bar and no second pause control (the now/next overlay and its `i` key of
  this wave were removed by D142).
  Superseded by D141 (section "Unified player"): buttons, keys and the badge moved to the shared controls of the page;
  client stitching shows a non-interactive progress of the running program instead of a seek bar. D142 removed now/next
  and the `i` key.
  Subtitles: `SubtitleOverlay` portaled into the stitch overlay, remounted per session; the engine adds the text
  `<track>` elements of the decision; image subtitles are burned in by the transcode path. Texts below
  `livetvPlayer.chrome.*` in `livetv-player.json`.
- **Logo:** `img.livetv-logo.livetv-logo-<position>` in the stitch overlay, rule `logoVisible(mode, program,
  shownAtMs)` (API > Logo).
- **Page test:** `web/src/livetv-player/page.test.tsx` (frozen by wave 0d until D141) was changed by this plan in two places: the
  render harness gets a `QueryClientProvider` (the chrome queries channels) and the controls check is scoped to
  `.livetv-player-controls` buttons; the "not available yet" case is narrowed to live HLS, because client stitching
  now plays.
- **Measured (E2E `livetv-stitch.spec.ts`, T4 runs, macOS, generated media):** `worstMs` Chromium tune-in 75 to
  130 ms, boundary 144 to 236 ms; WebKit tune-in 471 to 483 ms, boundary 263 to 293 ms; cold start 623 to 958 ms.

### Entities (both providers, one migration `AddLiveTv`)

All ids are `Guid` unless noted. Every table with an item FK brings an `IItemPurgeParticipant` and an
`IItemMergeParticipant` (`src/Snugshelf.Data/CLAUDE.md`). Every table with a user FK takes part in user deletion
(`IUserDeletionStep`).

| Entity | Columns | Keys and indexes | FK delete | Purge / merge / user deletion |
|---|---|---|---|---|
| `Channel` | `Id`, `Number` (int), `Name` (max 200), `Description?` (max 2000), `OwnerUserId`, `Visibility` (`Private`, `AllUsers`, `Selected`), `Playback` (`Default`, `ClientStitching`, `LiveHls`), `Seed` (long), `Epoch` (UTC), `TimeZone` (IANA id), `RoundStartMinutes?` (5 to 60, divides 60), `ProfileKey`, `LowProfileKey?`, `AudioLanguage?`, `SubtitleRule` (`Off`, `Forced`, `Language`), `SubtitleLanguage?`, `LogoHash?`, `LogoPosition` (`TopLeft`, `TopRight`, `BottomLeft`, `BottomRight`), `LogoMode` (`Always`, `Intermittent`), `AgeRating?` (int), `HasUnrated` (bool), `RatingStale` (bool), `CreatedAt`, `UpdatedAt`, `Version` | unique `Number`; index `OwnerUserId` | `OwnerUserId` RESTRICT | user deletion step deletes the owner's channels (cascades below) and revokes open sessions of them |
| `ChannelMember` | `ChannelId`, `UserId` | key (`ChannelId`, `UserId`); index `UserId` | both CASCADE | user deletion via cascade |
| `ChannelLibrary` (derived) | `ChannelId`, `LibraryId`, `IsClipLibrary` | key (`ChannelId`, `LibraryId`) | both CASCADE | written by `channel-schedule` |
| `ScheduleBlock` | `Id`, `ChannelId`, `Index`, `Days` (bit mask Mon..Sun), `StartLocal` (time of day), `Name?` | unique (`ChannelId`, `Index`) | `ChannelId` CASCADE | none |
| `ScheduleEntry` | `Id`, `BlockId`, `Index`, `SourceKind` (`Movie`, `Episode`, `Season`, `Show`, `Playlist`), `SourceItemId?`, `SourcePlaylistId?`, `Order` (`Chronological`, `Shuffle`, `Random`), `PlayMode` (`One`, `Count`, `Duration`, `Flood`), `Count?` (1 to 100), `DurationMinutes?` (5 to 1440), `FixedStartLocal?`, `MinRepeatDistance?`, `CustomTitle?` (max 200), `KeepMultiPartTogether` (bool) | unique (`BlockId`, `Index`); index `SourceItemId`; index `SourcePlaylistId` | `BlockId` CASCADE; `SourceItemId` RESTRICT; `SourcePlaylistId` CASCADE | purge: deletes entries of the item and enqueues `RebuildFrom`; merge: repoints to the target |
| `SourcePosition` | `EntryId`, `Round` (int), `Index` (int), `RoundSeed` (long), `RoundStartedAt` (UTC, wave 0b: start of the current round; a `Chronological` or `Shuffle` round holds exactly the items with `Item.CreatedAt <= RoundStartedAt`), `UpdatedAt` | key `EntryId` | `EntryId` CASCADE | none (no item FK) |
| `FillerPreset` | `Id`, `OwnerUserId`, `Name`, `Role` (`PreRoll`, `MidRoll`, `PostRoll`, `Tail`, `Fallback`, `Ident`), `Condition` (`Always`, `KindChange`, `SeriesChange`), `MidRollMode?` (`Chapters`, `Interval`), `IntervalMinutes?` (5 to 120), `MinSpacingMinutes` (default 8), `ClipCount` (1 to 10), `Order` (`Shuffle`, `Random`, `Chronological`), `ClipLibraryId?`, `ClipTag?` (max 100) | index `OwnerUserId` | `OwnerUserId` RESTRICT; `ClipLibraryId` CASCADE | user deletion deletes the owner's presets not used by another owner's channel, otherwise moves them to that channel's owner |
| `ChannelFiller` | `Id`, `ChannelId`, `Role`, `FillerPresetId`, `BlockId?` (null = channel-wide) | key `Id`; unique (`ChannelId`, `Role`) where `BlockId IS NULL`; unique (`ChannelId`, `Role`, `BlockId`) where `BlockId IS NOT NULL` | `ChannelId` CASCADE; `FillerPresetId` CASCADE; `BlockId` CASCADE | none |
| `ChannelProgram` | `Id` (long), `ChannelId`, `StartsAt` (UTC), `EndsAt` (UTC), `ItemId?`, `MediaVersionId?`, `InPointTicks`, `OutPointTicks`, `Role` (`Content`, filler roles), `EntryId?`, `GroupId` (long: assigned by the engine per channel, equal for a content program and its fillers; not a reference to `Id`), `Title` (max 300) | unique (`ChannelId`, `StartsAt`); index `ItemId`; index (`ChannelId`, `EndsAt`) | `ChannelId` CASCADE; `ItemId` SET NULL; `MediaVersionId` SET NULL; `EntryId` SET NULL | purge: see "Removed media, edits and access changes"; merge: repoints every row (past and future) to the target |
| `ChannelAudioPin` (D143) | `Id`, `ChannelId`, `ItemId`, `StreamIndex` (int), `Language?` (max 35, normalized), `Title?` (max 300, trimmed, empty = null), `Channels?` (int), `CreatedAt`, `UpdatedAt` | unique (`ChannelId`, `ItemId`); index `ItemId`; at most 1000 per channel | `ChannelId` CASCADE; `ItemId` CASCADE | purge deletes the item's pins; merge drops source pins whose channel already pins the target, then repoints (counter `livetv.audioPins`); channels that only pin an item are locked by merge and purge but never rebuilt; user deletion by cascade; part of the channel export |
| `MediaChapter` | `Id` (long), `MediaFileId`, `Index`, `StartTicks`, `EndTicks` (both part-local, from the start of the file), `Title?` (max 512) | unique (`MediaFileId`, `Index`) | `MediaFileId` CASCADE | none (file-level, follows `MediaFile`) |
| `MediaFile.ChaptersProbedAt?` | marker so the backfill does not re-probe files without chapters | none | none | none |
| `ClipTag` | `ItemId`, `Tag` (max 100, lower case), `Source` (`Folder`, `Manual`) | key (`ItemId`, `Tag`); index `Tag` | `ItemId` CASCADE | purge: the Live TV participant deletes the rows of the purged items; merge: union of tags (target wins on a duplicate) |
| `PlaybackSession` (changed) | new `ChannelId?`, `Role` (`Normal`, `Live`, `Preloaded`), `Mode` gains `Live`, `EndReason` gains `Advanced` | indexes as in "Sessions and history" | `ChannelId` SET NULL | existing participants |
| `User` (changed) | new `CanCreateChannels` (bool, default false) | none | none | none |
| `ServerSettings` (changed) | new `LiveTvCreators` (`Admins`, `AdminsAndAllowed`, default `Admins`), `LiveTvDefaultPlayback` (`ClientStitching`, `LiveHls`, default `ClientStitching`) | none | none | none |

- **Item kind and library type:** `ItemKind.Clip` and library type `clips`. A clip has one `MediaVersion` and one
  `MediaFile` like a movie.
  - Tags come from folder names below the library root plus manual tags. Folder tags = every folder segment between
    the library folder and the clip's file (`ClipRules.FolderTags`, through `ClipTags.Normalize`, a rejected segment
    gives no tag); every tag the path derives is `Folder`, the rest `Manual`. The scan replaces folder tags and keeps
    manual ones, `PUT /clips/{itemId}/tags` replaces manual tags and keeps folder ones (one rule: `ClipTagSync`). A clip
    without any file keeps its folder tags. A moved clip is a new item (anchor = path): its manual tags stay with the
    old item and are lost (decided 2026-12-02, no move detection).
  - The default age rating of a clip library is the setting `DefaultAgeRating` in `Library.Settings` (API
    `defaultAgeRating`, 0/6/12/16/18 or null, only on clips libraries); absent or null = not rated (D135 (4) amended
    2026-12-02: `EffectiveAgeRating` null, `UnratedPolicy` applies, the channel gets `HasUnrated`). The per-clip
    override is `ContentRating` through `PATCH /items/{id}` (evaluated to `Item.AgeRating`);
    `EffectiveAgeRating = AgeRating ?? library default` (`ClipRules.Effective`), applied by the scan, the metadata
    refresh, the item edit and a default change (enqueues `metadata-refresh` of the library).
  - Clips are excluded from browse, search, hubs, history, deletion rules and import by their kind.
- **Programs are a cache:** they are rebuilt from blocks, entries and positions. Backups include them; nothing else
  depends on them except open sessions (`ChannelId` and item).

### Rating, access and visibility

- **Stored rating:** `Channel.AgeRating` is the maximum `EffectiveAgeRating` over every item the channel can play
  within the horizon and beyond. That covers every item reachable from its entries (all episodes of a series
  source) plus every clip its filler presets can pick. `HasUnrated` is true if any of them has no rating.
  Since `m6-schedule` both sets are what the engine may schedule for the owner (decision BLK-3), so the rating never
  exceeds the owner's limit. A clip without an own rating from a clips library without `DefaultAgeRating` is unrated,
  so a channel using such clips carries `HasUnrated` (`m6-clips` decision).
- **Recompute:** the `channel-schedule` job recomputes in the same run that rebuilds programs. Triggers:
  - a schedule or filler edit
  - a scan or metadata change that adds an item to, or changes the rating of an item in, a source or clip library
    of the channel (event from the scan and metadata jobs, mapped by `ChannelLibrary` and `ScheduleEntry`)
  - a clip tag change
- **While stale:** any change that can raise the rating sets `RatingStale = true` first, and the channel is then
  visible only to its owner and admins until the job has run.
- **A viewer sees a channel when all of these hold:**
  - visibility: owner, admin, `AllUsers`, or listed in `ChannelMember` for `Selected`
  - the rating part of `ItemViewer` (`MaxAge` against `Channel.AgeRating`, `UnratedPolicy` against `HasUnrated`) allows it
  - the viewer has access to every non-clip library in `ChannelLibrary`
- **Clip libraries:** do not require viewer access (they are filler material), but count in the rating. The owner
  needs access to them when editing. At run time clips need no owner library access but respect the owner's rating
  (`MaxAge`, `UnratedPolicy`; decision N-MAJ-1): a preset keeps picking from a clips library the owner lost, also after
  an ownership transfer or the D136 (3) preset move.
- **Otherwise:** 404 `channel.not_found` on every endpoint (list, guide, `now`, play, logo, stream), with the same
  body as for a channel that does not exist.
- **Editor user directory** (`GET /livetv/users`, wave 0e, developer decision 2026-12-02): the users a channel editor
  may pick as members of a `selected` channel. Readers: admins, callers with the effective create right
  (`CreatorRights.CanCreateAsync`) and owners of at least one channel (owners keep editing after the right is revoked);
  guests follow the same rule; everyone else gets 403 `channel.edit_forbidden`, 401 without sign-in. It lists every
  existing, active, non-system user (guests included, the caller included; exactly the set the member validation
  accepts) as `LiveTvUserView(Id, Name)`, ordered by `NameKey`, unpaged like `GET /users`. `Name` is the sign-in name:
  these non-admins see the sign-in names of all users by design. The answer carries `Cache-Control: private,
  no-store`; sign-in stays protected by the `auth` rate limit and the failed-attempt throttle. A stored member id
  missing from the directory (disabled since) must be dropped by the client before a `PATCH` with `memberIds`; the
  server refuses it with 400 `request.invalid`, field `memberIds`.

### Time zone and daylight-saving rules

- Each channel has an IANA `TimeZone`. The default is `LiveTv:DefaultTimeZone`, which is the server's local zone
  when empty.
- Block starts, fixed starts and round start times are local times in that zone. Programs are stored in UTC.
- **Spring forward:** a local time inside the gap starts at the first valid instant after the gap. A block whose
  start falls into the gap starts at that instant.
- **Fall back:** an ambiguous local time uses its first occurrence. A block or fixed start never starts twice in
  the repeated hour; the repeated hour simply continues the running block.
- Round start times are computed in local time and then converted, so they stay on :00 and :30 locally across a
  change.
- Tests: a 7-day build over each change in `Europe/Berlin` and `America/New_York`, plus a zone without daylight
  saving.

### Schedule build rules

- **Overrun:** a content program is never cut for a fixed or block start. The start slips to the end of the running
  group (its post-roll included), and the following programs shift with it until the next round start time absorbs
  the delay (the padding shrinks). A fixed start that lies beyond the end of its occurrence is skipped there.
- **Fit (worst case):** a candidate group starts at the previous group's content end plus that group's worst-case
  post-roll (moved to the next round start when round starts are set); it fits when ident, pre-roll, content with its
  mid-rolls and its post-roll as if the condition held end at or before the limit (`Duration` window, next fixed start,
  occurrence end). A 58-minute group with a 2-minute post-roll never fits 60 minutes.
- **Stop rule:** a run materializes while the next program would start before `now + HorizonHours`. A group is laid
  out up to its last content segment; its post-roll, the padding after it and the next group belong to the next run,
  which first chooses the next content and then decides the post-roll. So incremental runs equal a one-shot build.
- **Padding:** with `RoundStartMinutes` set, the gap from the end of a content program (and its post-roll) to the
  next round start is filled by the `Tail` role. A gap no clip fits into is filled by `Fallback`, looped, the last
  loop cut.
- **Dead air (decision BLK-1):** without fallback clips, or when no entry yields content, the engine writes item-less
  `Fallback` programs (`ItemId` null, empty `Title`), each ending at the next round start or, without round starts, at
  the next local :00 or :30, so none is longer than 30 minutes; the timeline never has holes. `RebuildFrom(at)` cuts a
  running item-less fallback at the effective point (a cut that leaves no length deletes it).
- **Guide:** shows content programs only; their pre-, mid- and post-roll and tail are folded in by `GroupId`.
  `ScheduleEntry.CustomTitle` replaces the item title in the guide.

### Engine rules (`m6-schedule`)

Rules the work package of `m6-schedule` (2026-12-02) fixed where this file was silent. Code:
`src/Snugshelf.Streaming/LiveTv/Schedule/` (notes in its `CLAUDE.md`).

**Terms**
- **Group:** one content item with its ident, pre-roll, content segments, mid-rolls, post-roll and the `Tail` and
  `Fallback` programs after it up to the next group; all share one `GroupId`. Group ids grow with time per channel.
- **Unit:** what `Count` counts: an item, or a multi-part group of episodes (decision Q2).
- **Padding-only group:** padding without a preceding group (epoch start, empty occurrence, late start) gets its own
  `GroupId`; guide and channel list fold it to one entry with role `Fallback`, no item and an empty title.

**Calendar**
- Round starts are every instant whose local minute is a multiple of `RoundStartMinutes`, both passes of a repeated
  hour included, so they stay on local :00/:30 and zones with :30 offsets work.
- If two block occurrences resolve to the same instant (a gap moves one block onto another's start), the block with the
  later `StartLocal` wins and the other is skipped that day.
- A block occurrence runs from its start to the next block occurrence start of the channel. Entries play in index
  order and loop until the occurrence ends; the first build starts at the epoch inside the occurrence that contains it,
  with entry 0. No blocks or no playable content: padding only.

**Sources and the owner's view (decisions BLK-3, N-MAJ-1)**
- `Movie`/`Episode` = the item; `Season` = its episodes by number; `Show` = all episodes, seasons by number with season
  0 last (D123); `Playlist` = entries by `Position`.
- Eligible = not removed, `EffectiveAgeRating` allowed by the owner's viewer (`ItemViewer.AllowsRating`), a
  `MediaParts.DefaultVersion` over the non-removed versions that is `MediaParts.Playable`, and a runtime of at least 1 s
  (sum of the parts' `MediaFile.Runtime`, a single file falls back to `MediaVersion.Runtime`). Ineligible items are
  skipped and counted (`livetv.skipped`). A program plays that version; in/out points are on the version axis.
- The owner's full viewer decides what may be added (403 `channel.source_forbidden`) and what the engine schedules. The
  owner's library access is checked when editing only: an entry from a library the owner lost keeps playing and reads
  `sourceForbidden: true`.
- Clips: kind `Clip`, eligible like items, selected only through `ClipQueries.Matching` on the one clip item source
  `ChannelRatingCalculator.ClipItemSourceAsync` = `VisibleItemsFor(owner with every clips library)` (rating applies,
  library access does not). The trigger mapping (`AffectedChannelsAsync`, which channels a changed clip reaches) runs
  `ClipQueries.Matching` on the changed clip ids instead, because it spans every owner; it never picks or rates, the
  owner's rating is applied before `RatingStale` is set.
- A run whose owner has no viewer ends without writes (`livetv.ownerMissing`). A lowered owner `MaxAge` applies from the
  next run; programs already materialized keep airing up to `HorizonHours` (documented lag).

**Orders and positions**
- `Chronological` = source order; `Shuffle` = per round the items ordered by `Mix(RoundSeed, itemId)`, so existing items
  keep their relative order when one is added; `Random` = a seeded pick per index that never repeats one of the entry's
  last `MinRepeatDistance` content programs (capped at source size minus 1), also across runs (random history from the
  kept programs). `RoundSeed = Mix(Channel.Seed, EntryId, Round)`. Every random choice is SplitMix64 over
  `(seed, stable key)`, never `System.Random`, `HashCode` or `GetHashCode`.
- Start position `Round 0, Index 0` for every order (decision Q3, overrides S3 "Random Start Point"). A new round sets
  `RoundStartedAt` to the start of its first content program; `Reset` drops the positions, so the first content program
  after it sets `RoundStartedAt`. Positions count from a unit's first written content program.
- An entry whose source changed on a schedule `PUT` restarts at the start; an unchanged kept entry keeps its position.
- Multi-part units (decision Q2): consecutive episodes of one season whose titles are equal after removing a trailing
  part marker (`(1)`, `(I)`, `Part 1`, `Pt. 2`, `Teil 1`; roman numerals only after `Part`/`Pt.`/`Teil` or in
  parentheses) form one unit for `Season` and `Show` sources with `KeepMultiPartTogether`. A unit is placed whole (the
  fit rule over the sum of its groups), `Count` counts units, `Random` picks and `Shuffle` permutes units; a unit whose
  first group is kept is finished by the next run and is not lost for the rewind.

**Fillers**
- A block filler of a role overrides the channel-wide one. Pre-roll and ident check `Condition` against the previous
  content program (`KindChange`: kind differs; `SeriesChange`: show differs, a movie differs from every other item; no
  previous content = holds); the post-roll checks against the next content, decided when the next group is chosen.
- Ident (decision Q1): at the start of a group that starts on a block start or a round start, before the pre-roll,
  with its `Condition`; without round starts only at block starts.
- Mid-roll: at chapter starts on the version axis (`VersionChapters`, D88 offsets) or every `IntervalMinutes` when the
  mode is `Interval` or the item has no chapters; a break only at least `MinSpacingMinutes` after the content start or
  the previous break and before the content end. Each content segment is its own `Content` program; `ClipCount` clips
  per break.
- `Tail`: clips in preset order while the next one fits; when one does not, up to `ClipCount` further picks are tried
  (they use pick numbers even when they miss). Then `Fallback`: one clip looped, the last loop cut. Clips and items
  under 1 s never play.
- **Pick numbers:** a pick is a pure function of `(Channel.Seed, preset id, role, GroupId, pick number)`; the pick
  number counts the programs of that role already in the group (kept ones included), so a continued group picks what a
  one-shot build picks. `Chronological` takes clip `(GroupId * ClipCount + pick) mod n`: a role that plays `ClipCount`
  clips per group walks the list across consecutive groups without gaps or repeats, groups that skip the role skip
  clips, and extra `Tail` attempts may overlap the next group's clips. (The first rule, `walk mod n` with
  `walk = GroupId * 1024 + pick`, restarted every group at clip 0 for every n dividing 1024; fixed 2026-12-02.)
  `Shuffle` takes position `walk mod n` of the seeded permutation of round `floor(walk / n)`, `Random` a seeded pick
  per walk index, both with `walk = GroupId * 1024 + pick`.

**Resume, rebuild and caps**
- Suffix rule (decision N-BLK-1): the planner lays out a group from its original start and returns only the programs
  after the last kept one (a break with 1 of 3 clips kept emits 2; after a kept post-roll program its rest follows
  without re-evaluation; an unfinished content continues from its out-point). The continuation keeps `GroupId` and pick
  numbers; `GroupId` continues from the largest kept one.
- The builder passes the last kept content program's item as `ResumeState.LastContent` by id regardless of
  eligibility. A kept content program whose entry was deleted (`EntryId` null) counts as finished: its post-roll and
  padding use the channel-wide fillers and the next group starts with entry 0 of the occurrence. A running program with
  `ItemId` null (purged item) ends its group. A timeline that ended in the past restarts at now with stored positions.
- `RebuildFrom(at)` works at `max(at, now)` at job start, floored to whole ms (a merged older `at` never rewrites aired
  programs; decision N-MAJ-2). It keeps every program up to the end of the program running there (a content program is
  never cut), deletes later ones and rewinds each entry by the units it lost. The next content starts at the next round
  start when round starts are set (padding before it), else at the end of the kept program (decision N-MAJ-7). A
  rewind that crosses back into round r-1 restores `Round r-1` with round r's `RoundStartedAt`; an item added during
  the rewound part may then play once, and for `Shuffle` one played item may repeat and another be skipped (documented).
- Cap: one run writes at most 20,000 programs; a capped run stops after the last complete program without fill
  (`livetv.capped`, decision N-MAJ-4) and the ticker's next round continues, so the result equals an uncapped build.
- Times: every boundary and in/out point is a whole millisecond (exact on both providers). Titles: `CustomTitle`, else
  the movie or clip title, else `{show} - S{ss}E{ee} - {episode}`, truncated to 300; item-less programs have an empty
  title.

**Rating triggers**
- Schedule, channel (time zone, round minutes, owner) and preset writes set `RatingStale` first when they can raise the
  rating (schedule and preset writes always) and request `RebuildFrom(now)`.
- Module subscribers for `ItemsScanned`, `ItemsChanged`, `ItemsRemoved`, `ItemsMerged` and `ClipTagsChanged` add item
  ids to an in-memory pending set (above 10,000 ids it collapses to their libraries). A background processor maps them
  to channels, takes `channel:{id}` of all of them (sorted), then reads the stored rating, sets `RatingStale` only where
  a rise is possible (a rating above the stored one, or unrated while `HasUnrated` is false), publishes the narrowing
  after the commit and requests `RebuildFrom(now)`. Changes that arrived just before a crash stay unflagged until the
  ticker's first round recomputes every channel (documented).

**Decisions (2026-12-02; D numbers assigned by the M6 follow-up)**
- BLK-1 dead air grid; BLK-2 the `IFillerPlanner` contract, worst-case fit and per-group pick numbers; BLK-3 owner's
  view; N-MAJ-1 clips at run time; N-BLK-1 suffix rule; N-MAJ-2 to N-MAJ-5, N-MAJ-7 (`RebuildFrom` at `max(at, now)`,
  `LastContent`, cap without fill, whole multi-part units, content after an edit at the next round start); GAP-11 a
  preset's `Role` cannot change while a `ChannelFiller` uses it (400 `request.invalid`, field `role`).
- Q1 ident at block and round starts; Q2 multi-part markers (above); Q3 start at `Round 0, Index 0`.
- Q4 playlist edits: no new event. Every run that could first materialize a new playlist item recomputes the rating in
  the same transaction, so no program of it reaches a viewer under a stale rating; the stored rating lags until that
  run (about an hour with the ticker hysteresis).
- Q5 ownership transfer: entries on the previous owner's playlists and fillers with the previous owner's presets keep
  playing and read `sourceForbidden`; the new owner can only delete them. The engine applies the new owner's view from
  the rebuild the transfer requests.
- Q6 roadmap "Fillers" is ticked by `m6-schedule` (engine fillers, logo storage, signed URL, channel fields); the logo
  burn-in (`m6-livehls`) and the client overlay (`m6-stitch`) belong to those plans' acceptance.
- Q7 program retention: `housekeeping` step `channel-programs` (order 65) deletes programs that ended more than 8 days
  ago (a constant, longer than a weekly block occurrence plus a DST hour, which a resume reads), keeping per `Random`
  entry the programs of its newest `MinRepeatDistance` groups with content (the random history). Step `channel-logos`
  (order 88) deletes logo files older than 1 hour without a matching channel row and hash.

### Removed media, edits and access changes

- **A source item is removed while its program plays:**
  - The playback participant `streaming` revokes and deletes open channel sessions of that item like any session;
    the Live TV participant does not touch sessions.
  - The Live TV participant nulls `ItemId` and `MediaVersionId` of the running program only when it plays a purged
    item, deletes every program with `StartsAt > now`, and records `RebuildFrom(now)`.
  - Live HLS: the channel run switches to the fallback filler at the next segment, so the timeline keeps its
    timing.
  - Client stitching: the player gets 404 for the removed item, asks `now`, and gets the fallback filler.
  - If the source becomes empty, its entry is skipped and the guide shows the fallback.
- **An item is added to a source:** it is picked up by the next rebuild (triggered by the scan event); positions
  stay valid because they index into the ordered source.
  - The current round of a `Chronological` or `Shuffle` entry holds exactly the items with
    `Item.CreatedAt <= SourcePosition.RoundStartedAt` (wave 0b), so an item added during a round plays from the next
    round on; a new round sets `RoundStartedAt` to its start.
  - For `Chronological`, a new item before the current position plays only in the next round.
  - For `Shuffle`, the current round's permutation is kept and the item joins the next round.
- **Edits:**
  - Schedule and filler edits rebuild from the end of the running program; the running program is never cut. With
    round starts the next content starts at the next round start ("Engine rules (`m6-schedule`)").
  - A manual `Reset` sets all positions back to the start and rebuilds from now.
- **The creator loses access to a source library:**
  - The channel keeps playing for viewers who may see it.
  - The creator can no longer edit entries from that library (403 `channel.source_forbidden`), but can delete them.
  - The owner gets a warning in the channel's editor view.
- **The creation right is revoked** (`CanCreateChannels` false, or the setting changed to `Admins`): existing
  channels stay and remain editable by their owner; creating new ones is refused.
- **The creator is deleted:**
  - Their channels are deleted by the user deletion step and open sessions of them end with `Revoked`.
  - Admins can transfer ownership beforehand (`PATCH /channels/{id}` with `ownerUserId`, admins only).

### Settings

**Section `LiveTv`** (`settings.json`, `SNUGSHELF__LiveTv__*`; validated in `SettingsValidator`):

| Key | Default | Limits |
|---|---|---|
| `HorizonHours` | 48 | 6 to 168 |
| `MaxActiveChannels` | 0 = floor(cores / 2), at least 1 | 0 to 64 |
| `AheadSeconds` | 18 | 6 to 60 |
| `LeadSeconds` | 3 | 1 to 30 |
| `IdleSeconds` | 60 | 10 to 600 |
| `SegmentSeconds` | 6 | 2 to 10 |
| `WindowSegments` | 6 | 3 to 30 |
| `KeepSegments` | 2 | 0 to 30 |
| `PreloadLeadSeconds` | 10 | 3 to 60 |
| `PreloadTimeoutSeconds` | 120 | 30 to 600 |
| `DefaultTimeZone` | empty = server zone | IANA id |
| `Profiles` | `1080p` (1920x1080, 25 fps, 8 Mbit/s), `720p` (1280x720, 25 fps, 3.5 Mbit/s) | 1 to 8 entries; size, fps, video bitrate, audio 48 kHz stereo AAC 160 kbit/s |
| `Loudnorm` | true | bool |

**Admin settings in `ServerSettings`** (`GET`/`PUT /server-settings`): `LiveTvCreators` and `LiveTvDefaultPlayback`.

### Job, lock and event

- **Job kind `channel-schedule`:** one per channel (`MergeWhileQueued` only, D136). Operations: `Extend` (to
  the horizon), `RebuildFrom(at)`, `Reset`, `Recompute` (rating and `ChannelLibrary` only).
  - Load model (amended by `m6-schedule`): the module ticker `ChannelScheduleTicker` runs once per minute and
    requests `Extend` for a channel whose materialized end lies before `now + HorizonHours - 1 h`, and for every
    channel on its first round after the start (which also recomputes ratings the in-memory trigger set lost). The
    per-boundary request for watched channels and the 15-minute round of the contract are dropped: under the same
    1-hour hysteresis they could never fire earlier. Edits and the triggers above request `RebuildFrom(now)`. With the
    default 48 h horizon that is about one run per channel and hour; queued requests merge. A channel whose owner is
    disabled (disabling, unlike deleting, keeps the channels) is left out of every round: its run would end with
    `livetv.ownerMissing` and no writes, so it would otherwise be requested every minute. Enabling the owner makes it
    due on the next round (no programs, so its end lies below the edge).
  - Counters in `Job.Result`: `livetv.programs` (inserted), `livetv.dropped` (deleted), `livetv.skipped` (ineligible
    items and clips), `livetv.capped` (run stopped at 20,000 programs), `livetv.vanished` (channel row gone or FK
    failure on insert; the job ends `Succeeded`), `livetv.ownerMissing` (owner disabled or without a viewer; no
    writes).
  - It is not startable by a user directly; `Reset` is an endpoint.
- **Lock key `channel:{channelId}`:** rank 25, between `scan:{libraryId}` (20) and `cleanup-run` (30). It is held
  by `channel-schedule`, by channel edits and by the item purge participant for affected channels (returned from
  `LockKeysAsync`).
- **Client event `channel`:** `{ type: "channel", channelId, change: "updated" | "programs" | "removed" }`.
  - Visibility rule in `EventVisibility`: sent to every user who may see the channel by the rule above, plus its
    owner and admins.
  - `removed` also goes to everyone who could see it before the change, so lists drop it.
  - A `channel-schedule` run publishes `programs` after its commit when it deleted programs or inserted programs that
    start within 24 h of now (a plain `Extend` that only appends beyond 24 h publishes nothing), and `updated` (plus
    `removed` on a narrowing) when rating, stale flag or libraries changed.

### API (`/api/v1`, OpenAPI tag `livetv`)

| Endpoint | Request | Response | Errors |
|---|---|---|---|
| `GET /channels` | none | `ChannelSummary[]`: `id`, `number`, `name`, `logoUrl?`, `ageRating?`, `now` and `next` (`ProgramView`, each a folded group: content with its fillers, a padding-only group as `Fallback` without item), `canEdit` (admin or owner, wave 0e) | none |
| `POST /channels` | `ChannelCreate`: `name`, `number?`, `visibility`, `memberIds?`, `playback`, `timeZone?`, `roundStartMinutes?`, `profileKey`, `audioLanguage?`, `subtitleRule`, `subtitleLanguage?` | 201 `Channel` | 403 `channel.create_forbidden`, 409 `channel.number_taken`, 400 `request.invalid` |
| `GET /channels/{id}` | none | `Channel` (with `canEdit`) | 404 `channel.not_found` |
| `PATCH /channels/{id}` | partial `ChannelCreate` plus `version`; `ownerUserId` admins only | `Channel` | 404, 403 `channel.edit_forbidden`, 409 `channel.version_conflict` |
| `DELETE /channels/{id}` | none | 204 | 404, 403 |
| `GET /channels/{id}/schedule` | none | `Schedule`: `blocks[]` with `entries[]`, `fillers[]`, `version` | 404, 403 (owner and admins only) |
| `PUT /channels/{id}/schedule` | `Schedule` (full replace) | `Schedule` | 400 `schedule.invalid` (with field paths), 403 `channel.source_forbidden`, 409 `channel.version_conflict` |
| `POST /channels/{id}/reset` | none | 202 (job id) | 404, 403 |
| `PUT /channels/{id}/logo` | PNG or WebP body, at most 1 MiB and 1024 px per side | 200 `{ logoUrl }` | 404, 403 `channel.edit_forbidden`, 413 `logo.too_large`, 415 `logo.unsupported` |
| `DELETE /channels/{id}/logo` | none | 204 | 404, 403 |
| `GET /channels/{id}/audio-pins` (D143) | none | `ChannelAudioPinList`: `items` of `ChannelAudioPinView` (`itemId`, `title?` (guide title rule), `hidden` (item invisible to the caller or removed, then no title and `matched` null), `streamIndex`, `language?`, `trackTitle?`, `channels?`, `matched?` (resolves on every non-removed playable version)) | 404 `channel.not_found`, 403 `channel.edit_forbidden` |
| `GET /channels/{id}/audio-pins/{itemId}` (D143) | `mediaVersionId?` (default version when omitted) | `ChannelAudioTracks`: `itemId`, `title`, `mediaVersionId`, `versions` (`id`, `isDefault`, `width?`, `height?`, `runtimeTicks?`), `tracks` (embedded audio: `index`, `language?`, `title?`, `channels?`, `codec?`, `isDefault`), `pinnedIndex?`, `ruleIndex?` | 404 `channel.not_found`, `item.not_found`; 403 `channel.edit_forbidden`; 400 `request.invalid` (`mediaVersionId`) |
| `PUT /channels/{id}/audio-pins/{itemId}` (D143) | `ChannelAudioPinInput`: `streamIndex`, `mediaVersionId?` | 200 `ChannelAudioTracks`; under `channel:{id}`, idempotent; event `channel` `updated` when a row changed | 404, 403 as GET; 400 `request.invalid` (`streamIndex`, `mediaVersionId`); 409 `channel.audio_pins_full` (1001st pin) |
| `DELETE /channels/{id}/audio-pins/{itemId}` (D143) | none | 204 (also without a pin); event `channel` `updated` when a row was removed | 404 `channel.not_found`, 403 `channel.edit_forbidden` |
| `GET /channels/{id}/logo?v={hash}` | none | the image, `Cache-Control: private, max-age=31536000, immutable` | 404 |
| `GET /channels/{id}/now` | `at?` (UTC, default server time) | `NowView`: `serverTime`, `program` (`ProgramView`: `id`, `itemId?`, `title`, `role`, `startsAt`, `endsAt`, `inPointMs`, `outPointMs`), `offsetMs`, `next`; `program` is the raw program row covering `at` and `next` the row after it, not folded (players need the exact in and out points of fillers too) | 404, 503 `channel.schedule_pending` (job enqueued) |
| `GET /guide` | `from`, `to` (at most 24 h), `channelIds?` | `GuideChannel[]` with `programs[]` (folded groups: content with its fillers folded in; a padding-only group as `Fallback` without item) | 400 `request.invalid` |
| `GET /livetv/options` (`getLiveTvOptions`, wave 0e) | none | `LiveTvOptionsView`: `profiles` (`LiveTvProfileView`: `key`, `width`, `height`, `fps`, `videoBitrate`, configured order), `defaultTimeZone` (as `POST /channels` without `timeZone` stores it), `canCreateChannels` (the caller's effective right); every signed-in user | 401 |
| `GET /livetv/users` (`listLiveTvEditorUsers`, wave 0e) | none | `LiveTvUserView[]`: `id`, `name` (sign-in name) of every active non-system user, ordered by `NameKey`, `Cache-Control: private, no-store` (rule in "Rating, access and visibility") | 401, 403 `channel.edit_forbidden` |
| `POST /channels/{id}/play` | `mode?`, `profile?`, `deviceProfile?`, `maxBitrate?`, `uiLanguage?` (the device comes from the token) | live HLS: `LivePlay`: `viewerId`, `url` (playlist), `profile`, `serverTime`; client stitching: `StitchPlay`: `now` (`NowView`), `decision` (`DecideResponse` of the current program, or `null` by the null-decision rule of "Wave 0e additions"), `preloadLeadSeconds` (`LiveTv:PreloadLeadSeconds`) | 404 `channel.not_found` only, 429 `playback.limit_reached`, 429 `livetv.capacity`, 409 `livetv.bitrate_limit` |
| `POST /playback/decide` (changed, `m6-stitch`) | new `channelId?`, `preloadFor?` (rules in "Wave 2: client stitching (`m6-stitch`)") | unchanged shape | 404 `channel.not_found` (`channelId` unknown or not visible), 404 `item.not_found` (not the item of a program of the channel inside the decide window), 409 `playback.preload_invalid` (`preloadFor` without `channelId` or with `sessionId`; anchor unknown, ended, of another user or device, not `Normal`, or of another channel) |
| `GET/POST/PUT/DELETE /filler-presets[/{id}]` | `FillerPreset` | `FillerPreset` | `POST`: 400 `request.invalid`, 403 `channel.create_forbidden` (only `POST`; own presets stay editable after the right is revoked); `GET {id}`: 404 `filler_preset.not_found`; `PUT`: 400 `request.invalid` (also a role change while a channel uses the preset), 404, 409 `filler_preset.version_conflict` (also when channels keep starting to use the preset while the write locks them); `DELETE`: 204, 404, 409 `filler_preset.version_conflict` (same lock case) |
| `GET /clips` | `libraryId?`, `tag?` (normalized like `ClipTags.Normalize`), `q?` (title text, folded contains, at most 100 characters), `cursor?`, `limit?` (1 to 200, default 50) | `ClipPage`: `items` (`ClipView`: `id`, `libraryId`, `title`, `runtimeMs?`, `contentRating?`, `ageRating?`, `effectiveAgeRating?`, `tags[]` (`ClipTagView`: `tag`, `source`), `addedAt`), `nextCursor?`; keyset by (`SortKey`, `Id`), own cursor. Not removed clips the caller sees; a listed clip may have a missing file, consumers filter by presence | 401, 403 `channel.create_forbidden` (admins and channel creators, checked before 400), 400 `request.invalid` (limit, cursor, `tag` or `q` too long; empty `q=`/`tag=` = absent) |
| `GET /clips/tags` | `libraryId?` | `ClipTagCount[]`: `tag`, `count` (clips the caller sees), ordinal | 401, 403 `channel.create_forbidden` (admins and channel creators) |
| `PUT /clips/{itemId}/tags` | `string[]` (manual tags, at most 100, each through `ClipTags.Normalize`) | `string[]` (every tag of the clip, ordinal); `ClipTagsChanged` when the tag set changed | 401, 403 `channel.create_forbidden`, 400 `request.invalid` (missing or null body, more than 100 entries, a rejected entry), 404 `item.not_found` (unknown, not a clip, or not visible to the caller) |
| `POST /live/{channelId}/viewers/{viewerId}/progress` (`reportLiveProgress`, `m6-livehls`) | `LiveProgressRequest`: `at` (program date-time on screen), `paused` | `SessionView` | 401, 404 `playback.session_not_found` (foreign, unknown or other-channel viewer) |
| `POST /live/{channelId}/viewers/{viewerId}/timeshift` (`startLiveTimeshift`, `m6-livehls`) | `LiveTimeshiftRequest`: `at` | `LiveTimeshiftView`: `url`, `rev`, `startsAt` | 401, 404 `playback.session_not_found`, 404 `request.not_found` (`at` outside the range), 429 `playback.limit_reached` |
| `DELETE /live/{channelId}/viewers/{viewerId}/timeshift` (`stopLiveTimeshift`, `m6-livehls`) | none | 204 | 401, 404 `playback.session_not_found`, 429 `livetv.capacity` |
| `DELETE /live/{channelId}/viewers/{viewerId}` (`leaveLiveChannel`, `m6-livehls`) | none | 204 | 401, 404 `playback.session_not_found` |
| `GET /iptv/channels.m3u` (`getIptvPlaylist`, tag `iptv`, `m6-iptv`) | API key: `api_key` or `Bearer snk1_...` | M3U (`audio/x-mpegurl`), `private, no-store` | 401 `auth.unauthorized`, `auth.api_key_invalid`, 429 `auth.too_many_attempts` |
| `GET /iptv/guide.xml` (`getIptvGuide`, `m6-iptv`) | API key | XMLTV (`application/xml`), `private, no-store` | as above |
| `GET /iptv/channels/{id}/stream.m3u8` (`tuneIptvChannel`, `m6-iptv`) | API key | 302 to the viewer's live playlist, `private, no-store` | as above, 401 `auth.token_revoked`, 404 `channel.not_found`, 409 `livetv.bitrate_limit`, 429 `playback.limit_reached`, `livetv.capacity`, 503 `channel.schedule_pending`; HEAD 405 |
| `GET /iptv/channels/{id}/logo?v={hash}` (`getIptvChannelLogo`, `m6-iptv`) | API key | the image, `private, max-age=31536000, immutable` | as above, 404 `channel.not_found` (no access, no logo, stale hash) |

- **Latency target for `now`:** p95 below 50 ms on the reference hardware (4 cores) with 20 channels and a 48 h
  horizon. It reads one materialized row by (`ChannelId`, `StartsAt <= at < EndsAt`) and never builds on request.
  - `now` needs at most 4 queries (viewer from the cache, channel with audience, current and next program). Without
    a row covering `at` it answers 503 `channel.schedule_pending` and requests `Extend` only when `at` lies in
    `[now, now + HorizonHours]`; outside it answers 503 without a request.
  - Measured (`m6-schedule`, 2026-12-02, indicative, not the reference hardware): Apple silicon developer machine,
    Release build, Postgres on a remote Docker host. `LiveTvNowBenchmark` (20 channels, about 17,500 programs over
    48 h, 2,000 calls through HTTP): p95 4 ms on Postgres, 0 ms on SQLite (p50 3 and 0 ms). `LiveTvBuildBenchmark`
    (500-episode show, 3 presets over 200 clips, 15 streams per file): first `Extend` 355 ms (Postgres) and 369 ms
    (SQLite) for 1,861 programs, an `Extend` an hour later 83 and 79 ms; budget 2 s. The reference run on 4 cores is a
    TESTPLAN item.
- **Logo:**
  - Stored at `{Paths:Config}/channel-logos/{channelId}-{hash}.{ext}`, the hash in `Channel.LogoHash`.
  - Live HLS burns it in by `LogoPosition` and `LogoMode`.
  - Client stitching draws the same image as a positioned overlay in the player, because direct play has no
    transcode.
  - `LogoMode` (wave 0e, shared by both modes): `Always` = always visible; `Intermittent` = visible only on content
    programs, during `[k x 600 s, k x 600 s + 15 s)` (k = 0, 1, 2, ...) after the content program's `startsAt`, never
    on filler programs. Live HLS burns it in, client stitching draws it as an overlay with the same windows (evaluated
    from `engine.shownAt()` once per second, up to 1 s later than a frame-accurate burn-in; accepted). Wave 2 plans add
    only their mode note inside their own sections.
  - Live HLS note (`m6-livehls`): the channel run burns the logo into every program process it starts (looped image
    input, `overlay` with `enable` windows relative to the process start, so `Intermittent` is frame-accurate); a logo
    change applies from the next program process. Details in "Live HLS (`m6-livehls`)".
  - Client stitching (`m6-stitch`): `img.livetv-logo` in the stitch overlay, `logoVisible` judged from
    `engine.shownAt()` once per second, so it switches up to 1 s later than the burn-in; a refetched channel view
    brings a freshly signed `logoUrl` and the image keeps the old picture until the new one has loaded.

### Stream URL forms

**Live HLS:**
- `GET /api/v1/live/{channelId}/{lt}/{profile}/live.m3u8`
- `GET /api/v1/live/{channelId}/{lt}/{profile}/{initHash}/init.mp4`
- `GET /api/v1/live/{channelId}/{lt}/{profile}/seg/{mediaSequence}.m4s`

Details:
- `lt` is the viewer token `l1.{viewerId}.{kid}.{mac}`. `MediaSessionFilter` handles it next to `s1` tokens: MAC
  check, liveness of the viewer's current session, `Touch`.
- The playlist is a sliding window of `WindowSegments` with `EXT-X-PROGRAM-DATE-TIME` on every segment. Media
  sequence numbers count from `Channel.Epoch` (grid and program date-time rule in "Wave 0e additions").
- Segment files are shared by all viewers of the channel and profile, in `/transcode/live/{channelId}/{profile}/`.
- Timeshift: `GET /api/v1/live/{channelId}/{lt}/shift/{rev}/...`, keyed by viewer id plus `rev` (wave 0e, developer
  decision 2026-12-02). Viewer routes (progress, timeshift start and stop, leave): "Wave 0e additions".
- **As implemented (`m6-livehls`):**
  - `rev` = first 12 lowercase hex of SHA-256 over `"{viewerId:N}|{at.UtcTicks}"` (`ShiftRevision`), folder
    `/transcode/live/shift/{viewerId:N}/{rev}/`; at most one shift stream per viewer, a new one replaces the old.
    Its grid uses `epoch = at`, its program date-times are channel time (`at + n x SegmentSeconds`).
  - The `l1` token is a bearer secret in the path, like `s1`: `LogMasking` masks the segment after
    `/live/{channelId}/` (never `viewers/`), the viewer routes carry no token. The MAC covers viewer id and user id
    (`snugshelf/st/viewer/v1|{viewerId:N}|{userId:N}`); the filter resolves the viewer, checks the MAC for its user and
    that the route channel is the viewer's (else 401 `media.token_invalid`); an unknown or ended viewer is 401
    `playback.session_ended`.
  - Every stream request also checks the channel for the viewer's user (`LiveChannelAccess`, cached per user and
    channel for `SegmentSeconds` on the schedule clock), so a viewer who lost the channel gets 404 `channel.not_found`
    within one segment, and checks the profile (the viewer's run profile, else 404).
  - Answers: playlist `Cache-Control: no-store`; init `private, max-age=31536000, immutable` (the URL carries the
    init hash); segment `private, max-age=(WindowSegments + KeepSegments) x SegmentSeconds`. 404 `request.not_found`
    outside the window or for an unknown init hash or `rev`; 503 `server.unavailable` with `Retry-After: 2` after a
    bounded real-clock wait of 2 x `SegmentSeconds` for a cell that is not ready yet, and at once for a failed run.
    The window is computed on the schedule clock. A playlist request of a viewer whose run does not exist (idle stop,
    restart of the run) joins it again.

**Client stitching:** the normal `/files/{id}?st=` and `/stream/{sessionId}/{st}/{rev}/...` URLs of each program's
session; nothing new.

**Limits recap:**

| Mode | `MaxStreams` | `MaxTranscodes` (user) | `ServerMaxTranscodes` | `LiveTv:MaxActiveChannels` |
|---|---|---|---|---|
| Live HLS viewer | 1 per viewer | no | no | no |
| Live HLS channel run | no | no | 1 per run | 1 per run |
| Live HLS timeshift | 1 (the viewer's session) | 1 | 1 | no |
| IPTV viewer (`m6-iptv`) | 1 per key (its device) | no | no | no (its run counts as a live HLS run) |
| Client stitching | as normal playback; a preloaded session counts only once promoted | as normal | as normal | no |

### Live HLS (`m6-livehls`)

Owned by `m6-livehls` (ownership table in "Wave 0e additions"); `m6-stitch` aligns its track rules to the channel
rules below. Code: `src/Snugshelf.Streaming/LiveTv/Runs/` (module notes in its `CLAUDE.md`), routes in
`LiveStreamEndpoints.cs`, engine `web/src/livetv-player/liveHls.ts`.

- **Run lifecycle:** run key `live:{channelId:N}:{profile}` (also the run slot key). The first `play` of a key starts
  the run after checking free space, `LiveTv:MaxActiveChannels` over running runs and the run slot, all under one
  lock (refusal: 429 `livetv.capacity`, the just opened session ends `Stopped`). Every viewer of the key shares it. A
  run without counting viewers stops `IdleSeconds` later (sweep every second on the schedule clock); stopping sends
  SIGTERM, kills after 5 s, removes the folder and releases slot and capacity in `finally`.
- **Clocks:** schedule decisions use the injected `TimeProvider`: the cell of now, the window end, which program
  process starts, viewer activity, idle stop and timeshift idle. Waiting for FFmpeg output (segment readiness, process
  exit, the kill grace) uses the real clock with bounded waits.
- **Program processes:** one FFmpeg process per program, at most two per run (current and next). Programs that end
  before the cell of now are never produced; a fresh start begins at the cell before now with the program covering
  it; the next program's process starts once now + `AheadSeconds` reaches its start - `LeadSeconds`. The run reads
  the program rows when it starts a process, so schedule edits apply from the next program boundary.
- **Burst (2026-12-03):** pacing is `-readrate 1` with `-readrate_initial_burst`. A process that starts behind now (the
  fresh start at the cell before now, a crash restart) bursts up to now + `AheadSeconds` + one segment at once
  (`ChannelRuns.BurstSeconds`), so the window reaches its end at encoder speed; other processes burst `AheadSeconds`.
  The first playlist of a run waits (real clock, up to 2 x `SegmentSeconds` = 12 s by default) until the window
  reaches the cell before the one of now + `AheadSeconds`, then answers with what is ready; a shorter first window
  started players on a few seconds of buffer.
- **Command (S1 form, no `-copyts`):** input `-ss` = source position of the process start, output `-t` = the rest of
  the program on the frame grid (frame index round((t - epoch) x fps), consecutive programs meet on one frame),
  `-output_ts_offset` = 1 + (process start - epoch). After input `-ss` the main video and audio enter the graph at
  pts 0 (measured with jellyfin-ffmpeg 8.1.3, 2026-12-03), so every output starts at its own time 0 with audio and video
  within one AAC frame. Keyframes forced at every grid point, `-g 999999`, no scene-cut keyframes, `-bf 0` (no
  B-frames, so fragment times need no reordering), `-preset veryfast`, threads from `TranscodeProcessOptions`. Sources
  shorter than their program (a container that outlasts its video, a short audio track) are padded: video
  `tpad=stop=-1:stop_mode=clone`, audio `apad`; `-t` ends the output, so the boundary cell has no gap. A source without
  audio gets `anullsrc`; a program without item, with missing files or a file FFmpeg cannot open plays the slate (black
  plus silence) for its length. Loudness: `loudnorm=I=-23:TP=-2:LRA=11` when `LiveTv:Loudnorm`; its lookahead keeps
  the live edge at about now + 13 to 24 s instead of now + `AheadSeconds` (measured 2026-12-03). loudnorm stamps its
  end-of-input flush (the last ~3 s of a source) 89 ms late while keeping every sample (jellyfin-ffmpeg 8.1.3,
  measured 2026-12-03: a timestamp gap inside the program, `-t` then cut the late tail, 7 AAC frames short over 24 s),
  so the audio is restamped by its sample count right after it (`asetpts=STARTPTS+N/SR/TB`).
- **Channel track rules** (shared reading, `ChannelTracks`; languages compare through `PlaybackLanguages.Same`; no
  device-playable preference, the run transcodes every source):
  - Audio (D143, `Core/LiveTv/ChannelAudioRule`, the one audio rule of both modes): candidates are the embedded audio
    streams of the playing version's primary file. A pin of (channel, item) (`ChannelAudioPin`) chooses the stream with
    its `StreamIndex` when language, title and channels equal the pin's, else the one stream equal in those three (only
    when exactly one is), else it is ignored. Without a usable pin: among the streams in the channel's `AudioLanguage`
    the default one, else the lowest index; none in that language or no rule: the default stream, else the lowest index.
    A pin applies to programs whose process (live HLS, `LeadSeconds` before the start) or preload (stitching) starts
    after the save, and to every tune-in without `sessionId`; a running program and a stitch re-decide with `sessionId`
    keep their track; shift streams use the pins at their start.
  - Subtitles (burned in): `Forced` = a forced stream in the language of the chosen audio (none when that has no
    language); `Language` = a stream in `SubtitleLanguage`, non-forced before forced; `None` = nothing. Tie-breaks:
    text before image, default first, embedded before external, lowest index. Burn-ins keep the timestamps of the main input: text subtitles go through
    `setpts=PTS+{seek}/TB,subtitles=...,setpts=PTS-{seek}/TB` (libass sees source time, the pts leaving equal the
    pts entering); embedded image subtitles are overlaid directly; an external image file (VobSub, PGS) is its own
    input with `-seek_timestamp 1 -ss {seek - 30}` and `setpts=PTS-{shift}/TB` to the main input's time 0. Measured
    with jellyfin-ffmpeg 8.1.3 after a tune-in with in-point (2026-12-03): text and image cues show at their output
    time; FFmpeg overlays the first image cue of a process one frame (40 ms at 25 fps) late, later cues on time.
- **Logo:** burned in by `LogoPosition` and `LogoMode` (note in "API" > "Logo").
- **Fragments and cells:** each process writes fMP4 into its own folder; the run moves every listed fragment into the
  run folder and places it on the frame grid by its container times (`tfdt` plus the first composition offset of
  `trun`, `FragmentTimes`), not by FFmpeg's rounded `EXTINF`. A cell is ready only when its fragments cover it without
  a gap from its start (or from a timeline start) to its end; from then on it never changes. Cells the window already
  trimmed are not holes (a program longer than the window keeps producing past them). The window stops before the
  first cell a running process still owes. A mismatch cell keeps only the fragments of its newest init.
- **Inits:** `InitHash` = first 16 hex of SHA-256 over the init bytes; a program's init is compared with the init of
  the newest ready segment, `EXT-X-DISCONTINUITY` plus `EXT-X-MAP` only where it differs. Every init stays served
  while a kept segment references it. FFmpeg version, encoder and profile are logged with each new init hash.
- **Capacity and disk:** each run counts as one server transcode and one active channel; free space is checked before
  a run start (refusal 429 `livetv.capacity`) and before each program process (refusal: slate plus a warning).
- **Failures:** an unexpected FFmpeg exit restarts that program once at its first incomplete cell; a second one before
  a clean end marks the run `Failed` (processes stop, slot and capacity released, sessions stay open, every stream
  request 503 `server.unavailable`, the page shows `failed`); the marker expires `IdleSeconds` after its last request
  or a new `play` for the key starts a fresh run. A hardware encoder failing before its first fragment switches the
  run to software. Slower than real time logs a warning once per minute (channel, program, encoder, last stderr line)
  and keeps going; there is no automatic profile drop and no admin notice yet (ROADMAP Backlog).
- **Purge:** a running program whose row lost its item switches to the slate at the first cell no playlist listed yet.
- **Lifecycle rules (D-14):**
  - Restart: no run survives. Startup step `live-sessions` (slot `StartupSlots.Sessions`, before `sessions`) ends
    every open `Live` session `Timeout` with `EndedAt` = now in one transaction; the engine maps it (and a progress
    404) to `revoked`, so the page re-plays once. The hosted service `LiveRunStartupCleanup` empties
    `{Paths:Transcode}/live/` at start (not a slot-11 step: slot 11 holds only the session steps).
  - Channel deleted or hidden: `DeleteAsync` ends the channel's sessions `Revoked`; the runtime reacts to the channel
    client event (`removed`, `updated`): a run whose channel row is gone stops at once, otherwise every remaining viewer
    is checked again without the cache and one who lost the channel has its session ended `Revoked`. Its next stream
    request is 401 `playback.session_ended`, the engine finds `GET /channels/{id}` 404 and ends `gone`.
- **Tests:** `LiveTvApiTests` rows of the six stream routes and the four viewer routes are `Implemented`, and every
  live route answers 401 without the viewer token (`media.token_invalid`) or without sign-in before anything else;
  viewer classes `LiveTv/Runs/Viewers/*` and engine classes `LiveTv/Runs/Engine/*` (real FFmpeg, both providers, green
  with jellyfin-ffmpeg 8.1.3 as in CI); every engine gapless check is `LiveProbe.AssertGaplessWithAudioAsync`
  (per-packet tolerances plus decoded audio within -1 AAC frame / +0.1 s of the expected seconds, because the fMP4
  muxer stretches the packet before an audio timestamp gap); the burn-in tests also assert that video and audio of
  the first segment start within one AAC frame; list in `src/Snugshelf.Streaming/LiveTv/Runs/CLAUDE.md`.
- **Engine (WebUI):** `createLiveHlsEngine` pre-fetches the playlist, starts hls.js (`loadLiveHls`, `liveHlsConfig`:
  `liveSyncDuration` = live edge minus planned time, `autoStartLoad: false`, `liveMaxLatencyDuration` infinite so
  hls.js never jumps toward the edge while the playhead is in the window, `startOnSegmentBoundary` so hls.js starts at
  the fragment holding the planned time without a start seek) or native HLS (Safari). `play()` waits for the first
  `canplay` (or the `seeked` of a start seek still running): on Linux WebKit a `play()` overlapping the start seek
  after the first append froze the page (E2E, 2026-12-04). Then one correction seek when shown and planned differ by
  more than 250 ms after the first frame; it also covers the offset inside the first fragment. Progress every 10 s and on
  pause; a resume before the window's first program date-time starts a timeshift; "Back to live"; 429 ends `limit`,
  503 fails `server.unavailable`, other stream errors ask the server (`GET /channels/{id}`, then progress) for
  `gone`, `revoked` or `ended`; native HLS standing still 10 s does the same. A refused `play()` (autoplay policy,
  aborted load; WebKit E2E 2026-12-04, pipeline of `d9b675b`) reports `paused` at the stream's position with a
  console warning naming the error, so Resume plays it with the next gesture instead of leaving the engine stuck.
- **E2E (`web/e2e/livetv-livehls.spec.ts`, channel numbers 8000-8099):** tune-in within 1 s of the planned position,
  three program boundaries with different sources without a stall, pause beyond the window into timeshift and back
  to live, a channel deleted while playing ends `gone`, in `<run>-livetv` (Chromium) and `<run>-livetv-webkit`. The
  servers run small live profiles (`1080p` key at 320x180, `720p` key at 256x144, 25 fps, `MaxActiveChannels` 2;
  `APP_LIVE_*` variables of the CI job `e2e`, the same values in `web/e2e/serve.mjs`), because the frozen
  `createChannel` sends `profileKey` `1080p`. Freeze rule of the boundary test (D144): when every failing check lies
  inside a proven host freeze (a gap over 1 s of both the page's recorder tick and the test-process clock at the same
  time, plus the recovery until playback runs at 0.9 of wall again, at most 30 s), CI skips it as `environment-freeze`;
  locally, or with one failing check outside a freeze, it fails, and every run attaches `recording.json`.
  - Measured locally (2026-12-03, developer machine, not the reference hardware): Chromium cold start 2016 ms, worst
    tune-in deviation 131 ms, back to live 115 ms; WebKit cold start 1804 ms, worst 421 ms, back to live 307 ms. Spec
    durations about 4.5 min (Chromium) and 3 min (WebKit); the whole `prefix` chain 12.8 to 13.1 min. CI job `e2e`
    timeout raised to 40 min (estimate, the first measured CI time decides the post-merge check). Cold start on the
    reference hardware is a TESTPLAN item.

### IPTV (`m6-iptv`)

Product decisions: D139 (binding text in the work package of plan `2026-12-04-m6-iptv`). Code: `src/Snugshelf.Server/Iptv/`
and `Api/IptvEndpoints.cs` (module notes in `Iptv/CLAUDE.md`), viewer side in `src/Snugshelf.Streaming/LiveTv/Runs/Viewers/`
(`LiveIptvTuneIn`, notes in `Runs/CLAUDE.md`). Routes in the API table above (tag `iptv`).

- **Key:** only API keys, only on `/iptv/*`: query parameter `api_key` or `Authorization: Bearer snk1_...`. A header key reuses
  the result of `AccessTokenHandler` (checked once; header wins over the query); a JWT header is ignored, a JWT alone is 401.
  Every URL in the M3U and XMLTV carries the key in `api_key`, because clients cannot send headers on follow-up requests.
- **M3U:** `#EXTM3U url-tvg="<guide>" x-tvg-url="<guide>"`; per visible channel in number order `#EXTINF:-1 tvg-id="<id N>"
  tvg-chno tvg-name [tvg-logo] group-title="Snugshelf",<name>`, two `#KODIPROP` lines (inputstream.adaptive, HLS mime type)
  and the stream URL. Names are sanitized (quotes replaced, control characters removed).
- **XMLTV:** channels (name and number as display names, logo icon) and programmes from now - 1 h to now +
  `LiveTv:HorizonHours`, read in guide windows of at most 24 h and deduplicated; episodes `title` = series, `sub-title` =
  episode, `desc`, `category` `Series`, `episode-num` (`xmltv_ns`, `onscreen`); movies `title`, `desc`, `category` `Movie`,
  `date`; item details through `ItemService.GuideDetailsAsync` (visible items only); fillers folded as in `GET /guide`.
- **Tune-in:** the stream URL checks user, device and channel like `play`, then `LiveIptvTuneIn` plays live HLS whatever the
  channel's mode and answers 302 to the absolute live playlist URL. Tune-ins are serialized per device; the same device,
  channel and profile reuses its viewer (fresh URL, run joined again); anything else replaces the device's session, and a
  replaced viewer's run without another counting viewer stops at once, so zapping does not hold `MaxActiveChannels`. No leave
  and no timeshift over IPTV: a client that stops requesting idles out after `IdleSeconds`; one that paused beyond the window
  gets 404 for old segments and is expected to reload the stream URL. HEAD is 405, so a probe never tunes in.
- **IPTV viewer view:** stream requests of an IPTV viewer are checked with the key's non-admin view (D138 (1)); the engine's
  re-check on a channel event keeps the user's view (an admin key's session is not revoked when the audience narrows, its
  stream requests still answer 404 within one segment). A channel's owner always sees it.
- **Server-derived progress:** after every 200 segment of an IPTV viewer the server applies `at = min(segment start, now)`,
  `paused = false`, through the reported-progress rules, at most every 10 s on the schedule clock; an advance out of a
  content program writes that program's ended session at `PositionAt(min(EndsAt, now))` to the sinks. Position bias: the
  fetched segment can run ahead of the screen by the client's buffer, `min(..., now)` caps it at the planned position.
- **URLs:** absolute from `Request.Scheme` (trusted `X-Forwarded-Proto`), the `Host` header and `Http:BaseUrl`, never
  `Request.PathBase`; the proxy must forward the public `Host` (DEPLOYMENT).
- **Security:** the M3U and XMLTV URLs are as secret as the key: logs mask every `api_key` value; operators mask it in proxy
  access logs; deleting the key (or revoking its device) cuts the client off (next stream request 401
  `playback.session_ended`, next tune-in 401 `auth.api_key_invalid`). Clients sharing one key share one session; each app
  that plays at the same time needs its own key. Rate limits: a header key is limited per user, a query key per client
  address (it is checked after the limiter).
- **Limits:** fMP4 HLS only (MPEG-TS in the ROADMAP Backlog); activity is refreshed by M3U, XMLTV and tune-in requests, not
  per segment.

### Unified player (`unified-player`, D141)

Plan `unified-player` (2026-12-05). The live player `/livetv/$id` uses the layout, the stage with the three view modes
and the shared controls of the normal player (`web/src/player/PlayerControls.tsx` on a `PlayerTransport`,
`useStageControls`); only what live TV lacks is left out. Notes: `web/src/livetv-player/CLAUDE.md` "Unified player".

- **Engine contract additions (`engine.ts`):** `setVolume(volume)` (0..1 on every element of the engine, also those
  loaded later; 0 mutes), `canSeek`, `seekRange()` (`{ start, end }` on the server clock, null while unknown or without
  seeking), `seekTo(at)` (program date-time, clamped into the range, no-op without `canSeek`) and
  `pictureInPictureElement()` (null where the engine swaps elements). No new host callback; existing members unchanged.
- **Live HLS seek:** the seek range mirrors the server's timeshift rule (`LiveViewerActions`, `LiveViewerAdvance`):
  end = the planned live position (`serverNow()`), never the playlist edge; start = the start of the last content
  program the viewer advanced out of (the engine counts a program as left once the loaded edge passed its `endsAt`,
  like the server, which advances a viewer when a segment of the next program is served), else the current program
  (content or filler); fillers never count and the start never moves backwards. A target inside the playing stream's
  window seeks in place (in the live stream more than `correctionThresholdMs` behind live = state `timeshift` with
  `canGoLive`; "Back to live" then seeks in place without `DELETE`); before the window `POST .../timeshift` with the
  clamped `at` (from a shift stream too, replacing it); past a shift stream's edge the live stream at the target when
  its window holds it (`DELETE`, one load), else a new `POST`; at the live position back to live. Seeks are serialized
  (latest target wins), wait for a start to settle, stay paused while paused; a 404 `request.not_found` keeps the stream
  (notice `seekUnavailable`), another refusal while shifted reloads live (notice `timeshiftUnavailable`). The start
  order (`play()` only after `canplay` or `seeked`) is unchanged. Controls: seek bar over the range, +/-10 s, arrow
  keys, "Back to live" whenever behind live, picture in picture, "From the start" in the programs list.
- **Client stitching:** no seek (`canSeek` false; seeking would need a larger engine rework), a non-interactive progress
  of the running program instead of a seek bar, no +/-10 s, no picture in picture; `setVolume` applies to both video
  elements and to every element loaded after a swap.
- **Both modes:** play/pause (engine pause and resume, timeshift as before), volume slider and mute (the stitch
  auto-mute keeps working, the volume carries over to the next channel), channel down/up buttons and keys (no now/next overlay, no
  info button and no `i` key since D142: the programs list shows the schedule), live badge in the top bar while live, time text
  "LIVE" plus the shown time while live, else the distance behind live. No quality and no audio/subtitle choice
  for viewers (developer decision 2026-12-05); an editor of the channel (admin or owner) gets an "Audio track" button
  per program with an item in the programs list, which sets the channel's audio pin for everyone (D143). The queue button `Sendungen`/"Programs" lists the channel's guide groups from the
  full hour 2 h before to the full hour 7 h after the current hour on the server clock (not pickable, running one
  current, guide error as text while playback goes on). The stage, view mode and controls survive a channel change;
  each channel is a fresh keyed round below them. Engine layers (slate, stitch overlay, logo, notices) sit below the
  controls and take no clicks.

### Endpoint files and WebUI area (wave 0 skeleton)

- **Server:**
  - `src/Snugshelf.Server/Api/ChannelEndpoints.cs` (also the `/livetv` editor group, wave 0e), `ChannelPlayEndpoints.cs`, `GuideEndpoints.cs`,
    `LiveStreamEndpoints.cs`, `FillerPresetEndpoints.cs` and `ClipEndpoints.cs` (D136), wired in `SnugshelfHost`.
  - Contracts in `src/Snugshelf.Core/LiveTv/` (`LiveTvContracts.cs`: error codes, interfaces `ILiveTvChannels`,
    `IChannelSchedule`, `IChannelRuns`, `IChannelPlayHandler`, `IChannelScheduleRequests`, job parameters;
    `LiveTvViews.cs`: DTOs; `ChannelAccess.cs`).
  - The engine belongs to `m6-schedule` (`src/Snugshelf.Streaming/LiveTv/Schedule/`, module notes in its
    `CLAUDE.md`); client stitching to `m6-stitch` (`src/Snugshelf.Streaming/LiveTv/Stitch/`), channel runs to `m6-livehls`
    (`src/Snugshelf.Streaming/LiveTv/Runs/`).
- **WebUI** (D136): area `livetv` (`web/src/livetv/`, route `/livetv`, channel list, guide and the admin and owner
  editors, `m6-web`) and area `livetv-player` (`web/src/livetv-player/`, route `/livetv/$id`, page and engine contract frozen
  after wave 0d until D141, `stitch.ts` for `m6-stitch` and `liveHls.ts` for `m6-livehls`, ownership in "Wave 0e additions").
  Error texts `channel.*`, `schedule.*`, `logo.*`, `livetv.*`, `filler_preset.*` live in `livetv.json`.
- **WebUI area `livetv` (`m6-web`, module notes `web/src/livetv/CLAUDE.md`):**
  - Routes `/livetv` (channel list), `/livetv/guide`, `/livetv/channels`, `/livetv/channels/new`,
    `/livetv/channels/$id`, `/livetv/channels/$id/schedule`, `/livetv/fillers`, `/livetv/clips` (static segments win
    over the player's `/livetv/$id`). Navigation (D150): one entry `livetv` (8) in the sortable sidebar list, it
    opens `/livetv/guide` and is current on every Live TV page but the player; the guide links the channel list
    (`/livetv`) and shows "Manage channels" as an icon link to whoever may manage; `livetv-player` has no entry. Texts: `livetv.json` and `livetv-filler.json`
    (`livetvFiller.*`, filler preset and clip tag body texts, no `errors.*`).
  - Wave 0e routes in the editors: `GET /livetv/options` gives the effective create right (`canCreateChannels`: "New
    channel", "New preset", clip tag link; never derived from the role), the profile choices and the default time zone
    of the create form; `GET /livetv/users` fills the member list of a `selected` channel and the admin-only owner
    select (stored members missing from the directory are dropped before the `PATCH`); `ChannelSummary.canEdit` builds
    the management list from `GET /channels` without a request per channel.
  - `timeZone` and `number` are not clearable on edit (`ChannelPatch.clear` cannot name them): the editor has no empty
    time zone choice, sends `timeZone` only when another zone is picked and requires `number`.
  - **Cache shape contract (binding for every plan that reads `['livetv', ...]` query keys):** the cached value of every
    `['livetv', ...]` key is the unwrapped API response unchanged, never a `select` result stored in the cache;
    `['livetv','channels']` holds the raw `GET /channels` body and `['livetv','channel',id]` the raw `ChannelView`, so
    `m6-stitch` reads both with its own `queryFn`. Key list and invalidation rules: `web/src/livetv/CLAUDE.md`.

### Exit criterion "tune-in within 1 s"

Applies to the position as defined in S1 under "Planned position", for both modes; the cold-start time is reported
separately.
