# M6 spike S3: ErsatzTV semantics mapping

Retrieved: 2026-12-01 (every row below, unless the row says otherwise). Plan `2026-12-01-m6-spikes`, task T2.
Input for the section "ErsatzTV semantics" of `docs/features/LIVE_TV.md`; reference decision: D135.

## License and use of the material

- ErsatzTV is licensed under the **Zlib license** (GitHub repository metadata `ErsatzTV/legacy`, SPDX `Zlib`; README names the same;
  retrieved 2026-12-01: https://github.com/ErsatzTV/ErsatzTV and https://github.com/ErsatzTV/legacy). The successor line
  "ErsatzTV Next" lives in `ErsatzTV/next` (not evaluated for license here).
- **No code was taken.** Only documented behavior is used. Source files were read in four places only to name the
  state fields and to describe behavior the docs leave open (marked "source" in the rows); nothing was copied or ported.
- Snugshelf names its own entities (D5); the "Snugshelf name" column is a proposal for wave 0, not ErsatzTV's naming.
- ErsatzTV has two scheduling generations: "classic" schedules and "block" schedules (plus sequential and scripted ones).
  D135 follows the classic model (entries with order and play mode inside blocks per weekday) and borrows
  from the block model only the idea of separating primary content from secondary content (decos).
- Documentation gaps found: the official site has no page for watermarks, loudness normalization, time zones, playout
  build/extend/reset, or removed media. Rows say so where this applies. Third-party mirrors of the docs (for example
  mintlify.wiki) exist; they were not used as a source.

## Source pages

| Id | URL |
|---|---|
| S-items | https://ersatztv.org/docs/scheduling/classic/items |
| S-classic | https://ersatztv.org/docs/scheduling/classic/ |
| S-sample | https://ersatztv.org/docs/scheduling/classic/sample |
| S-block | https://ersatztv.org/docs/scheduling/block/ |
| S-playouts | https://ersatztv.org/docs/scheduling/playouts |
| S-seq | https://ersatztv.org/docs/scheduling/sequential/ (and `/playout`, `/reset`, `/content`) |
| S-script | https://ersatztv.org/docs/scheduling/scripted/ |
| S-filler | https://ersatztv.org/docs/lists/filler/ |
| S-playlist | https://ersatztv.org/docs/lists/playlist |
| S-channels | https://ersatztv.org/docs/channels/ |
| S-gfx | https://ersatztv.org/docs/advanced/graphics-engine/ |
| S-changelog | https://raw.githubusercontent.com/ErsatzTV/legacy/main/CHANGELOG.md (first 100000 characters read) |
| S-src-filler | https://raw.githubusercontent.com/ErsatzTV/legacy/main/ErsatzTV.Core/Domain/Filler/FillerPreset.cs and `.../Scheduling/FillerExpression.cs` |
| S-src-state | https://raw.githubusercontent.com/ErsatzTV/legacy/main/ErsatzTV.Core/Domain/PlayoutAnchor.cs and `.../CollectionEnumeratorState.cs` |
| S-src-wm | https://raw.githubusercontent.com/ErsatzTV/legacy/main/ErsatzTV.Core/Domain/ChannelWatermark.cs |

## Mapping table

Verdict: **adopt** = take the concept as it is, **adapt** = take it changed, **reject** = do not build.
Snugshelf names are proposals. "Entry" = `ScheduleEntry`, "block" = `ScheduleBlock`, "program" = materialized `Program`.

### Schedule items and collection types

| ErsatzTV concept | What it does | Verdict for Snugshelf (reason from D135) | Snugshelf name | Source |
|---|---|---|---|---|
| Schedule (classic) | Ordered list of schedule items, each tied to a collection; the schedule loops. A playout assigns a schedule to a channel and tracks the ordered playback of the collection items individually per playout, so two channels with one schedule do not play the same thing at the same time. | Adapt. D135 has one schedule per channel built from blocks per weekday and time of day, no shared schedule objects. Position tracking per channel and source is kept. | `Channel` + `ScheduleBlock` list | S-classic, S-playouts |
| Schedule item | One row: start type, collection type and collection, playback order, playout mode and its parameters, fillers, custom title, guide mode, plus watermark and stream selection overrides. | Adapt. Entry keeps source, order, play mode, fillers, optional custom title. Per-entry watermark and stream selection are rejected (D135: logo and audio rule per channel). | `ScheduleEntry` | S-items |
| Collection types: Collection (manual), Television Show, Television Season, Artist, Multi Collection, Smart Collection (saved search), Playlist | What an item draws from. | Adapt. D135 sources: movie, episode, season, series, playlist; collections and tags once they exist. Artist is out of phase 1 (no music). Smart collection and multi collection wait for the collections feature (D135 "once they exist"). | `ScheduleEntry.SourceKind` (`Movie`, `Episode`, `Season`, `Series`, `Playlist`, later `Collection`, `Tag`) | S-items |
| Playlist | Ordered list of items of mixed types (collection, show, season, episode, movie, song, image, ...), each with its own playback order; "Play All" flattens an item so all its media play before the playlist advances; "Show in EPG" per item. | Adopt as a source kind (D135 lists playlist). Per-item order and play-all are adapted: a playlist item carries order and a "play all" flag. The docs do not define how a flattened result is ordered; Snugshelf decides itself (chronological inside the item). | `Playlist` source in `ScheduleEntry` | S-playlist |
| Marathon (sequential content source) | Group by show, season, artist or album, play all items per group, optionally shuffle groups. | Reject as a separate concept. The same effect is "Shuffle In Order" plus play mode `Flood`/`Count` over a series. | none | S-seq `/content` |
| Random Start Point (schedule option) | Each schedule item starts at a random point within its collection. | Adapt. Only as the initial position of a source when the entry is first used (derived from the channel seed, so it stays deterministic). The changelog confirms ErsatzTV also randomizes the first use of a collection (26.7.0). | initial `SourcePosition` from seed | S-classic, S-changelog |
| Keep Multi-Part Episodes Together, Treat Collections As Shows | For shuffled items, groups multi-part episodes so they play together in order; the second option extends the grouping across shows of a collection. | Adapt. Needed for series shuffle; group detection by the Snugshelf multi-part rule (D88 versions are not the same thing: that is one episode in several files). Treating crossovers across series is rejected for phase 1. | `ScheduleEntry.KeepPartsTogether` | S-classic |
| Shuffle Schedule Items | Shuffles the item order when a playout is built; disables fixed start times and flood. | Reject. D135 has fixed block order and start times; shuffling entries is a different feature. | none | S-classic |

### Playback orders

| ErsatzTV concept | What it does | Verdict | Snugshelf name | Source |
|---|---|---|---|---|
| Chronological | By release date, then season and episode. | Adopt. | `Order.Chronological` | S-items |
| Random | Random order, repeats possible. | Adapt. D135: seeded, with a minimum repeat distance (ErsatzTV has none; the docs say repeats are possible). | `Order.Random` | S-items |
| Shuffle | Random order, no repeats until every item has played once. | Adopt as "seeded permutation per round" (D135). The docs do not say how the next round is permuted; changelog 26.7.0 says a new order is picked after everything has played. | `Order.Shuffle` | S-items, S-changelog |
| Shuffle In Order | Groups (episodes by show, videos by artist, movies as one group) stay chronological inside, the groups are shuffled; only for collection-like sources. | Adapt, later. D135 lists only three orders. Useful once collections exist; documented so wave 0 can leave the enum extensible (a stored string, not a closed contract). | `Order.ShuffleInOrder` (not in wave 0) | S-items |
| Season, Episode | By season number then episode number, only for a show. | Reject as a separate order: `Chronological` over episodes of a series already sorts by season and episode in Snugshelf. | none | S-items |
| Custom playback order (collection) | Mentioned only in changelog 26.13.0. The docs page does not describe it. | Reject for phase 1 (not documented; no D135 need). | none | S-changelog |
| Multi-episode group size, Fill With Group Mode (Ordered Groups, Shuffled Groups) | `Multiple` with group size plays one multi-part group; Fill With Group fills each scheduling with one whole group, rotating in fixed or shuffled order. | Reject Fill With Group (complex, only with collections). Multi-episode group size is adapted as the play mode `Count` with `Unit = Group` after `KeepPartsTogether`. | `PlayMode.Count` (unit item or group) | S-items |

### Play modes

| ErsatzTV concept | What it does | Verdict | Snugshelf name | Source |
|---|---|---|---|---|
| One | Plays one item, then advances. | Adopt. | `PlayMode.One` | S-items |
| Multiple (Count) | Plays a fixed number of items, then advances. Other sub-modes: Collection Size, Multi-Episode Group Size, Playlist Item Size. | Adopt `Count N`. Collection size and playlist item size are adapted as `Count` with a unit `All` (D135 does not list them; cheap to add if the contract keeps unit as a field). | `PlayMode.Count` | S-items |
| Duration | Plays the maximum number of complete items that fit in the given duration (no trimming). Tail mode when no complete item fits: none (advance at once), Offline (offline image for the rest), Filler (fill the rest with a collection, then offline). "Discard To Fill Attempts" skips non-fitting items a number of times (only with shuffle or random). | Adopt `Duration`. Tail handling is adapted: the remainder is handled by tail filler or fallback of the entry (D135 filler kinds), never by an offline image. Discard attempts: adapt as a bounded number of tries, deterministic from the seed. | `PlayMode.Duration` + `TailBehavior` | S-items, S-changelog (26.13.0: duration with discard attempts stops at its duration) |
| Flood | Plays until the next item's start time, or indefinitely if there is none. | Adopt (D135: up to the next fixed start). | `PlayMode.Flood` | S-items |
| Trim (YAML sequential only) | Cuts the last item to fit exactly. | Reject. D135 pads the gap with fillers; a program is never cut. A content item that overruns is handled by the overrun rule below. | none | S-seq `/playout` |

### Fixed start times, overruns, block and template scheduling

| ErsatzTV concept | What it does | Verdict | Snugshelf name | Source |
|---|---|---|---|---|
| Start type Dynamic / Fixed | Dynamic starts right after the previous item; Fixed starts at a time of day. | Adapt. D135 has fixed block starts per weekday and time of day plus optional per-channel round start times (for example every 30 min); entries inside a block start dynamically. | `ScheduleBlock.StartTime`, `Channel.RoundMinutes` | S-items |
| Overrun of a fixed start: Strict vs Flexible | Strict waits for the exact start time even if that adds unscheduled time until the next day; Flexible starts immediately instead of waiting if waiting would push into the next day. Changelog 26.7.1: flexible waits only if the target is within 12 hours. | Adapt. Snugshelf must choose and document one rule. Proposal: the overrunning program finishes, then the next fixed start is the next possible one (round start or block start); the gap before it is padded by fillers; no strict wait beyond the next round. The 12 hour rule shows that a "wait for tomorrow" case needs a limit; Snugshelf avoids it by always using the next round start. Open in the docs: what ErsatzTV does with the part of a block that was skipped. | `OverrunPolicy` (single policy, not configurable in phase 1) | S-items, S-changelog |
| Block | Like a classic schedule with a fixed duration in minutes; contains block items. | Adapt. D135 block = a time range per weekday with ordered entries; ErsatzTV blocks have a fixed duration and all items play mode One, Snugshelf blocks may use any play mode. | `ScheduleBlock` | S-block |
| Block item | Collection type, collection, playback order, Show In EPG, Disable Watermarks; play mode is always One and cannot change. | Adapt as `ScheduleEntry` (with the full play modes). Show In EPG maps to guide grouping below; Disable Watermarks is rejected (one logo per channel). | `ScheduleEntry` | S-block |
| Template | Says when to schedule blocks on a non-specific day (for example weekday and weekend). | Adopt the idea differently: D135 uses blocks per weekday directly; a reusable "template" object is not built in phase 1. | weekday field on `ScheduleBlock` | S-block |
| Playout template | Combines block templates and deco templates on specific days with a prioritized list like alternate schedules. | Reject for phase 1 (specific dates, holidays). Revisit after M6. | none | S-block |
| Deco | Secondary content kept apart from primary content: watermark (inherit, disable, override, optionally also over filler), default filler (inherit, disable, override, trim to fit), dead air fallback (inherit, disable, override). | Adapt the three secondary-content roles as channel-level settings (logo, default filler, fallback); the inherit/override layering per time range is rejected. Reason: D135 has one logo and one fallback per channel. | `Channel.Logo`, `Channel.DefaultFiller`, `Channel.Fallback` | S-block |
| Default filler | A second pass after all blocks are scheduled fills unscheduled time with random items of the default filler collection; "Trim To Fit" controls whether the last filler item may run past the next block start. | Adopt as the gap padding of D135 ("the gap is padded with fillers"). Trim: Snugshelf never trims a clip below its full length; instead it picks a clip that fits, else loops fallback (below). | filler role `Gap` | S-block |
| Dead air fallback | When no item matches the current time, one random item is looped and cut to fill the gap until the next item; replaces the "channel is offline" image. | Adopt as filler kind `Fallback` (D135). | filler role `Fallback` | S-block, S-filler |
| Sequential and scripted schedules | YAML or external script produce the playout, reset instructions (`skip_items`, `skip_to_item`, `wait_until`). | Reject. A programmable interface is out of scope; D135 builds from the data model. | none | S-seq, S-script |

### Time zones and daylight-saving changes

| ErsatzTV concept | What it does | Verdict | Snugshelf name | Source |
|---|---|---|---|---|
| Time zone and DST handling | **Not documented** on the official pages (checked the scheduling, playouts, channels and troubleshooting pages). The changelog only says that classic (25.9.0), block (25.9.0), sequential (25.9.0) and scripted (25.8.0) builds were fixed to build "correctly across a UTC offset change", and that checkpoints are saved whenever a build crosses midnight (26.7.0). Behavior beyond that is unknown from the documentation. | Not adopted from ErsatzTV. Snugshelf fixes its own rule in the contracts of wave 0: block start times are wall-clock times in the channel time zone, programs are stored in UTC; on the spring-forward day a block that starts in the skipped hour starts at the first valid instant, on the fall-back day the repeated hour exists once as a start. The ErsatzTV bug history is the reason a test for both transitions is mandatory. | `Channel.TimeZone` (IANA id), tests for both transitions | S-changelog (25.8.0, 25.9.0, 26.7.0) |

### Fillers

| ErsatzTV concept | What it does | Verdict | Snugshelf name | Source |
|---|---|---|---|---|
| Filler preset | Named, reusable, attached to any number of schedule items. Fields (source): kind, mode, duration, count, pad-to-nearest-minute, allow watermarks, a source (collection, single media item, multi collection, smart collection, playlist), an expression, "use chapters as media items". | Adopt as a reusable object. Fields adapted: kind, condition, mode, a clip source (library `clips`, tag, single clip), no expression language. | `FillerPreset` | S-filler, S-src-filler |
| Pre-roll | Plays before each media item. | Adopt (D135). The ErsatzTV docs have no condition; D135 adds a condition (always, kind change, series change). | filler kind `PreRoll` + `Condition` | S-filler |
| Mid-roll | Plays between chapters within each media item. Source shows it can be limited by an expression evaluated at each chapter boundary except the last (variables: seconds since the last chosen point, number of points, total duration, fraction elapsed, remaining time, matches so far, time of the point, point number, chapter title); an erroring expression means no mid-roll; the original chapters are unchanged for later items. Mid-roll at fixed intervals is **not documented**; D135 asks for "every N minutes". | Adapt. Mid-roll at chapters (needs chapters stored at scan, M6 chapter task) and every N minutes; a minimum content length and a minimum spacing between breaks as plain numbers instead of an expression language. ErsatzTV documents no minimum lengths; the expression's "seconds since last point" is the closest equivalent and is replaced by the numeric minimum spacing. Without chapters the mid-roll falls back to the interval. | filler kind `MidRoll` + `MinSpacing`, `Interval` | S-filler, S-src-filler, S-changelog (25.4.0, 26.2.0, 26.13.0) |
| Post-roll | Plays after each media item. | Adopt (D135, with condition). | filler kind `PostRoll` | S-filler |
| Tail | Plays after all media and filler of the schedule item, before the next schedule item. | Adopt as the padding to the next round start. | filler kind `Tail` | S-filler |
| Fallback | Filler that is looped and cut as needed to fill any remaining gap. | Adopt (D135). The cut applies only to the fallback clip (a fill, not a program). | filler kind `Fallback` | S-filler |
| Filler modes Count, Duration | Count plays a number of filler items; Duration plays as many complete items as fit in the given time. Count can be random per build (changelog 26.13.0: "Random Count" gives the same number when the same day is rebuilt). | Adopt both; random counts come from the seed so a rebuild gives the same number. | `FillerPreset.Mode` | S-filler, S-changelog (26.13.0) |
| Filler mode Pad (pad to nearest minute) | After the other filler is added, adds more filler until the wall-clock minute is a multiple of the chosen number (for example 30 pads an episode to a half hour). | Adopt as "round start times" of D135 (per channel) and as a preset mode for entries inside a block. The multiple is validated (divisor of 60 or a multiple of 60). | `FillerPreset.Mode = PadTo`, `Channel.RoundMinutes` | S-filler, S-sample (sample 4) |
| Filler through playlist and chapters-as-items | A playlist can be the filler source; individual chapters can be scheduled as items. | Reject for phase 1; clips are single files. | none | S-changelog (25.4.0, 26.1.0) |
| Loop of one filler when none fits | Part of fallback (see above). | Adopt. | filler kind `Fallback` | S-block |

### Guide, grouping, titles

| ErsatzTV concept | What it does | Verdict | Snugshelf name | Source |
|---|---|---|---|---|
| Custom Title | Groups all playout items of one schedule item in the EPG under one custom title and hides other metadata. | Adopt. | `ScheduleEntry.GuideTitle` | S-items |
| Guide Mode Normal / Filler | Normal shows each item; Filler hides items from the guide and extends the previous item's end time. | Adapt. Fillers are never shown in the guide as their own rows; the previous program's end is extended (or the break is a sub-part of the program). The guide shows one row per content item. | program part flag `IsFiller` | S-items |
| Show In EPG (block and playlist item) | When on, items from that item appear in the guide. Behavior when off is not documented. | Adapt as above; the default is on for content, off for filler. | `ScheduleEntry.ShowInGuide` | S-block, S-playlist |
| `epg_group` (sequential) | Groups instructions into one guide entry. | Reject (instruction language). | none | S-seq `/playout` |

### Watermarks and graphics

| ErsatzTV concept | What it does | Verdict | Snugshelf name | Source |
|---|---|---|---|---|
| Watermark object | Per-channel or per-item overlay. **Not documented on the official site** (no watermark page found). Source fields: mode (None, Permanent, Intermittent, OpacityExpression), image source (custom upload, channel logo, built-in resource), location, size, width percent, margins, frequency in minutes and duration in seconds (intermittent), opacity, z-index, "place within source content". Changelog confirms intermittent mode and opacity. | Adapt, reduced. D135 has a channel logo burned into live HLS and drawn by the client in client stitching. Adopt: location, size percent, margin, opacity, mode `Permanent` and `Intermittent` (frequency and duration) as channel settings. Reject: opacity expressions, several watermarks, per-item overrides, "place within source content". Watermarks are not applied to filler by default (ErsatzTV: "Use Watermark During Filler", "Allow Watermarks" on presets); Snugshelf decides: logo always on, in filler too. | `Channel.LogoPlacement` | S-src-wm, S-changelog, S-block (deco watermark), S-channels (logo upload) |
| Graphics engine (image, text, subtitle, motion elements) | YAML elements: image with opacity percent, location, margins, scale percent, z-index; text with styles; ASS subtitle templates; motion video overlays with a start time and an end behavior (loop). On and off per schedule item, block item, deco. Timed on/off beyond that (interval display) is not documented. | Reject. Only the channel logo is needed (D135). | none | S-gfx |
| Channel logo | Uploaded image; appears in most client guides. | Adopt (D135: uploaded image, burned in or drawn by the client, also in XMLTV later). | `Channel.Logo` | S-channels |

### Playout build, extend, reset and kept state

| ErsatzTV concept | What it does | Verdict | Snugshelf name | Source |
|---|---|---|---|---|
| Playout (assigns a schedule to a channel and tracks progress) | Created per channel; keeps the playback position of each collection individually. | Adopt the idea: one persistent position per source per channel. | `ChannelSourcePosition` (`SourcePosition`) | S-playouts |
| Build modes | Docs name "reset" and "continue" (scripted page) without defining them. The classic docs do not describe build, extend or reset. From the changelog: playouts are built ahead and extended by an hourly build (26.12.0: "without waiting for the next hourly playout build"); refresh keeps progress and is not a reset (25.9.0, 26.7.0); checkpoints are saved when a build crosses midnight (26.7.0); already played items are removed from on-demand channels (26.6.0). A third-party mirror mentions a daily rebuild time; not verified on the official site. | Adapt. Snugshelf: job `channel-schedule` extends the materialized window to `LiveTv:HorizonHours` after each program boundary and on a timer; edits and library changes rebuild from the end of the running program (D135); a full reset (positions back to the start) is a separate explicit user action. | job `channel-schedule` (`Extend`, `RebuildFrom`, `Reset`) | S-script, S-changelog (25.9.0, 26.6.0, 26.7.0, 26.12.0) |
| Kept state (source) | Anchor: enumerator state of the schedule items, next start, multiple-remaining, duration finish, in-flood, in-duration-filler, next guide group, next instruction index (sequential), a context string. Per collection: **seed**, **index**, started flag. | Adopt the shape. Snugshelf keeps per `(channel, source)`: seed, index within the current round, round number; per channel: the seed, the end of the last materialized program, the open `Count`/`Duration` remainder of the running entry. The same seed gives the same order (exit criterion of M6). | `SourcePosition { Seed, Round, Index }`, `ChannelState` | S-src-state, S-changelog (26.7.0, 26.9.0) |
| Seeds and determinism | Shuffle order is random per build with a seed; the troubleshoot view shows seeds so items from the same shuffle can be identified; changelog notes bugs where shuffled state was reset by a refresh. | Adopt with a stricter rule: every random choice (order, filler pick, random count) derives from the channel seed and a stable key (source, round, position), never from build time; so a rebuild of the same day is identical (ErsatzTV needed a fix for that in 26.13.0). | `ChannelSeed` | S-changelog (26.3.0, 26.13.0) |
| Removed or missing media | **Not documented.** Changelog: songs with missing files appear in a trash view (25.9.0); library scans that change subtitles sync the playouts (26.13.0); content that ends before its scheduled duration is covered by fallback (26.11.0); playout items are located again after a config folder copy (26.11.1, 26.11.2). | Not adopted from ErsatzTV. Snugshelf rule for wave 0: a source item removed while its program is planned drops from the plan at the next rebuild; the running program plays to the end if the file exists, otherwise the fallback covers the rest; the position index is clamped. Added media enter the permutation at the next round (so the current round stays stable). | rule in `docs/features/LIVE_TV.md` | S-changelog |
| Playout items and history | Items are stored; erasing a playout erases related history, gaps and build status (26.2.0); build gaps are shown (26.7.1). | Adapt: the materialized program table is the plan; gaps are a Snugshelf warning in the channel editor. | `Program` | S-changelog (26.2.0, 26.7.1) |
| On-demand channels | Progress of on-demand channels is saved so channels do not restart at the same spot (26.8.0). | Adopt: "something plays only while somebody watches" (ROADMAP M6) is satisfied because the plan is timeline-based (wall clock), not progress-based; progress is not needed. | wall-clock timeline | S-changelog (26.8.0) |

### Loudness and streaming

| ErsatzTV concept | What it does | Verdict | Snugshelf name | Source |
|---|---|---|---|---|
| Loudness normalization | FFmpeg profile setting: off or LoudNorm with a target in LUFS (changelog 26.1.0: default -16 LUFS; 26.11.0: never applied to copied audio, switching it off copies the stream). **Not described on the official docs pages.** | Adapt. Needed so filler and content do not jump in level in a shared live stream. Snugshelf applies it only on the transcode path of live HLS, with one target per channel profile; never on a direct copy. Client stitching plays normal sessions and does not normalize. Whether the normalization uses a single or two-pass filter is a decision of S1/wave 0 (not documented by ErsatzTV). | `Channel.Loudness` (target LUFS, off by default) | S-changelog (26.1.0, 26.11.0) |
| FFmpeg profile | A set of transcoding settings applied to all content on a channel. | Adopt: one output profile per channel, fixed (D135). | `Channel.OutputProfile` | S-channels |
| Stream selector mode (default, custom) | Default audio: filter by preferred language and title, then the default or most channels; subtitles: filter by language, mode none, forced, default or any; custom selector for more control. | Adapt. D135: audio language and subtitle burn-in per channel rule (no several renditions). The default selector is the model; the custom selector is rejected. | `Channel.AudioLanguage`, `Channel.SubtitleMode` | S-channels |
| Streaming modes | Primary: HLS Segmenter (transcodes, supports watermarks, best at program boundaries) and MPEG-TS (a thin wrapper over the segmenter, for clients that need a tuner); secondary: HLS Direct (no transcode, no watermark, some clients have problems at program boundaries), MPEG-TS legacy (to be removed). | Background only. Confirms D135 and the S1 question: a transcoding segmenter handles boundaries best, a direct copy has client problems at boundaries. Snugshelf does not offer the choice; the mode is client stitching or live HLS. | none | S-channels |
| Channel number | Whole numbers or one decimal. | Adapt: a sortable channel number per channel for zapping and XMLTV. | `Channel.Number` | S-channels |

## Recommendation summary

**Adopt:** chronological/shuffle/random orders (seeded), play modes One, Count, Duration, Flood, source positions with seed and index, filler kinds pre/mid/post/tail/fallback, filler presets as reusable objects, pad-to-minute and round starts, custom guide title, channel logo, dead air fallback, per-channel output profile, per-source persisted state.

**Adapt:** fixed starts and overrun rule (one policy), blocks (any play mode), playlists as sources, mid-roll at chapters or interval with numeric minimum, tail behavior of duration mode (fillers, no offline image), multi-part grouping, watermark reduced to logo placement and intermittent mode, loudness normalization only on the live transcode path, stream selector default only, time zone and DST rules (own contract), removed and added media rules (own contract), build/extend/reset as one job.

**Reject:** shuffle of schedule items, trim, fill-with-group, season/episode order as separate order, marathons, playout templates and deco layering, sequential and scripted schedules, graphics engine, expressions, opacity expression and multiple watermarks, offline image, per-entry watermark or stream selection, custom playback order.

## Open points the ErsatzTV docs do not answer

- Time zone and daylight-saving rules (only bug fixes are listed).
- Minimum lengths of fillers and mid-roll spacing (no documented minimum; the expression variables are the only lever).
- Build, extend, reset semantics beyond the names; horizon length; daily rebuild (only a third-party mirror mentions it).
- What happens to a played-out position when media are removed or added (only changelog hints).
- Loudness filter details; watermark location and size enum values (not in the docs pages read).
- Interval-based mid-roll without chapters.
These are decided by Snugshelf in the contracts of wave 0, not inferred from ErsatzTV. Where a row above proposes a rule or name that `docs/features/LIVE_TV.md` "Contracts for wave 0" states differently (for example removed media), the contracts apply.
