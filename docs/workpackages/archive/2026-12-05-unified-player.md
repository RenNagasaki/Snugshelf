# Unified player: live TV player with the normal player's layout and controls, queue button

Implementation plan: [2026-12-05-unified-player](../plans/2026-12-05-unified-player.md)

## Goal

One player look and one set of controls for the whole WebUI. The live TV player (`/livetv/$id`) gets the layout and
the controls of the normal player (`/play/$id`) and leaves out only what live TV lacks. Both players get a queue
button next to the view buttons: the normal player shows the playlist while one plays (`?playlist=`), else the
current season of the series being watched, later the collection; the live TV player shows the channel's programs
(`Sendungen`). Users switching between a movie and a channel find the same buttons in the same places, the queue
makes "what comes next" visible in every view (page, window, fullscreen), and zapping or picking the next title keeps
the view, as the developer's player design canvas shows.

## Starting point

- Normal player: `web/src/player/Player.tsx` and `PlayerControls.tsx` (overlay: top back link and title, centre play
  button, bottom seek bar, +/-10 s, "Up next", volume, time, quality, "Audio & subtitles" with speed, picture in
  picture, view group page/window/fullscreen), notes in `web/src/player/controls.CLAUDE.md`. `PlayerControls` is tied
  to one `<video>` through `useMediaState` and `media.*`; idle timer, keys and the Esc order live in `Player.tsx`.
  `pages/player.tsx` shows "Up next" (`NextEpisodes`, the next four episodes of the season) next to the player. The
  route renders the page with `key={id}`, so the next title remounts the stage and leaves fullscreen and window view.
- Live TV player: `web/src/pages/livetv-player.tsx` (page header "Live TV", a bare 16:9 stage the engine mounts into,
  text buttons Pause/Resume and "Back to live" below it, route also with `key={id}`), `LiveChrome.tsx` (text buttons
  channel down/up, mute, info, live badge, now/next, logo and subtitles in the stitch overlay, keys on the chrome
  root). No view modes, no volume slider, no time display, no overlay controls. Engines `stitch.ts` (client
  stitching, two `<video>` elements swapped at every out-point, slate for dead air) and `liveHls.ts` (one `<video>`,
  "live" = the planned position on the server clock, the playlist edge runs 13 to 24 s ahead of it; timeshift through
  `POST .../viewers/{viewerId}/timeshift`), contract `engine.ts`.
- Server timeshift rule (`LiveViewerActions`, `LiveViewerAdvance`): `at` must not be after now; it is allowed anywhere
  in the viewer's current program (content or filler) and in earlier programs only from the start of the last content
  program the viewer advanced out of; otherwise 404 `request.not_found`. Each accepted `POST` starts a new shift
  transcode.
- `engine.ts`, `pages/livetv-player.tsx`, `page.css`, `page.test.tsx` and `web/playwright.config.ts` were frozen by
  LIVE_TV "Wave 0d additions"/"Wave 0e additions" so the three wave 2 plans (`m6-stitch`, `m6-livehls`, `m6-web`) could
  run in parallel. All three are merged and no plan is open, so the freeze has done its job; this plan lifts it
  explicitly for these files (D141). LIVE_TV, `web/CLAUDE.md`, `web/e2e/CLAUDE.md` and the `LiveChrome.tsx` header still
  say "no seek bar, never a second pause control"; D141 supersedes that.
- Viewer data exists without an API change: `GET /api/v1/guide` (content programs of visible channels folded with their
  fillers, padding-only groups as role `fallback` with an empty title, window at most 24 h, 404 for a channel the user
  cannot see; `useGuide` in `web/src/livetv/api.ts`, `useProgramTitle` in `web/src/livetv/list/parts.tsx`, `formatTime`
  in `web/src/livetv/time.ts`), `GET /items/{id}/children` (`useChildren`), playlists (`usePlaylist`, `nextEntry` in
  `web/src/playlists/api.ts`).
- E2E: `player.spec.ts` runs in `<run>-playback` (Chromium only, library `Player Shows` with one episode); the live TV
  specs run in Chromium and WebKit; the live window is 36 s (6 x 6 s) and most E2E programs last 30 s.
- Design: the developer's player design canvas (boards "Player - Normalbild", "Player - Browser-Vollbild",
  "Player - Vollbild", prop `kontext` = Playlist, Staffel, Kollektion, Live TV). The link is in the local notes only and
  never goes into tracked files.

## Scope

- **Shared controls and stage behaviour:** `PlayerControls` works on a transport abstraction (`PlayerTransport`)
  instead of a `<video>`, and one hook (`useStageControls`) owns the idle timer, the base keys, the Esc order, click
  (play/pause) and double click (fullscreen) on the picture for both players. Bar order as in the design: play, -10 s,
  +10 s, mode buttons (normal: "Up next"; live: channel down/up), volume button and slider, time, spacer, extra text
  buttons (live: "Back to live", now/next), quality, queue, "Audio & subtitles", picture in picture, view group. Time
  text and `aria-valuetext` follow the scrub thumb as today. The back link carries its own label per player.
