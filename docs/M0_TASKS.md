# M0: task list (buildability)

> This list breaks [ROADMAP.md](ROADMAP.md) M0 down into steps that can be implemented. It brings no new mechanics. What a step is to do is in the linked documents; only order, scope and completion criteria are here. Scope and clarifications from the M0 pass: D54, D56, D57 and D58 in [OPEN_QUESTIONS.md](OPEN_QUESTIONS.md).
>
> **For every step:** `node .claude/verify.js` is green (from T4). Every model change has migrations for both providers. Every integration test runs against both providers. New UI texts exist in de and en. Errors come as `problem+json` with a stable `code`.

## Before the first code: decided

| Topic | Decision | Location |
|---|---|---|
| Start order (S-1) | one complete list, steps 0 to 16 | ARCHITECTURE section 9, D54 |
| FKs to `Device` (S-4) | `RefreshToken` and `ApiKey` `CASCADE`, `PlaybackSession` `RESTRICT` | D57 |
| Device at login and clock jump (E-9) | `deviceId` from client storage, a new device for a foreign device or `AccessRevokedAt` in the future | D56 |
| SSE base and timers | in M0, job system in M1 | D58 |
| Backup before the migration | only from M1 | D58 |
| Postgres in local tests | `SNUGSHELF_TEST_PG`, otherwise Testcontainers | D58 |
| Node | 24 LTS | D58, DEPLOYMENT |
| Warning about `Http:TrustedProxies` | on the first request with `X-Forwarded-For` | D58, ARCHITECTURE section 11 |
| WebUI in M0 | auth pages, admin users, notices, `Über` (About) | D58 |

**Remains open but does not block the start** (checked in the respective step, not decided):
- Runner of the own GitLab instance: privileged `docker:dind`, `buildx` and `binfmt` for arm64, services for Postgres and PgBouncer (T1, spike e).
- Allowlist of licenses for `license:check`. Implemented in T5 as `tools/licenses/allowed.json`: MIT, BSD-2/3-Clause, 0BSD, ISC, Apache-2.0, MPL-2.0, LGPL-2.1+/3.0, GPL-3.0+, AGPL-3.0, Zlib, Unlicense, CC0-1.0, CC-BY-4.0 (data only), BlueOak-1.0.0, plus **PostgreSQL** (Npgsql, permissive like BSD). Deviations only by exception with justification (`tools/licenses/exceptions.json`).

## Order

```
T0 ─ T1 (spikes, parallel) ─┐
T2 ─ T3 ─ T4 ─ T5 ──────────┴─ T6 ─ T7 ─ T8 ─ T9 ─ T10 ─ T11 ─ T12 ─ T13 ─ T14 ─ T15
```

T1 runs alongside T2 to T5. Spike a must be finished before T6, spike b before the Dockerfile in T5.

### T0: repo base (done)
`git init -b main`, `LICENSE.md` (AGPL-3.0), `.gitignore`, remote `origin`. Of this, only the status sentence in `CLAUDE.md` is still open, as soon as code exists.

### T1: Spikes (each result replaces the sentence "a spike clarifies" in the document) (done) except for two leftovers (2026-11-18)
**Result:** a, b and d measured or evidenced (DATABASE, DEPLOYMENT). Leftovers: c) PG 19.0 is GA (19.11.2026), `postgresql-client-19` has come from PGDG `main` since 2026-11-20; `postgres:19` is still missing on Docker Hub, `allow_failure` stays until then. d) Detection via two `pg_backend_pid()` calls does not hold up, what is reliable is `ProcessID` != `pg_backend_pid()`, decided: every pooler is rejected (D59). e) read from the runner manifest, the probe job in T5 measures `buildx`, `binfmt` and the service aliases.

- a) Npgsql on ICU collations (postgres:18): How are `Contains`, `StartsWith`, `EndsWith` and `IndexOf` translated, and does that work on non-deterministic collations? Plus a draft of the test that finds forbidden translations. -> [features/DATABASE.md](features/DATABASE.md)
- b) jellyfin-ffmpeg: package source and package name for noble amd64 and arm64 -> [DEPLOYMENT.md](DEPLOYMENT.md), basis for `tools/install-jellyfin-ffmpeg.sh`
- c) PG 19: GA (announced for 19.11.2026), `postgres:19`, `postgresql-client-19` in the PGDG repo. When everything is there, strike `allow_failure` from DATABASE and DEPLOYMENT.
- d) Pooler detection: `pg_backend_pid()` twice against PgBouncer with `pool_mode=transaction` and without a pooler.
- e) Runner capabilities (see above).

