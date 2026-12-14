# Addons

> Status: 2026-12-14, binding for every M8 plan (decision D159, [OPEN_QUESTIONS.md](../OPEN_QUESTIONS.md)).
> Companion: [VIEWS.md](VIEWS.md) (the view description addons contribute to). Target design: the code follows it in
> the M8 plans "Addon contract and loader", "Addon installation and updates" and "Neutral core tables and first-party
> addons" (ROADMAP M8).

An **addon** is a .NET package that the server loads in-process and that contributes functions through one public
contract. First-party addons ship in the image and use only that contract; third-party addons are installed by the
operator or an admin. An addon never ships code to clients: its UI is described with the view catalogue
([VIEWS.md](VIEWS.md)), so a third-party library type works in every client without an app update as long as the
catalogue and the native engines cover it.

Terms: **addon** (the package and what it contributes), **module** (a src project of this repository), **extension
point** (a contract kind an addon can fill), **core** (everything that is not an addon). Older texts that say
"plugin" mean an addon.

## 1. Kinds and contributions

### 1.1 Extension points of M8

| Extension point | What the addon provides | Today (first-party) |
|---|---|---|
| Library type | type name, item kinds and hierarchy, path parser, identity impact, settings form and validation, content kind for media managers, playback engine per leaf kind, views of its items and libraries | movies, shows, clips (video), youtube |
| Metadata provider | match and refresh of items of given kinds, images, people, collections, age ratings | TMDB, NFO |
| Catalogue provider | titles outside the libraries: Discover lists, title details, trailers, person titles, catalogue ids for requests, watchlist wishes and recommendations | TMDB (plus the AniList season list) |
| Request backend | sends approved requests, reports state and holdings (D146, D148) | Sonarr/Radarr |
| Media manager | ownership of files by path, unmonitor, file deletion through the manager, a "monitored" rule condition, webhook (D12, D20, D145) | Sonarr/Radarr |
| Import source | `IWatchHistorySource` (D22, D40, D90, D91) and the self-import flow | Plex |
| Notification transport | delivery of notification box entries over another transport (mail, push) | none yet; the box itself is core |
| Feed source | external channels with entries users follow and watch through an embedded engine (D155 (i)) | YouTube |

Per addon, beside its extension points: views and sections (section 5), settings forms, translations, jobs and
timers, home hubs, notification kinds, D63 steps, purge, merge, user deletion and export handling of its data, client
event types, security audit kinds, CSP sources, endpoints, health and metrics (section 3).

### 1.2 Later extension points

Not part of M8, named so the contract leaves room: deletion actions beyond the media manager, rule conditions beyond
"monitored", external sources, subtitle providers, auth (OIDC), scrobbling, home blocks as a kind of their own, Live TV
sources, metadata export.

## 2. Contract

### 2.1 Abstractions assembly

- One assembly `Snugshelf.Addons.Abstractions`, versioned with semantic versioning independent of the server, license
  **AGPL-3.0** like the server. Third-party addons must be under an AGPL-3.0-compatible license (section 8).
- Entry point: one public class per addon implementing `IAddon` with
  `void Configure(IAddonBuilder builder)`; the builder registers contributions (section 3) and services into the
  addon's own service collection, which can resolve the host services the contract exposes.
- Exposed: the extension point interfaces, view and form building types (the document model of VIEWS.md), item and
  library read access through query interfaces (`IItemQuery`, `ILibraryQuery`, the viewer and `VisibleItemsFor`
  semantics), an item writer for library types (the scanner's `ParsedMediaPath` contract), the addon store (section
  6), secrets, `TimeProvider`, `IHttpClientFactory`, logging, `IJobScheduler`, `INotificationPublisher`, the problem
  helper with the addon's code prefix, the image result helper that applies the ETag rule.
- Never exposed: `SnugshelfDbContext` and any EF Core type, raw SQL, host internals (auth services, key material,
  session registry, the backup), other addons' services.
