# Tests: cut the per-start cost of integration test hosts (request delegate generator)

Implementation plan: [2026-12-03-host-start-rdg](../plans/2026-12-03-host-start-rdg.md)

## Goal

Cut the CPU cost and the serialized section of every integration test host start, so `test:server:pg18`
can use more of its cores (Backlog item "Tests: host start caps the throughput of `test:server:pg18`",
2026-12-02). The request delegates of the minimal API endpoints are generated at compile time (request
delegate generator, RDG) instead of being compiled from expression trees in every host. Production gets
the same benefit once per process start.

## Starting point

Diagnosis of 2026-12-03 (local, isolated host-start scaling benchmark on SQLite plus a macOS `sample`
profile symbolized with the runtime perf map; temporary instrumentation, not committed):

- `app.StartAsync` dominates a host start. All hosted services together take about 1 ms, managed lock
  contention is near zero.
- `UseAuthorization` creates `AuthorizationPolicyCache`, whose constructor materializes every endpoint
  (`CompositeEndpointDataSource`). `RequestDelegateFactory.Create` compiles each of the ~180 minimal API
  handlers from expression trees into `DynamicMethod`s, which the JIT compiles anew in every host:
  38 to 54 % of all CPU samples are in the JIT, 85 % of them under `LambdaCompiler.CreateDelegate` from
  `RequestDelegateFactory`.
- The JIT serializes on the per-module ReJIT inline tracking lock (`JITInlineTrackingMap::AddInlining`,
  on by default through `ProfApi_RejitOnAttach=1`): 80 % of the native mutex wait samples. Its lists grow
  with every new dynamic method, so the cost rises with threads and with run time.
- Benchmark without config reload watchers (Linux-like): CPU per start 200 ms at 1 parallel, 300 to
  365 ms at 8 to 12, throughput flat at about 20 starts/s; `DOTNET_ProfApi_RejitOnAttach=0` lifts 12
  parallel to 33 starts/s. With `EnableRequestDelegateGenerator=true`: about 30 ms CPU per start and
  81 starts/s at 8 parallel (with server GC).
- macOS only: `WebApplication.CreateBuilder` adds the `appsettings*.json` sources with
  `reloadOnChange`, which starts FSEvents watchers; the builder phase took p50 115 ms and up to 2.5 s per
  host at 8 parallel, and 1 ms with `hostBuilder:reloadConfigOnChange=false`. The CI records `build_ms` of
  1 to 3 ms, so Linux is not affected, but local runs are.
- Side effect found: with RDG the generated `docs/api/openapi.json` marks the query parameter
  `channelIds` of `getGuide` (`[FromQuery] Guid[]? channelIds`) as `required: true`. `GuideApiTests` calls
  `/guide` without it and stays green, but it cannot tell an empty array from null (the handler treats both
  alike), so the bound value is still to be checked; the published contract would be wrong.
- The full build with RDG had 0 warnings, so every current endpoint shape is supported by the generator.

## Scope

- `EnableRequestDelegateGenerator` in `src/Snugshelf.Server/Snugshelf.Server.csproj` (the only project
  that maps endpoints).
- `getGuide`: `channelIds` stays optional in `docs/api/openapi.json` (the committed document must not
  change at all), with unchanged runtime binding.
- An architecture test that fails when any endpoint of `Snugshelf.Server` is still mapped through a
  runtime-compiled `Delegate` overload (IL scan, so it also catches a single endpoint the generator skipped).
- `TestHost` builds without config reload watchers (`hostBuilder:reloadConfigOnChange=false`).
- Local measurement before and after (IntegrationTests module at 4 and 8 threads with timing records),
  results in this work package.
- Docs: `src/Snugshelf.Server/CLAUDE.md` (RDG rule), `tests/CLAUDE.md` (host start cost, reload
  watchers), Backlog item in `docs/ROADMAP.md` split into the done part and the open follow-up.

## Out of scope

- CI changes (`.gitlab-ci.yml` is claimed by plan 2026-12-02-m6-livehls): `DOTNET_ProfApi_RejitOnAttach=0`,
  server GC for the test process, more test threads. They are decided after the first pipeline with this
  change (post-merge check), as a Backlog follow-up.
- Shared hosts per class and a shorter tail of `test:server:pg18` (Backlog follow-up).
- M6 wave 2, e2e flakes and the e2e app-freeze item, CI job split.

## Acceptance criteria

- [x] `Snugshelf.Server` builds with `EnableRequestDelegateGenerator=true` and 0 warnings in Debug and in
  Release (`TreatWarningsAsErrors` turns any RDG diagnostic RDG001 to RDG015 into an error; the image is a
  Release build).
  Result: Debug and Release 0 warnings, 0 errors (2026-12-03).
