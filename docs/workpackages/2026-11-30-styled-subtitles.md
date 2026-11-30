# Styled subtitles through libass (JASSUB)

Implementation plan: [2026-11-30-styled-subtitles](../plans/2026-11-30-styled-subtitles.md)

## Goal

Text subtitles look in the WebUI player the way their authors made them. Anime typesetting from ASS/SSA (fonts
including the font attachments of the MKV, colors, outlines, `\pos`, rotation, karaoke, signs) and SRT with positions
(`{\an8}`) or colors render through libass in the browser (JASSUB). Plain dialogue without typesetting stays in the
WebVTT overlay, which keeps the browser's font fallback for every script and stays above the control bar.

## Starting point

- `SubtitleCache` converts every text track (SRT, ASS, MicroDVD, SubViewer, mov_text, WebVTT, embedded or external)
  with ffmpeg to WebVTT, served at `GET /subtitles/{streamId}.vtt` (D81, D88, D89). An embedded track reads the whole
  media file. No `-sub_charenc`: external files that are not UTF-8 lose their non-ASCII lines.
- Measured 2026-11-30 with the local ffmpeg: the WebVTT encoder drops `{\an8}` and `<font color>` of SRT and every ASS
  style; converting the same SRT to ASS keeps `{\an8}` and `{\c&HFF&}`. Converting an embedded ASS track of an MKV
  with `-c:s ass -f ass` keeps `[Script Info]` (`PlayResX/Y`), `[V4+ Styles]` and every override tag.
  `ffprobe -select_streams t` lists MKV attachments with `filename` and `mimetype` tags;
  `ffmpeg -dump_attachment:<index> <out> -i <file> -t 0 -f null -` writes one byte-identical.
- The scanner records no attachments; `MediaStreamType` has no attachment value.
- The player draws WebVTT cues itself in `SubtitleOverlay` (`web/src/player/subtitles.tsx`, D133 (4)), raised above
  the control bar; native rendering only in picture-in-picture and native iOS fullscreen. Part A (committed on `main`
  before this plan is claimed): the overlay has no background box, white text with a black outline.
- CSP `script-src 'self'` forbids WebAssembly compilation; `worker-src 'self' blob:`, `connect-src 'self'` and
  `Cross-Origin-Opener-Policy: same-origin` are set, no COEP.
- JASSUB 2.5.38 (npm; WASM + worker, WebGL with Canvas2D fallback, single-threaded without COEP). License
  `LGPL-2.1-or-later AND (FTL OR GPL-2.0-or-later) AND MIT AND MIT-Modern-Variant AND ISC AND NTP AND Zlib AND
  BSL-1.0`; transitive `rvfc-polyfill@1.0.8` is `GPL-3.0`. JASSUB loads only its default font (Liberation Sans) unless
  fonts are given. The developer approved the dependency on 2026-11-30 and chose the hybrid renderer (plain SRT stays
  in the WebVTT overlay) the same day.

## Scope

- **Server, conversion:** `SubtitleCache` writes `.vtt` and `.ass` of a track in one ffmpeg run (one read of the
  media file, both cached as `{streamId}-{mtime}[-fps].vtt|.ass`, one process per key, cleanup by `subtitle-cache`).
  ASS output: embedded ASS/SSA with `-c:s copy -f ass`, every other codec with `-c:s ass`. External `.ass`/`.ssa` are
  stored as their original text (keeps `[Fonts]`/`[Graphics]`), only re-encoded to UTF-8 when needed.
  **Charset rule for external text files** (both outputs): UTF-8 (BOM allowed) as is; UTF-16 with BOM decoded in
  .NET; anything else that is not valid UTF-8 is read with the code page of the track language (`zh` 54936, `ja`
  932, `ko` 949, `ru/uk/bg/sr` 1251, `pl/cs/sk/hu/hr/sl/ro` 1250, `el` 1253, `tr` 1254, `he` 1255, `ar/fa` 1256, else
  1252; a failing strict decode falls back to 1252); ffmpeg always gets a UTF-8 temp copy inside the cache folder.
  Hit check per output: a miss runs the two-output conversion (one conversion); if it fails, one retry with the
  WebVTT-only command of today caches only `.vtt` and `.ass` answers 500 (the client uses the overlay).
