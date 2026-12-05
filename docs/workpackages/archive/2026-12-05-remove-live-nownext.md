# Remove the live TV now/next overlay

Implementation plan: [2026-12-05-remove-live-nownext](../plans/2026-12-05-remove-live-nownext.md)

## Goal

Drop the live TV now/next overlay and everything that only exists for it (info button, `i` key, the overlay's timers and texts). The programs list of the unified player (queue button `Sendungen`/"Programs": card in page view, overlay in window and fullscreen view) already shows the whole schedule with the running program marked, so now/next repeats it and covers the picture (developer decision 2026-12-05 after the by-hand tests of TESTPLAN section 11).

## Starting point

`main` at db2bb3e (pipeline 2551 green). `LiveChrome.tsx` renders `div.livetv-nownext.livetv-nownext-overlay` (content programs only; open 5 s after tune-in, on a content change, on `showToken` and while `controlsShown`), into `.livetv-chrome` for live HLS or portaled into the stitch overlay. `pages/livetv-player.tsx` holds `showToken`, the `i` extra key and the trailing info `IconButton` (`livetvPlayer.controls.nowNext`, `controlIcons.info`) and passes `controlsShown` and `showToken`. Styles `.livetv-nownext*` in `stitch.css`; texts `livetvPlayer.controls.nowNext`, `livetvPlayer.chrome.now`, `.next`, `.noProgram` in both locales (`livetvPlayer.chrome.time` is also used by the page's program time). The E2E `livetv-stitch.spec.ts` compares the overlay's now title with the `now` API.

## Scope

- `LiveChrome.tsx`: remove the overlay, `nowNextOf`, `lastContent`, `nowNextShowMs`, the props `controlsShown` and `showToken` and their timers; keep the channel queries (`useLiveChannels`, `useLiveChannel`, `useNeighbourChannels`), the invalidation of `['livetv','channels']` on a program change (shared key with the Live TV list), logo, stitch subtitles, auto-mute notice and `data-program-id`.
- `pages/livetv-player.tsx`: remove `showToken`, `showNowNext`, the `i` extra key and the info button; the `trailing` slot keeps "Back to live".
- `PlayerControls.tsx`: drop `controlIcons.info` and the now/next mention in the `trailing` doc comment if nothing else uses them.
- `stitch.css`: remove the `.livetv-nownext*` rules (also inside the media query).
- Locales `de`/`en` `livetv-player.json`: remove `controls.nowNext`, `chrome.now`, `chrome.next`, `chrome.noProgram`; keep `chrome.time`, `chrome.live`, `chrome.autoMuted`.
- `LiveRoundProps` loses `controlsShown` and `showToken` (the stage's own `is-controls-shown` stays); `LiveChrome` loses what only served now/next (its `useLiveChannels()` call and `summary`, `isContent`, `time`, `line`) while the exported hooks stay.
- Tests: `LiveChrome.test.tsx` and `page.test.tsx` lose the now/next cases and gain the absence checks below; `data-program-id` and the `['livetv','channels']` refetch on a program change, so far checked only inside now/next cases, get a test of their own; E2E `livetv-stitch.spec.ts` compares `data-program-id` of `.livetv-chrome` with the `now` API program id instead of the overlay title.
- Docs: new decision D142 in `docs/OPEN_QUESTIONS.md` (amends D141), `docs/features/LIVE_TV.md` (Extras, wave 0d/0e chrome lines, Unified player "Both modes"), `web/CLAUDE.md` ("Live player" bullet), `web/src/livetv-player/CLAUDE.md`, `web/src/player/controls.CLAUDE.md` (bar order, stage keys), `web/e2e/livetv.CLAUDE.md`, TESTPLAN section 11 (a by-hand item), ROADMAP backlog item "arm the stage idle timer on mount" (drop the now/next mention).

## Out of scope

- Arming the stage idle timer on mount (own backlog item).
- The slow `DELETE .../timeshift` (own backlog item).
- Server side: the guide and `now` APIs and the channel summary's `now`/`next` stay (used by the Live TV list, guide and engines).
- Archived plans and work packages and finished roadmap lines keep their historical wording.

## Acceptance criteria

- [x] Neither live mode renders `.livetv-nownext` and the bar has no "Show now and next" button; `i` on the stage does nothing (unit tests in `page.test.tsx` for stitch and live HLS)
- [x] Logo, stitch subtitles, auto-mute notice and `data-program-id` behave as before: the remaining `LiveChrome.test.tsx` cases stay green and a dedicated test checks `data-program-id` ('7' then '8') and one refetch of `['livetv','channels']` on the program change
- [x] No source file references `nownext`, `nowNext`, `showToken`, `nowNextShowMs`, `controlsShown` of LiveChrome or the removed text keys (`grep` over `web/src` and `web/e2e` empty apart from unrelated matches)
- [x] Both locales have the same keys (`src/i18n/i18n.test.ts` green)
- [x] `livetv-stitch.spec.ts` no longer depends on the overlay (compares `data-program-id` with the `now` API program id)
- [x] D142 recorded; LIVE_TV.md, the four CLAUDE.md files, TESTPLAN section 11 and the ROADMAP backlog item no longer describe now/next as current behaviour
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green for exactly the final tree

## Post-merge checks

- After the developer's push: the origin/main pipeline is green, including `e2e` (`livetv-stitch.spec.ts` in every livetv project).

## Open questions

None.