- Layout (D160): the namespace `Snugshelf.Addons.Abstractions.Views` holds the document model of VIEWS.md and is owned
  by the server views code; the rest of the assembly is the addon contract. The assembly carries its own version
  (1.0.0 at the start) and requests Microsoft.Extensions at the baseline 10.0.0 (section 4.2), checked by
  `Snugshelf.Addons.Abstractions.Tests`; an architecture test keeps EF Core, ASP.NET Core, the providers and every
  `Snugshelf.*` project out of it.
- **Compatibility:** an addon names the contract range it was built against (`>=1.3 <2`). The server provides one
  contract version; an addon outside the range is not loaded (section 4.2). Minor versions only add; a major version
  is a break and the server supports the previous major for at least 12 months (like the view format, VIEWS.md 7.1).

### 2.2 Neutral terms in core contracts

The core names no type, provider or source. The current exceptions are replaced in the refactor plan:

| Today | Target |
|---|---|
| `ItemKind` enum (`Movie`, `Show`, `Season`, `Episode`, `Clip`) | item kinds as strings registered by library types (`movie`, `show`, `season`, `episode`, `clip` by the video addon); the core knows only the roles **container** and **playable** a library type assigns per kind |
| `LibraryTypeNames` constants | names registered by library types |
| `ILibraryTypeHandler.ArrKind` and `arrKind` on library views | `ContentKind` (`movie`, `series`, or none) per library type; media managers declare which content kinds they serve |
| `ArrKind` in core entities | the media manager's own kind string in its service row (section 6.3) |
| `NotificationKinds.YouTubeVideo` | notification kinds registered by addons (`snugshelf.youtube:video`); core kinds stay (`recommendation`, `request-available`, `episode-on-shelf`, `episode-aired`) |
| TMDB ids as identity of Discover titles (`WatchlistWish`, `MediaRequest`, `Recommendation`, `ArrLibraryEntry`) | catalogue ids: provider id plus id (`tmdb`, `12345`) |
| `CollectionKind.Tmdb` | `CollectionKind.Provider` with the provider id |
| `Person.TmdbId`, `Person.DiscoverSeenAt` | `Person.ProviderId` plus `Person.ProviderKey`, `Person.CatalogueSeenAt` |
| `AddedAtSource.Arr`, `AddedAtSource.Nfo` | `AddedAtSource.Provider` plus the providing addon id |
| `CleanupAction.DeleteViaArr`, condition `inArrMonitored`, `ArrUnmonitorKind` | `DeleteViaManager` and condition `managerMonitored` from the media manager extension point; unmonitor kinds as the manager's action kind strings in `ExternalPendingAction`; the API keeps today's values for the *arr addon |
| `SecurityAuditKind.ArrWebhookSecretIssued` | the *arr addon's audit kind `snugshelf.arr:webhook-secret-issued` |
| lock key `arr-request:{kind}:{tmdbId}` | `request-send:{serviceId}:{catalogueId}` in the core request workflow |
| job kinds `youtube-feeds`, `anime-mapping` | addon job kinds `snugshelf.youtube:feeds`, `snugshelf.tmdb:anime-mapping` |
| `RequestBecameAvailable.TmdbId` | catalogue id |
| `IArrClient`, `ArrOwnershipResolver`, `ArrPaths`, `ArrLibraryRules` in `Snugshelf.Core` | move into the *arr addon behind the media manager and request backend interfaces of the contract |

`ItemKind` as strings is a model change of the `Items` table (both providers); the API keeps today's values, so
`/api/v1` answers do not change.

## 3. Host registries

An addon contributes to host registries only through the builder. Every contributed key is namespaced with the addon
id (`snugshelf.youtube:...`), so two addons cannot collide; a library type name, item kind, route prefix or root
navigation key that another enabled addon already registered refuses the later addon at load (first-party first, then
by addon id).

