# Addon contract 1.8.0: host services for snugshelf.youtube (M8)

Implementation plan: [2026-12-28-m8-addon-host-services](../plans/2026-12-28-m8-addon-host-services.md)

## Goal

Contract 1.8.0 and its host side offer everything the YouTube code needs that an addon cannot do today, so the next plan
can move that code into the first-party addon `snugshelf.youtube` without a reference to `Snugshelf.Data`. This plan moves
nothing: YouTube stays built in, `openapi.json` stays byte-identical, and users see no change.

## Starting point

- Binding: `docs/features/ADDONS.md` (2.1, 3, 5, 6, 9, 10), D164, D167, D168, D171, D175, D176. Contract version 1.7.0.
- Developer decisions of 2026-12-28: two serial plans (this one, then the move); the move copies the user data and keeps the
  old tables for an image rollback; the codes `youtube.*` stay without prefix; notification, job and audit kinds are renamed.
- Gaps found by reading `src/Snugshelf.Integrations/YouTube` and `YouTubeEndpoints.cs` against the contract:
  - Addon endpoints exist only below `/api/v1/addons/<id>/`, are left out of `openapi.json`, need a signed-in user, always
    prefix problem codes and cannot redirect. The export runs in the build before the first-party bundle exists, so it
    can never read an operation from an addon package.
  - `IAddonStore`, `IAddonSecrets` and `IAddonAudit` write in separate transactions; link and unlink need one.
  - The store reads one target per call; the feed job needs every linked user.
  - `FeedEntryState` and the addon's own notifications cannot be read or deleted by an addon.
  - `OnStoreUserDeleted` runs after the user's rows are gone, so a stored token cannot be revoked.
  - `library-changed` for one user, the viewer of a user inside a job, "queue only when idle" and a first timer run
    earlier than one interval have no contract member.
  - `AddCspSource` is validated and listed but not applied. The WebUI needs the YouTube hosts on every page while a YouTube
    library exists (`ServerSettingsSnapshot.YouTubeLibraryExistsAsync`).
  - The web page of an `engine` action and links to WebUI pages are host annotations (`ViewAnnotations.WebUrl`,
    `WebUiPages`), and `ViewDispatch` strips host marks from addon blocks.
  - Enrichment of raw answers is a fixed list by operation id (`EnrichedOperations`). YouTube keeps its ids, so the move needs
    nothing here, but a declared operation outside that list cannot be enriched.
- Not a gap: enrichment inside views. `SectionData.Model` is in the contract and `DocumentDataTransform` enriches it for addon
  sections too.
- How the YouTube data fits the store (checked for the next plan): seen ids become one user row per channel with ids and
  times of 30 days. A feed holds about 15 videos, so a row stays far below the 256 KiB limit, and a feed run writes one row per
  changed channel instead of one per video (times are refreshed at most once a day). The export moves to `addons.snugshelf.youtube`, as ADDONS.md 6.2 says; only tests read the key `youTube`.

## Scope

Points marked (developer) were decided on 2026-12-28, the rest are plan determinations. Together they become D177.

