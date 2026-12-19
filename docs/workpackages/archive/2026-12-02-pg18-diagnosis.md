# Diagnose the test:server:pg18 slowdown, template databases for integration tests

Implementation plan: [2026-12-02-pg18-diagnosis](../plans/2026-12-02-pg18-diagnosis.md)

## Goal

Find out why `test:server:pg18` keeps getting slower and why its duration varies by about 28 % at the same test
count, with measurements from inside the job instead of guesses. The result is a documented cause (or a ranked list of
causes with evidence) in `docs/DEPLOYMENT.md`, so that a follow-up plan can decide between a harness fix, a different
parallelism or a test split. Independent of the diagnosis (developer decision 2026-12-02) the integration tests get
template databases: one migration per test process instead of one per test, measured before and after. Apart from
that this plan changes no test behaviour and no parallelism.

## Starting point

- Measurements so far (DEPLOYMENT, row `test:server:pg18`): no CPU quota, no throttling, steal 0.3 to 0.7 %, node idle
  64 to 71 %, fsync of the temp folder ~1.7 ms. 4 threads and 2 modules since 2026-11-29.
- Analysis of the GitLab test reports of 19 pipelines (2026-11-21 to 2026-12-02, test-report API, `execution_time` per
  test, done in the planning session):
  - Between the last two full runs with 4 threads the sum of the IntegrationTests times grew by 1101 s; only 205 s of it
    come from new classes, the rest is old classes getting uniformly slower.
  - The same 350 tests that existed on 2026-11-21 took 723 s in total then and 906 to 1348 s with 4 threads now.
    `Auth.SetupTests` (almost only a host start) averaged 1.4 s, then 4.3 to 5.7 s, last 8.9 s.
  - SQLite and Postgres are equally slow (p50 3.6 vs 3.9 s), so the Postgres service alone is not the cause.
  - With 12 threads (until 2026-11-28) the time per test grew almost linearly with the test count at constant
    parallelism (SQLite p10 0.5 -> 4.6 s). This points to something that builds up during a run.
  - A run alone in its pipeline: sum 3437 s instead of 4401 s at the same test count.
- Hypotheses, none proven:
  - H1 accumulation in the test process (hosts, hosted services or timers not stopped, growing thread count or heap);
  - H2 accumulation on the Postgres service (about 600 test databases pile up during a run: `TestDatabase.Dispose`
    only clears pools and the folder, `PostgresFixture` drops them only at the end of the run; connections);
  - H3 fixed cost per host start grows with the schema and the start steps (each test migrates a fresh DB, 29 migrations);
  - H4 concurrent load on the shared node (other jobs and projects) explains the variance;
  - H5 the shared Docker host is busy (Testcontainers of the pooler and version tests; for `e2e` the app
    containers). Related evidence 2026-12-02: in an `e2e` run on `main` the app container logged nothing for 12.6 s
    and then answered every waiting request in milliseconds (a frozen container, not a slow request); a retry was
    the remedy.
- GitLab keeps only the JUnit report (no per-test start time); the xunit v3 runner offers no TRX without a new package.

## Scope

- Opt-in timing records in the integration test harness (`TestHost`, `TestDatabase`) behind an environment variable:
  per host start the phases (build, start steps incl. migrations, app start), per host stop its duration, per Postgres
  test DB its creation time, each with UTC timestamp, test name, number of live hosts, thread count and managed heap.
- A background load sampler in the CI job `test:server:pg18` (and pg19 through the shared template): every 10 s node
  load and `/proc/stat` cpu line, CPU ticks, threads and RSS of the test processes, number of databases and connections
  of the Postgres service, number of running containers on the Docker endpoint. Both outputs as job artifacts.
- A Docker host sampler (helper container on the job's Docker endpoint, load and CPU counters every 10 s) in
  `test:server:pg18` and `e2e`, kept in `diag/docker-host.tsv`.
- An analysis script that turns the artifacts of one job into a report: time per test and phase over the run (deciles),
  slope over the run, live hosts, threads, heap, Postgres databases and connections, node load and Docker containers
  over the run; tested with fixture data.
- Template databases (both providers): migrated once per test process, each test gets a copy; tests about
  migration and startup on an empty database use an explicit empty one.
- Instrumented full runs on the plan branch before (A) and after (B) the template databases (the developer pushes the
  branch and retries the job once each time), analysed, result and evidence for or against H1 to H5 in DEPLOYMENT.

## Out of scope

- Any other fix: dropping test databases during the run, harness changes beyond the timing records and the template
  databases, other parallelism, splitting the test job. They follow in a separate fix plan after this result.
- Squashing the migrations (separate topic, would break existing databases).
- `test:server:pg19` runs (manual only, crashes the runner node).
- Load of other projects measured from outside the job (runner admin API, node exporter); only what the job can see.
- `smoke:image`/`scan:trivy` short-circuit, M6 features, other repos.

## Acceptance criteria

- [x] With `SNUGSHELF_TEST_TIMINGS_DIR` unset the harness writes nothing and behaves as before; set, every host start,
      host stop and Postgres test DB creation writes one line in the format of the plan (test `TestRunTimingsTests`,
      run filtered in T1; under real load confirmed by the timing records of the branch run in T4).
- [x] `test:server:pg18` sets the variable, starts the sampler before `dotnet test` (password only in the sampler's
      environment), stops it in `after_script`, and keeps `diag/` and `junit/` as artifacts with `when: always`;
      `tools/verify/ci-rules.test.mjs` green; the branch run's archive contains `diag/load.tsv`, at least one
      `diag/timings-*.tsv` and `junit/*.xml`.
- [x] `tools/ci/docker-host-sampler.sh` runs in `test:server:pg18` and `e2e` and never fails the job; the branch run
      archives of both jobs contain `diag/docker-host.tsv` with samples over the whole run, and the helper container is
      gone afterwards.
- [x] `node tools/verify/pg18-diag.mjs <artifact dir>` prints the report; `tools/verify/pg18-diag.test.mjs` checks the
      deciles, the slope and the joins against fixture data with known values.
- [x] Integration tests start from a copy of a per-process migrated template (both providers); only tests about
      migration, the backup before a migration, version handling or a fresh-install start, plus tests that use a table a copy already fills as scratch space, use `CreateEmptyAsync`,
      each with a why-comment at the call site; copies are in the state `db upgrade` leaves (no lock repair warning);
      template tests (all migrations applied, no start-step rows, copies independent) green; run B's test case set
      equals run A's plus only the template test class, and run B is green.
- [x] Two instrumented full `test:server:pg18` runs per checkpoint (A before, B after the template databases; push plus
      one retry each) analysed; DEPLOYMENT row
      `test:server:pg18` states for H1 to H5 whether the data supports it, rules it out or cannot decide it from these
      runs (then what data would), with the numbers, and the before/after of the template databases (median
      `startup_ms`, `db-create` ms, IntegrationTests module time, job duration) (privacy: "job duration N s",
      no pipeline or job numbers, no host names).
- [x] `docs/features/DATABASE.md` "Tests" describes the template databases; `tests/CLAUDE.md` names the variable,
      the record format and `CreateEmptyAsync`, `tools/CLAUDE.md` the sampler and the analysis
      script.
- [x] Green `VERIFY_LEVEL=quick node .claude/verify.js` on exactly the final tree of the plan branch.

## Post-merge checks

- The next two full `test:server:pg18` runs on `main` (after backend changes of other sessions) produce `diag/`; run
  the analysis on both and add the variance comparison to the DEPLOYMENT row in a docs commit.

## Open questions

None.
