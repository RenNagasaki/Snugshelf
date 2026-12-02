# Test process leak: one EF Core internal service provider per host

Implementation plan: [2026-12-02-ef-provider-leak](../plans/2026-12-02-ef-provider-leak.md)

## Goal

Stop the integration test process from keeping every stopped host alive, so `test:server:pg18` no longer runs into the memory limit of its build container (OOM kill, exit 137) and host starts no longer slow down within a run.

## Starting point

- `SnugshelfDbContextFactory` calls `UseLoggerFactory(loggerFactory)` with the host's `ILoggerFactory` (`DatabaseProviders.AddSnugshelfDatabase`). The logger factory is part of EF Core's service-provider cache key, so EF Core's static, unbounded `ServiceProviderCache` keeps one internal service provider per host for the life of the process, and with it the host's logger factory, its Serilog sinks (in tests the `CapturingSink` with every log event of the test) and a freshly built EF model.
- Evidence (diag artifacts of both failed attempts of the main pipeline after 022cb79 and of the last green `plan/pg18-diagnosis` run): the managed heap grows by about 4.5 MB per host stop on both providers while only 3 to 4 hosts are alive; the test process reaches about 7.4 GB RSS; the job runs on the shared runner, whose build container limit is 8 GiB (the backlog entry says 16 GiB, which is the limit of the paused DinD slots); both attempts die at the same host count (about 1268 host starts); the green run peaked just below the limit with about 1231 hosts, M6 wave 1 added the rest.
- In production one host lives per process, so the cache holds a single entry there; the leak only hurts processes that build many hosts (the integration tests).

## Scope

- `SnugshelfDbContextFactory` with a logger factory owns its EF internal service provider: built once per factory from the provider's EF services plus that logger factory, passed with `UseInternalServiceProvider`, disposed with the factory (the host's DI container disposes the singleton). Without a logger factory (CLI, design time, `TestDatabase.CreateContexts`) the EF cache stays as it is: its key is stable there.
- `IDatabaseProvider` gains the registration of the provider's EF services (`AddEntityFrameworkNpgsql` / `AddEntityFrameworkSqlite`), implemented by both providers.
- EF logging through the host logger factory, the SQLite `PragmaInterceptor` and the test `ForbiddenSqlGuard` keep working.
- Red-first tests (factory level and host level), doc updates, the backlog entry ticked with the corrected limit.

## Out of scope

- `.gitlab-ci.yml` (claimed by plan m6-wave0d): its `timeout` comment that names the leak goes to the backlog as a follow-up, as does lowering the 40 min timeout.
- Dropping Postgres test database copies before the end of the run, the runner's memory limit, the libass WebKit e2e flake, the app-freeze backlog item of the e2e job, M6 wave 0d and wave 2.
- Other holders of stopped hosts that lie outside the claimed files: if the host-level test stays red after the EF fix, stop and report the holder instead of widening the scope.

## Acceptance criteria

- [ ] A host-level test in `tests/Snugshelf.IntegrationTests/Database/` starts and disposes a `TestHost` on each provider and asserts that the host's service provider is collected after a forced GC (`WeakReference.IsAlive == false`); it was run red on the unchanged code (failure recorded in the session) and is green after the fix.
- [ ] A factory-level test in `tests/Snugshelf.Data.Sqlite.Tests/ContextFactoryTests.cs`: after disposing a `SnugshelfDbContextFactory` created with a logger factory and using one context of it, the logger factory is collected after a forced GC (red before, green after); an EF command executed through such a factory reaches that logger factory (concrete category `Microsoft.EntityFrameworkCore.Database.Command`); a context of such a factory still carries the SQLite pragmas (`PRAGMA busy_timeout` returns the value from `PragmaInterceptor`).
- [ ] `IDatabaseProvider` declares the EF service registration and both providers implement it; no `if (isSqlite)` outside the provider projects (architecture tests green).
- [ ] Locally green: `VERIFY_LEVEL=quick node .claude/verify.js` for exactly the final tree, and the integration classes `HostCollectionTests`, `StartupTests`, `DatabaseTemplateTests`, `BackupRestoreTests` and `TestRunTimingsTests` on both providers (Docker via context `docker-host`).
- [ ] Docs updated: `docs/features/DATABASE.md` (context factory and its EF service provider), `src/Snugshelf.Data/CLAUDE.md`, `docs/DEPLOYMENT.md` (pg18 row: cause H1 found and fixed, memory limit of the shared runner), `tests/CLAUDE.md` where it describes host lifetime; backlog entry in `docs/ROADMAP.md` ticked with the corrected limit and the cause, plus a new backlog entry for the `.gitlab-ci.yml` timeout comment.

## Post-merge checks

- After the developer's push: the origin/main pipeline's `test:server:pg18` is green, and its `diag/timings-*.tsv` shows a flat heap (no linear growth per host stop, `heap_mb` at the end within a few hundred MB of the start) and host starts no longer growing towards 3 s.

## Open questions

None.
