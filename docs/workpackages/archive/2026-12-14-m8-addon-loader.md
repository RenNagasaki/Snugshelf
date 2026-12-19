# M8 wave 1: addon contract and loader

Implementation plan: [2026-12-14-m8-addon-loader](../plans/2026-12-14-m8-addon-loader.md)

## Goal

The server loads addons through a versioned contract (D159, binding text `docs/features/ADDONS.md`): the
`Snugshelf.Addons.Abstractions` contract with `IAddon` and the builder, an own `AssemblyLoadContext` per addon, the
load checks of ADDONS.md 4.2 with refusal of exactly the failing addon, every host registry of ADDONS.md section 3
with namespacing, the addon store with limits, merge policies and schema versions, enable and disable with an
availability query, addon endpoints with their own OpenAPI, and a restart endpoint so enabling or disabling takes
effect without shell access. Wave 2 (first-party addons, installation) then builds on a finished contract and loader.

## Starting point

- Schema step D160 is on `main` (`d695180c`, pipeline green): tables `AddonState`, `AddonData` (purge, merge
  `keep-target` and user deletion participants in `src/Snugshelf.Data/Addons/`), `SecurityAudit.Kind` 200 characters
  (still the enum `SecurityAuditKind`, stored as its name), the empty project `Snugshelf.Addons.Abstractions` (version
  1.0.0, Microsoft.Extensions baseline 10.0.0, referenced only by the server).
- The spike `tools/spikes/m8-addon-load-context/` proved the load context, the shared list and the reference scan
  (ADDONS.md 4.2 "Spike result"); it published fixtures with `dotnet publish`.
- Host catalogues are closed: `JobKinds.All` (the scheduler throws for an unknown kind), static `JobLockKeys.Rank`
  (used by `AcquireAllAsync` at 27 call sites; `InProcessJobLock` refuses unknown keys), `ClientEventTypes` with the
  `EventVisibility` switch (default false), the `SecurityAuditKind` enum (no `switch` on it in `src`; readers:
  housekeeping `RetentionSteps`, the export `UserExporter`), `StartupSlots` {11, 12} (the sequence refuses other
  slots), cron-based timers (`TimerScheduler`, an invalid cron stops the start), settings as a closed typed tree
  (unknown keys are ignored), `Job.Kind` at most 64 characters. Domain events `ItemPurged`, `LibraryDeleted`,
  `UserDeleted` do not exist. No metrics export exists. `feature.unavailable` does not exist.
- The host DI container and routing are built before the start sequence migrates (`StartupSequence`); the restore
  follow-up is step 9.
- ROADMAP "bottleneck files" allow `SnugshelfHost.cs`, `EventVisibility`, `JobKinds`/`JobLockKeys`, settings and
  `StartupSequence` changes only in wave 0. This plan builds the extension points themselves and changes them as a
  recorded exception (D161), listing the shared ones as `shared`; the Server views plan adds only its own lines.
- Developer decisions of 2026-12-14 for this plan (D161 records them): load into open registries after migrations,
  sealed before the port opens; admin API list, enable/disable, per-addon OpenAPI, plus `POST /admin/restart` with the
  admin password and `Server:AllowRestart` (default true); CSP sources registered and validated only; addon settings
  from `settings.json`/env; own endpoint abstraction without ASP.NET types; a narrow `IItemQuery`/`ILibraryQuery`;
  own contract types for HTTP clients and health instead of `IHttpClientFactory`/HealthChecks (the shared list stays
  the measured one); `Job.Kind` widened by a migration in this plan (`migrations: true`; Server views has none);
  fixtures use a library without security advisories for the conflict test; the shared assembly version check with
  a readable reason; fixture addons as projects in `Snugshelf.slnx`; the 9.2 behaviour with a host test per row moves
  to the first-party addons plan (roadmap amended).

## Scope