| Registry | Contribution | Rule and check |
|---|---|---|
| Jobs | job kinds and `IJobHandler` | kind `<addonId>:<name>`; long or deleting work is a job (D54) |
| Timers | timer with interval | short, repeatable work only (D54) |
| Locks | lock keys with a rank from the addon band (ranks 100..199, above every core lock) | `InProcessJobLock` accepts registered keys only; an addon may take core locks only through the contract's documented operations |
| Client events | event type plus a visibility rule | type `<addonId>:<name>`; a type without a rule refuses the addon; the visibility test table covers first-party types, the loader self-check calls every rule once |
| Domain events | subscriptions to core domain events (`ItemIdentityChanged`, `ItemPurged`, `LibraryDeleted`, user deleted) | read-only reactions, in their own transaction |
| Security audit kinds | kinds `<addonId>:<name>` | written through the contract's audit service only |
| Settings | addon settings with a form (section 5.4) and optional `SNUGSHELF__Addons__<addonId>__<name>` env overrides | listed in ARCHITECTURE section 9 for first-party addons; third-party settings are listed in the admin UI only |
| CSP sources | `frame-src`, `img-src`, `media-src`, `connect-src` hosts | applied only to the WebUI pages that show the addon's views |
| Export parts | rows of the addon store with user scope go into `GET /users/me/export` automatically; extra parts through `IUserExportPart` | the export lists each addon as its own part |
| User deletion | user-scoped store rows are deleted automatically; extra steps through `IUserDeletionStep` | the deletion table of ARCHITECTURE section 7 gets one row per first-party addon |
| Item purge and merge | item-scoped store rows follow the core rule (section 6.2); extra participants through `IItemPurgeParticipant`/`IItemMergeParticipant` working on the addon store and neutral tables | first-party participants keep their tests |
| D63 steps | housekeeping, restore follow-up and start-up steps | start-up steps only in the new slot `StartupSlots.Addons`, after the module slots 11 and 12 and before step 13 (setup); inside it by addon id, then step name |
| Home hubs | `IHomeHub` on `IItemQuery` | order values from the addon band 100..199 |
| Health and metrics | readiness contribution (never blocks the server's readiness, shows as degraded) and meters prefixed with the addon id | |

## 4. Package, manifest and loading

### 4.1 Package and manifest

A package is a zip file `<addonId>-<version>.snugaddon` with `addon.json`, the addon's assemblies and their private
dependencies, `translations/<lang>.json` and an optional `signature.json`.

```json
{
  "id": "org.example.audiobooks",
  "version": "1.4.0",
  "contract": ">=1.2 <2",
  "minServerVersion": "1.8.0",
  "entry": { "assembly": "Example.Audiobooks.dll", "type": "Example.Audiobooks.AudiobooksAddon" },
  "publisher": "Example",
  "license": "AGPL-3.0-or-later",
  "source": "https://example.org/audiobooks",
  "names": { "en": "Audiobooks", "de": "Hoerbuecher" },
  "descriptions": { "en": "Audiobook libraries with chapters and progress.", "de": "Hoerbuch-Bibliotheken mit Kapiteln und Fortschritt." },
  "contributes": { "libraryTypes": ["audiobooks"], "engines": ["audio-player"], "routes": ["audiobooks"] },
  "storeSchemaVersion": 3
}
```

- `id`: reverse-DNS, lowercase, at most 100 characters; `snugshelf.*` is reserved for first-party addons.
- `license`: an SPDX id from the AGPL-compatible list (section 8); others are refused.
- `source`: where the source of exactly this version is available (AGPL-3.0 section 13; shown on About).
- `contributes` is informative for the admin UI and the repository; what counts is what `Configure` registers. A
  registration outside `contributes` refuses the addon (no hidden contributions).
- `engines`: native engines the addon's views need; the admin UI shows which clients can use them.

### 4.2 Loading

- Addons load at server start, after migrations and before the start-up slots (ARCHITECTURE section 9 order). There
  is no loading or unloading at runtime: install, update, enable, disable and removal take effect at the next start
  (one instance per database, D26; the admin UI offers the restart where the operator allows it, otherwise it says so).
- Each addon gets its own `AssemblyLoadContext`. Shared with the host (resolved from the default context): the
  framework, `Snugshelf.Addons.Abstractions`, `Microsoft.Extensions.*` abstractions and `System.Text.Json`. Everything
  else resolves privately per addon, so two addons may carry different versions of a library. A spike (M8, before the
  loader) proves this with a conflicting package version.
- **Spike result (2026-12-14, `tools/spikes/m8-addon-load-context.md`): every claim above holds on .NET 10.** With a
  stand-in abstractions assembly, an `AssemblyLoadContext` per addon and an `AssemblyDependencyResolver` on the
  addon's main dll, one addon ran Newtonsoft.Json 12.0.0.0 and another its own 13.0.0.0 next to the host's 13.0.0.0;
  the contract types stayed the host's (one abstractions instance). An addon built against Microsoft.Extensions 9.0.0
  ran on the host's 10.0.0.0 with `IOptions<T>` and `JsonSerializerOptions` keeping their type identity. Two addons
  read items through a query interface implemented by the host with `VisibleItemsFor` on `SnugshelfDbContext`, and no
  EF or `Snugshelf.Data` type crossed the contract (transitive reference scan, public signature scan, load log; a
  leaky fixture was caught). Consequences for the loader plan:
  - The shared list is a fixed name list, measured: `Snugshelf.Addons.Abstractions`,
    `Microsoft.Extensions.DependencyInjection.Abstractions`, `Microsoft.Extensions.Options`,
    `Microsoft.Extensions.Primitives`, `Microsoft.Extensions.Logging.Abstractions` (listed, not exercised) and
    `System.Text.Json`, plus the framework. Options and Primitives are not named `*.Abstractions` but carry contract
    types (`IOptions<T>`, `StringValues`), so "`Microsoft.Extensions.*` abstractions" means this list.
  - Without its own context an addon silently gets the host's higher version of a private library (12.0.0.0 reference,
    13.0.0.0 loaded, no error), so the own context is mandatory for every addon, first-party included.
  - Shared assemblies unify upward (9.0 reference, 10.0 loaded); a newer reference than the host's fails (next item,
    measured for the abstractions assembly). So `Snugshelf.Addons.Abstractions` declares the lowest supported
    Microsoft.Extensions version, never the server's current one, so addons built against it run on newer servers.
  - An addon built against a newer shared assembly than the host carries fails when its types load
    (`ReflectionTypeLoadException` with a `FileNotFoundException` for the requested version), before `Configure`, and
    leaves the other addons intact, but the error names neither the addon nor the version gap in a readable way (the
    requested version is only inside the exception's file name). Measured for the abstractions
    assembly; for `Microsoft.Extensions.*` it is a conclusion from the same default-context rule. The loader plan
    decides whether a load check compares the addon's referenced shared versions (assembly metadata) with the host's
    and refuses with a readable reason.
  - Each addon loads its own copy of a private library even when the host has the same version (measured with
    Newtonsoft.Json; memory per addon).
  - The scan shape (transitive metadata references, public signatures, load log, with a leaky fixture as negative
    control) is the template for the architecture test of section 11.
- Load checks, in order: manifest valid, id unique, contract range, `minServerVersion`, license, signature state
  (section 7), store schema (section 6.2), `Configure` without exception, no collision (section 3). A failing check
  marks the addon `failed` with the reason in the core table `AddonState`, raises an admin notice and the server starts
  without it. A first-party addon that fails stops the start only when a core feature cannot run without it; none can
  (section 9.2).
- `AddonState` (core table, since the M8 wave 1 schema step, D160): addon id, installed version, pending version,
  enabled, status (`loaded`, `failed`, `disabled`, `missing`), reason, trusted publisher key, installed by, the schema
  version of the stored `AddonData` (`StoreSchemaVersion`, section 6.2), display data of the last loaded manifest
  (`names`, publisher, license, so a missing addon still shows its name), timestamps. Both providers, part of the
  backup.
- **Load source in M8 wave 1 (D160):** an addon with an `AddonState` row loads from `/config/addons/<id>/<version>/`
  (the extracted layout of section 7.3, `<version>` = `InstalledVersion`); a folder without a row is ignored and raises
  an admin notice. The signature state check is an interface the installation plan fills; until then a row counts as
  confirmed.

### 4.3 Enable, disable, remove

- Every addon, first-party included, can be disabled by an admin (decision 11). Disabled addons are not loaded; their
  data stays.
- What a disabled addon means for the core is fixed per extension point in section 9.2.
- **Remove** deletes the package at the next start and keeps its data (store rows and neutral table rows) marked as
  belonging to a missing addon; the admin deletes the data explicitly ("Delete data", a job, security audit entry).
  Reinstalling the same id finds its data again.

## 5. Views, forms and translations

### 5.1 View contributions

An addon contributes through `IViewContributor`:

- **Routes** under its own prefix (`addon/<addonId>/...`) for its own pages (for example the YouTube library page).
- **Sections** into core views at named **slots**: `home` (as a hub), `item/{id}` (`after-header`, `after-actions`,
  `after-children`, `end`), `library/{id}` (extra tab), `search` (result section of its kinds), `settings` (own tab),
  `notifications` (its kinds), `root` (navigation entries).
- Documents and sections are built with the contract's document model; the server resolves fallbacks, store policy
  and capabilities for addon content exactly as for core content (VIEWS.md 6.4), and validates every `call` and
  `submit` URL against the routes the server and the addon registered.

### 5.2 Library type views

A library type owns the views of its items and libraries: it answers `item/{id}` for items of its kinds and may add
or replace library tabs. The core provides the default views (detail header, children list, actions from the
playable role, the generic grid tab); a type replaces only what it needs. Clips, movies and shows of the video addon
use exactly this mechanism, so the core views carry no video terms.

### 5.3 Engines

An addon cannot add a native engine; it names the engine its leaf kinds play with (`video-player`, `audio-player`,
`page-reader`, `epub-reader`, `youtube-embed`). A client that lacks the engine gets the fallback of VIEWS.md 6.4; the
admin UI lists which engines an installed addon needs.

### 5.4 Settings forms

Library settings, item settings and addon settings are described as forms (VIEWS.md 4.5) and validated by the
addon's validator (the current `ISettingsValidator` pattern). Addon settings forms appear under
`admin/addons/<addonId>` and are served to admin-capable clients only; library settings forms appear in the library
editor of the same clients. Secret fields are write-only and stored through the contract's secret store (encrypted with
the server's keys like today's API keys of external services).

