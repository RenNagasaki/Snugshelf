# E2E: live HLS boundary test robust against host load, CI artifacts under the size limit

Implementation plan: [2026-12-07-livehls-boundary-load](../plans/2026-12-07-livehls-boundary-load.md)

## Goal

The test "live HLS: three program boundaries with different sources without a stall"
(`web/e2e/livetv-livehls.spec.ts`) no longer turns the CI red when the shared Docker host freezes, as long as the freeze
is proven by measurement. Everything else that fails it stays red, including a backward or extra seek outside a
proven freeze (the viewer sees it whatever the cause) and a freeze of the page alone (our own code blocking the main
thread). A failing `e2e` job always keeps its evidence, so the next red run is judged from data.

## Starting point

- The origin/main `e2e` job on `e235cd2` (a WebUI admin page without live TV code) failed twice (CI e2e runs of
  2026-12-06 evening), both times only this test in `prefix-livetv-webkit`:
  - Run 1: `currentTime over boundary 2 (Remux Probe > Two Audio Probe, 16.4 s wall)`. Its artifacts arrived (37 MB)
    and explain it: the Docker host sampler (`diag/docker-host.tsv`) has a 36 s gap with load1 18.7 on 8 CPUs; the
    page's own 100 ms recorder has gaps of 22 s and 10.5 s at the same time; afterwards `currentTime` stood still for
    16 s until new segments arrived. A host freeze, not a player bug.
  - Run 2: `at most one correction seek`: 5.526 -> 7.887 (start correction) and 83.528 -> 77.520 about 78 s after
    tune-in, a backward jump of one 6 s segment. Its artifacts were lost: `413 Request Entity Too Large`. Cause open.
- Successful `e2e` uploads reach 37 MB and 45 MB (one live HLS trace alone is ~36.6 MB, it carries every HLS segment);
  the run 2 upload was larger and refused. App logs are ~1.9 MB each, `diag/` ~10 KB.
- The same commit ran green locally (macOS WebKit, whole `prefix-livetv-webkit` chain); the two previous origin/main
  pipelines passed the test in all four live TV projects.
- Precedent (ROADMAP Backlog, plan `2026-12-04-e2e-webkit-stability`): "flaky" Linux WebKit live TV failures were real
  app bugs that reproduced with `tools/e2e-repeat.sh` only with both chains in parallel and `E2E_FRESH_CHANNEL=1`.
- `liveHls.ts` writes `currentTime` at the start correction and in three seek/resume paths; hls.js is its own Vite
  chunk `assets/hls-*.js`, the engine is in `index-*.js`.

## Scope

1. CI evidence: the `e2e` job trims `e2e-results` to a budget of 40 MB (uploads of 37 and 45 MB succeeded, logs and
   `diag/` add ~4 MB, one live HLS trace still fits) by deleting `trace.zip` files largest-first, lists dropped traces in `dropped-traces.txt`,
   and copies the results out in `after_script` with `RUNNER_SCRIPT_TIMEOUT` below the job timeout, so a timed-out
   script keeps them too. The job log prints the sizes of
   results, logs and `diag/`.
2. Recording: every `currentTime` write of the boundary test records its origin (`hls`, `engine`, `unknown`) and the
   raw top three stack frames. The test process runs its own 100 ms clock next to the page's. The whole recording,
   both clocks' gaps and the verdicts go to `recording.json`, attached by file path (so it lands in
   `e2e-results`), from tune-in on, also when the test fails or times out earlier.
3. Judgment (developer decision 2026-12-07):
   - A host freeze is a wall-time span where the page's interval tick (every call, independent of media samples) and
     the test-process clock both have a gap over 1 s at the same time. A page-only gap is not a host freeze.
   - A failing check is "inside a freeze" when its interval overlaps a host freeze or the recovery span after it
     (until `currentTime` runs at >= 0.9 of wall again over 2 s, at most 30 s; run 1 needed 16 s).
   - When every failing check is inside a freeze and the run is in CI (`CI` set): the test is skipped with the
     annotation `environment-freeze` and an `e2e environment:` log line with the freeze spans and the failed checks.
     Locally, or when one failing check is outside a freeze, it fails as before, with the freeze data in the message.
   - The checks themselves stay as they are: at most one correction seek (the start correction), no `waiting` after
     the first frame except around it, per boundary `currentTime` progress >= 0.9 x wall and shown progress <= wall
     + 1. Seek failures name each write's origin and frames.
   - Every run prints one `e2e boundary:` line (per-boundary rates, freezes, verdict) so passing runs give a
     distribution too.