1. **Contract 1.8.0, additive (plan):** new members and types only. An addon built for 1.7 or earlier loads unchanged.
2. **Legacy operations stay declared by the host (plan):** the host keeps route, operation id, parameters, schemas,
   statuses, texts, authorization, rate limit and enrichment of a first-party legacy operation as a normal minimal-API
   endpoint whose body hands the call to the addon.
   - `ILegacyEndpoints` (host, DI) maps such endpoints into the `/api/v1` group; there is no production implementation yet.
     The next plan turns `YouTubeEndpoints` into one.
   - `IFirstPartyBuilder` (contract, implemented by the host's builder) has `HandleLegacy(operationId, handler)`, listed in the
     manifest as `contributes.legacyOperations`. Refused at load: an addon outside `snugshelf.*`, an operation the host does
     not declare for this addon, the same operation twice, an unlisted one.
   - A declared operation without a handler (addon disabled, failed, missing or an older held-back version) answers 404
     `addon.not_found`; the start logs a warning when a loaded addon leaves one out. Like other addon endpoints, a handler
     keeps answering after the addon is disabled until the restart.
   - `ILegacyEndpoints` may give an operation its own answer for that case, so a browser callback redirects instead of
     showing JSON. The next plan declares the 404 where `openapi.json` lacks it today, an additive change.
   - The endpoint binds its JSON body, which keeps the schema, and hands the bound value over: `ReadJsonAsync` of a legacy request reads that
     value, never the consumed stream. An empty body or `null` arrives as null; invalid JSON answers as today.
   - A declared operation can name its enriched model as endpoint metadata; the filter and the OpenAPI transformer read
     it besides the fixed list.
   - The handler gets an `AddonLegacyRequest`: `AddonRequest` plus `CallerId` (null when anonymous; `UserId` then throws), the
     public base path and an absolute URL for a server path, built by the rules of today's `RedirectUri` and `BasePath`.
   - Rejected: exporting `openapi.json` from the loaded packages (the bundle is built after the export), and hand-written
     OpenAPI fragments in the addon.
3. **Results (plan):** `AddonResult.Redirect(path)` answers 302 to a path of this server (starts with one `/`, no `//`, no
   backslash, no control character; the host adds the base path). A problem may name a text variant and ICU arguments. In a
   legacy operation a code with a core text `problems.<code>` stays without prefix (rule of D176 (5)) and uses the core text;
   every other code, and every code of a normal addon endpoint, is prefixed as today.
4. **One transaction (plan):** `IAddonTransactions.RunAsync(callback)` opens one database transaction and hands over the
   store, secrets, audit, feed entry states and own notifications bound to it. `true` commits; `false`, an exception or 10 seconds roll
   back. Inside the callback every host service of the addon that writes to the database outside this transaction
   (store, secrets, audit, feed entry states, notifications, jobs, notices, services, a nested transaction) throws
   `InvalidOperationException` instead of deadlocking on SQLite. The bound services close when the callback ends or runs out of time: a
   later call throws, and the host waits for a running database call before it rolls back.
   `PublishAsync` of bound notifications throws, so an addon publishes after the commit (developer, 2026-12-28).
5. **Audit address (plan):** the host writes the client address of the current request into addon audit entries, as core
   entries have it. The contract never shows the address to an addon. This is the only visible change for existing addons.
6. **Store across users (plan):** `IAddonStore.ListUsersAsync(key, afterUserId, limit)` pages the user-scoped rows of one
   exact key over all users (at most 500), ordered by user id. Secrets are never listed.
7. **Feed entry states (plan):** `IAddonFeedStates` reads up to 500 given entries, pages all states of one user (at most 500), sets watched and position, deletes one user's states and
   deletes states older than a date in batches. Always and only with the calling addon's id as `SourceKind`.
   A housekeeping step runs inside the host's transaction, so its context also offers feed entry states and own notifications bound
   to it (new optional members); what existing steps may call does not change.
8. **Own notifications (plan):** `IAddonNotifications` also pages the addon's rows of a kind (id, user, dedupe key, creation time; at most
   500, rows the user removed included) and deletes them by id or by user and kind. Rows of another addon or a core kind are out of reach.
9. **User deletion with a side effect (plan):** `OnUserDeleting(callback)` runs in the deletion transaction as its first step,
   before any row of the user goes, with bound store and secrets and 10 seconds, and may return an action that runs in the background after the commit (30 seconds at
   most). A failing callback is rolled back to a savepoint, reported and does not stop the deletion; a rolled-back
   deletion never runs the action. The guard of item 4 applies inside the callback. While the addon is not loaded (disabled at the start, failed), its rows go
   without the callback, so a token is not revoked at the provider; after a disable at runtime it is called until the restart, like
   `OnStoreUserDeleted` (developer, 2026-12-28).
10. **Small services (plan):** `IAddonUsers.GetViewerAsync(userId)` (null for an unknown or system user),
    `IAddonClientEvents.PublishLibraryChangedAsync(libraryId, userId)` only for libraries of the addon's own types,
    `IAddonJobScheduler.EnqueueIfIdleAsync(name)` (null while a job of that kind is queued or running; two calls at the same moment may queue
    two), and an `AddTimer` overload
    with the delay of the first run (0 to the interval).
11. **CSP while a library exists (plan):** `IFirstPartyBuilder.AddLibraryCspSource(libraryType, directive, host)` adds
    `https://<host>` to that directive of every response while a library of that own type exists that is not being deleted, and
    the addon is loaded and enabled. Disabling it takes the source away with the next response. Refused for other addons, because the WebUI is one page and the source would apply to
    all of it. Without such a source the header stays byte-identical in all of today's combinations.
12. **Web page hand-off (plan):** host service `IViewLinks` gives an addon the absolute URL of a WebUI page and marks an
    `engine` action with the web page to open without that engine (an `https` URL or a binding). The mark survives `ViewDispatch`;
    copied host marks are still stripped.
13. **Proof (plan):** the first-party fixture and small test addons use every new member on both providers. An OpenAPI test
    maps four real YouTube operations a second time through `ILegacyEndpoints` and compares the operation objects.
14. **Failure notices (developer, added on 2026-12-28 during the implementation):** the notice about a failing addon step
    inside an open transaction (housekeeping, user deletion) is written after that transaction. On SQLite it waited about 30
    seconds for the lock and was lost. Further callers found by reading are in the roadmap backlog.

### Old and new