- **Server, typesetting flag:** an ASS track is **typeset** when its source codec is `ass`/`ssa`, or when its converted
  ASS has, inside a `{...}` override block, a tag other than `\b`, `\i`, `\u`, `\s` (with `0`/`1`/empty); `\N`,
  `\n`, `\h` outside blocks do not count. **Coverage rule:** a track is not typeset when the version has no font
  attachments, the ASS has no `[Fonts]` section and its dialogue text has a letter outside Latin, Greek and Cyrillic
  (JASSUB's default font covers only those); such tracks use the WebVTT overlay with the browser's font fallback.
  Derived on read (pure function over the source codec and the cached `.ass`, the merged one for multi-part), no
  sidecar.
- **Server, fonts:** font attachments of every media file of the track's version (part order, then attachment index).
  Font = mimetype `font/*`, `application/x-truetype-font`, `application/x-font-ttf`, `application/x-font-otf`,
  `application/vnd.ms-opentype`, `application/font-sfnt`, `application/font-woff`, or extension `.ttf/.otf/.ttc/.woff/
  .woff2`, and the bytes start with an sfnt/woff signature (`00 01 00 00`, `OTTO`, `true`, `ttcf`, `wOFF`, `wOF2`).
  Only Matroska/WebM files are probed. Extraction on first need with an explicit output path per attachment (never
  the `filename` tag), stored content-addressed as `{Paths:Cache}/fonts/blobs/{sha256}{ext}` (ext from the whitelist,
  else from the mimetype, else `.ttf`) plus an index `{Paths:Cache}/fonts/files/{mediaFileId:N}-{mtime:x}.json`
  (hash, ext, size, family names). Family names from the sfnt `name` table (IDs 1, 4, 6; every face of a TTC); WOFF/
  WOFF2 without names. A dedupe hit sets the blob's mtime to now before the index is written; an index entry whose
  blob is missing answers 404 and the index is deleted (rebuilt on the next `/info`). Caps: 200 fonts and 256 MiB per media file, the rest skipped with one warning. ffmpeg/ffprobe
  missing or failing: empty font list, logged once per file. A missing part contributes no fonts.
- **API:**
  - `SubtitleTrack` gains `AssUrl` and `InfoUrl` (relative like `Url`, every text track).
  - `GET /subtitles/{id}.ass` -> `text/x-ssa; charset=utf-8`.
  - `GET /subtitles/{id}/info` -> `SubtitleInfo(bool Typeset, IReadOnlyList<SubtitleFont> Fonts)`,
    `SubtitleFont(string Url, IReadOnlyList<string> Names, long Size)`; `Fonts` is filled only when `Typeset`.
  - `GET /subtitles/{id}/fonts/{hash}` -> the font bytes (`font/ttf`, `font/otf`, `font/collection`, `font/woff`,
    `font/woff2`, ETag); a hash not in the version's index -> 404.
  - Same `st` token, session, version, image-format and library checks as `.vtt`; `MediaPaths.SubtitleAss`,
    `SubtitleInfo`, `SubtitleFont`. OpenAPI and `schema.gen.ts` regenerated. Rate limit `media` (3000 per window) and
    `st` log masking already cover the new URLs.
- **Multi-part (D88):** ASS merge when `PlayResX`, `PlayResY`, `LayoutResX/Y`, `ScaledBorderAndShadow`, `WrapStyle`,
  `YCbCr Matrix` and the styles section are equal: header of part 1, `Dialogue:` and `Comment:` shifted by the part
  offsets, `[Fonts]`/`[Graphics]` of all parts appended (deduplicated by name). Otherwise `.ass` and `/info` answer 404
  and the client uses the WebVTT overlay. `PartSubtitles.Merge` (WebVTT) stays unchanged.
- **CSP:** `script-src 'self' 'wasm-unsafe-eval'`, nothing else changes; the guard against `'unsafe-eval'` stays.
- **WebUI:** dependency `jassub` pinned exactly to `2.5.38`, loaded lazily (own chunk, only `/play/$id`).
  `SubtitleOverlay` for the chosen text track: fetch `/info` on the main thread; `Typeset` and `supportsAss()` and not
  in a native view -> fetch the `.ass` text and create JASSUB with `subContent`, an own canvas
  (`canvas.player-subtitles-ass`, under the controls, `pointer-events: none`), `availableFonts` for named fonts (lazy),
  `fonts` for unnamed ones, `queryFonts: false`; every `<track>` `disabled` meanwhile. Otherwise (not typeset, any
  fetch fails, JASSUB `ready` rejects, unsupported) the WebVTT overlay as today with the chosen track `hidden`.
  Native views keep `showing`. Track change, new decision URLs, native view and unmount destroy the instance; a late
  `ready` of a destroyed instance is ignored. Every instance gets a fresh canvas element (a canvas can be transferred
  to a worker only once); `data-subtitle-renderer="libass"` is set only after `ready` resolves. The typeset canvas keeps the authored positions and is not raised above
  the control bar. Absolute URLs via `new URL(imageUrl(baseUrl, url), document.baseURI)`. The stage carries
  `data-subtitle-renderer="libass|webvtt|native"`.
- **Licenses:** `tools/licenses/exceptions.json` gets `jassub` (full expression; FreeType used under
  GPL-2.0-or-later) and `rvfc-polyfill` (`GPL-3.0`, combinable with AGPL-3.0 per section 13 of both licenses), with
  the developer's approval of 2026-11-30; `allowed.json` stays unchanged.
- **Docs:** D134 (and the partial supersession of D133 (4), notes on D88/D89), PLAYBACK, ARCHITECTURE, DEPLOYMENT
  (bundled JASSUB/libass licenses, font cache size), unit CLAUDE.md files, roadmap tick.

## Out of scope

- Image subtitles (PGS, VobSub, DVB): still burned in. Burning in a text subtitle (forced, transcode) keeps using the
  WebVTT file and loses typesetting (known limit in D134).
- Fallback fonts for non-Latin text inside typeset ASS without attached fonts: the coverage rule sends such tracks to
  the WebVTT overlay (glyphs shown, typesetting lost); T2 records in a spike whether libass in JASSUB falls back per
  codepoint (result in D134), shipping fonts is a later item.
- Encoding detection beyond the language-based code page (e.g. a Shift_JIS file with an unknown language reads as
  1252).
- Font files next to the media file or in a `Fonts` folder of a release.
- COEP for multi-threaded JASSUB (COOP is already set; COEP would affect the whole WebUI).
- Raising typeset subtitles above the control bar, user styling options, OS caption settings for the canvas.
- Changes to the scanner, the data model or `TranscodeManager`.
- Native apps: they get `AssUrl`/`InfoUrl` through the API, rendering there is their own work.

## Acceptance criteria

- [x] `GET /subtitles/{id}.ass` of an embedded ASS track keeps `PlayResX: 1920`, the style line and
      `{\pos(200,150)\frz15}`; an external SRT with `{\an8}` and `<font color="#ff0000">` gives `{\an8}` and
      `{\c&HFF&}` (integration test, both DB providers).
- [x] One ffmpeg run per embedded track for `.vtt` and `.ass` together (integration test counts processes).
- [x] External `.ass` with a `[Fonts]` section served byte-identical; an external Windows-1252 SRT and `.ass` with
      `ä` give UTF-8 output containing `ä` in both `.vtt` and `.ass`, with the same number of events as the source;
      a GBK SRT with language `zh` contains `你好` (integration and unit tests).
- [x] `/info`: `typeset` true for an ASS source and for an SRT with `{\an8}`, false for a plain SRT (only `<i>`/`<b>`,
      two lines) and for a Japanese ASS without attached fonts; true for the same Japanese ASS when the MKV attaches a
      font; fonts listed only when typeset (integration test).
- [x] Multi-part: two SRT parts -> one ASS, part 2's `0:00:01.00` becomes `0:00:31.00` for a 30 s part 1; two ASS parts
      differing only in `Title` and Aegisub sections merge; different styles -> `.ass` and `/info` 404 (unit and
      integration tests).
- [x] Fonts: `/info` of an MKV with a valid TTF (`application/x-truetype-font`), a valid WOFF2 (by extension), a
      `text/plain` attachment and a garbage `.ttf` lists exactly the two fonts with names (TTF) and without (WOFF2);
      `/fonts/{hash}` returns the bytes with the right Content-Type; an unknown hash, a foreign session (403), a bad
      token (401), an image subtitle and a file outside the library folders give the same answers as `.vtt`; an
      attachment named `../../evil.ttf` is stored only inside the blob folder; the second request starts no process;
      two files with the same font store one blob; a reused blob is not deleted by the cleanup (integration and unit
      tests).
- [x] Cache cleanup removes `.vtt`/`.ass`, font indexes and unreferenced blobs older than 30 days and keeps fresh ones
      (unit test).
- [x] `decide` returns `assUrl` and `infoUrl` for every text subtitle; OpenAPI and `api:check` current.
- [x] CSP `script-src` is exactly `'self' 'wasm-unsafe-eval'`, no directive has the token `'unsafe-eval'` (test).
- [x] Player unit tests: typeset -> JASSUB with `subContent`, own canvas, `availableFonts`/`fonts` from `/info`,
      tracks `disabled`, renderer `libass`; not typeset -> no JASSUB module loaded, overlay shows cues, `webvtt`;
      `/info` or `.ass` 404 or `ready` rejects -> `webvtt` with cues; track change before `ready` -> only the new
      instance renders, the old one destroyed once; the second instance gets a different canvas element; native view ->
      `native`; absolute URLs under base `/snug`.
- [x] E2E (Chromium and WebKit media projects): "Anime Probe (2024)" (black video, ASS sign: a filled red vector box
      `\p1` at `\an7\pos(480,300)` from 0:05 to 0:08, no font dependency) reports `libass` after `ready`; with the
      controls hidden: no red before 4.5 s, red in the top-left quarter and none in the bottom half between 5.5 and
      7.5 s. In WebKit the pixel checks are skipped with the reason (Playwright WebKit captures no canvas drawn by a
      worker, probe of 2026-11-30); there the test asserts `libass`, exactly one canvas with the video's box and the
      libass log of rendering the 5 to 8 s event (developer decision 2026-11-30). The cue-box test keeps passing with renderer `webvtt` on its plain
      SRT. An engine without `OffscreenCanvas` skips the libass test with the reason.
- [x] `license:check` green, `THIRD-PARTY-NOTICES.md` generation lists `jassub`.
- [x] `node .claude/verify.js` (full) green.
- [x] Docs updated (D134, D133/D88/D89 notes, PLAYBACK, ARCHITECTURE, DEPLOYMENT, CLAUDE.md files), roadmap task
      ticked.

## Post-merge checks

- On the reference instance after `:edge`: an anime episode with typeset ASS (signs, karaoke, attached fonts) plays in
  Safari and Chrome with the authored look; an SRT with `{\an8}` shows at the top; a plain Japanese SRT shows its
  glyphs in the WebVTT overlay. Reported by the developer.

## Open questions

None.