### 5.5 Translations

`translations/<lang>.json` holds the addon's texts by key; the server resolves them with the request language and
falls back to the addon's English text. Texts follow [sprache.md](../sprache.md); first-party addon texts are checked
by the same tests as core server texts. Addon problem codes carry the addon id as prefix.

## 6. Storage

### 6.1 Rule

Addons store data only in core structures (decision 9): items, versions, files, streams, `Item.ExtraJson`,
`Library.Settings`, the neutral tables of section 6.3 for their extension point, and the addon store. No addon ships
an EF model or a migration; the core's migrations (both providers) are the only schema changes.

### 6.2 Addon store

Core table `AddonData`: addon id, scope (`global`, `library`, `item`, `user`, `user-item`), scope ids, key (at most
200 characters), JSON value (at most 256 KiB), `UpdatedAt`, `Version`. Per addon at most `Addons:StoreLimitMiB`
(default 512) in total; a write over the limit fails with a problem the addon passes on.

- **Purge:** rows with an item scope of a purged item are deleted in the purge transaction; library scope rows with the
  library. The item and library references cascade as well (D160), so an addon store write racing a purge or merge
  never fails the job; a write for an item that is already gone fails for the addon.
- **Merge:** per key the addon declares `keep-target`, `keep-newer` or `custom` (its merge participant decides inside
  the merge transaction); default `keep-target`.