1. **Contract** (`Snugshelf.Addons.Abstractions`, never `Views/`): `IAddon.Configure(IAddonBuilder)`, `AddonContext`
   (id, version, folder, `ILoggerFactory`, `TimeProvider`), the builder with one registration group per registry of
   ADDONS.md 3, services into the addon's own `IServiceCollection`, and these host services: `IAddonStore`,
   `IAddonJobScheduler`, `IAddonLocks`, `IAddonClientEvents`, `IAddonAudit`, `IAddonNotices`, `IAddonSettings`,
   `IAddonSecrets` (get, set, delete by name; encrypted with the server's Data Protection keys, purpose per addon,
   stored as a global `AddonData` row under a reserved key prefix that `IAddonStore` never lists, not exported, not
   counted against the store limit),
   `IAddonHttpClients` (`HttpClient Create(string name)`, framework type), `IItemQuery`/`ILibraryQuery` with
   `AddonViewer`, and the result helpers of item 2. `ContractInfo.Version` = 1.0.0. Local names of every
   contribution match `^[a-z0-9][a-z0-9-]{0,63}$`, so `<addonId>:<name>` fits 200 characters. Only the measured shared list
   (ADDONS.md 4.2) and the framework are referenced.
2. **Endpoint abstraction:** `MapGet/MapPost/MapPut/MapDelete(pattern, policy, rateLimit, handler)` under
   `/api/v1/addons/<addonId>/`; contract request (route values, query, `ReadJsonAsync<T>`, caller user id and admin
   flag, viewer, language, cancellation) and results (JSON, status, no content, problem, image with the ETag rule of
   D157 (6)); policies only `api`, `admin`, `interactive`; rate limits only the host's named limiters; declared request
   and response types for the OpenAPI. Addon problem codes are `<addonId>.<code>` (VIEWS.md 9.3). A pattern whose
   first segment is `openapi.json` or `enabled` is refused (host routes).
