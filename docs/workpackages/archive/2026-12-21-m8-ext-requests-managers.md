# M8 wave 2: addon extension points, request backends and media managers (contract 1.5.0)

Implementation plan: [2026-12-21-m8-ext-requests-managers](../plans/2026-12-21-m8-ext-requests-managers.md)

## Goal

Request backends and media managers become extension points of the addon contract (contract 1.5.0, ADDONS.md 1.1,
2.1, 3, 6.3, 9.2), so a third-party addon can take approved requests, report their state and the titles it already
holds, and own, delete and unmonitor library files without server changes. Sonarr and Radarr become the built-in
implementation of both points, reached through the same host adapters as addon services, and every core consumer
(request workflow, request and holdings sync, Discover states, deletion rules, scanner date added) goes through the
contract only. The *arr types leave `Snugshelf.Core`, so the later first-party plan `snugshelf.arr` only moves code
into a package. Third of four serial extension point plans (D168 (1)).

Decisions (session of 2026-12-21; decisions 1 to 4, 13 to 16 with the developer, the rest derived from ADDONS.md,
D145 to D148, D167, the pattern of D169 and the plan review of 2026-12-21; recorded as D170 unless a parallel plan took
that number first):

1. **Service management stays per addon (developer).** An addon creates, tests and deletes its own `ExternalService`
   rows and their `ExternalServiceTarget` rows through a host service of the contract (`IAddonServices`): rows of the
   calling addon only (every member, also the events of decision 9, ignores service ids of other addons), settings
   and target settings as JSON the addon's point implementation validates, the secret through the existing Data
   Protection purpose, the webhook secret issued and verified by the host (256 bits, SHA-256, constant time, throttled
   like today). The host computes the ownership impact of an update itself (base URL changed, or the media manager's
   `IsOwnershipChange` on the settings) and runs the `IExternalServiceChangeParticipant`s inside the change transaction.
   `ExternalServiceChange` carries the service's points (decision 14) and the content kinds of its registered points
   instead of one content kind: the Cleanup participant moves armed manager-dependent rules of libraries of any listed
   kind to DryRun (`cleanup.rule.arr_changed`, D145 (4)) only for a media-manager service; the holdings participant
   drops holdings (D148 (3)) only for a request-backend service. One protocol implementation (`ExternalServiceChanges`
   in `Data/Integrations`) serves `AddonServices` and the *arr `ArrInstanceService`. The built-in *arr keeps
   `/integrations/arr/...` and its WebUI; third-party addons manage their services through their own endpoints until
   the settings forms (wave 3). No generic core CRUD.
2. ***arr types leave Core (developer).** Into `Snugshelf.Integrations/Arr` (namespace `Snugshelf.Integrations.Arr`):
   `IArrClient` with `ArrCallResult`, `ArrCallStatus`, `ArrCallCodes`, `ArrEntryKind`, `ArrEntryRef`,
   `ArrMonitorState`, `ArrFile`, `ArrEpisodeInfo`, `ArrEntryIds`, `ArrEntry`; `IArrOwnership`, `IArrOwnershipSnapshot`,
   `ArrOwnership`, `ArrOwnershipStatus`, `ArrOwnershipQuery`, `ArrOwnershipInstanceInfo`, `ArrInstanceState`,
   `ArrLibraryCoverage`, `ArrOwnershipResolver` with its records; `ArrKinds`, `ArrKeys`; `ArrSettings.cs` (`ArrKind`,
   `ArrMinimumAvailability`, `ArrSeriesType`, `ArrUnmonitorKind`, `ArrActionKinds`, `ArrSettingsJson`,
   `ArrServiceSettings`, `ArrTargetSettings`, `ArrRequestOverrides`, `ArrUnmonitorIds`); `IArrDateAdded`;
   `ArrInstanceCodes`; `ArrLibraryRules.cs` (`ArrSeasonState`, `ArrTargetProfile`, `ArrHeldRules`,
   `ArrLibraryQuality`); `IArrRequestSender`, `RequestSendInput`; `TransitionalArr` (as `ArrAddon`). Stay in Core:
   `HeldTitle` (neutral, decision 3), `RequestDownload`, `RequestSendResult`, `IRequestSync`, the holdings sync trigger
   (renamed `IHoldingsSync`), and `ArrOption` (an API DTO of `RequestTargetOptions`; its OpenAPI component name is frozen
   until the first-party plan, an explicit exception of the architecture test). The generic path helpers `ArrPaths`
   stay in Core as `LocalPaths`; `IPathMapper` and `PathMapping` stay in Core (Import uses them). An architecture test
   (`ManagerLiterals`, with a negative control) forbids the *arr types, `ArrAddon`, the namespace
   `Snugshelf.Integrations.Arr` and the literals `"sonarr"`, `"radarr"`, `"snugshelf.arr"` outside
   `Snugshelf.Integrations/Arr/**`, `Snugshelf.Integrations/IntegrationsModule.cs`, `Snugshelf.Server/Api/ArrEndpoints.cs`
   and the `arrKind` mapping in `Snugshelf.Server/Libraries/LibraryService.cs`; `ArrOption` is allowed in
   `Core/Requests` and its readers. The date added provider id comes from the reporting manager's addon id instead of
   `TransitionalAddedAtProviders.Arr` (`AddedAtRules`); `TransitionalAddedAtProviders.Nfo` stays until the
   `snugshelf.nfo` plan.
