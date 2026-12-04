# E2E stability: WebKit live HLS freeze, canceled first navigation, IPTV:48

Implementation plan: [2026-12-04-e2e-webkit-stability](../plans/2026-12-04-e2e-webkit-stability.md)

## Goal

The e2e job on origin/main is green again without hiding real hangs. It was red in 6 of the last 9 jobs
(2026-12-03/04; the Backlog item counted 5 of 8 before the last retry), each time a different single test, mostly WebKit plus Live TV, with `retries: 0`. Each
failure cause gets a measured diagnosis and one of: app fix, test fix, or (only if a residual flake remains
and with a flaky report) a retry policy decided separately by the developer.

## Starting point

- Backlog item "E2E: the suite is red in 5 of the last 8 origin/main e2e jobs" in `docs/ROADMAP.md` holds
  the evidence per pipeline.
- **WebKit page freeze (main lead):** CI e2e run of 2026-12-04 for `5aa1f95` and its second retry, `prefix-livetv-webkit` `livetv-livehls.spec.ts:158`
  (tune-in) and `lan-livetv-webkit` `livetv-livehls.spec.ts:328` (resume into timeshift). Both times hls.js
  appended `init.mp4` and `seg/0.m4s` on a fresh MediaSource and requested `seg/1.m4s`; the server answered
  200 in milliseconds, the browser never received it, screencast and `expect` polling stopped, no console
  line, the Docker host was idle. Both starts used `startLoad(positionOf(details, planned))` away from 0
  (`web/src/livetv-player/liveHls.ts` `startHls`), so hls.js seeks to the start position right after the
  first append (hls.js `seekToStartPos()`), while `play()` was already called in the same tick as `startLoad`.
  The VOD player tests start at 0 without a start seek, so their stability says nothing about it.
- CI WebKit is Playwright WebKit on Linux (`mcr.microsoft.com/playwright:v<version>-noble`, GStreamer media
  backend). macOS WebKit uses AVFoundation, so a local macOS loop is only a counter-check (developer decision
  2026-12-04: reproduce on the Docker host like CI).
- **Canceled first navigation:** first retry of the CI e2e run of 2026-12-04 for `5aa1f95`, `prefix-media-webkit`
  `playback-media.spec.ts:190`: `page.goto('login')` in `signIn` (from `beforeAll` via `signInForToken`) on a
  fresh page failed with "Provisional navigation canceled".
- **IPTV:48:** CI e2e run of 2026-12-04 morning for `569972d`, `prefix-livetv` `livetv-iptv.spec.ts:48`: tune-in answered 503
  instead of 302 after 1.5 min. Commit `fde96ce` (2026-12-04, after that pipeline) waits out 503
  `channel.schedule_pending`; IPTV:48 has been green in the later CI runs of 2026-12-04.
- `livetv-stitch.spec.ts:70` (CI e2e run of 2026-12-04 midday) is fixed by `5aa1f95`.

## Scope

- A repeat runner in `tools/` that runs named e2e projects/tests CI-like on the configured Docker endpoint
  (app container plus Playwright noble container, the web build of the working tree copied in) in a loop,
  and a trace analyzer that lists network entries and screencast frame gaps per `trace.zip` to spot a freeze.
- Measured diagnosis of the WebKit freeze on Linux WebKit: baseline rate with today's start order, then the
  candidate start orders, each over the same number of iterations.
- The fix of the live HLS start order in `liveHls.ts` (and `player/hls.ts` `liveHlsConfig` if the config
  changes), with unit tests, if the measurement shows a start order that avoids the freeze.