- **User deletion and export:** user-scoped rows are deleted with the user and exported in the addon's export part.
- **Schema versions:** `storeSchemaVersion` in the manifest. Stored data of a higher version than the installed addon
  refuses the addon at load (as an older image refuses a newer schema, D50); a lower version runs the addon's
  `IAddonStoreUpgrade` in one transaction before the start-up slots.
- **Backup and restore:** `AddonData`, `AddonState` and the neutral tables are in the database dump. The nightly backup
  also archives `/config/addons` (installed packages) like `/config/keys` and `/config/avatars`, and `db restore` swaps
  it the same way (D55 `pre-restore` included), so a restore brings back the addon set of its time. An addon present
  in the archive's state but missing as a package is marked `missing`; its restore follow-up steps run when it is
  installed again.

### 6.3 Neutral core tables (target of the refactor plan)

| Today | Target | Notes |
|---|---|---|
| `ArrInstance` | `ExternalService` (addon id, kind string, name, base URL, encrypted secret, settings JSON incl. path mappings and "remove entry after delete", webhook secret hash, version) | one table for request backends and media managers |
| `ArrRequestTarget` | `ExternalServiceTarget` (service, content kind, name, quality `standard`/`uhd`, default, settings JSON with profile, root folder, tags, anime fields, search on add, user tag) | quality instead of `Is4K` |
| `ArrLibraryEntry` | `ExternalHolding` (service, external entry key, content kind, catalogue ids, quality key, held seasons, `SyncedAt`) | D148 rules unchanged |
| `ArrUnmonitorPending` | `ExternalPendingAction` (service, action kind string, payload JSON, library, candidate, attempts, last error) | the deletion tables keep their FK semantics |
| `MediaRequest` *arr columns (`ArrInstanceId`, `ArrEntryId`, `QualityProfileId`, `RootFolderPath`, `Tags`) and `TmdbId`/`TvdbId` | `ServiceId`, `ExternalEntryKey`, `TargetSettings` JSON, catalogue ids | the request workflow stays core (section 9.1) |
| `YouTubeChannel` | `FeedSource` (addon id, external id, title, thumbnail, fetch state JSON, last fetched, failed runs) | fits podcasts later |
| `YouTubeFollow` | `FeedFollow` (user, library, feed source) | |
| `YouTubeVideo` | `FeedEntry` (feed source, external id, title, published, thumbnail, fetched, unavailable) | |
| `YouTubeVideoState` | `FeedEntryState` (user, entry, watched, position) | |
| `ImportSource`, `ImportSourceLibrary`, `ImportAccountMap`, `ImportSourceItem`, `ImportSourceItemKey`, `ImportRecord`, `ImportRun` | unchanged | already source-neutral: source keys are opaque text built by the source (D90, D91) |
| `WatchlistWish`, `Recommendation` (TMDB title ids) | catalogue ids | |
| `UserNotification` | unchanged, `Kind` from the registered kinds | |
| `ServerSettings.YouTubeOAuthClientId`, `YouTubeOAuthClientSecretEncrypted`, `YouTubeApiKeyEncrypted` | YouTube addon settings (global store, secrets) | |
| `ServerSettings.PlexClientIdentifier` | Plex addon global store | |
| `ServerSettings.TrailerEmbedEnabled`, `EpisodeAirCheckedThrough` | TMDB addon settings and global store | |
| `ServerSettings.ArrOwnershipCheckedAt` | *arr addon global store | |
| `User.CanRequest`, `CanRequest4K`, `CanRequestAdvanced`, `AutoApprove`, `AutoApprove4K`, quotas | unchanged (core request rights; "4K" reads as quality `uhd`) | |
| `Item` series status and match key from TMDB | neutral names (`SeriesStatus`, `MatchKey`) filled by the metadata provider | |
| `Person.TmdbId`, `Person.DiscoverSeenAt` | `ProviderId`/`ProviderKey`, `CatalogueSeenAt` | |
| `Collection.Kind = Tmdb`, `Collection.TmdbId` | `Provider` kind plus provider key | |
| `ItemKind` | registered kind strings (section 2.2) | |
| Library setting `Anime` | video addon library setting (already validated by it) | |