- **View kept across titles and channels:** the stage stays mounted when `id` changes (next title, queue pick, channel
  up/down); only the playback (decision, engine round) restarts, so window and fullscreen view survive.
- **Queue (normal player):** a queue button labelled by its source. Source: the playlist while `?playlist=` resolves
  (a playlist that answers 404 falls back to the season), else the whole current season of an episode (by number,
  episodes without a number last, the current one marked, lower numbers marked as past), else none (movie without
  playlist: no button, no card). In page view the list stands as a card next to the player (replaces "Up next") and
  the button moves the focus to the card (scrolling it into view, no overlay: the page-view stage is too small for
  one). In window and fullscreen view the button opens the list as an overlay inside the stage (close button, Esc;
  counts as an open field so the controls stay shown). The overlay title is plain text, not a heading (the region
  carries the name; a heading inside the stage would break the page's heading order). Picking an entry plays it (`/play/$id`, `?playlist=` kept for playlist entries); the
  current entry scrolls into view.
- **Collection slot:** the source type has a `collection` kind and the panel renders any source generically, so the
  collection only needs a source hook once collections exist (M5 "Collections"). No collection is built, fetched or
  shown.
- **Queue (live TV):** the same button, labelled `Sendungen` (de) / "Programs" (en), lists the channel's guide groups
  for a window around now on the server clock (past ones marked, the running one current, start time as the number,
  `fallback` groups titled like the guide does), not pickable; a guide error shows a text in the card while playback
  goes on. Live HLS adds the action "From the start" (seek to the start of the seek range); otherwise the action row
  stays empty.
- **Live TV layout and controls:** the live page uses the normal player's page layout (stage with the three view
  modes, details under the stage: program title, channel, time; programs card next to it in page view) and the shared
  controls; engine layers (slate, stitch overlay, logo, notices) sit below the controls and never take their clicks.
  Live HLS: seek bar over the range the server allows (start: the last content program the viewer watched to its end,
  else the current program; end: the planned live position), +/-10 s, keys left/right, "Back to live" whenever behind
  live. Client stitching: no seek bar and no +/-10 s, a non-interactive progress of the running program instead. Both:
  play/pause (pause and resume of the engine, timeshift as today), volume slider, mute (the stitch auto-mute keeps
  working), channel down/up, now/next (opened by hovering or focusing the stage and by `i`), live badge, keys of both
  players merged on the stage. Picture in picture and the iPhone fullscreen fallback for live HLS only (client
  stitching swaps elements at every out-point; there the fullscreen button is hidden where only video fullscreen
  exists). Stitch subtitles move up with the controls like in the normal player.
- **Engine contract (`engine.ts`) additions:** volume, seek capability, seek range, seek to a program date-time, the
  element for picture in picture; implemented by both engines (stitching: volume only, the rest reports "not
  available").
- Tests (Vitest, E2E incl. axe on both player pages), release test plan section and doc artifacts as listed in the
  implementation plan.

## Out of scope

- Collections themselves (M5 "Collections"): data, API, pages.
- The design's queue actions without a function behind them: shuffle, repeat, automatic next (D130 stays its own
  roadmap task), hide watched, record a program, reminders; also watch party, stream to device and "Skip intro"
  (existing roadmap tasks).
- Quality choice and audio/subtitle choice in the live TV player (developer decision 2026-12-05: neither).
- Seeking in client stitching (would need a larger stitch engine rework).
- Any server or API change; schema and `openapi.json` stay as they are.
- The e2e post-merge checks of plan 2026-12-04-e2e-webkit-stability.
- The live HLS and stitch start order: `play()` only after `canplay` outside a seek or after `seeked` stays exactly as it
  is, also for the new seek path.

## Acceptance criteria