| Who meets whom | Result | Evidence |
|---|---|---|
| New image, `/config` of the previous image | no migration, no new rows; `snugshelf.video` arrives as a new version by the image version | D176 tests, `VideoUpgradeTests` |
| Rollback to the previous image | nothing of this plan is stored except audit addresses, which it reads already | no migration in the diff, `VideoUpgradeTests` |
| Third-party addon built for contract 1.7 or earlier | loads and answers as before; its new audit entries carry the client address | `BaselineTests`, `Library` (1.4) and `Full` (1.6) fixtures |
| Addon that needs `>=1.8` on the previous image | refused with the contract reason | existing loader test of the contract range |
| Open WebUI tab or app of the old image | no change | `openapi.json` unchanged |

## Out of scope

- Moving YouTube code, data, settings, views, texts or WebUI files; renaming kinds; copying user data (next plan).
- Dropping the old YouTube tables (own roadmap task).
- `snugshelf.tmdb`, `snugshelf.nfo`, `snugshelf.arr`, `snugshelf.plex`, settings forms.
- Applying `AddCspSource` of third-party addons (comes with the addon pages of the WebUI rebuild).
- A WebUI warning before disabling an addon, TESTPLAN section 38, the e2e trace hang, Backlog items.

## Acceptance criteria

- [x] `ContractInfo.Version` and the assembly are 1.8.0, `BaselineTests` is green, and the `Full` and `Library` fixtures load
  without a change to their contract range (the `FirstParty` fixture moves to `>=1.8 <2` on purpose).
- [x] `docs/api/openapi.json` and `web/src/api/schema.gen.ts` are unchanged against `main`, and no golden view file changed.
- [x] `getYouTubeVideo`, `setYouTubeChannelBell`, `getNextYouTubeVideo` and `youTubeOAuthCallback`, mapped a second time through
  `ILegacyEndpoints` with their enriched model, give OpenAPI operation objects equal to the originals except path and operation id.
- [x] A legacy operation of the first-party fixture answers 200 with the enriched body when a catalogue header is sent, 204, 302
  with the base path, a problem with an unprefixed core code and its de and en text, and a prefixed one for its own code;
  the anonymous one works without a sign-in, the others answer 401. With the fixture disabled at the start each answers 404
  `addon.not_found`, and one with its own answer redirects. A loaded fixture without one handler logs the warning.
- [x] A legacy PUT reads its JSON body in the handler; an empty body arrives as null; invalid JSON gives the same status and code as
  `setYouTubeChannelBell` today.
- [x] An anonymous legacy call has `CallerId` null and `UserId` throws; the absolute URL and the base path equal today's `RedirectUri` and
  `BasePath` with and without `Http:BaseUrl`. A problem with a text variant and arguments shows them in de and en.
- [x] The loader refuses every case of scope 2 and an `org.*` addon that uses `IFirstPartyBuilder`, each with its reason.
- [x] `Redirect` refuses `//host`, `https://host`, `/\\host` and a path with a line break.
- [x] A transaction that writes store, secret, audit, feed state and deletes a notification leaves none of it after `false`, an
  exception or the time limit, and all of it after `true`; inside it an unbound store write, a job, a notice and a nested transaction throw at once,
  and so does a bound call after the time limit (both providers).
- [x] An addon audit entry written in a request has the client address, one written in a job has none.
- [x] `ListUsersAsync` returns every user of the key exactly once over several pages and no other addon's rows. Feed states and
  notifications of another addon are neither read nor deleted. A housekeeping step of a test addon deletes old states and a
  notification through its context (both providers).
- [x] Deleting a user hands the callback the still readable secret; the returned action runs once after the commit, never
  after a rollback. A callback that writes and then throws, fails in a database statement, calls an unbound service or runs out of time does not stop the
  deletion: devices and reset codes are gone and a locked keep mark belongs to the system user (both providers).
- [x] `library-changed` for one user reaches only that user; a library of another type is refused. `EnqueueIfIdleAsync` queues one job for
  two calls in a row. `GetViewerAsync` is null for an unknown and the system user. A timer with a first-run delay runs then and afterwards at its interval (fake clock).
- [x] The CSP header contains a fixture source only while a library of the fixture's type exists and the addon is enabled,
  loses it with the next response after disabling, and equals
  today's strings for the combinations of trailers and YouTube library without it.
- [x] An addon view with a marked `engine` action becomes a `handoff` to the web page for a catalogue without that engine; a mark
  copied from a host-built section is still removed, also inside a toggle.
- [x] D177, ADDONS.md, VIEWS.md, DATA_MODEL.md, ARCHITECTURE.md, a TESTPLAN section and the CLAUDE.md files are updated.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` and the full `Snugshelf.IntegrationTests` are green on the plan branch.

## Post-merge checks

- The origin/main pipeline of the merge commit is green, including `openapi:check`, `openapi:breaking`, `smoke:image` and `e2e`.
- On the first `:edge`: `/admin/addons` shows `snugshelf.video` as loaded, no open notice, and a YouTube library still shows
  its videos, plays one and lists the account link.

## Open questions

None.