3. **Manifest and loader:** start step 8a "addons" (after the keys are loaded, before the restore follow-up of step 9;
   ARCHITECTURE section 9 keeps the other numbers). It reads `AddonState`; per enabled row it loads
   `/config/addons/<id>/<InstalledVersion>/addon.json` and runs the checks in this order, each refusing exactly that
   addon: manifest valid (JSON object; `id` matches `^[a-z0-9]+(\.[a-z0-9-]+)+$`, at most 100, equal to the row id and
   the folder name, not `snugshelf.*` for a third-party folder; `version` equal to `InstalledVersion`; `entry.assembly`
   a plain file name present in the folder; `names.en` present; `storeSchemaVersion` an integer >= 0, default 0;
   `contributes` lists only known keys), id unique, contract range (own parser: `>=a.b[.c]`, `<a[.b[.c]]`, space
   separated), `minServerVersion` against the server version from `ISystemInfo`, license allowlist of ADDONS.md 8,
   signature state through `IAddonSignatureCheck` (wave 1: a row counts as confirmed), store schema (stored higher
   than the manifest refuses), shared assembly versions (references of the addon's assemblies to the shared list
   against the host's loaded versions; the reason names assembly, referenced and host version), `Configure` without
   exception, contributions valid (namespacing, rank band, timer interval 1 min..24 h, settings types and values,
   CSP directive and host syntax, every client event type with a rule, the visibility self-check, no collision with
   core or an earlier addon in addon id order, every contribution listed in `contributes` under its key: `jobs`,
   `timers`, `locks`, `clientEvents`, `auditKinds`, `settings`, `csp`, `hubs`, `endpoints`, `steps`, `healthChecks`;
   `libraryTypes`, `engines`, `routes` are accepted and informative in wave 1), then the store upgrade. All
   registrations of an addon go into a staging registry and are committed to the host registries only after every
   check passed; a failure discards the staging registry and the addon's service provider. Failure: `Status = failed`,
   `Reason`, admin notice `addon.load_failed` (addon id in the notice detail). A row without its folder becomes `missing`, a disabled row `disabled`
   (not loaded), a folder without a row raises notice `addon.folder_without_state` (the loader ignores
   `/config/addons/packages` and folders starting with `.`). A loaded addon gets `Status = loaded` and refreshed
   `Names`, `Publisher`, `License`; `StoreSchemaVersion` is written only by the store upgrade runner (item 5). Own collectible `AssemblyLoadContext` per addon (the spike's
   resolver on the entry assembly, the measured shared list), own `ServiceProvider` per addon, disposed by an
   `IShutdownStep`. Registries are sealed before step 15 marks the start complete.
4. **Registries** (ADDONS.md 3), names local in the contract and prefixed `<addonId>:` by the host:
   - jobs (`Job.Kind` widened to 200 by the migration of this plan) with contract handlers and job context;
   - timers with an interval, run by a host loop per timer on the injected `TimeProvider` (never cron);
   - locks with ranks 100..199: keys `addon:<rank>:<addonId>:<name>[:<suffix>]` built by the key factory,
     `JobLockKeys.Rank` reads the rank from the key (static, no registry), `InProcessJobLock` refuses an `addon:` key
     whose name and rank are not registered (injected catalog, empty default);
   - client events with a visibility rule over `AddonSubscriber(UserId, IsAdmin)`; unknown types stay invisible;
   - domain event subscriptions to `ItemIdentityChanged` and the new `ItemPurged(ItemIds, LibraryId)`,
     `LibraryDeleted(LibraryId)`, `UserDeleted(UserId)`, published after the commit, each addon handler in its own
     scope; addon handlers and rules run inside a wrapper that catches, logs with the addon id and raises at most one
     notice `addon.handler_failed` per addon and hour; a throwing rule counts as false;
   - security audit kinds: `SecurityAuditKind` becomes a string-backed value type (static members for every core kind
     with today's names, `ToString()` returns the stored text, `From(string)` validates, no usable default), stored
     unchanged for core kinds and `<addonId>:<name>` for addon kinds; new core kinds `AddonEnabled`, `AddonDisabled`,
     `ServerRestarted`;
   - settings `Addons:<addonId>:<name>` from `settings.json` and `SNUGSHELF__Addons__<addonId>__<name>` (container env or
     `_FILE`; shells cannot export dotted names), typed with defaults, an invalid value fails only that addon;
   - CSP sources (`frame-src`, `img-src`, `media-src`, `connect-src`, host syntax) validated and kept per addon, shown in
     `GET /addons`, not applied (applied with the addon pages of the WebUI rebuild);
   - export: store rows of the scopes `user` and `user-item` in `GET /users/me/export` under key `addons`
     (`{ "<addonId>": { "user": {...}, "userItem": [...] } }`), plus addon export parts under the same object;
   - user deletion, item purge and merge: store rows follow the core rule; addon callbacks run inside the core
     transaction with an `IAddonStore` bound to it; merge policy per key prefix `keep-target` (default), `keep-newer`
     (later `UpdatedAt`), `custom` (addon callback); an addon exception rolls the core operation back and raises notice
     `addon.failed` naming the addon; a synchronous request (user deletion) answers 409 `addon.failed` with the addon id
     in `detail` (an exception handler in the host), the jobs `item-purge` and `library-delete` fail with code
     `addon.failed`, a message naming the addon and notice `addon.failed` scoped to the addon (`Job.Result` stays
     counters only, developer decision 2026-12-14);
   - D63 steps: housekeeping and restore follow-up steps through host adapters; restore follow-up: step 9 runs the
     follow-up steps of the addons loaded in step 8a inside its transaction and sets `AddonState.RestorePending` for
     every row not loaded (new column of this plan's migration); the loader runs a pending addon's follow-up steps
     right after its load at a later start in one transaction and clears the flag; start-up steps in the new slot
     `StartupSlots.Addons` (value 20; slots only order) after 11 and 12, by addon id then name;
   - home hubs (order 100..199) on `IItemQuery`, with a title per language from the addon (fallback English) carried as
     an optional `title` on the home hub result;
   - health: one host check `addons` (ready tag) runs every addon check with a 2 s timeout; an error, timeout or
     unhealthy result reports `Degraded`, never unhealthy;
   - meters: names registered and prefixed with the addon id (`<addonId>.<name>`), listed per addon in `GET /addons`;
     no export (the host has none).
5. **Store:** `IAddonStore` over `AddonData` per scope with optimistic `Version`, list by key prefix (LIKE wildcards
   escaped), value at most 256 KiB, per addon at most `Addons:StoreLimitMiB` (default 512, summed inside the write
   transaction; one value of overshoot under concurrency accepted and documented), problem `addon.store_limit`. Schema
   version: stored higher than the manifest refuses the addon; stored lower runs `IAddonStoreUpgrade` in one
   transaction, then stores the manifest version; stored 0 without an upgrade implementation just stores it.
6. **Enable, disable, availability:** `GET /api/v1/addons` (admin: id, version, status, reason, enabled, names,
   publisher, license, source, contributes, contract range, CSP sources, engines, `restartAllowed`,
   `restartPending`: an `Enabled` value changed since this start), `PUT /api/v1/addons/{id}/enabled` (admin, takes effect at the next start, audit
   `AddonEnabled`/`AddonDisabled`, 404 unknown id), `IAddonAvailability.For(<contributes key or extension point
   name>)` listing loaded and enabled addons (host-only; wave 2 builds the 9.2 rules on it).
7. **Addon OpenAPI:** addon endpoints are excluded from the host document; `GET /api/v1/addons/{id}/openapi.json`
   (admin) serves the addon's document built from its descriptors with `JsonSchemaExporter`. How first-party addons
   keep their legacy paths in the committed document is designed in wave 2 (host-only builder extension, not part
   of the public contract).
8. **Restart:** `POST /api/v1/admin/restart` (admin, rate-limit policy `auth`, `{ password }` like
   `POST /admin/keys/rotate`): wrong password 403, `Server:AllowRestart=false` 409 `feature.unavailable`, a running
   `backup` job 409 `server.busy`, otherwise audit `ServerRestarted`, 202, then an ordered stop with exit code 0;
   DEPLOYMENT.md names the container restart policy (`unless-stopped` or `always`; `on-failure` does not restart on 0).
9. **Tests:** fixture addons as projects `tests/Snugshelf.Addons.Fixtures.<Name>` in `Snugshelf.slnx` (no test
   framework, dynamic loading output), built before the integration tests and copied into a test `/config/addons`
   folder; the permanent load-context test (ADDONS.md 11); the architecture test reusing the spike's scan shape.

## Out of scope

Server views and the `Views/` namespace, `IViewContributor` and route/slot registration (wave 2); extension point
interfaces (library type, metadata, catalogue, request backend, media manager, import source, notification transport,
feed source) and the 9.2 behaviour with a host test per row (first-party addons plan); first-party legacy paths in the
committed OpenAPI (wave 2); `INotificationPublisher`, addon notification kinds and addon translations with
server-localized problem details (named in the roadmap task of the first-party addons, wave 2); secret fields in
settings forms (wave 3); installation, updates, signatures, `/config/addons` in backup and restore (installation plan); neutral
tables and the first-party addon refactor; settings forms and storing addon settings in the database (wave 3);
applying CSP sources; a metrics export; a WebUI page for addons; item writer for library types; the Apple app; the
WebUI rebuild; Feedback J; D130; D131.

## Acceptance criteria

- [x] Contract: the types of scope items 1 and 2 exist in `Snugshelf.Addons.Abstractions` outside `Views/`;
  `ContractInfo.Version` is 1.0.0; `BaselineTests` stay green (no new package); the architecture test (spike scan
  shape: transitive metadata references and public signatures) finds no EF Core, ASP.NET Core, provider or
  `Snugshelf.*` type other than the abstractions in the contract and in every fixture addon, and finds the `Leaky`
  fixture (negative control).
- [x] Load context: two fixture addons with different assembly versions of the conflict library load next to each
  other, each endpoint reports its own library version, and both report the host's `Snugshelf.Addons.Abstractions`
  (same MVID, default load context) (host-level test).
- [x] Load checks: each rule of "manifest valid" (one test per rule), id differing from its folder or row (unit test; a duplicate id cannot occur, the `AddonState` key), contract range, `minServerVersion`,
  license, store schema higher, newer shared assembly reference (reason names assembly and both versions),
  `Configure` exception, a local name longer than 64 or outside the pattern, collision of a job kind, client event type, endpoint pattern and lock key, a contribution
  missing from `contributes`, a client event type without a rule, a timer interval out of range, an invalid setting
  value and a reserved endpoint segment each set exactly that addon to `failed` with a readable reason and notice
  `addon.load_failed`; the server starts, the other fixture addon is `loaded`, and none of the failed addon's job
  kinds, timers, endpoints, hubs or event types is registered (host-level tests, one per check).
- [x] State: a row without its folder becomes `missing`, a disabled row `disabled` and is not loaded, an unknown
  folder raises `addon.folder_without_state` and `packages` or dot folders do not; a loaded addon refreshes `Names`,
  `Publisher` and `License` (host-level tests).
- [x] Registries: the `Full` fixture's job runs through its handler, its timer runs once per interval with a
  `FakeTimeProvider` (once after a clock jump), its lock key orders after every core key and an unregistered `addon:`
  key is refused, its client event reaches exactly the subscribers its rule allows, its subscriptions receive
  `ItemPurged`, `LibraryDeleted` and `UserDeleted` once after the commit and not on rollback, a throwing subscriber
  does not stop the core subscriber of the same event, its audit kind is stored as `<addonId>:<name>`, its setting comes
  from `settings.json` and is overridden by env (dotted id), its home hub with its title appears in `GET /home` for a
  viewer who sees the items and not for one who does not, its throwing health check keeps `/health/ready` at 200 with
  `Degraded`, its start-up step runs in the addon slot, its meter is listed as `<addonId>.<name>`, a processed restore
  marker runs a loaded addon's follow-up step in step 9 exactly once, and a disabled addon's at the first start after
  it is enabled again (host-level tests).
- [x] Secrets: a secret written by a fixture endpoint reads back, the raw `AddonData` row differs from the value, the
  secret is absent from `IAddonStore` lists, from the export and from the store limit sum, and another addon cannot read
  it (host-level test, both providers).
- [x] Store: per scope write, read, list (a key containing `%`), delete and `Version` conflict; 256 KiB value limit
  and the per addon limit answer `addon.store_limit` through a fixture endpoint; purge, library deletion and user
  deletion remove the scoped rows; merge follows `keep-target`, `keep-newer` and `custom` per key; user-scoped rows
  appear in `GET /users/me/export` under `addons`; a lower stored schema version runs the upgrade once and stores the
  new version, a failing upgrade rolls back and fails only that addon (integration tests, both providers).
- [x] Transactions: an addon purge callback that throws rolls the purge back, the job fails with `addon.failed` and a
  message naming the addon, and notice `addon.failed` scoped to the addon is raised; an addon user deletion callback that throws keeps the user and the
  request answers 409 `addon.failed` (integration tests).
- [x] Endpoints: `GET /addons` (with `restartAllowed`), `PUT /addons/{id}/enabled` (audit, next start, 404),
  `GET /addons/{id}/openapi.json` (admin, the fixture's endpoints with schemas, 404 for an unknown or not loaded
  addon), a fixture endpoint with policy `admin` refuses a user and with `api` serves one, problem codes carry
  `<addonId>.`, an image result answers 304 on a matching ETag; `IAddonAvailability` lists loaded enabled addons only;
  the committed `docs/api/openapi.json` contains the new core endpoints and no fixture endpoint; `openapi:breaking`
  passes (only additions) (host-level tests, `tools/export-openapi.sh`, `npm run api:check`).
- [x] Restart: wrong password 403, `Server:AllowRestart=false` 409 `feature.unavailable`, running backup 409
  `server.busy`, otherwise 202, audit `ServerRestarted` and an ordered stop with exit code 0 (host-level test with an
  injected lifetime).
- [x] Audit kinds: core kinds keep their stored names (no data change); the export shows the kind text of a core and
  an addon kind, and housekeeping truncates a `LoginFailed` row and leaves an addon-kind row (integration, both
  providers).
- [x] Migration of this plan (`Job.Kind` 200, `AdminNotice.Code` 200, `AddonState.RestorePending`) for both providers, `tools/check-migrations.sh`
  green, no `ef_temp_` in the `Up` scripts, Down/Up test.
- [x] Docs: ADDONS.md (2.1 contract as built incl. HTTP and health types, 3 registries as built, 4.1 manifest rules
  and `contributes` keys, 4.2 step 8a and checks, 6.2 store limits and merge policies, 10 endpoints and restart), ARCHITECTURE
  sections 3, 7 (domain events) and 9 (step 8a, slot, lock band, settings `Server:AllowRestart`,
  `Addons:StoreLimitMiB`, `Addons:<id>:<name>` with the env limitation), DEPLOYMENT.md restart policy, D161 in
  OPEN_QUESTIONS, TESTPLAN section 27 (with the mixed state: an older image refuses the newer schema, D50), DATA_MODEL
  rows, `src/Snugshelf.Server/CLAUDE.md` and `src/Snugshelf.Data/CLAUDE.md` sections,
  `src/Snugshelf.Addons.Abstractions/CLAUDE.md`, root `CLAUDE.md` unit rows for the fixture projects, roadmap tick.
- [x] Green `VERIFY_LEVEL=quick node .claude/verify.js` on exactly the final tree; the integration namespaces `Addons`,
  `Purge`, `Libraries`, `Users`, `Housekeeping`, `Import`, `Auth`, `Database` green on the Docker host on the final tree.

## Post-merge checks

- The origin/main pipeline after the developer's push is green, including `migrations:check`, `test:server:pg18`,
  `openapi:check`, `openapi:breaking` and `privacy-gate`.

## Open questions

None.