3. **Opaque string keys with a data migration (developer).** Entry and file keys are opaque strings in the contract:
   `^[A-Za-z0-9._~:-]{1,200}$` (decision 6 checks it). `CleanupDeletedFile` becomes (`MediaFileId`, `Path`, `Size`,
   `FileKey`, `ServiceId`, `EntryKey`) with JSON names `fileKey`, `serviceId`, `entryKey`; `CleanupPlannedFile`,
   `HeldTitle(Is4K, ServiceId, EntryKey, Seasons)`, `RequestDownload(ServiceId, EntryKey, Progress, Eta)` and
   `RequestSendResult(Success, ServiceId, EntryKey, ...)` and `OpenRequest` follow. Migration `ManagerEntryKeys` (both providers)
   rewrites every `FilesDeleted` element that carries an old name: Postgres with `regexp_replace` on the text of the
   compact patterns with the `'g'` flag (`"arrFileId":<n>` -> `"fileKey":"<n>"`, `"arrFileId":null` -> `"fileKey":null`, `"instanceId":` ->
   `"serviceId":`, `"arrEntryId":<n>|null` likewise, each pattern with optional whitespace after the colon for rows
   written through `jsonb` by `ArrRequestTargets`), restricted to rows matching an old name, so key order is kept and
   the text never grows (each rename is at least as short as the quotes it adds); SQLite with `json_each` and
   `json_group_array ... ORDER BY key` (minified, never longer; element order kept, the key order inside an element may
   change on SQLite, values are compared parsed). An element without `instanceId` stays without `serviceId`. At runtime `CleanupFiles.Read` treats an element that still carries `arrFileId`, `instanceId` or
   `arrEntryId` (case-insensitive, Web JSON defaults) as legacy and the step fails with `cleanup.arr_mismatch` (never
   silent null keys); `CleanupFileRemovals` refuses to rewrite a row with a legacy element. `Down` restores the
   old names and numbers and refuses before any change (Postgres `RAISE EXCEPTION`, SQLite check constraint guard as in
   `NeutralCoreTables`) when a `fileKey` or `entryKey` is not canonical decimal in `int` range
   (`^(0|[1-9][0-9]{0,9})$` and at most 2147483647), a `serviceId` names a service whose `AddonId` is not
   `snugshelf.arr`, a row's restored text would exceed `MaxFilesDeletedLength` (`serviceId` -> `instanceId` adds one
   character per element), or a `MediaRequest` failure code is longer than 64 characters. The same migration carries the model changes of decision 14 and decision 6 (`MediaRequest`
   failure code widened). A step that would push `FilesDeleted` over `CleanupCandidate.MaxFilesDeletedLength` fails
   before the write with `cleanup.arr_mismatch` and a message naming the limit. After going live only reversible by a
   restore.
4. **Opaque target settings and overrides, API unchanged (developer).** `ExternalServiceTarget.Settings` and
   `MediaRequest.TargetSettings` are JSON the backend validates. The request API keeps its fields
   (`qualityProfileId`, `rootFolderPath`, `tags`, `targetId`, the options of `GET /requests/options` with `ArrOption`):
   the core packs the advanced fields into a JSON object and asks the service's backend to validate and normalize it;
   a backend without advanced options answers 400 `media_request.advanced_unsupported` for a request that sets one, and
   the options answer empty lists. Third-party backends send, report state, holdings and queue without advanced options.