**Done when:** Every result is in the target document, with source or measurement. The spike code becomes a test or is deleted.

### T2: solution skeleton (done) (2026-11-18)
Projects and dependencies per ARCHITECTURE section 3, one `*.Tests` per project, plus `Snugshelf.IntegrationTests`. `global.json` (SDK 10), `Directory.Build.props` (nullable, `TreatWarningsAsErrors`), central package versions, `packages.lock.json` (CI cache key per DEPLOYMENT). Architecture tests (NetArchTest): dependency direction, raw SQL only in `Data.Postgres` and `Data.Sqlite`.
**Done when:** `dotnet build` without warnings, architecture tests green, and a test with a deliberate violation fails.

### T3: `web/` skeleton (done) (2026-11-18, `openapi-typescript` only in T5: 7.13 expects TypeScript 5, the skeleton uses 6.0 because `typescript-eslint` 8.73 does not yet support TypeScript 7)
Vite, React, TS, Node 24, TanStack Router and Query, i18next (de/en), `base: './'`, reader for the `Http:BaseUrl` JSON block (ARCHITECTURE section 8), `web/src/platform/secure.ts` with ESLint rule `no-restricted-properties` (D36), Vitest. The API client is generated by `openapi-typescript` from `docs/api/openapi.json`, wired up in T5.
**Done when:** `npm run lint`, `typecheck` and `test` green. A test file with `navigator.locks` outside `secure.ts` makes the lint fail.

### T4: `.claude/verify.js` (done) (2026-11-18, red test -> exit 2, without Docker and without `SNUGSHELF_TEST_PG` -> exit 3)
Builds and tests server and web. Postgres comes from `SNUGSHELF_TEST_PG`, otherwise via Testcontainers (D58). The line `BITTE PRUEFEN UND FERTIGSTELLEN` is removed.
**Done when:** green on a clean state, `exit ≠ 0` on a red test (checked once deliberately), a clear message without Docker.

### T5: host skeleton, pipeline and image (done) (2026-11-18, pipeline green on `main` from `5dac5ab`)
**Status:** Host, CLI, health, `/system/info`, problem+json, OpenAPI export, `web/src/api` (openapi-typescript 7.13 via npm `overrides` on TS 6, plus `openapi-fetch`), Dockerfile, `.gitlab-ci.yml` with `probe:runner`, tools and license check are in place, `verify.js` green. The image is verified locally (arm64) and in the pipeline (amd64 and arm64, `smoke:image`, Trivy without HIGH/CRITICAL), `probe:runner` is measured and is now only manual (DEPLOYMENT). Two corrections from the first runs: the pipeline sets DOCKER_HOST/TLS itself (template `.dind`), buildx needs a Docker context. Deviations from the draft: `test:server` as two jobs instead of a matrix (only PG 19 with `allow_failure`), .NET portable instead of published per RID, smoke test `smoke:image` up to `e2e` (T14) is still to come, `THIRD-PARTY-NOTICES.md` for now only as a CI artifact (into the image with T14), own TLS without reload (T9), `Logging:MinimumLevel` new in the table.

- Options for every setting from the table in ARCHITECTURE section 9 (D39) including `_FILE`, validation at startup. Time zone. Serilog (JSON to stdout, file with rotation, masking of `st`, `token` and the `/stream/` segment).
- CLI branch before the host (step 0) with `healthcheck`. `/health/live` and `/health/ready` without BaseUrl. Start steps 1 to 3 and 16. Graceful shutdown as a skeleton (section 9).
- `GET /system/info` (version, `minClientVersion`, `license`, `sourceUrl`), `problem+json` foundation, OpenAPI export (`tools/export-openapi.sh` -> `docs/api/openapi.json`).
- `.gitlab-ci.yml`: `test:server` (matrix PG 18/19), `test:web`, `migrations:check` (from T6), `openapi:check`, `license:check` (generates `THIRD-PARTY-NOTICES`), `build:image`, `scan:trivy`, `e2e` (from T14), `publish:edge`. The CI lint checks the `needs`.
- Dockerfile per DEPLOYMENT (cross build, Node 24, folder with UID 1000, wrapper `snugshelf`, `HEALTHCHECK`).
**Done when:** The pipeline is green on `main`, the image starts (still without DB) and runs as UID 1000, `snugshelf healthcheck` reports healthy. Tests: no `st` in the request log, abort with a `chown` hint on a non-writable folder, `healthcheck` without host.

