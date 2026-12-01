# Spike M6 S4: chapters (cost of `-show_chapters`, table shape, coverage)

Date: 2026-12-01
Machine: Apple M5 Pro, 18 cores (cap 14 = floor(0.8 x 18) for FFmpeg `-threads`), 48 GiB RAM, macOS 27.2.1, local NVMe
FFmpeg/ffprobe: 9.0.2 (Homebrew build, not jellyfin-ffmpeg; `tools/install-jellyfin-ffmpeg.sh` targets Linux)
Script: `tools/spikes/m6-chapters.sh` (coverage), measuring harness for the numbers below was a throwaway script,
not tracked (method below is complete enough to repeat it).

## Method

- Source: lavfi `testsrc2` 160x90 at 5 fps + sine audio, H.264 ultrafast + AAC, generated once as MKV
  (30 s and 3600 s), then remuxed with `-c copy` into MKV and MP4. Chapters come from an ffmetadata file with
  `[CHAPTER]` blocks (equal length, titles "Chapter N"). Variants: no chapters, 5 chapters (30 s), 12 chapters
  (60 min), 100 chapters (60 min). Long files are about 30 MB. Generated into a temp folder outside the repo, deleted
  at the end.
- Commands (exact current scan arguments from `FfprobeMediaProbe`, D88 parts):
  - current: `ffprobe -v error -print_format json -show_format -show_streams -- <file>`
  - plus: the same with `-show_chapters`
  - only: `ffprobe -v error -print_format json -show_chapters -- <file>`
- Per file and command: 1 warm-up plus 10 runs, median, wall time of the process (fork, exec, exit), output to
  `/dev/null`, warm page cache. Cold-cache numbers need the developer's media disk (see the section at the end).
- The machine was otherwise idle. Run-to-run noise is about +-0.5 ms.

## Raw values (median of 10, ms)

| file | chapters | current | current + `-show_chapters` | `-show_chapters` only |
|---|---|---|---|---|
| short (30 s) MKV | 0 | 23.7 | 23.9 | 23.7 |
| short (30 s) MKV | 5 | 23.9 | 23.9 | 23.8 |
| short (30 s) MP4 | 0 | 23.9 | 23.5 | 23.8 |
| short (30 s) MP4 | 5 | 23.7 | 23.9 | 23.7 |
| long (60 min) MKV | 0 | 24.1 | 23.9 | 23.9 |
| long (60 min) MKV | 12 | 23.9 | 23.9 | 25.4 |
| long (60 min) MKV | 100 | 25.4 | 24.0 | 23.9 |
| long (60 min) MP4 | 0 | 25.6 | 25.7 | 25.8 |
| long (60 min) MP4 | 12 | 25.8 | 25.9 | 25.2 |
| long (60 min) MP4 | 100 | 25.9 | 26.1 | 25.9 |

A second full pass gave the same picture (all values 23.3 to 26.2 ms, no systematic difference between the three
commands). Output size: 100 chapters add about 26 KB of JSON (`-show_chapters` only: 30.7 KB; format plus streams
without chapters: 4.1 KB for the same file); 5 or 12 chapters add 0.3 to 1 KB.

## Findings

1. **`-show_chapters` costs nothing measurable at probe time.** The demuxer reads the chapter list while opening
   the file, the same open that `-show_format -show_streams`
   already pays. The wall time is the process start (about 24 ms for MKV, about 26 ms for MP4 on this machine); the
   difference with or without chapters, with 0, 5, 12 or 100 chapters, is inside the noise of +-0.5 ms (below 2 %).
2. **A separate call is not worth it.** `-show_chapters` alone costs a full process start plus a second open of the
   file (about 24 ms warm, an additional seek read on a cold disk or share), against about 0 ms when added to the
   existing call. Decision: add `-show_chapters` to the scan probe arguments and parse `chapters` from the same JSON.