Every neutral table names the addon id that owns a row where more than one addon can fill it; rows of a disabled or
missing addon stay and are ignored by the core until it is back.

## 7. Installation and updates

### 7.1 From the volume

The operator puts a package into `/config/addons/packages/`. At the next start the server verifies it like a
download (section 7.3) and installs it. An unsigned package from the volume installs only when the admin confirmed it
in the admin UI once (the addon shows as `waiting for confirmation` until then).

### 7.2 From the WebUI

Admins install from a package URL or from a **repository** the admin added (server setting `Addons:Repositories`, a
list of `https` URLs; there is no built-in repository and no repository URL in the code). A repository is a static
`index.json`:

```json
{
  "name": "Example addons",
  "publisherKeys": [ { "id": "example-2026", "ed25519": "MCowBQYDK2VwAyEA..." } ],
  "addons": [
    { "id": "org.example.audiobooks", "version": "1.4.0", "contract": ">=1.2 <2", "minServerVersion": "1.8.0",
      "url": "https://example.org/addons/org.example.audiobooks-1.4.0.snugaddon",
      "sha256": "9f2c...", "size": 1840211, "signatureKey": "example-2026" }
  ]
}
```

- The admin trusts publisher keys explicitly (shown with their fingerprint); a repository's keys are offered for
  trust when it is added, never trusted silently.