### T6: DB layer (spike a first) (done) (2026-11-18, `verify.js` green locally, green on `main` with the CI pipeline)
**Status:** `IDatabaseProvider` with Postgres and SQLite provider, migrations `InitialCreate` (meta table `DatabaseInfo`, `pg_trgm`, collation `snugshelf_ci`) in both provider projects, `tools/add-migration.sh` and `tools/check-migrations.sh` (also in `verify.js`), model rules, `AllDatabaseKinds`/`TestDatabase`/`TestHost` in the integration tests, start steps 4 to 6 and 8 in `DatabaseStartup` (host and CLI), `InstanceLockMonitor`, `db upgrade`, `InProcessJobLock`, `deploy/docker-compose*.yml`, `migrations:check`, `smoke:image` with both providers. Decision beforehand: D59 (every pooler is rejected). Deviations from the draft: capabilities via factory methods of the provider instead of `RegisterServices` (DATABASE), PgBouncer and `postgres:17` via Testcontainers instead of as a CI service, `verify.js` has needed Docker ever since, new exit codes 65, 69, 70, 75.
`IDatabaseProvider`, both providers, separate migrations projects, `tools/add-migration.sh` and `check-migrations.sh`, model rules (GUIDv7, `DateTimeOffset` in UTC or as ticks, `Version` as concurrency token), fixture with `DatabaseKind` for both providers. Start steps 4 to 6 and 8: version check, pooler detection, warning about SQLite on network FS, `IInstanceLock` of both providers including a check every 30 s and behavior on loss, `database.lock`, `pg_trgm`, `AutoMigrate=false` with abort. Schema check of the CLI (D50) and `db upgrade` without backup (D58). `IJobLock` (in-process). Compose examples for Postgres (PGDATA from PG 18) and SQLite.
**Done when:** The container starts with Postgres and with SQLite. A second instance does not start (both providers). Abort on a missing connection string, on a different provider, on a wrong PG major version and behind PgBouncer. `has-pending-model-changes` is green in CI.

### T7: admin notices, SSE base and timers (D58) (done) (2026-11-19, `verify.js` green locally, green on `main` with the CI pipeline)
**Status:** `AdminNotice` (migration `AddAdminNotice`, `AdminNoticeService` in Data with `IAdminNotices` in Core), `GET /admin/notices` and `ack` under the policy `admin`, `IEventBus` (Core) with `InProcessEventBus`, `EventHub` (buffer, resume, `CloseUser` for T10), `/events`, `IEventVisibility`, `TimerScheduler` with `IScheduledTimer` and `CronSchedule`. Auth until T10: placeholder `PendingBearerHandler` (every protected route 401), the tests replace it with `TestAuthHandler`. Deviations from the draft: `server-updated` is detected from the version in the `Last-Event-ID` (ARCHITECTURE section 7), no timer registered yet. Fixed on the side: Serilog set the static `Log.Logger` per host, several hosts in one test process wrote to foreign sinks (`preserveStaticLogger`, request log with the logger of the host).
`AdminNotice` with dedupe over (code, scope), `GET /admin/notices`, `ack`. `IEventBus` (in-process), `/events` with header auth (checked first against a test auth handler, the real one comes in T10), heartbeat every 15 s, boot ID in the event ID, `resync`, `IEventVisibility` with the types `notice`, `server-updated` and `resync`. Timer infrastructure with Cronos in `Server:TimeZone`.
**Done when:** `/events` without header -> 401. One recipient test per event type. Unknown `Last-Event-ID` -> `resync`. Test for the clock change in both directions.

