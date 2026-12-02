# Stopped hosts stay alive through the framework rate limiter timer

Implementation plan: [2026-12-02-host-rate-limiter-leak](../plans/2026-12-02-host-rate-limiter-leak.md)

## Goal

Stopped hosts must become garbage, so the integration test process no longer grows by one whole host per test and `test:server:pg18` stays below the memory limit of its build container (it is OOM-killed today, exit 137).

## Starting point

- Diag artifacts of both failed attempts (main pipeline after 022cb79) and of the last green `plan/pg18-diagnosis` run: the managed heap grows by about 4.5 MB per host stop on both providers while only 3 to 4 hosts are alive; the test process reaches about 7.4 GB RSS. The job runs on the shared runner, whose build container limit is 8 GiB (the backlog entry says 16 GiB, the limit of the paused DinD slots). Both attempts die at the same host count (about 1268 host starts); the green run peaked just below with about 1231; M6 wave 1 added the rest.
- Reproduced locally with a scratch probe over `TestHost` (SQLite only): after 10/20/30/40 started and disposed hosts all of them are still alive, heap after a full GC 76/126/177/227 MB.
- `dotnet-dump gcroot` on retained `ServiceProvider` instances: every root path runs static `TimerQueue` -> `TimerQueueTimer` -> `DefaultPartitionedRateLimiter<HttpContext, DefaultKeyType>.RunTimer` -> `RateLimitingMiddleware` -> the rest of the request pipeline -> `EndpointMiddleware` -> `RouteOptions` -> `RouteEndpointDataSource` -> the host's `ServiceProvider`. The framework middleware (`app.UseRateLimiter()` in `SnugshelfHost.UseSnugshelf`) creates this endpoint limiter itself and never disposes it; the middleware type is internal and not disposable, so nothing outside the framework can stop the timer.
- Refuted on the way (scratch probe against EF Core 10.0.15): EF Core's service-provider cache is not keyed on the logger factory; five factories with their own logger factories share one cache entry (plan `2026-12-02-ef-provider-leak`, cancelled).
- The gcroot evidence comes from SQLite hosts; the holder sits in the request pipeline, which is the same for both providers, and the CI heap grows by the same amount per host stop in the SQLite and the Postgres segments. The red-first run of `HostCollectionTests` on Postgres confirms it before the fix is written.
- In production one host lives per process, so the leak costs one pipeline there; it hurts processes that build many hosts (integration and server unit tests).

## Scope

- Replace `app.UseRateLimiter()` with an own middleware in `src/Snugshelf.Server/Http/`: it reads the framework's `EnableRateLimitingAttribute` / `DisableRateLimitingAttribute` endpoint metadata (so every `RequireRateLimiting(...)` call stays as it is), takes the most specific policy like the framework does, acquires from one `PartitionedRateLimiter<HttpContext>` keyed by policy and partition key, and answers a rejection with the existing 429 problem+json and `Retry-After`.
- The limiter is a DI singleton owned by the host's container (disposed with it, which stops its timer). Policies, partition keys (`Address`, `UserOrAddress`), limits from `RateLimitOptions` / `Http:RateLimits` and the rejection body stay unchanged. `AddRateLimiter` and the `RateLimiterOptions` configuration are removed.
- Red-first tests (server unit test and host-level integration test), docs, backlog entry ticked with the corrected limit and cause.

## Out of scope

- `.gitlab-ci.yml` (claimed by plan m6-wave0d): its `timeout` comment that names the leak and a lower timeout go to the backlog as a follow-up.
- Dropping Postgres test database copies before the end of the run, the runner's memory limit, the libass WebKit e2e flake, the app-freeze backlog item of the e2e job, M6 wave 0d and wave 2.
- Further holders outside the claimed files: if the host-level test stays red after the fix, find the holder with `dotnet-dump gcroot` and stop and report instead of widening the scope.
- Rate-limiting metrics of the framework middleware (`aspnetcore.rate_limiting` meters): not used by the project, they disappear with the framework middleware.

## Acceptance criteria

- [x] `RateLimitTests.A_stopped_app_releases_its_services` (server unit test, no Docker): an app with `AddSnugshelfRateLimiting` and the rate-limit middleware serves one limited request, is stopped and disposed, and a `WeakReference` to its `IServiceProvider` is dead after a forced GC. Run red against `app.UseRateLimiter()` (result recorded in the session), green after the switch.
- [x] `HostCollectionTests.A_stopped_host_is_collected` (integration test, both providers): a `TestHost` from `TestDatabase.CreateAsync` starts with `ExitCode == 0`, answers 200 on a rate-limited endpoint, is disposed, and the weak reference to `host.Services` is dead after a forced GC; red before the fix, green after.
- [x] The existing eleven `RateLimitTests` methods pass unchanged apart from the pipeline call in their test app (429 problem+json with `Retry-After`, per-address and per-user partitions, trusted proxies, settings, health not limited, every policy limits and partitions).
- [x] A new `RateLimitTests` case proves that an endpoint's own policy wins over its group's policy (group `api` with limit 5, endpoint `auth` with limit 2: the third request is 429, and a sibling endpoint of the group still answers 200 afterwards, so the group counter was not used). Further new cases: an endpoint whose `EnableRateLimitingAttribute` carries a policy object instead of a name fails closed (500 via `InvalidOperationException`, never passes unlimited); a request that reaches the middleware after its limiter was disposed is answered 503 with the problem body instead of an unhandled `ObjectDisposedException`.
- [x] `git grep -w -E 'UseRateLimiter|AddRateLimiter|RateLimiterOptions' -- src tests` finds nothing; every `RequireRateLimiting` call unchanged.
- [x] Locally green: `VERIFY_LEVEL=quick node .claude/verify.js` for exactly the final tree, and the integration classes `HostCollectionTests`, `AccessTokenTests`, `SearchEndpointTests` and `ArrTests` on both providers (Docker via context `docker-host`).
- [x] Docs updated: `docs/ARCHITECTURE.md` (rate limits: own middleware over `System.Threading.RateLimiting`, why), `src/Snugshelf.Server/CLAUDE.md` (pipeline line names the middleware; pitfall: framework objects with timers must be owned by DI), `tests/CLAUDE.md` (host lifetime guarded by the two tests), `docs/DEPLOYMENT.md` pg18 row (H1 cause found and fixed, 8 GiB limit of the shared runner) and the runner section (line ~221: the 16 GiB applies to the paused DinD slots, the shared runner has 8 GiB); backlog in `docs/ROADMAP.md`: OOM entry ticked with corrected limit, cause and fix, new entry for the stale `.gitlab-ci.yml` timeout comment.

## Post-merge checks

- After the developer's push, the origin/main pipeline: `test:server:pg18` green; in its `diag/timings-*.tsv` the `heap_mb` of the last `host-stop` is below 1000 (the green run before the fix ended above 5000) and the median `host-start` duration of the last 100 host starts is below 1500 ms (before the fix about 3000).

## Open questions

None.