- **Updates:** the job `addon-update-check` runs daily while a repository is configured and raises an admin notice for
  newer compatible versions; the admin applies an update in the WebUI, it is staged and takes effect at the next start.
  No update installs without the admin.

### 7.3 Verification and atomic install

1. Download only over `https`, at most `Addons:MaxPackageMiB` (default 100), from the request policy `admin`
   (`Admin:AllowedNetworks` applies); loopback and link-local targets are refused, private addresses only for a
   repository or URL the admin entered explicitly (SSRF rule).
2. SHA-256 must match the repository entry (or the hash the admin entered for a URL install).
3. Signature: `signature.json` holds an Ed25519 signature over the package hash and the manifest by a key the admin
   trusts. Unsigned or untrusted-key packages need the explicit admin confirmation of 7.1.
4. Extraction into a staging folder with a path check for every entry (no absolute paths, no `..`, no links), total
   size limit, then the manifest checks of 4.2.
5. Atomic switch: the staged folder is renamed to `/config/addons/<id>/<version>/` and `AddonState.PendingVersion` is
   set in one step; the next start loads it. The previous version stays until that start succeeded with the new one
   (rollback when it fails). An interrupted download or extraction leaves only a staging folder, removed by the next
   start.

## 8. Trust, security and license

- An addon runs with the server's full rights inside its process. Only admins install, update, enable or disable
  addons; the WebUI says so before every install of a third-party addon and shows publisher, license, source,
  signature state and contributions.
- Security audit kinds: `AddonInstalled`, `AddonUpdated`, `AddonEnabled`, `AddonDisabled`, `AddonRemoved`,
  `AddonDataDeleted`, `AddonPublisherTrusted`.
- **License:** the server and the abstractions are AGPL-3.0; addons must be under an AGPL-3.0-compatible license:
  `AGPL-3.0-only`, `AGPL-3.0-or-later`, `GPL-3.0-only`, `GPL-3.0-or-later`, `LGPL-3.0-*`, `LGPL-2.1-or-later`,
  `MIT`, `Apache-2.0`, `BSD-2-Clause`, `BSD-3-Clause`, `MPL-2.0`, `ISC`, `Zlib`. The manifest's `source` is shown on
  About next to the server's source offer.
- **Product promise (D16):** Snugshelf checks integrity, signature, license and contract of an addon and isolates
  failures at load; it does not review or sandbox third-party code. An operator who installs one trusts its publisher.
- **Failures at runtime:** an exception of an addon inside a core transaction (purge, merge, user deletion, library
  deletion) rolls the core operation back; the problem names the addon, an admin notice says which addon failed, and
  the admin can disable it to let the operation run. Outside transactions an addon failure ends only the addon's job,
  request or event handling.
- CSP sources of an addon apply only to its own WebUI pages; the security headers of the API are unchanged.

## 9. First-party addons and the core

### 9.1 The cut

| Addon | Contributes | From today's module |
|---|---|---|
| `snugshelf.video` | library types movies, shows, clips; kinds `movie`, `show`, `season`, `episode`, `clip`; their views; anime setting | `Snugshelf.LibraryTypes.Video` |
| `snugshelf.youtube` | library type `youtube`, feed source, `youtube-embed` engine use, subscription import, notification kind | `YouTubeHandler`, `Snugshelf.Integrations/YouTube` |
| `snugshelf.tmdb` | metadata provider and catalogue provider (Discover lists, title details, trailers, person titles, TMDB collections, the AniList current season list with its mapping job) | `Snugshelf.Metadata` (TMDB, Discover, anime) |
| `snugshelf.nfo` | metadata provider from NFO files | `Snugshelf.Metadata` (NFO) |
| `snugshelf.arr` | request backend and media manager for Sonarr and Radarr (ownership, unmonitor, deletion, `inArrMonitored`, webhook, path mappings, library sync) | `Snugshelf.Integrations` (*arr), *arr parts of `Snugshelf.Cleanup` |
| `snugshelf.plex` | import source and self-import | `Snugshelf.Import/Plex` |