### T8: key management (infrastructure) (done) (2026-11-19, `verify.js` green locally, green on `main` with the CI pipeline)
**Status:** `KeyStore` in `src/Snugshelf.Server/Keys/` with Data Protection (`FileSystemXmlRepository` in `/config/keys`), `signing.protected` (JWT and HMAC ring with `kid`) and `pseudonym.protected`, `AtomicFile` (temporary file, `fsync`, `rename`, leftovers removed on load), lock `keys`, timer `key-rotation` (hourly check, rotation after 90 days, 48 h overlap) with `KeysRotated`/`source=timer` via `ISecurityAudit` (until T10 `LoggingSecurityAudit`). `IKeyRotation` already knows `Immediate` for T12. Deviations from the draft: loading after start step 8 (under the start lock), new exit code 74 for unreadable keys.
Data Protection in `/config/keys`, JWT and HMAC keys with `kid`, pseudonym key (D37, never rotates), atomic writing, lock `keys`, timer `key-rotation` with 48 h overlap and audit `KeysRotated` (`source=timer`, the audit table comes in T10, until then behind an interface).
**Done when:** Rotation and overlap tested with a fake clock. A restart keeps the keys. The files are never half-written (abort test).

### T9: publicly operable (D10) (done) (2026-11-19, `verify.js` green locally, green on `main` with the CI pipeline)
**Status:** `NetworkPolicy`, forwarded headers only from `Http:TrustedProxies` including the warning (D58), `Admin:AllowedNetworks` in the policy `admin`, rate-limit policies, `IFailedAttemptThrottle` for T10/T11, security headers and CSP, CORS, HSTS, SPA delivery with data block and `<base>`, `TlsCertificateStore` with watcher, start step 14 and timer `certificate-check` (ARCHITECTURE section 8, section 11). Deviations from the draft: The progressive delay answers with 429 `auth.too_many_attempts` and `Retry-After` instead of waiting, `<base href>` in addition to the data block, new exit code 66, the limits of the policies are fixed values in `RateLimitOptions` instead of settings. The policy `auth` is attached to the endpoints from T10/T11 only.
Forwarded headers only from `Http:TrustedProxies`, the warning on the first request with `X-Forwarded-For` (D58), `Http:LocalNetworks`, `Admin:AllowedNetworks`, rate-limit policies `auth`, `api`, `media`, `hooks` and `search` including progressive delay per (user, IP) or per IP, security headers and CSP without `unsafe-inline`, BaseUrl as a JSON block in `index.html`, CORS, HSTS only on HTTPS, `Cache-Control` for hashed assets, own TLS with reload and timer `certificate-check` (start step 14).
**Done when:** Tests for spoofing without `TrustedProxies`, for rate limits, for the CSP (no inline script in `index.html`), for the TLS reload and for the notice 14 days before expiry (fake clock).

### T10: auth (done) (2026-11-19, `verify.js` green locally, green on `main` with the CI pipeline)
**Status:** Entities `User`, `Device`, `RefreshToken`, `SecurityAudit`, `Invitation`, `PasswordResetCode` with migration `AddAuth` (both providers), Argon2id (`IPasswordHasher`), `AccessTokenService` and `AccessTokenHandler` instead of `PendingBearerHandler`, `UserAuthStateCache` with test hook `UserAuthStateCacheHooks`, `AuthRevocation` as the central service for generation and device revocation, `AuthService` (login, refresh, `logout`, `logout-all`), `RefreshReuseCache`, `ActivityBuffer`, `SecurityAuditService` (Data) instead of `LoggingSecurityAudit`, start step 13 (`SetupBootstrap`) and `POST /setup` (ARCHITECTURE section 7 "Implementation (M0 T10)", section 11). Tests: `tests/Snugshelf.IntegrationTests/Auth/` against both providers, `tests/Snugshelf.Server.Tests/AuthUnitTests.cs`. Deviations from the draft: new columns `User.NameKey`, `RefreshToken.RevokedAt` and `CreatedAt` on Device, RefreshToken, Invitation, PasswordResetCode; `AdminNotice.AcknowledgedBy` without FK (DATA_MODEL); user fields of later milestones not created yet; new problem code `auth.token_expired`; timer `activity-flush`. `/auth/reset` and `/auth/invite` (redeeming) come with T11, because codes only arise there.
Entities and migrations: `User`, `Device`, `RefreshToken` (indexes `Hash` unique and `FamilyId`, FKs per D57), `SecurityAudit`, `Invitation`, `PasswordResetCode`. Argon2id. Start step 13 (setup token, admin via env) and `POST /setup`. Login with `deviceId` (D56), JWT with `sub`, `role`, `gen`, `did`, `iat`, `iatms` and `kid`. `IUserAuthStateCache` with a counter against the race and discarding after the commit (D45). Refresh with rotation, reuse detection and reuse interval (D29), `logout`, `logout-all`. **One central service raises `TokenGeneration`.** It discards the cache, deletes the plaintext of the successor and writes the audit. M3 hooks the ending of sessions in there (D41). `LastActivityAt` via a write buffer (at most once per hour). The SSE closes streams on disable or generation.
**Done when:** the auth tests from the list below, plus E-9 with a fake clock and `/setup` without or with a wrong token -> 403.