3. **Open cost on a cold disk is the real unknown.** MKV with chapters at the end of a file and MP4 with `moov` at
   the end need an extra seek; this is the same cost as for the streams today and is not changed by the flag. Not
   measurable here (warm cache); the developer run below is a coverage run, not a cold-cache benchmark.
4. **Data volume:** about 260 bytes of JSON per chapter; 100 chapters are an assumed outlier (real libraries not sampled). The rows are written once per file at scan and replaced when
   size or mtime change.
5. Edge cases seen in the JSON: chapter `start_time`/`end_time` are strings in seconds with timebase-dependent
   precision (`start`/`end` in the timebase, `time_base` as a fraction), `tags.title` is missing when the file
   has no titles, and MKV files may carry several editions. The parser must tolerate a missing title and convert via
   `start / time_base`, not by parsing `start_time`.

## Table shape (proposal)

Context: D88 (a `MediaVersion` of a movie can consist of several `MediaFile`s, `PartNumber`, `MediaFile.Runtime`,
`MediaVersion.Runtime` = sum; playback uses one time axis from 0 across the parts) and D131 (`MediaMarker(MediaVersionId, Kind, StartTicks,
EndTicks, Source=chapter)`, intro and credits derived from chapter titles).

**Chapters belong to `MediaFile`, not to `MediaVersion`.** Reason: the chapters are a property of the container
that ffprobe reads, a part has its own chapter list starting at 0, a changed file (size/mtime) is re-probed and its
chapters replaced by delete and insert without touching its siblings, and a file deleted from disk takes its
chapters with it (`CASCADE`). A version-level table would need the scan to rebuild all parts whenever one part
changes, and could not tell which part a chapter came from.

```
MediaChapter
  Id            long, key
  MediaFileId   FK -> MediaFile, ON DELETE CASCADE
  Index         int, 0-based position in the file; unique (MediaFileId, Index)
  StartTicks    long, relative to the start of the file (part-local), same tick unit as MediaFile.Runtime / MediaMarker
  EndTicks      long, relative to the start of the file; EndTicks >= StartTicks
  Title         string?, nullable, max 512, trimmed; null when the file carries none
```

- Index on `(MediaFileId, Index)` (the unique key) serves every read; no index on `Title`. No `Language`
  column (MKV titles per language are reduced to the first by ffprobe); add it only when a feature needs it.