**Core:** users, auth, devices, libraries and folders, items, versions, files, streams, scanning (calls the library
type), image cache, items API, hard deletion and merge, age ratings, playback and transcoding, sessions, Live TV,
deletion rules engine with direct deletion and trash, jobs and timers, collections (manual, smart), playlists,
watchlist, history, request workflow (rights, quotas, approval, states), reviews, recommendations and the report and
block functions, the notification box, home and views, backup and restore, the addon loader. `Snugshelf.Metadata`
keeps the items API, hard deletion and age rating as core; its TMDB, NFO, Discover and anime parts move into addons.

### 9.2 While an addon is disabled or missing

| Feature | Behaviour |
|---|---|
| Libraries of a disabled library type | stay, are not scanned or refreshed, are hidden from non-admins; admins see them marked "addon disabled"; items, history and states stay |
| Deletion rules on such libraries | armed rules go to DryRun with an admin notice (pattern of D145 (4)) |
| Deletion through a media manager (`DeleteViaArr`) | armed rules that need the manager go to DryRun with notice `cleanup.rule.manager_unavailable`; never a fallback to direct deletion (D12); the rule condition "monitored" counts as unknown, so rules with it do not match |
| Requests without a request backend | creating is refused with 409 `feature.unavailable`; open requests stay and show their last state |
| Discover, requests, recommendations of Discover titles, person titles, TMDB collections without a catalogue provider | off: their views and navigation entries are absent, their operations answer 409 `feature.unavailable`; stored wishes, requests and recommendations stay |
| Metadata without any provider | items keep their metadata; refresh and match report "no provider" |
| Live TV fillers | Live TV asks the capability "filler-capable kinds"; without the video addon no kind is filler-capable: channels run without fillers and an admin notice names them |
| Import without its source | archived sources stay archived; runs are refused; matched events stay (D44) |
| Feed source (YouTube) | follows, entries and states stay; feeds are not fetched; the library is hidden as above |

## 10. Endpoints

- First-party addons keep their current `/api/v1` paths (for example `/youtube/...`, `/integrations/arr/...`,
  `/import/sources`, `/discover`, `/requests`), registered from the addon; they stay in `docs/api/openapi.json` and
  under `openapi:breaking`, so moving code into an addon changes no client.
- New endpoints of any addon live under `/api/v1/addons/<addonId>/...`. Policies come from the host's set (`api`,
  `admin`, `interactive`) and rate limits from the host's named limiters; an addon cannot define new policies.
- Problem codes are prefixed with the addon id; error texts are server-localized (VIEWS.md 9.3).
- Third-party endpoints are not in the committed `openapi.json`; the server serves the OpenAPI of each loaded
  third-party addon at `GET /api/v1/addons/<addonId>/openapi.json` (admin), and the addon's semantic version is its
  compatibility promise.
- A `GET` that returns signed image URLs must answer through the contract's image result helper (ETag rule of D157
  (6)); first-party endpoints are covered by the existing table test.

## 11. Required tests (for the M8 plans)

- Loader: contract range, server version, license, signature states, store schema higher and lower, `Configure`
  exception, collision of type name, route and key: each refuses exactly that addon and the server starts.
- Load context: two addons with conflicting versions of the same library both work (spike, then a test).
- Disabled addon: every row of 9.2 as a host-level test with the first-party addon disabled.
- Store: purge, merge per policy, user deletion and export of every scope; limit; upgrade step; restore with a missing
  addon.
- Install: hash mismatch, bad signature, untrusted key, zip slip entry, oversize, interrupted extraction, rollback after
  a failing start.
- Transactions: an addon participant that throws rolls the purge back and names the addon.
- First-party addons: the existing test suites keep passing through the contract only (architecture test: no
  first-party addon project references `Snugshelf.Data` or `SnugshelfDbContext`).
