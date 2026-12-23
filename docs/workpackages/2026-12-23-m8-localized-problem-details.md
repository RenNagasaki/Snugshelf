# M8: server-localized problem details for every core problem code

Implementation plan: [2026-12-23-m8-localized-problem-details](../plans/2026-12-23-m8-localized-problem-details.md)

## Goal

Every core problem response carries a `detail` in the request language (German or English), written per
`docs/sprache.md` ("what happened, then what you can do"), so clients of described views can show `detail` as is
(VIEWS.md 9.3, D159). Operations that described forms submit to (VIEWS.md 4.5) additionally name the failing fields
with localized messages. `code` stays unchanged for logic; `title` stays the English developer text.

## Starting point

- D163 localizes `detail` only for 8 codes (`view.*`, `catalogue.*`, `social.report_own`, `social.block_self`,
  `social.block_unknown_user`) through `Http/LocalizedProblemDetails` wrapping `ProblemCodes.Apply`, texts under
  `problems.<code>` in `Localization/Texts/<lang>/problems.json`; D168 fills a missing addon `detail` from the addon's
  `problems.<code>` translation.
- Inventory of 2026-12-23: 292 constant core codes plus the status fallback `http.{status}`. Almost every site sets
  only an English `title` (service `Message`/`Title` mapped by the endpoint through `ApiProblem.Create`), `detail` is
  null. About 380 `ApiProblem.Create`/`WriteAsync` sites (178 of them `ApiProblem.NotSignedIn()`) and about 510
  `Fail(...)` sites on some 30 result types (`RequestResult`, `LiveTvResult`, `ItemResult`, `UserResult`, `ArrResult`,
  `TrashResult`, `CleanupRuleResult`, `ImportResult`, `SocialResult`, ...) in Core, Data, Metadata, Streaming,
  Cleanup, Integrations, Import, Scanning, LibraryTypes.Video and Server. One code often has several texts
  (`request.invalid` about 64 in about 40 files, `request.not_found` 9); 78 codes have texts with runtime values.
- Framework problems (routing 404, 405, 406, 409, 413, 415, binding 400, authorization 403) and middleware problems
  (auth challenge, throttle, rate limit, shutdown, admin networks, IPTV key, media session) carry only a code and a
  framework or fixed title.
- Field errors today: only Live TV names a field (extension `field`, `LiveTvFields.Split`), cleanup rules a `path`,
  `matchImportItems` an `errors` list of `{sourceItemId, code}`, catalogue registration `errors.blocks`. The addon
  `SettingsProblem.Field` is dropped in `ContractLibraryTypes`. No `ValidationProblem` anywhere.
- `server.internal_error` (addon view failure), `addon.failed` and `addon.store_limit` carry the addon id as
  `detail`; `feed.input_invalid` carries the addon-prefixed code as `detail`; tests assert both.
- The WebUI never reads `detail` (it translates by `code`, `errors.<code>` keys), so the current WebUI is unaffected.
- Developer decisions of 2026-12-23 (session file; D173): (1) every core code gets a default text; a site key only
  where the site's message says more than the default; codes unchanged. (2) An additional `errors` object keyed by
  field name for form targets; Live TV keeps `field`; the `matchImportItems` list and catalogue `errors.blocks` stay.
  (3) User-helpful runtime values (names, limits, allowed values, counts) as ICU arguments, never internal ids or
  exception messages; admin-area texts may name server paths, user-facing texts never. (4) The addon id moves into a
  new extension `addonId`; the addon-prefixed code of `feed.input_invalid` into a new extension `addonCode`.
  (5) Binding and JSON type errors on form targets answer the localized `request.invalid` default without `errors`;
  `errors` covers semantic validation.
## Scope

1. Mechanism (D173): Core values `ProblemText(Key, Arguments)` and `ProblemField(Name, Text?, AddonCode?, Literal?)`;
   result types and `ApiProblem` attach them to the `ProblemDetails` instance outside its `Extensions` (a
   `ConditionalWeakTable`), so they never reach the wire; `LocalizedProblemDetails` formats `detail` in the request language from the site key, else the
   default text `problems.<code>`, else for `http.<status>` the generic `problems.http`; addon codes as today (D168).
   `title` unchanged. The language resolution never fails a problem: on any error or cancellation it falls back to
   `Accept-Language`, then `en`; middleware problems (rate limit, shutdown, admin network, IPTV key, media session) use
   `Accept-Language` only and never read the database.
2. A default text `problems.<code>` in `de` and `en` for every core code, the framework and middleware codes included.
3. A site key `problems.<code>.<variant>` wherever a site's current message says more than the default, with
   user-helpful arguments.
4. Field errors: every `submit` target of the built-in view documents (and the own-settings operations of VIEWS.md
   8.3) answers a semantic validation 400 with `errors: { "<field>": "<localized text>" }`, keyed by the JSON body path
   the form field `name` uses; all failing fields where the validator collects them, else the first. Library
   settings fields as `settings.<key as the client sent it>`; item settings as the `ItemPatch` property
   (`episodeOrdering`). Addon `SettingsProblem.Field` reaches `errors` with the addon's `problems.<code>` translation,
   else the addon's literal `Detail`. Live TV keeps `field`. Binding and type errors stay without `errors`.
5. Extension `addonId` wherever a problem `detail` carries an addon id today; extension `addonCode` for the
   addon-prefixed code of `feed.input_invalid`.