- Purge and merge: `MediaChapter` is covered by `MediaFile` purge through the cascade; `IItemPurgeParticipant`
  and `IItemMergeParticipant` need no entry of their own as long as the table has no `ItemId` FK (verify at wave 0
  against the contract in `src/Snugshelf.Data/CLAUDE.md`, because the rule "every table with an item FK brings
  both" is stated for item FKs). A merge of versions (D88 `JoinParts`) moves `MediaFile` rows, so their chapters
  follow with no work.
- Scan: probe returns `ProbedChapter(Index, Start, End, Title)` inside `ProbedMedia`; the scan replaces all chapter
  rows of a file in one step when the file is new or changed; `StreamDetailsBackfill` gets a candidate rule
  "existing file without chapter probe" only if existing libraries are to be filled without a rescan (needs a
  marker column such as `MediaFile.ChaptersProbedAt`, otherwise a file without chapters is re-probed forever).

### Multi-part versions (D88)

Stored times stay part-local. The offset is applied when reading for a version:

```
versionStart(chapter) = sum(MediaFile.Runtime of the parts with a smaller PartNumber) + chapter.StartTicks
versionEnd(chapter)   = the same offset + chapter.EndTicks
```

- The offset basis is `MediaFile.Runtime`, the same value D88 uses for the `ffconcat` `duration` per part, so
  chapter times land on the playback time axis (and on the HLS keyframe axis of D86) without drift.
  Storing absolute times instead would require rewriting the later parts whenever an earlier part is replaced or a
  part is added, which is exactly what the scan does for part joins.
- Titles stay as they are; an API consumer may show "Part 2: Chapter 3" by `PartNumber`. For a version with parts,
  chapter 0 of part 2 is not a continuation of the last chapter of part 1; no merging.
- If a part is missing or incompatible (409 `playback.parts_unavailable`/`parts_incompatible`), the version has no
  coherent axis; chapters are then not offered for it (same rule as playback).

### Relation to D131 (`MediaMarker`)

- `MediaMarker` stays as decided: version-level, on the version time axis, `Source=chapter`. It is a **derived
  projection** of `MediaChapter`: a chapter whose trimmed, case-insensitive title is in the Core list becomes a
  marker with the offset formula above. Because chapters sit in a separate table, the title list can be extended or
  changed and markers recomputed without re-probing files; storing only markers (as D131 reads literally)
  would lose the chapters and force a rescan per list change.
- `MediaChapter` also serves what D131 does not cover: chapter list and chapter seek in the player. If that is out
  of scope for M6, the table can be introduced together with `MediaMarker` anyway at the cost of one migration and
  about 260 bytes of JSON plus roughly 60 bytes of row per chapter.
- Markers need a clear owner for recomputation: after a scan of a file, for the version of that file (all parts,
  since offsets shift), in the same step that replaces the chapters.
- Migration for both providers via `tools/add-migration.sh`; row in DATA_MODEL; both entities in the OpenAPI
  schema only if the API exposes chapters (D131 exposes `markers[]` only).

## Reference library (developer run)

The coverage on the reference library needs the developer. Run (read-only, one ffprobe per
video file, nothing is written, no file or folder name is printed):

```
tools/spikes/m6-chapters.sh <library folder>
```

Paste only the script's totals below (files total, probe failed, files with chapters, chapters total, per
container, histogram, probe time). Never paste file names, folder names or titles. Note whether the run was cold
cache (first run after a reboot, or after `sudo purge` on macOS) or warm, and the kind of disk (local, network).

Run 2026-12-01 (developer-approved), inside the server container of the reference instance, read-only,
counted with the bundled jellyfin-ffprobe. The container image has no `perl`, so the script itself could not
run there; the same counting (`-show_chapters`, totals only) ran as an inline loop without probe timing. Sample: the
first 150 MKV/MP4 files per content kind and disk (2130 files). Failed probes were not counted separately; a failed probe counts as a file without chapters.

| Content kind | Files (MKV / MP4) | With chapters | Chapters total | 0 | 1 to 4 | 5 to 12 | 13+ |
|---|---|---|---|---|---|---|---|
| Movie files | 480 (479 / 1) | 321 (67 %) | 6123 | 159 | 9 | 101 | 211 |
| Series episode files | 900 (893 / 7) | 220 (24 %) | 2872 | 680 | 34 | 74 | 112 |
| Anime episode files | 750 (750 / 0) | 410 (55 %) | 1859 | 340 | 160 | 250 | 0 |

Probe time: not measured (no `perl`); cold-cache cost stays unmeasured.

Validation of the script on the generated folder (10 files, subfolder and file names with spaces; macOS
system bash 3.2.57): files total 10, files with chapters 6 (60 %), chapters total 234, histogram
0: 4, 2-5: 2, 11-20: 2, 51+: 2, median probe time 23.0 ms, p95 26.0 ms. An empty folder prints zero totals.
`shellcheck` was not installed on the machine and was not run; `bash -n` and the bash 3.2 run pass. The Linux
branch (GNU `find`, `mktemp`, `awk`, `perl`) was not run.

## Not measured

- Cold-cache cost (needs the developer's media disk or a share).
- Real-world files (muxer-produced chapter lists, MKV with several editions, chapters stored in a trailing
  Chapters element), and jellyfin-ffmpeg on Linux; the container run of the T1 spike may cover the latter.
- The row count and index size in the database at a library of 10k files (about 400k chapter rows at 40 per
  file): trivial for both providers, no measurement taken.