5. **Two extension points on one service table.** `AddRequestBackend<T>(kind)` and `AddMediaManager<T>(kind)` register
   a service kind (`^[a-z0-9][a-z0-9-]{0,31}$`) of the addon, listed in `contributes.requestBackends` and
   `contributes.mediaManagers`; a service row belongs to its points by (`ExternalService.AddonId`, `Kind`) and its
   stored `Points` (decision 14). One kind may register both points (the built-in *arr registers `sonarr` and `radarr`
   for both). Each point declares the content kinds it serves (contract terms `movie`, `series`; the host maps
   `DiscoverKind.Show` to `series`); a request backend also declares per content kind the catalogue providers whose ids
   it accepts, the alternate providers it can look up by and the alternate providers it requires (the built-in: Radarr
   `tmdb` for `movie`; Sonarr `tmdb` with required alternate `tvdb` for `series`, so `media_request.no_tvdb` becomes the
   generic "required alternate id missing" answer with today's code for `tvdb`). A declared catalogue provider need not
   be registered at load (it may come from another addon); titles of an absent provider are not offered anyway.
   Refused at load: an invalid kind, a kind registered twice in one point by the addon, a missing manifest entry, no
   content kind, an unknown content kind, an invalid catalogue provider id, a catalogue support for a content kind not served or twice for one, a served
   content kind without catalogue support, a required alternate provider not among the alternates, an audit detail
   name outside `^[A-Za-z][A-Za-z0-9]{0,31}$`, an action kind outside
   `^[a-z0-9][a-z0-9-]{0,31}$` or declared twice, a missing `en` label (`requestBackends.<kind>`,
   `mediaManagers.<kind>`). Kinds are not global names: two addons may register the same kind string.
6. **Built-ins on the contract.** `Snugshelf.Integrations` and `Snugshelf.Cleanup` reference
   `Snugshelf.Addons.Abstractions` (Layering updated with the contract); the built-in `ArrRequestBackend` and
   `ArrMediaManager` implement the contract interfaces over today's code; one host registry per point turns every
   contract service, built-in or addon, into the core view, built-ins first, then addons by addon id and registration
   order. Names, codes, timer names (`arr-library-sync`, `request-sync`), audit kinds, stored values and API values stay
   (`deleteViaArr`, `inArrMonitored`, `arrKind`, `arr.*`, `media_request.arr_*`, `cleanup.rule.arr_changed`,
   `cleanup.unmonitor_pending`, `ArrWebhookSecretIssued`, the webhook path `/hooks/arr/{instanceId}`); the first-party
   plan renames. Only C# class names change (`HoldingsSync`, `DeleteViaManagerAction`). Addon calls run in a fresh scope
   through `AddonFailureGuard`: 15 s for an ownership snapshot load, `ResolveAsync`, `GetMonitoredAsync`, the coverage
   and a holdings list, 10 s for a send, a file list, a delete, a pending action, an entry removal and a webhook, 5 s
   otherwise; `IsMonitored` is guarded synchronously. Returned values are checked: keys per decision 3, quality keys the
   same rule, action kinds declared, payloads and normalized JSON within their column limits (`ExternalPendingAction`
   payload 20000, `ExternalService.Settings` 16000, `MediaRequest.TargetSettings` 8000). A failure, timeout or invalid
   value counts as the service not answering (`Unknown` for ownership and monitored, `cleanup.arr_unavailable` for
   steps, a kept holding set for the sync, the send's failure path with code `addon.handler_failed`) and raises
   `addon.handler_failed` once per addon and hour; built-ins run unwrapped (their HTTP timeouts apply) and never raise
   it. A backend's failure code matches `^[a-z0-9][a-z0-9_.-]{0,63}$` and its message fits the column; otherwise the
   send counts as `addon.handler_failed`. It is stored as `<addonId>.<code>`; `MediaRequest` failure code is widened to
   200 characters in `ManagerEntryKeys`.
7. **Request backend contract.** Send (idempotent: look up first, never add twice; the context carries request id,
   content kind, catalogue id with alternate ids, seasons with aired episodes, quality, the service record, target
   settings, overrides, the anime hint, user name and id for the optional user tag; the result is success with entry
   key, or a failure code and message), entry states of open requests per requested seasons (gone, incomplete, complete; the core checks local presence only for complete, REQUESTS.md), the download queue of given
   entry keys (progress, ETA), the holdings list (entry key, content kind, catalogue ids, quality key, held seasons;
   the D148 (2) held rules stay inside the *arr backend), the holding quality on read (D148 (4): standard or uhd from
   quality key, the service's targets and the overrides of sent and available uhd requests on it; a pure member, no
   I/O), target settings and override validation, optional advanced options, optional `IsActive(services)` (default:
   at least one service of the kind with a target; decision 15), optional `HandleWebhookAsync` (decision 9). The request
   workflow, rights, quotas, duplicate and presence checks, locks (D167 (2)), states, events and notices stay core
   (ADDONS.md 9.1); `RequestTitleIds.Of` (the catalogue id of a stored request) stays core workflow logic, only its
   *arr helpers (`TmdbKey`, `TvdbOf`, `HoldingIdsOf`) move into the *arr backend. Holdings are matched by (provider,
   key) of the title's catalogue id and the alternate ids the service's backend declares for that content kind,
   ordered by entry key ordinal.
8. **Media manager contract.** Library coverage per content kind for given library folders (covered, with the
   covering services, complete), an ownership snapshot per content kind (complete, service states,
   `ResolveAsync(localPath, externalIds)` -> `Owned(service, entryKey, fileKey)`, `None`, `Ambiguous`, `Unknown` with the
   D145 (2) rules inside the manager, `IsMonitored(service, entryKey)` and monitored states of season and episode
   refs), the files of an entry for a scope (file key, local path, size, season) with the pending action that matches
   the scope, delete one file, run a pending action (action kinds declared by the manager with an audit detail name,
   payload JSON of its own), remove an entry after delete when the service's settings ask for it, `IsOwnershipChange`
   (default: parsed JSON inequality), optional date added by path, optional `HandleWebhookAsync` (decision 9).
   Deletion stays file level after the path and size comparison in the core action (D20), never a fallback to direct
   deletion (D12).
9. **Webhooks and triggers through the host (developer).** The host serves `POST /api/v1/hooks/addon/{serviceId}`
   (`addonServiceWebhook`, rate limit `hooks`): HTTP Basic with any user name and the service's webhook secret as
   password, checked and throttled exactly like `/hooks/arr/{id}` (`IFailedAttemptThrottle` per IP, 429
   `auth.too_many_attempts` when throttled; unknown service, a service without webhook secret, a service of an
   unavailable addon and a wrong secret answer the same 401 `service.webhook_unauthorized`); only then the body is read
   (at most 1 MiB, otherwise 413 `service.webhook_payload_too_large`) and handed as raw bytes with its content type to
   `HandleWebhookAsync` of the row's media manager, then of its request backend (each point the row has and whose implementation sets the member; none -> 204
   without effect); an addon failure answers 204 and raises `addon.handler_failed` (the sender would not repeat).
   A media manager reports changed local folders of its own service through `IMediaManagerEvents.FoldersChanged`:
   the host maps them to libraries of the service's content kinds, ignores folders outside them and debounces partial
   scans (today's rules: 30 s quiet, at most 5 min, inner folders merge into outer ones, flush at shutdown) in a generic
   `ManagerScanDebouncer`. A request backend triggers the request sync and the holdings sync through
   `IRequestBackendEvents` (`QueueChanged`, `HoldingsChanged`, today's burst rules: 15 s quiet, at most 1 min). Both
   event services are created per addon id by a host factory (`IServiceEventsFactory.For(addonId)`): addons get theirs
   bound to their id, the built-in *arr code asks the factory with `snugshelf.arr`. The built-in webhook receiver keeps
   its route, auth, payload parsing and codes and calls these events.
10. **Availability (ADDONS.md 9.2).** A request backend service counts while its row has the point, its addon is listed
    by `IAddonAvailability` for `requestBackends` (built-ins always), its kind is registered at this start and the
    backend's `IsActive` holds. A media manager service the same with `mediaManagers`. Rows of a disabled or missing
    addon stay. **Requests:** without any active request backend `createRequest` answers 409 `feature.unavailable` and
    titles carry `requestable: false`; with backends but none serving the title's catalogue provider and content kind,
    `requestable: false` and 409 `media_request.no_target`; `RequestRightsView.HasDefaultTarget`/`HasDefault4KTarget` count
    only targets of active backends serving the kind; approve, retry and resend of a request whose service (the stored
    `ServiceId` once sent, before that the explicit target's service, or the default target resolved among active
    backends) is not active answer 409 `feature.unavailable` and change nothing; this is checked after the D169 (5) rule
    that approve and retry continue from stored request data without a catalogue provider; open requests keep their
    last state, the request and holdings syncs skip inactive services, and their holdings are ignored on read.
    **Deletion:** ownership across managers is one composite per content kind (`ManagerOwnership` in `Snugshelf.Cleanup`,
    used by the action and the matcher): `Complete` when every available manager's snapshot is complete and no
    media-manager row without an available manager exists; a path owned by exactly one service is `Owned`, by two or
    more `Ambiguous`; otherwise any `Unknown`, any failed manager or any unavailable manager row gives `Unknown`; else
    `None`. A row with the media-manager point whose manager is not available counts as a service that does not
    answer for every content kind (conservative: it also halts *arr deletion of the other content kind, recorded in
    D170): every ownership snapshot is `Complete = false` while such a row exists, a resolution
    without an exact owned match by an available service is `Unknown`, `managerMonitored` counts as unknown (rules with
    it do not match); start step `cleanup-manager-unavailable` (slot 12, every start, sorts after
    `cleanup-arr-ownership` and before `cleanup-runs`) puts every armed rule whose action is `DeleteViaManager` or whose
    conditions use `managerMonitored` into DryRun with reason and notice `cleanup.rule.manager_unavailable` (scope = rule
    id) when such a row exists or one of its libraries has a content kind no available media manager serves; the rule
    stays in DryRun when the addon is back (D145 (4)); arming answers `cleanup.rule.manager_unavailable` in that case,
    also for a rule whose action is not `DeleteViaManager` but whose conditions use `managerMonitored`; an
    `Executing` candidate whose service is not available fails its step with `cleanup.arr_unavailable` (retryable, then
    today's retry policy and D110 path); pending actions of an unavailable service are skipped without counting an
    attempt; date added skips unavailable managers.
11. **Keys of pending actions and audit.** `ExternalPendingAction.ActionKind` is the manager's action kind string
    (the *arr values stay `unmonitor-movie` and so on) and `Payload` its own JSON; the core dispatches by the service's
    manager and refuses an action kind the manager does not declare (`cleanup.arr_mismatch`). Audit `Detail.kind` comes
    from the manager's detail name (the *arr values `Movie`, `Episode`, `Season`, `Series` stay).
12. **`TransitionalArr` goes, `TransitionalCatalogue` shrinks.** `TransitionalArr` becomes `ArrAddon` inside the *arr
    code; `CatalogueTitleCheck` moves to `Core/Catalogue/Providers`; `RequestableTitles` reads the request backend
    registry; the *arr helpers of `RequestTitleIds` and the holding catalogue id rows move into the *arr backend;
    `TransitionalCatalogue` keeps `TmdbProviderId`, `TvdbProviderId`, `IsTmdb` and `Tmdb(key)` only for the Plex and
    watchlist import code until the 1.6.0 plan (architecture test: no use outside `Snugshelf.Import` and
    `Snugshelf.Integrations/Arr`).
13. **Core stays contract-free (developer, pattern of D169):** Core holds info registries only
    (`IRequestBackendRegistry`, `IMediaManagerRegistry` with `IsFrozen`, `All` as `ServicePointInfo(addonId, kind,
    points, contentKinds, builtIn)`, `Available(snapshot)`), `IServiceSnapshots`, `IHeldTitles` (implemented in
    `Snugshelf.Integrations/Requests`), `IManagerDateAdded` (implemented in the host) and neutral records. The access to
    the guarded contract instances lives in the consuming modules and is implemented in the host:
    `IMediaManagers.For(addonId, kind)` in `Snugshelf.Cleanup`, `IRequestBackends.For(addonId, kind)` in
    `Snugshelf.Integrations`; the built-in interfaces `IBuiltInRequestBackend`/`IBuiltInMediaManager` (contract interface
    plus `AddonId` and `Kind`) live in `Snugshelf.Integrations/Registries`. Cleanup and Integrations use the contract
    records directly, no second record set. The registries freeze with the library types after start step 8a.
14. **Points stored on the row (developer).** New column `ExternalService.Points` (comma-separated subset of
    `request-backend`, `media-manager`, at most 64 characters, not null) in `ManagerEntryKeys`: existing rows (all
    `snugshelf.arr`) get both; `IAddonServices.CreateAsync` sets the points the calling addon registered for the kind at
    this start; the *arr service sets both. The core identifies a manager row of a missing addon by it (decision 10).
    At every start (step 8a, after the freeze) the points of rows of available addons are reconciled to the kinds the
    addon registers at this start (a kind no longer registered gets no points and stops blocking). Rows of a disabled or
    removed addon keep their stored points and keep blocking manager-dependent rules (D12) until the addon is enabled
    again or its data is deleted through "Delete data" (ADDONS.md 4.3, plan "Addon installation and updates", whose
    roadmap task this plan amends to include `ExternalService` rows).
15. **The built-in request backend is active only with a service (developer).** The *arr backend's `IsActive` holds
    while at least one `sonarr`/`radarr` service with a target of the content kind exists. A server without *arr
    services and without addon backends answers `requestable: false` and 409 `feature.unavailable` on `createRequest`
    (today 409 `media_request.no_target`); the golden catalogue views follow.
16. **Fixtures.** `Fixtures.Full` gets the request backend `bookshop` (serves `bookdb` titles of `Fixtures.Library`) and
    the media manager `vault`; disabling `Fixtures.Full` removes both points and keeps the `bookdb` catalogue, so the
    expected codes come from the backend rows, not from an absent catalogue.

## Starting point

- Contract 1.4.0 (D169) on `main` (85d78259): library types, views, notification kinds, metadata and catalogue
  providers on the contract; registries frozen after start step 8a; `IAddonAvailability`, `AddonFailureGuard`,
  `AddonProviderCalls`, `IBuiltInProviderIds`, `ContractProviderSnapshots` as the pattern; `Layering.cs` allows the
  abstractions only for `LibraryTypes.Video` and `Metadata`.
- Neutral core tables (D167): `ExternalService`, `ExternalServiceTarget`, `ExternalHolding` with
  `ExternalHoldingCatalogueId`, `ExternalPendingAction`; `MediaRequest.ServiceId`, `ExternalEntryKey`,
  `TargetSettings`; content kinds instead of *arr kinds; request locks `request-send`/`request-title`.
- *arr code: `Snugshelf.Integrations/Arr` (14 files), `Sync` (8), `Requests` (3); core *arr types in
  `Snugshelf.Core/Integrations` (7 files), `Requests/ArrLibraryRules.cs`, the *arr parts of `RequestContracts.cs`,
  `Entities/ExternalService.cs` (`TransitionalArr`), `Items/AddedAtRules.cs` (`TransitionalAddedAtProviders.Arr`),
  `Catalogue/TransitionalCatalogue.cs`, `Paths/ArrPaths.cs`. Core consumers: `Cleanup/Actions/DeleteViaArr/**`,
  `Cleanup/Actions/CleanupActionContracts.cs`, `Cleanup/Rules/{CleanupMatcher,CleanupEvaluator,ArrDependentRules}`,
  `Cleanup/Runs/{ArrOwnershipUpgradeStep,CleanupStepLoop}`, `Data/Requests/ArrLibraryQueries.cs`,
  `Data/Cleanup/CleanupFileRemovals.cs`, `Scanning/LibraryScanner.cs` (`IArrDateAdded`),
  `Metadata/Discover/{DiscoverService,DiscoverStates,LocalTitles}`, `Server/Libraries/LibraryService.cs` (`arrKind`),
  `Server/Views/Routes/Browse/DiscoverViewRoutes.cs` (`RequestableTitles`). `RequestableTitles.IsRequestable` is
  `TransitionalCatalogue.IsTmdb`; `RequestService` refuses a show without tvdb id with `media_request.no_tvdb`.
- The WebUI already hides the request action for `requestable` other than true and for 409 `feature.unavailable`
  (D169 (5)); the *arr admin screens use `/integrations/arr`.

## Scope

1. Contract 1.5.0 (decisions 1, 5, 7, 8, 9): request backend, media manager, `IAddonServices`,
   `IMediaManagerEvents`, `IRequestBackendEvents`, records, builder methods, manifest keys, `ContractInfo` and assembly
   version 1.5.0, documented defaults; contract tests and `BaselineTests` 1.5.0; Layering for Integrations and Cleanup.
2. Host: loader validation and refusals (decision 5), registries with availability snapshots and guarded addon calls
   (decision 6), the `IAddonServices` implementation with the shared change protocol, the webhook route, the generic
   scan debouncer and the sync triggers (decision 9), `GET /addons` listing the new contributes keys.
3. Migration `ManagerEntryKeys` with the string keys, `ExternalService.Points` and the widened failure code (decisions
   3, 6, 14).
4. Built-in `ArrMediaManager` and `ArrRequestBackend` over today's *arr code (decision 6); the *arr types move out of
   Core (decision 2), `ArrPaths` becomes `LocalPaths`.
5. Core consumers through the contract: deletion action, matcher, evaluator, participants, upgrade step, pending
   action processor; request create, approve, retry, resend, cancel, options, views, rights; request sync and holdings
   sync; Discover held and downloading states; scanner date added with the provider id (decisions 7 to 13).
6. The 9.2 rows of request backends and media managers (decisions 10, 15) with host tests.
7. Fixture addon `Fixtures.Full` with `bookshop` and `vault` (decision 16) and service endpoints through
   `IAddonServices`.
8. Docs: ADDONS.md (1.1, 2.1 "As built" 1.5.0, 2.2, 3, 6.3, 9.1, 9.2, 10, 11), VIEWS.md (route row of the title
   view), REQUESTS.md (create flow, library sync, 9.2 behaviour), DELETION_RULES.md, DATA_MODEL.md (`FilesDeleted` keys,
   `Points`, failure code, added-at provider, direct reader list), DATABASE.md (migration), ARCHITECTURE.md (*arr
   section), D170 in OPEN_QUESTIONS.md, TESTPLAN section for 1.5.0, the CLAUDE.md files of the touched units.

## Out of scope

- Import and feed sources, user-scoped addon secrets (contract 1.6.0); `TransitionalCatalogue` uses of the import code.
- The first-party addon plans (`snugshelf.arr` package, renaming `deleteViaArr`, `inArrMonitored`, `arr.*`, the audit
  kind, the timer names, the webhook path, moving `ServerSettings.ArrOwnershipCheckedAt` into the addon store), addon
  installation and updates, addon settings forms (a generic service admin UI), the notification transport,
  server-localized problem details for core codes.
- A WebUI change beyond the texts of the two new codes: the API is unchanged and the WebUI already handles
  `requestable` and `feature.unavailable`.
- Backlog items (requestable on DiscoverEntry cards, AniList source text, item detail rating texts, About page notice).
- Deletion actions beyond the media manager, rule conditions beyond "monitored" (ADDONS.md 1.2), a notice for a
  manager whose snapshots stay incomplete.

## Acceptance criteria

- [x] Contract 1.5.0: `ContractInfo.Version` and the assembly version are 1.5.0; `BaselineTests` and the contract tests
      cover the kind rule, the key rule, content kinds, catalogue support with required alternates, the documented
      defaults and a 1.4 addon without the new points (test).
- [x] Loader: every refusal of decision 5 refuses exactly that addon and names kind and point; two addons with the same
      kind string load side by side (test).
- [x] `IAddonServices`: an addon reads and writes only its own service and target rows and cannot address another
      addon's service through any member or event; `Points` is set from the registration; a base URL change of a
      media-manager service moves armed manager rules to DryRun with `cleanup.rule.arr_changed`, the same change of a
      request-backend-only service moves none and drops its holdings; the webhook secret is issued once in plain text,
      stored as SHA-256 and verified in constant time with throttling (test).
- [x] Webhook route: a correct secret hands the raw payload to the addon's handler and a `vault` folder change enqueues
      one debounced partial scan; unknown service, missing secret, unavailable addon and wrong secret answer the same 401
      `service.webhook_unauthorized`; a throttled caller gets 429 `auth.too_many_attempts`; a body over 1 MiB 413
      `service.webhook_payload_too_large`; a throwing handler answers 204 and raises `addon.handler_failed` (test).
- [x] No core consumer uses an *arr type: `ManagerLiterals` with a negative control is green; the *arr types of
      decision 2 are gone from `Snugshelf.Core`; `ArrPaths` is `LocalPaths`; `TransitionalArr` no longer exists;
      `TransitionalCatalogue` is used only in `Snugshelf.Import` and `Snugshelf.Integrations/Arr` (architecture test).
- [x] Migration `ManagerEntryKeys` on both providers: elements rewritten with element order kept (and key order on
      Postgres, also for a row in `jsonb` spacing), an element without `instanceId` stays without `serviceId`, existing services get both points,
      the failure code takes 200 characters; `Down` restores the old form and refuses, with nothing changed, a
      non-numeric `entryKey`, a non-numeric `fileKey`, `"007"`, a value above `int` range, a `serviceId` of a non-*arr
      service, a failure code over 64 characters and a row that would exceed the length limit (test per provider); a legacy-named element read at runtime fails the step with
      `cleanup.arr_mismatch` (test).
- [x] The existing *arr suites stay green through the contract: `IntegrationTests` `Arr`, `Cleanup` (with `ArrDelete`),
      `Requests`, `Metadata/DiscoverTests`, `Scanning`, `Views/Routes/Browse/DiscoverViewTests`, `Integrations.Tests`,
      `Cleanup.Tests` (test run); expectations changed on purpose are listed in D170 with their method names.
- [x] Fixture request backend `bookshop`: a `bookdb` title is `requestable: true`, a request is created, approved and
      sent through it with the entry key stored, its queue progress and holdings appear on the title and in the create
      flow (held -> 409 `media_request.duplicate`), advanced fields answer 400 `media_request.advanced_unsupported`, a
      send failure marks the request `Failed` with `<addonId>.shop_down` (test).
- [x] Fixture media manager `vault`: a `DeleteViaManager` rule on a covered movie library deletes the owned file through
      the manager after the path and size comparison, records `serviceId`/`entryKey`/`fileKey`, runs the pending action
      with audit detail `Entry` and removes nothing directly; `managerMonitored` matches by the manager's flags; date
      added comes from the manager with `AddedAtProvider` = the fixture's addon id (test).
- [x] A throwing, slow or invalid-value addon backend or manager counts as not answering (`Unknown`,
      `cleanup.arr_unavailable`, holdings kept, send failed with `addon.handler_failed`), raising `addon.handler_failed`
      for the addon only; built-ins never raise it (test).
- [x] 9.2 rows with `Fixtures.Full` disabled, each a host test: without *arr services `createRequest` of a `bookdb` and
      a `tmdb` title answers 409 `feature.unavailable` and both carry `requestable: false`; with an *arr service and a
      target of the title's content kind, a `bookdb` title answers 409 `media_request.no_target`; approve and retry of a `bookshop` request 409
      `feature.unavailable` with the row unchanged; open requests keep their state and the syncs skip the service; with
      a `vault` row present the start step puts the armed manager rules into DryRun with notice
      `cleanup.rule.manager_unavailable`, they stay there after re-enabling; arming is refused; an `Executing` candidate
      fails with `cleanup.arr_unavailable`; `managerMonitored` counts as unknown and a `vault`-owned file is never
      resolved `None`; pending actions of `vault` are skipped without an attempt; the points of an available addon's row
      whose kind is no longer registered are cleared at start (test).
- [x] `/api/v1` unchanged apart from the new webhook route: the breaking report against `85d78259` finds nothing; the
      new codes `media_request.advanced_unsupported` and `cleanup.rule.manager_unavailable` have de and en texts
      (`backend-contract.test.ts`); the webhook codes are listed in the API docs only (external callers see them);
      `GET /addons` lists `requestBackends` and `mediaManagers` (test).
- [x] Docs of scope 8 updated, D170 recorded, TESTPLAN section added, roadmap task ticked, the installation roadmap
      task names `ExternalService` rows under "Delete data".

## Post-merge checks

- The origin/main pipeline after the developer's push is green, including both Postgres integration jobs.

## Open questions

None.