4. The judgment is a pure function in its own module with unit tests (run 1 shape, run 2 shape, page-only gap,
   mixed failures, local vs CI).
5. Reproduction: `tools/e2e-repeat.sh` runs the boundary test CI-like (Linux WebKit, both chains in parallel,
   `E2E_FRESH_CHANNEL=1`, 40 counted iterations) and classifies every failing iteration (host freeze, app glitch
   with origin, other). The result goes into a ROADMAP Backlog entry.

## Out of scope

- Fixing a player or server bug the reproduction finds (`web/src/**`, `src/**`): reported, planned separately. The
  plan merges anyway (evidence and budget have value on their own), the Backlog entry stays open with the finding.
- Playwright `retries` for live TV projects (rejected: would hide glitches that only appear under load).
- The Docker host freeze itself, raising the upload limit, other flaky tests in the Backlog.
- The other live HLS tests and `web/e2e/livetv.ts`.

## Acceptance criteria

- [x] `tools/verify/e2e-artifacts.mjs` with node tests: under budget nothing deleted; over budget the largest
      `trace.zip` goes first (ties by path) and a smaller one stays once the budget holds; non-trace files over
      budget deleted nothing and reported; empty and missing folder exit 0; `attachments/*.json` never deleted; the
      stdin invocation (`node --input-type=module - <dir> <budget>`) works in a spawned process.
- [x] Job `e2e`: budget variable `"40000000"`, `RUNNER_SCRIPT_TIMEOUT: 34m`, trim and `docker cp` in `after_script` before the runner is removed,
      sizes printed; `tools/verify/ci-rules.test.mjs` green.
- [x] `web/e2e/liveBoundaryJudgment.ts` with `web/tests/live-boundary-judgment.test.ts`: run 1 shape in CI ->
      skip verdict naming the freeze; the same locally -> fail; page-only gap -> fail; two correction seeks outside a
      freeze -> fail naming both origins; missing media samples with continuing page ticks -> no freeze;
      recovery ending early -> a later failure is outside; one failing check inside and one outside a freeze -> fail; no gaps -> the
      old checks unchanged (pass and fail cases).
- [x] The boundary test uses it, attaches `recording.json` by path in every run (also on an early failure) and prints
      the `e2e boundary:` line; a local `prefix-livetv-webkit` chain run (includes `prefix-livetv`) is green and
      `e2e-results` holds one `recording*.json` per project.
- [x] Decision D144 in `docs/OPEN_QUESTIONS.md`. Docs: `web/e2e/livetv.CLAUDE.md` (spec bullet), `tools/CLAUDE.md` (script), `docs/DEPLOYMENT.md` (`e2e` row and
      the M6 boundary criterion row), `docs/features/LIVE_TV.md` (E2E bullet) describe the freeze rule and the evidence.
- [x] Reproduction ran as in Scope 5; the Backlog entry lists projects, iterations, image, counts per class and the
      origins of every app-class failure; an app-class failure is reported to the developer before the merge.
- [x] Green `VERIFY_LEVEL=quick node .claude/verify.js` for exactly the merged tree.

## Post-merge checks

- The next origin/main `e2e` job uploads its artifacts (no 413), with `recording*.json` for all four live TV
  projects.
- Every `environment-freeze` skip in the following origin/main `e2e` jobs is listed in the Backlog entry with its date;
  more than one in five jobs is reported to the developer (the host freeze then needs its own fix).
- The first CI host freeze after the merge is checked in its `recording.json`: the test-process clock shows a gap
  too (else the AND rule never fires in CI and the rule needs revisiting).

## Open questions

None.