- [x] A Debug build leaves `docs/api/openapi.json` byte-identical to `main` (`git diff --exit-code docs/api/openapi.json`),
  in particular `channelIds` of `getGuide` without `required`; `cd web && npm run api:check` green.
  Result: byte-identical after a full Debug rebuild; fix `GuideEndpoints.ChannelIdsOptional` (operation transformer); `api:check` exit 0.
- [x] `GuideApiTests` green on both providers, including the call without `channelIds`; the binding of an
  absent `channelIds` is checked once in this tree (whatever fix is chosen) and noted here: the same as on
  `main` (empty array), or, if RDG or the fix binds null, the comment in `GuideEndpoints.cs` and the binding
  sentence in `src/Snugshelf.Server/Api/CLAUDE.md` say so.
  Result: the generated delegate binds `Query["channelIds"].ToArray()` into a new `Guid[]`, so absent = empty array as on `main`;
  no required check at runtime; comment and `Api/CLAUDE.md` stay correct. `GuideApiTests` green (8 host starts, both providers).
- [x] `RequestDelegateGeneratorTests` (ArchitectureTests, Mono.Cecil IL scan) names every call in
  `Snugshelf.Server` to an endpoint mapping overload that takes a `System.Delegate`; it fails with RDG switched
  off (listing the endpoints) and passes with it on (checked once by hand, result noted here).
  Result: RDG off (`--no-incremental -p:EnableRequestDelegateGenerator=false`): red, "179 endpoint mappings compiled at
  runtime" in `Snugshelf.Server`; RDG on: 12 of 12 projects green.
- [x] `TestHost` passes `hostBuilder:reloadConfigOnChange=false`; with `SNUGSHELF_TEST_TIMINGS_DIR` set, the
  local IntegrationTests run shows `build_ms` p90 below 20 ms (value noted here).
  Result: `build_ms` p50/p90 1/9 ms at 4 threads (before 65/104), 2/26 ms at 8 threads (before 67/118); the criterion
  holds at the default 4 threads, at 8 threads p90 is 26 ms.
- [x] Local IntegrationTests module (`dotnet test --project tests/Snugshelf.IntegrationTests`) green at 4
  threads (`docker info` names the remote Docker host first). A class whose failures are all connection
  timeouts to the Docker host is rerun until green; any other failure blocks. The classes covering the
  sensitive endpoint shapes must have run green in this tree (noted here): endpoints with
  `EmptyBodyBehavior.Allow` (channel play, clip tags, library history, library scan), endpoints behind
  `MediaSessionFilter`, query arrays (`GuideApiTests`); the SPA fallback is covered by `Snugshelf.Server.Tests`
  in the quick verify.
  Result: 1641 tests, 1605 passed, 36 skipped (benchmarks, same as before), 0 failed at 4 and at 8 threads, no rerun
  needed. Host starts per class in the timing records: ChannelPlayDispatchTests 20, ClipTagApiTests 10, HistoryTests 14,
  ScanTests 18, PlaybackFlowTests 22 (MediaSessionFilter), GuideApiTests 8, SessionTransitionTests 56.
- [x] Local measurement noted here: module duration and `start_ms` p50/p90 at 4 and 8 threads, before
  (main) and after (this tree), from the timing files; binding: `start_ms` p50 after is at most half of before,
  at 4 and at 8 threads. The higher thread count is min(8, floor(0.8 x cores)) of the machine, read with
  `sysctl -n hw.ncpu` or `nproc` and noted here.
  Result (18 cores, higher count 8): 4 threads 12:26 -> 6:57 min, `start_ms` p50/p90 455/739 -> 12/47 ms;
  8 threads 10:50 -> 6:51 min, `start_ms` p50/p90 826/1504 -> 23/84 ms.
- [x] Docs updated: `src/Snugshelf.Server/CLAUDE.md`, `tests/CLAUDE.md`; Backlog item split in `docs/ROADMAP.md`.
- [x] Green `VERIFY_LEVEL=quick node .claude/verify.js` for exactly this tree.

## Post-merge checks

- After the developer's push: the origin/main pipeline is green, and `test:server:pg18` duration and the
  `diag/` report (`node tools/verify/pg18-diag.mjs`) are compared with the baseline of 945 s at 4 threads
  (2026-12-02); the result decides the Backlog follow-up (threads, `DOTNET_ProfApi_RejitOnAttach=0`,
  server GC for the test process).
- Merge order: this plan goes to `main` before the M6 wave 2 branches are merged. Their owners rebase onto
  `main`, rebuild in Debug and check the `docs/api/openapi.json` diff of their new endpoints (RDG infers
  `required` differently for nullable arrays); a branch forked before this merge would otherwise regenerate
  the document without RDG and turn `openapi:check` red on `main`. Reported to the developer right after the
  merge, and carried in the next prompt and the open Backlog follow-up.

## Open questions

None.