### T11: user management (admin) (done) (2026-11-19, `verify.js` green locally, green on `main` with the CI pipeline)
**Status:** `Users/UserAdminService` (admin endpoints under `/users`, everything under `admin-set`), `Auth/AccessCodes` and `Auth/AccountCodeService` (`POST /auth/reset`, `POST /auth/invite`), `AuthService.ChangePasswordAsync` (`PUT /users/me/password`), `AuthRevocation` extended by `DisableUser`, `EnableUser`, `ChangeRole` and `UserDeleted`, deletion steps `IUserDeletionStep` in `Snugshelf.Data/Users`, system user `deleted` via migration `AddSystemUserDeleted`, CLI `admin reset-password` and `admin list` (ARCHITECTURE section 7 "Implementation (M0 T11)"). Tests: `tests/Snugshelf.IntegrationTests/Users/` against both providers (`UserAdminTests`, `UserDeletionTableTests`), `tests/Snugshelf.Server.Tests/AccessCodeTests.cs`. New problem codes `user.not_found`, `user.last_admin`, `user.self_lockout`, `auth.code_invalid`. Role change via `PATCH /users/{id}` (`role`). `purgeHistory` only takes effect with the playback tables (M3). Known limit: disabling and deleting another admin can never trigger `user.last_admin` via the API (the actor is an active admin themselves), the check remains as protection, only demoting the last admin can reach it.
Invitation (code only once in the response, D42), reset code, disable and enable, role change (demoting raises the generation, D43), deletion with and without history including the system user `deleted`. The deletion table from ARCHITECTURE section 7 applies to the tables that exist in M0. Protection of the last admin under `admin-set` (D38), `PUT /users/me/password`, CLI `admin reset-password` and `admin list`.
**Done when:** Tests from the list below. For the deletion table, a test that demands a rule for every existing user table so that later tables do not slip through.

### T12: immediate rotation (done) (2026-11-19, `verify.js` green locally, green on `main` with the CI pipeline)
**Status:** `Keys/KeyRotationService` behind `POST /admin/keys/rotate` (policy `admin` and `auth`, password with `IFailedAttemptThrottle` per user and IP, wrong password 403 `auth.invalid_credentials`), `revokeLogins` missing = `true`. `AuthRevocation.RaiseAllGenerationsAsync` raises the generation of all users via `ExecuteUpdate` in the transaction of the audit `KeysRotated` (`source=api|cli`, `revokeLogins`, new `kid`s), after the commit `AllUsersChange.Committed` clears cache, reuse interval and all event streams (`EventHub.CloseAll`). Then an `AdminNotice` `keys.rotated`. CLI `Cli/KeysCommand` (`keys rotate --now [--keep-logins]`) takes the start lock (if the server is running: exit 75) and builds the keys through the same wiring as the host (`AddSnugshelfKeys`). Tests: `tests/Snugshelf.IntegrationTests/Keys/KeyRotationTests.cs` against both providers. Deviations from the draft: The keys rotate before the DB transaction (if it fails, the old tokens are invalid anyway, a second call makes up the revocation). Image tokens only exist with T13, here only the fact is checked that the old `kid` of the HMAC key is immediately no longer valid.
`POST /admin/keys/rotate` with password and `revokeLogins` (D33), CLI `keys rotate --now [--keep-logins]` with the server stopped.
**Done when:** Old access and image tokens -> 401, with `revokeLogins` also every refresh. The CLI aborts when the server is running.