- Cause and fix of "Provisional navigation canceled" on the first `page.goto`.
- Cause and fix of the timeshift resuming about one segment later than paused (found in the first repeat run on 2026-12-04, Chromium; added with the developer's OK).
- Confirmation of the IPTV:48 cause against the CI trace of 2026-12-04 morning (503 body) and the fix `fde96ce`.
- Docs: `web/src/livetv-player/CLAUDE.md`, `docs/features/LIVE_TV.md` (S1 start order), `web/e2e/CLAUDE.md`,
  `tools/CLAUDE.md`, roadmap Backlog item ticked with the outcome.

## Out of scope

- Sign-in 500 `DbUpdateConcurrencyException`, `submitPastRateLimit`, e2e artifact upload 413, Docker host
  disk, the open-GOP `test.fail`, the known M6 follow-ups.
- A retry policy for WebKit projects. If a residual flake remains after the fixes, it is reported with its
  evidence and a retry policy (only with a flaky report) is proposed to the developer as a plan change.
- Changes to the CI e2e job beyond what the repeat runner needs to read from it (`.gitlab-ci.yml` is only
  touched if the diagnosis needs an extra artifact, and then sparingly).

## Acceptance criteria

- [x] `tools/e2e-repeat.sh` runs a named Playwright project/grep N times on the configured Docker endpoint with the CI Playwright image; the web build it tests is proven served (asset hash check after the app restart); iteration 1 (chain) is counted apart, a failed chain aborts, skipped tests do not count as passed; failing iterations keep `trace.zip`, log and JUnit; `--cleanup <run id>` removes leftovers; no host, node or VM names in the file (privacy gate clean).
- [x] `tools/verify/trace-gaps.mjs <trace.zip|dir>` lists network requests (start, status or "NO RESPONSE", duration, path) and screencast gaps above a threshold; `node --test tools/verify/trace-gaps.test.mjs` checks the exact lines on a fixture with a known gap, a request without response, an unfinished action, an empty trace and the threshold boundary, and is green.
- [x] Baseline measured on Linux WebKit with a fresh channel per iteration: freezes and iterations recorded in the plan table, with the trace-gaps output of at least one reproduced freeze; or, with 0 freezes in both baseline runs, the counts recorded and the developer's decision on the next step recorded.
- [x] Each candidate start order (S, K, B) measured to M = ceil(3/p) fresh iterations (at most 120, beyond that "undecided" with the developer's decision recorded), stopped at its first freeze, or recorded as not applicable (K); results in the plan table (variant, iterations, freezes, other failures, worst tune-in ms). (Outcome: S 2 freezes, B 0; K not measured because B qualified first, dropped by developer decision 2026-12-04.)
- [x] Outcome of the freeze, one of: (a) `liveHls.ts` uses a qualifying variant for tune-in, timeshift and back to live, `liveHls.test.ts` checks the new order with concrete values, the final code shows 0 freezes over M tune-in iterations and 20 timeshift iterations, and the named local e2e `prefix-livetv` and `prefix-livetv-webkit` are green; or (b) no variant qualifies, the table and the developer's decision on the next step (plan change) are recorded.
- [x] "Provisional navigation canceled": cause named with evidence; outcome one of: handled in `signIn` for exactly that error with a flaky annotation visible in the CI report or job log; or app-caused, with the developer's decision (plan change) recorded.
- [x] Timeshift resume (T7): cause named with evidence; fixed in the side that produces the wrong value with a unit test red before the fix (server side only after a claims extension), and 11 repeat iterations of the pause test in `prefix-livetv` without "timeshift plays behind live"; or, if the behaviour is correct, the test assumption corrected with the developer told why.
- [x] IPTV:48 outcome recorded in the Backlog: the 503 code from the CI evidence, or "code not recoverable" with the coverage by `fde96ce`.
- [x] Docs updated (start order in `docs/features/LIVE_TV.md` S1 and `web/src/livetv-player/CLAUDE.md` if changed, both tools in `tools/CLAUDE.md`, the WebKit findings and `E2E_FRESH_CHANNEL` in `web/e2e/CLAUDE.md`), Backlog item ticked with the outcome and its pipeline numbers rewritten as description + date.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the final tree; `prefix-media-webkit` named e2e green locally.

## Post-merge checks

- The next origin/main CI runs after the developer's push: e2e green; report each e2e job result until 5 consecutive e2e jobs have run, and any WebKit failure with its trace-gaps output.
- If the start order changed: the developer checks Resume, Back to live and channel up by hand in Safari on the reference instance (a deferred `play()` may lose the user gesture; Playwright WebKit relaxes autoplay).

## Open questions

- If the baseline does not reproduce the freeze on the Docker host within the planned iterations: stop and
  report; the developer decides whether to raise the count, change the load (e.g. both runs in parallel like
  CI) or go with the analysis of the CI traces alone.