- [x] `PlayerControls` takes a `PlayerTransport` (no `RefObject<HTMLVideoElement>` in its props) and both players use `useStageControls`; the existing `player.test.tsx` and `panels.test.tsx` expectations hold except the replaced "Up next" card; while scrubbing, the time text shows the thumb position (unit test).
- [x] Normal player, episode without `?playlist=`: the queue button ("Staffel"/"Season") opens an overlay inside the stage listing every episode of the season in number order with the current one `aria-current="true"`; picking another episode plays it; in page view the same list is a card next to the player and `NextEpisodes` is gone.
- [x] Normal player with `?playlist=<id>`: the queue lists the playlist's entries in order with the current one marked; picking an entry plays it with `?playlist=<id>` kept; a 404 playlist falls back to the season; a movie without a playlist shows neither the button nor the card.
- [x] The queue source type has a `collection` kind that the panel renders like the others (unit test with a hand-built collection source); no collection data is fetched anywhere.
- [x] In page view the queue button focuses the card (no overlay opens); the queue overlay works in window and fullscreen view, closes with its close button and with Esc (in window view the first Esc closes the overlay, the second leaves the window view; in browser fullscreen the browser's Esc leaves fullscreen and the overlay stays open), and keeps the controls from fading out while open.
- [x] Changing the title (queue pick, "Up next") in window view and changing the channel (channel up/down) in window view keep window view: the stage element stays the same and `player-window-open` stays on `<html>` while the next title or channel loads, no state of the old title or channel shows (unit tests on `PlayerPage` and the live page; fullscreen by hand, TESTPLAN item).
- [x] Live TV page while playing: stage with the three view modes and the shared controls (big play button, play/pause, volume slider, mute, time text, programs button, view group), live badge while live, channel down/up buttons, now/next, logo and stitch subtitles; no quality and no "Audio & subtitles" button; while starting and in every other page state the top bar and the view group, with the page notice (and retry) inside the stage outside page view; the stitch slate never covers the controls.
- [x] Live HLS seek (unit tests in `liveHls.test.ts`): `seekRange().end` is the planned live position (server clock), not the playlist edge; `seekRange().start` follows the server rule (current program after tune-in during content or filler; last content program once a loaded segment reached its end; backward seeks never advance), and the program reported to the page follows backward seeks; a target inside the playing stream's current window seeks in place (latest level details; native HLS through `getStartDate()`), before it starts or replaces a timeshift with the clamped `at`, at the live position goes back to live; a user seek behind live in the live stream reports `timeshift` with `canGoLive` and "Back to live" seeks in place, while a stall keeps `playing`; a seek from a shift stream into the live window loads the live stream once at the target (no jump to live in between); a seek refused with 404 keeps the current stream and shows the notice, another refusal while shifted reloads live with the notice; seeks are serialized (two seeks during one pending `POST` give exactly two `POST`s, the first and the last target); a seek while paused stays paused and resume plays at the target; `play()` only after `canplay`/`seeked`.
- [x] Client stitching: no seek bar, no +/-10 s, no picture in picture; a non-interactive progress of the running program; `setVolume` applies to both video elements and to elements loaded after a swap (unit test).
- [x] Programs list in live TV: the channel's guide groups for the window around now on the server clock, the running one current and scrolled into view, past ones marked, `fallback` groups titled like the guide, entries not pickable, a guide error shows a text and playback goes on; "From the start" only for live HLS and it seeks to `seekRange().start`.
- [x] Every new or changed UI string exists in `de` and `en` (`i18n.test.ts` green), wording per `docs/sprache.md` (`Sender`, `Sendung`/`Sendungen`; no `Programm`, no `Kanal`); unused keys removed.
- [x] The measurement attributes (`data-shown-at`, `data-sampled-at`, `data-first-frame-at`, `data-play-requested-at`), `data-page-state`, `data-engine-state`, `data-channel-id` on `.livetv-player` and `data-program-id` on `.livetv-chrome` keep their meaning, also after a channel change without remount (`page.test.tsx` green).
- [x] E2E green in a local Playwright run: new `player-queue.spec.ts` (Chromium project `<run>-playback`, own `shows` and `movies` libraries on their own fixture folders: season queue, playlist queue, movie without button, Esc, axe with the overlay open and closed); `livetv-livehls.spec.ts` (in every project an in-place seek enters `timeshift` and "Back to live" returns within the existing tolerance; in the Chromium `prefix` run, the only one with a program longer than the window, a seek to the program start opens a shift stream; axe while playing) and `livetv-stitch.spec.ts` (no `.player-seek`, channel up from `.player-bar`, programs list opens, axe while playing) in their Chromium and WebKit projects.
- [x] D141 in `docs/OPEN_QUESTIONS.md`; the "no seek bar / no second pause control" statements in LIVE_TV, `web/CLAUDE.md`, `web/e2e/CLAUDE.md` and `LiveChrome.tsx` are updated; `docs/release/TESTPLAN.md` has a "Unified player" section; the other doc artifacts of the implementation plan are updated; the roadmap task is ticked.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on exactly the final tree.

## Post-merge checks

- The origin/main pipeline after the developer's push is green, including the `e2e` jobs with the live TV projects (qualified CI, ci-watch).
- By hand on the next `:edge` (TESTPLAN "Unified player" by-hand items): Safari native HLS seek, iPhone fullscreen for live HLS, picture in picture across a timeshift reload, channel change in browser fullscreen.

## Open questions

None. Decided with the developer on 2026-12-05: live HLS seek bar over the range the server allows, stitching
progress only; queue actions without a function are left out (empty action row as the extension point); queue as a
card in page view (the button focuses it) plus an overlay in window and fullscreen view (changed 2026-12-05 after
E2E showed the overlay unusable in the small page-view stage; the overlay title is not a heading); no quality and no track choice in live TV; the view survives a title
or channel change; the roadmap task moved from the Backlog to M5.