### T13: signed media URLs (done) (2026-11-19, `verify.js` green locally, green on `main` with the CI pipeline)
**Status:** `Snugshelf.Core.Security.MediaUrlSigner` (`IMediaUrlSigner`, in `MediaUrls.cs`) and `Snugshelf.Core.Playback.ISessionLiveness` including `SessionEndReason`. Formats, check order and status in ARCHITECTURE section 7 "Implementation (M0 T13)". Test doubles `FakeSessionLiveness` and `FakeSigningKeys` in `tests/Snugshelf.Core.Tests/Fakes.cs`, unit tests in `MediaUrlSignerTests`, the rotation with the real `KeyStore` in `tests/Snugshelf.Server.Tests/MediaUrlKeyRotationTests.cs`. Deviations from the draft: The signer is not yet registered in DI, a real `ISessionLiveness` comes with the sessions (M3), the first callers with `/images` (M1) and `/stream` (M3). The generation is not in the image token, the caller reads the UserId via `ReadImageToken` and checks against the current generation.
`IMediaUrlSigner` (session token, image token in 24 h windows, valid until N+1), `ISessionLiveness` in Core with a test double (D17).
**Done when:** Unit tests for signature, foreign resource, foreign user, generation, image window and `kid` after `keys/rotate`.

### T14: WebUI in M0 (D58) (done) (2026-11-19, `verify.js` green locally including E2E, green on `main` with the CI pipeline incl. `e2e`)
**Status:** Pages, token handling and event stream per ARCHITECTURE section 8 "Implementation (M0 T14)". Server additions (API-first, also for apps): `setupRequired` in `/system/info`, `GET /users/me`, `GET /system/licenses` (`Api/ThirdPartyLicenses.cs`, files from `tools/check-licenses.sh`). `THIRD-PARTY-NOTICES.md` and `third-party-programs.json` get into the image via `license:check`, `SOURCE_URL` as a build arg from the CI variable `SNUGSHELF_SOURCE_URL`. E2E `web/e2e/onboarding.spec.ts` (projects `prefix` and `lan`, axe), locally in `verify.js`, in CI as job `e2e` against the image. Deviations from the draft: own SSE parser instead of `@microsoft/fetch-event-source`, on macOS the LAN run uses Google Chrome (ARCHITECTURE section 8). Open: `sourceUrl` points to the internal host until the CI variable is set.
Initial setup (setup token, admin), login with `Code eingeben` (Enter code), redeem invitation and reset (code from the fragment), own password, `Abmelden auf allen Geräten` (Sign out on all devices), `Über` (About) (AGPL section 13, `THIRD-PARTY-NOTICES`, source version of jellyfin-ffmpeg), admin pages for users and notices. Token handling: access token only in memory, refresh token in IndexedDB, `deviceId` in IndexedDB, refresh under Web Lock with fallback, expiry after `auth.token_revoked`. One SSE stream per browser via Web Locks and `BroadcastChannel`, without a secure context per visible tab. Banner without a secure context.
**Done when:** Playwright E2E setup -> login -> invitation -> acceptance, plus one run each with a BaseUrl prefix and over `http://` on a non-loopback address (incl. `Einladungslink kopieren` (Copy invitation link)). E2E: password change in tab A, tab B stays signed in.

### T15: M0 acceptance (done) (2026-11-19, `verify.js` green locally, green on `main` with the CI pipeline)
**Status:** Every exit criterion and every security test below is assigned to a test (classes in `tests/Snugshelf.IntegrationTests` unless stated otherwise, all against both providers). On the image, `smoke:image` (both platforms) checks: start with SQLite and Postgres, second instance -> exit 75 (both providers), UID/GID 1000, `/setup` without token -> 403 (new, via `busybox` in the network of the container, the image has no curl) and `docker exec … snugshelf admin reset-password admin` (new). Found and fixed on the first run in CI: The image did not deliver the WebUI (without `WORKDIR /app` the content root was `/`), and `e2e` started the arm64 variant under QEMU after `smoke:image [linux/arm64]` (now `--platform linux/amd64`, amd64 is the main platform). Gaps that the acceptance closed: the emergency access via `docker exec` in the smoke test, `admin list` against a different migration state (`Database/StartupTests.Admin_list_against_another_schema_state_fails`, before only the general CLI mode) and the code of `admin reset-password` after `AutoMigrate=false` and `db upgrade` (`Without_auto_migrate_start_aborts_until_db_upgrade`).
Exit criteria from the ROADMAP: start with Postgres and SQLite, no second instance, `/setup` without token -> 403, the M0 security tests below green, UID 1000. Plus update `CLAUDE.md` (status, structure, references) and tick the list here.