6. OpenAPI: `ProblemDetails` documents `code`, `errors` (object of strings), `addonId`, `addonCode`; the two other
   `errors` shapes get their own schemas on their operations (`registerCatalogue`: `errors.blocks`,
   `matchImportItems`: list of `{sourceItemId, code}`).
7. Guard tests: a committed inventory of every core code with its owner, a text test per owner area, key presence and
   usage, argument-name rule, a test-host check that no `detail` carries a GUID, an absolute path outside admin
   routes or an exception type name, and (last) a missing default text that throws outside production.
8. Docs: VIEWS.md 4.5 and 9.3, ARCHITECTURE section 7 "Errors", ADDONS.md 5.1, 5.4, 5.5, 6.2, 10, 11, OPEN_QUESTIONS
   D173, `src/CLAUDE.md` change types (new problem code), `src/Snugshelf.Server/CLAUDE.md` localization bullet,
   `tests/CLAUDE.md` inventory convention, roadmap tick.

## Out of scope

- New or changed problem codes, statuses or `title` texts (codes are a stable API; titles stay English).
- The current WebUI: it keeps translating by `code` (its 17 codes without a web key stay as they are); the WebUI
  rebuild (ROADMAP "Afterwards") is where it starts showing `detail`.
- Non-HTTP codes: admin notice codes, job error codes, counters, request failure reasons, YouTube link reasons,
  per-recipient result codes, addon-facing `service.*` exceptions (they are not problem responses).
- Addon problem texts (D168 path unchanged) and first-party addon packaging (other M8 tasks).
- Changing the `matchImportItems` `errors` list or catalogue `errors.blocks` shapes.
- Other M8 tasks and backlog items.

## Acceptance criteria

- [ ] `tests/Snugshelf.ArchitectureTests/ProblemCodes.inventory.txt` lists every core problem code once (code, owner
      task, defining file; 292 codes of the 2026-12-23 inventory plus any found during the work), a test proves every
      listed code is a string literal in a non-test Snugshelf assembly, and a test proves each has a `problems.<code>`
      text in `de` and `en` that differ and end with a full stop.
- [ ] Tests prove every `problems.*` key exists in both languages, formats with its arguments, and is used (site keys
      as complete string literals in the IL, default keys through an inventory code that is itself an IL literal);
      `ServerTextUsageTests` and `ServerTextCatalogueTests` pass with the new key families.
- [ ] Outside production a core (non-addon) code without a default text throws when its problem is written (host
      test); in production `detail` falls back to `problems.http` with the status, never to `title`.
- [ ] A problem whose language read throws or is cancelled still answers with an English (or `Accept-Language`)
      `detail` (host test); a burst of `request.rate_limited` 429 answers reads no database row for the language (host test).
- [ ] With `Accept: text/html` a problem with a site key carries no internal entry on the wire (host test).
- [ ] Framework and middleware problems carry a localized `detail`: routing 404, 405, 415, binding 400, authorization
      403, 401 without a token, 429 with `Retry-After`, admin network 403, each by a host test in German and English.
- [ ] Per area task: host tests show the German and the English `detail` of a site key with an argument and of a
      default text (request language by `User.Locale` and by `Accept-Language`).
- [ ] Every `submit` target (collections create and update, playlists create and rename, `createRequest`,
      `sendRecommendation`, `setItemState`, `saveOwnItemReview`, `createChannel`, `updateChannel`,
      `replaceChannelSchedule`, `lookupDeviceCode`, `approveDeviceCode`, `denyDeviceCode`, `updateOwnUser`,
      `setOwnHomeCarousel`, `setOwnLanguage`, `setOwnThemeLanguage`, `setOwnNotificationPrefs`, `setOwnHomeShelves`,
      `setOwnSidebarOrder`) answers an invalid field with 400 and `errors` naming that field (the expected key is written
      in the area task's test) with a localized text, each by a host test; Live TV answers still carry `field`.
- [ ] A library setting refused by an addon `SettingsProblem` with a field answers `errors["settings.<key>"]` with
      the addon's translation (host test with a fixture addon); a built-in validator's field answers
      `errors["settings.<Key>"]` with the `item.setting_invalid` default; an item setting answers
      `errors["episodeOrdering"]`.
- [ ] `server.internal_error` of an addon view, `addon.failed`, `addon.store_limit` and every other problem that
      carried an addon id carry `addonId` and (after T10) a localized `detail`; `feed.input_invalid` carries `addonCode`; the
      existing addon and feed host tests assert the extensions.
- [ ] No ICU argument name in any `problems.*` text ends in `Id`, `Ids`, `Exception` or `Message`; `Path` arguments
      appear only in admin-area keys (test); the test-host `detail` check is active for every integration test.
- [ ] German texts pass the existing banned-word and wording tests; no text or argument names a media manager or
      says "download".
- [ ] `docs/api/openapi.json` re-exported with the documented extensions and the two separate `errors` schemas;
      `npm run api:check` green; `oasdiff` reports no breaking change.
- [ ] The docs of scope item 8 describe the built state; the ROADMAP M8 task is ticked.
- [ ] `dotnet test --project tests/Snugshelf.IntegrationTests` (against the `docker-host` context) and a green
      `VERIFY_LEVEL=quick node .claude/verify.js` for exactly the merged plan tree.

## Post-merge checks

- After the developer's push: the origin/main pipeline is green (qualified CI runs the integration tests on both
  databases and E2E), watched with the ci-watch Monitor.
- On `:edge` (after `deploy:trigger`): one problem in German and English by `Accept-Language` (for example
  `GET /api/v1/items/<unknown>` -> 404 with a localized `detail`).

## Open questions

None.