## Security tests from ARCHITECTURE section 10 that belong to M0

Status of T15: all items green, after (done) comes the test. All other tests from section 10 need sessions (M3), libraries (M1), restore (M1), import (M3.5), deletion rules (M4) or API keys and device administration (M5).

- **T9:** Forwarded-header spoofing without `Http:TrustedProxies`, rate limits. (done) Server.Tests `ForwardedHeaderTests`, `RateLimitTests`
- **T7:** `/events` without header -> 401, one recipient test per event type. (done) Server.Tests `EventStreamTests`, `EventHubTests.Recipients_per_type`
- **T5:** The request log contains no `st`. (done) Server.Tests `HostEndpointTests.Request_log_contains_no_tokens`, `LogMaskingTests`
- **T10:**
  - Two parallel refreshes -> the same successor, no `AdminNotice`. (done) `Auth/RefreshTests`
  - Repetition after 31 s or an older token of the family -> the family is revoked. (done) `RefreshTests`
  - Refresh, `logout-all`, then the old token after 5 s -> 401 `auth.refresh_revoked`. (done) `RefreshTests`
  - Restart within the reuse interval -> 401 `auth.refresh_retry_unavailable` without revocation. (done) `RefreshTests`
  - Disabled user with an old access token -> immediately 401. (done) `Auth/AccessTokenTests`
  - Deleted user with an old access token -> 401. (done) `AccessTokenTests`
  - Reuse detection, then the old access token of the device -> 401, also after a restart. Another device -> 200, a new sign-in of the same device -> 200. (done) `RefreshTests`
  - Logout, then the old token -> 401, a new sign-in in the same second -> 200. (done) `AccessTokenTests`
  - Disable during a cache miss (test hook) -> 401. (done) `AccessTokenTests`
  - Initial setup complete: `/setup` 403, env admin overwrites nothing. (done) `Auth/SetupTests`, `smoke:image`
- **T11:**
  - Demoted admin with an old token -> `/users` 401. (done) `Users/UserAdminTests`
  - Demoting fails with 409 -> the old token remains valid. (done) `UserAdminTests`
  - Disable and enable -> login without restart. (done) `UserAdminTests`
  - Wrong reset code 20x -> progressive delay. A second code invalidates the first, a redeemed code is not valid a second time. (done) `UserAdminTests`, Server.Tests `FailedAttemptThrottleTests`
  - Last admin: all 409 cases, plus parallel disables. (done) `UserAdminTests`
  - CLI `admin reset-password` with the server running: code redeemable via `/auth/reset`, the generation rises, the code is not in the log. (done) `UserAdminTests`
  - `deleted`: refused or 404, emergency access -> `ResetViaCli` and `AdminNotice`. (done) `UserAdminTests`
  - Admin disables user, both are deleted -> both pseudonyms in `Detail`. (done) `UserAdminTests.Deleting_follows_the_table_and_pseudonymizes_the_audit`
  - Delete user -> no orphaned rows, `SecurityAudit.UserId = null`. (done) same, `UserDeletionTableTests`
  - Delete the admin who invited -> invitation stays valid, `CreatedBy` and `AcknowledgedBy = null`. (done) same
  - E2E `docker exec … snugshelf admin reset-password admin` -> code, no migration in the log. (done) `smoke:image`
- **T6/T11:**
  - `admin list` against a different migration state -> exit != 0. (done) `Database/StartupTests`
  - `AutoMigrate=false` with a new image -> abort, `db upgrade`, start, afterwards `admin reset-password` returns a code. (done) `StartupTests`
- **T12:**
  - `POST /admin/keys/rotate` -> old tokens 401, with `revokeLogins` also the refresh. (done) `Keys/KeyRotationTests`
  - CLI `keys rotate --now` with the server running -> abort. (done) `KeyRotationTests`
- **T13:** Signature, generation, image window (part of D17 without `PlaybackSession`). (done) Core.Tests `MediaUrlSignerTests`, Server.Tests `MediaUrlKeyRotationTests`
- **T14 (E2E):** Password change with two tabs. (done) `web/e2e/onboarding.spec.ts`
- **Added later:**
  - `admin reset-password` next to 10 simulated streams without `SQLITE_BUSY` (M3).
  - Device deleted by `housekeeping` after 91 days (M1).
  - Revocation of a single device (M5).
