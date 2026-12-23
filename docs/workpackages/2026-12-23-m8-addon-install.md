# Addon installation and updates (M8)

Implementation plan: [2026-12-23-m8-addon-install](../plans/2026-12-23-m8-addon-install.md)

## Goal

Admins and operators can install, update, confirm, remove and purge third-party addons safely: packages come from
`/config/addons/packages`, a package URL or an admin-added repository, are verified by SHA-256, Ed25519 publisher
signatures against admin-trusted keys, a zip path check and size limits, are switched in atomically and take effect at
the next start with a rollback to the previous version when the new one fails. A daily update check raises notices,
`/config/addons` is part of backup and restore, and "Delete data" purges a removed addon's rows through a job with a
security audit entry. The WebUI gets the addon admin page that does not exist yet. This is the install path the four
first-party addon plans depend on (ROADMAP M8 waves, decided 2026-12-17) and the M8 exit criterion "Install refuses a
hash mismatch, a bad or untrusted signature, a zip slip entry and an oversize package, and an interrupted install never
loads (test)".

## Starting point

- Binding spec: `docs/features/ADDONS.md` sections 4.1 to 4.3, 6.2 (backup and restore), 7, 8, 10, 11 (D159).
- Built (D160, D161 to D171): `AddonState` (id, `InstalledVersion`, `PendingVersion` unused so far, `Enabled`, status
  `loaded`/`failed`/`disabled`/`missing`, `Reason`, `TrustedPublisherKey` unused so far, `InstalledByUserId`, store
  schema, `RestorePending`, display data), `AddonData`, the loader (start step 8a, `Addons/Loading/AddonLoader`) that
  loads `/config/addons/<id>/<InstalledVersion>/` and skips `packages` and `.`-folders, the stub
  `IAddonSignatureCheck` (`ConfirmedSignatureCheck`: every row counts as confirmed), `GET /addons`,
  `PUT /addons/{id}/enabled`, `GET /addons/{id}/openapi.json`, `POST /admin/restart`.
- Security audit kinds `AddonEnabled`, `AddonDisabled` exist; `AddonInstalled`, `AddonUpdated`, `AddonRemoved`,
  `AddonDataDeleted`, `AddonPublisherTrusted` (ADDONS.md 8) do not.
- No WebUI page lists addons at all; the restart endpoint has no WebUI button.
- Backup archives the dump, `keys/` and `avatars/` (`Backup/BackupArchive`, `DirectorySwap` on restore), not
  `/config/addons`.
- SSRF rules for foreign downloads exist in `Snugshelf.Metadata/Http/SafeDownloader` (`AddressPolicy`: loopback,
  link-local, cloud metadata, multicast blocked; address check in `ConnectCallback`).
- .NET 10 has no Ed25519 in `System.Security.Cryptography`.
- D173: every core problem code needs its inventory line and de/en texts; the test host's `ProblemDetailCheck` fails a
  test whose problem answers a core code without text.

## Scope

Decisions of the developer (2026-12-23, two rounds, session file) and plan determinations; all of them become decision
D174 in `docs/OPEN_QUESTIONS.md` and the "as built" text of ADDONS.md 4.2, 4.3, 6.2, 7 and 8.

1. **Ed25519:** new dependency `BouncyCastle.Cryptography` (2.7.x, MIT-style license; T2 checks the nuspec license
   expression against `tools/licenses/allowed.json` and adds an override in `tools/licenses/nuget-overrides.json` only
   if the expression is not plain `MIT`), used only to verify signatures, referenced by `Snugshelf.Server` only.
2. **Signature format:** `signature.json` at the package root is `{ "key": "<fingerprint>", "signature": "<base64>" }`.
   The signed text (UTF-8, `\n` line ends) is `snugshelf-addon-v1`, then `manifest <sha256 hex of addon.json bytes>`,
   then one line `<sha256 hex> <path>` per file entry except the root `signature.json` (a nested `x/signature.json`
   counts), paths with `/`, ordinal order. The **content digest** is the SHA-256 of that text; it is stored per
   version and re-checked at every load. A key **fingerprint** is the lowercase SHA-256 hex of the key's
   SubjectPublicKeyInfo DER; a repository's `publisherKeys[].ed25519` is that DER in base64, `publisherKeys[].id` and
   an entry's `signatureKey` are only labels inside the index. A golden digest of a fixed two-file package is written
   into ADDONS.md 7.3 and a test.
3. **Trust states:** `signed` (a signature that verifies with a trusted key), `unsigned` (no `signature.json`, or a
   `key` that is not trusted: not verified, shown as "signed by an unknown key <fingerprint>"). A malformed
   `signature.json` or a signature that fails with a trusted key refuses the package (`addon.signature_invalid`); it
   can never be confirmed. `unsigned` installs only with an explicit admin confirmation: in the install commit
   (`confirmUnsigned`) or, for a volume package, afterwards (status `awaiting-confirmation`). A key that loses trust
   refuses its addons at the next start with a reason naming the fingerprint; such an addon becomes
   `awaiting-confirmation` and can be confirmed as unsigned (the confirmation clears `TrustedPublisherKey`, the audit
   names the old fingerprint) or the key trusted again.
4. **Storage:** new core tables `AddonRepository` (https URL unique, name from the index, last check time and error,
   created by) and `AddonPublisherKey` (only trusted keys: fingerprint unique, public key, name, trusted at and by),
   both providers, in the database dump, managed in the WebUI; the `Addons:Repositories` setting of ADDONS.md 7.2 and
   ARCHITECTURE is dropped. New `AddonState` columns: `ContentDigest`, `UnsignedConfirmed`, `PendingContentDigest`,
   `PendingPublisherKey`, `PendingUnsignedConfirmed`, `PendingAttempts`, `RemovePending`, `Contributes` (the
   `contributes` object of the last installed or loaded manifest, at most 16000 characters, so a missing addon's
   library types stay known), `UpdateVersion`, `UpdateRepositoryId` (SET NULL), `UpdateCheckedAt`;
   `TrustedPublisherKey` holds the installed version's key fingerprint. New statuses `installed` (loads at the next
   start) and `awaiting-confirmation`; the status column widens (today 10 characters). `UnsignedConfirmed` has **no
   model default** (EF bool sentinel rule): the migration's `AddColumn` sets `true` for existing rows only (they
   counted as confirmed, D160), new rows get the value from code; the next load computes the digest of a row with
   `ContentDigest` null.
5. **Install = inspect, then commit** (API-first, ADDONS.md 8 shows the package before every install):
   - **Inspect** (`POST /addons/install/inspect`, `{ url, sha256 }` or `{ repositoryId, addonId, version }`, or a
     volume package at start): download (item 6), package file at most `Addons:MaxPackageMiB` (default 100, 1 to
     2048), SHA-256 against the expected hash (the repository entry's or the admin's; none for a volume package),
     extraction into `/config/addons/.staging/<token>/` refusing absolute paths, `..` segments, backslashes, drive
     letters, link entries (zip external attributes), duplicate names (case-insensitive), more than 10000 entries and
     an extracted total above 4 x `Addons:MaxPackageMiB` (counted while streaming), a missing `addon.json`; the
     manifest checks of 4.1, the compatibility checks of 4.2 (contract range, `minServerVersion`, license) as
     `addon.incompatible` with the failed check, `snugshelf.*` refused (`addon.id_reserved`) until the first-party
     plan lifts this in the installer and in `AddonManifestParser`, a `contributes` longer than 16000 characters
     refused; signature state (item 3); the version rule (below). Answer: `{ token, addonId, version, names,
     descriptions, publisher, license, source, contributes, trust, keyFingerprint, installedVersion, pendingVersion,
     expiresAt }`. A staged inspection expires after 30 minutes and at every start.
   - **Commit** (`POST /addons/install`, `{ token, confirmUnsigned, password }`): re-checks the staged folder's
     content digest and the version rule, then the **atomic switch**: rename the staged folder to
     `/config/addons/<id>/<version>/` and write the row in one transaction (a failed write moves the folder back to
     staging). An unknown or expired token answers 404 `addon.inspection_not_found`.
   - **Version rule:** no row = new install (row `installed`, enabled, `UnsignedConfirmed` from the commit). A row
     whose installed folder is missing (status `missing` after remove or restore) = the package becomes the installed
     version directly (any version; the loader's store schema check still refuses an addon older than its stored
     data), the row keeps its data and `RestorePending`. A row with status `failed` whose folder exists accepts the
     same version as a repair (folder replaced, digest recomputed). Otherwise the version must be newer than the
     installed version by semantic version precedence and becomes `PendingVersion` with its pending columns (a second
     pending version replaces the first; its folder goes at the next start); a downgrade or the same version answers
     409 `addon.version_not_newer`. A row with `RemovePending` answers 409 `addon.remove_pending`.
   - Audit `AddonInstalled` (new or reinstalled) or `AddonUpdated` (pending version) with version, source and trust.
6. **Downloads:** only `https` (also after redirects, at most 5), timeout 5 minutes, size limit of item 5 while
   streaming, the system proxy is used; the connected address is checked in `ConnectCallback` with `AddressPolicy`
   (loopback, link-local, metadata, multicast always refused). Private addresses: allowed for a URL the admin
   entered (URL install, repository index); a package URL listed in a repository index only when its host equals the
   index host, otherwise public addresses only. Repository indexes: at most 1 MiB, 30 s, schema of ADDONS.md 7.2
   validated, fetched live (no cache). Host tests replace the address check and the HTTP handler (system boundary);
   there is no test-only setting.
7. **Concurrency:** every state-changing addon operation (commit, confirm, remove, undo removal, enable and disable,
   the delete data job) takes the new core lock `addon-install:{addonId}` (rank 15: after `backup` 10, before `scan:`
   20; ARCHITECTURE lock catalog row) without waiting (taken = 409 `addon.busy`, a stale row `Version` too). The
   commit, the only operation that changes files and rows together, first takes the core lock `backup` without
   waiting (taken = 409 `server.busy`): the backup job holds `backup` for its whole run, so dump and folder copy never
   see a half-done switch. `backup` is exclusive, so two commits overlapping within milliseconds can refuse each other
   with `server.busy`; accepted (retry). The other operations change only rows, and the dump is transactional. Inspect
   takes no lock (its download may take minutes; the commit re-checks everything).
8. **Start (start step 8a, before loading):** remove `/config/addons/.staging/*`; apply `RemovePending` (delete
   `/config/addons/<id>/`, status `missing`, reason "removed", data kept); remove version folders of a row that are
   neither installed nor pending (left by a promotion or a crash); a version folder of an id without row stays and
   keeps raising `addon.folder_without_state` (existing rule); then every `*.snugaddon` in
   `/config/addons/packages/` runs inspect and commit (no hash, no password, user null): installed or staged = file
   deleted; refused = file kept with notice `addon.package_refused` (scope = file name, cleared when the file is
   gone); unsigned = committed with `UnsignedConfirmed` false (new id: status `awaiting-confirmation`; installed id:
   pending version awaiting) with notice `addon.awaiting_confirmation`, file kept until the confirmation (a file whose
   content digest already waits is not processed again); then the loader. `addon.package_refused` clears when the
   file is gone, `addon.awaiting_confirmation` on the confirmation, `addon.update_failed` on the next successful load
   of that addon. Placing a file in `packages/` is the operator's consent to install it: a signed volume package by
   a trusted key installs without an inspection screen (ADDONS.md 8 as built says so).
9. **Signature check at load** (real `IAddonSignatureCheck`): recompute the content digest of the folder (new,
   removed and changed files all count) and compare with the stored one ("The files changed since the install.");
   `signed` needs its key still trusted; `unsigned` needs `UnsignedConfirmed`, otherwise status
   `awaiting-confirmation` without `addon.load_failed`. The addon folder is read-only for addons (ADDONS.md 2.1 and
   6.1 say so as built).
10. **Pending version and rollback:** an unconfirmed pending version is skipped (the installed version loads, notice
    `addon.awaiting_confirmation` names the pending version); a pending version whose folder is missing (for example
    after a restore) is discarded with `addon.update_failed`; a pending version of a disabled addon stays pending,
    is not counted by `restartPending` and is handled at the first start after the addon is enabled again.
    Otherwise the loader loads `PendingVersion` first and sets `PendingAttempts` to 1. A load failure before the store
    upgrade committed discards the pending folder and values, loads the installed version in the same start and
    raises `addon.update_failed` (scope = addon id, with the reason). A failure after the store upgrade committed
    (restore follow-up step) keeps the new version as installed with status `failed` (the old version would refuse
    the higher store schema). After a successful load the promotion (pending values become the installed ones,
    `PendingAttempts` 0) commits once the host started (`IHostedLifecycleService.StartedAsync`: every start step done
    and the port open; a failed write is logged and the next start treats the version like an early-ending start). A start that ends earlier for any reason counts as a failed attempt: the next start finds `PendingAttempts`
    1 and discards that pending version, loading the previous one with `addon.update_failed` ("The new version did not
    complete the start."), unless the pending version's store upgrade already committed (the stored store schema is
    higher than the installed manifest's `storeSchemaVersion`): then the pending values are promoted and the new version loads normally, because the old one
    cannot run any more. This is the rollback of ADDONS.md 7.3 (5).
11. **Update check:** job `addon-update-check` (`RunExclusive`, a second request returns the queued job) and a daily
    timer (05:00 `Server:TimeZone`) while at least one repository exists, plus `POST /addons/update-check`. Per row
    with an installed folder, without `RemovePending` and not `snugshelf.*`, the newest repository entry with a
    version higher than the pending version (or the installed one), a matching contract range and
    `minServerVersion` sets `UpdateVersion` and `UpdateRepositoryId` and raises `addon.update_available` (Info, scope
    = addon id); none clears both and the notice; removing a repository clears the columns and notices pointing to
    it. An unreachable or invalid repository records `LastError` and raises `addon.repository_unreachable` (Warning,
    scope = repository id). `POST /addons/{id}/update` runs inspect for `UpdateVersion` and answers the inspection;
    the admin commits it like any install. Nothing installs without the admin.
12. **Remove:** `DELETE /addons/{id}` sets `RemovePending` (clears a pending version, audit `AddonRemoved`), effect at
    the next start; `DELETE /addons/{id}/removal` undoes it before the restart.
13. **Delete data** (`POST /addons/{id}/delete-data` with password -> job `addon-delete-data`, target type `Addon`,
    target id = `AddonState.Id`, one job per target): only for a row with status `missing` and no folder; 409
    `addon.data_in_use` (counts in the text) while libraries of the addon's library types exist (types from
    `Contributes` that no loaded addon or built-in registers at this start; a row without `Contributes`: every library
    whose type is not registered at this start, and the problem names the types) or non-archived import sources of
    type `<addonId>:*` exist. The endpoint runs these checks and probes `addon-install:{id}` (`addon.busy`) before it
    enqueues. The job holds only `addon-install:{id}` (item 7; it changes no files; taken = the job fails with
    `addon.busy`, retryable) and checks again.
    **Step 1, services:** each of the addon's `ExternalService` rows is deleted through
    `ExternalServiceChanges.CommitAsync` (change kind deleted, points from the stored `Points`, every content kind),
    one service per call in its own transaction as the protocol defines; its participants take `cleanup-run`, move
    armed manager-dependent deletion rules to DryRun (reason `ArrChanged`, D145) and refuse while an `Executing`
    `DeleteViaManager` candidate names the service; the job's `apply` callback (inside that transaction) deletes the
    service's `ExternalPendingAction` rows (RESTRICT), the service row and marks its requests. A refusal or a `Locked`
    outcome (a deletion run holds `cleanup-run`) fails the job with `addon.data_in_use` (site key `deletion_running`,
    retryable) and the remaining rows stay; the job is resumable (a rerun continues with what is left). Targets,
    holdings and their catalogue ids cascade. `Sent` requests whose `ServiceId` named a deleted service become
    `Failed` with `FailureCode` `addon.data_deleted` in the same transaction, so they no longer count as open and the
    user can request the title again (event `request-changed` after the commit, as for every request state change); approve and retry refuse them
    (409 `addon.data_deleted`, checked first), resend leaves them unchanged and the request sync does not touch
    `Failed` rows; finished requests stay unchanged; not yet sent requests
    only lose their target (`TargetId` null by FK) and use the default target like after any target deletion.
    **Step 2, the rest in one transaction:** `FeedFollow` then `FeedSource` rows (entries cascade), `FeedEntryState`
    with `SourceKind` = id, `UserNotification` rows of kinds `<addonId>:*`, the `off` entries `<addonId>:*` in
    `User.NotificationPrefs` (per user with a `Version` retry, event `notification-prefs` after the commit),
    `ItemTheme` rows of sources `<addonId>:*`, admin notices scoped to the addon id or with codes `<addonId>.*`,
    queued jobs of kinds `<addonId>:*` set to `Cancelled`, every `AddonData` row (secrets included), the `AddonState`
    row. Kept: archived import sources with their history (D44), security audit rows, provider ids in library
    settings and item external ids. Audit `AddonDataDeleted` with the counts and `complete` (also written when a run
    fails after step 1 deleted something, then `complete: false`), `Job.Result` counters per table (services,
    requests marked, jobs cancelled included). A later install of the id starts fresh.
14. **Backup and restore:** the archive manifest gains `addons: true` and entries `addons/<id>/<version>/<path>`
    (nested paths, checked like extraction) for every version folder except `packages/` and `.`-folders, streamed;
    the install commit refuses while the backup holds its lock (item 7). `db restore` with `addons: true` swaps the folder like the avatars (an archive of a
    state without addons restores an empty folder) and moves the current `packages/` into the restored tree; an
    archive without the flag (written before this plan) keeps the current folder. `FormatVersion` stays 1. The backup
    before the migration (start step 7, still the old schema) leaves `addons/` and the flag out while the database is
    before migration `AddonInstallation`, so the previous image can restore it for a rollback; every later archive
    needs this image or newer (D50, newer schema), and DEPLOYMENT says so. An addon of
    the restored state without its folder becomes `missing`; its restore follow-up steps run when it is installed
    again (item 5, existing loader rule). Backup size: up to 4 x `Addons:MaxPackageMiB` per installed version.
15. **Admin API** (policy `admin`, all under `/api/v1/addons`): `GET` extended with `trust`, `keyFingerprint`,
    `pendingVersion`, `pendingTrust`, `removePending`, `update` (`{ version, repositoryId }`), the new statuses and
    `restartPending` that also counts installs, pending versions and removals; `POST install/inspect`,
    `POST install`, `POST {id}/update`, `POST {id}/confirm`, `DELETE {id}`, `DELETE {id}/removal`,
    `POST {id}/delete-data`, `POST update-check`, `GET`/`POST repositories`, `DELETE repositories/{id}`,
    `GET repositories/{id}/addons` (live index entries with compatibility, installed version and key trust),
    `GET`/`POST keys`, `DELETE keys/{fingerprint}`. **Password:** install commit, confirm, trust key and delete data
    take `password` (update is an inspect and needs it at the commit); checked through the shared
    `AdminConfirmation.ConfirmAsync` of `POST /admin/restart` (400 missing with the new site key
    `problems.request.invalid.addon_password_required`, 401 `auth.token_revoked`, 403 `auth.invalid_credentials`
    throttled, 429 `auth.too_many_attempts`), rate limit `auth`. Large URL installs run inside one request: DEPLOYMENT
    tells operators behind a reverse proxy to raise its timeout for `/api/v1/addons/install/inspect`. Problem codes `addon.*` with de/en
    texts (reasons of `addon.package_invalid` and `addon.incompatible` as site text keys per reason, never English
    free text in a German `detail`) and inventory lines; OpenAPI and `schema.gen.ts` regenerated. Security audit kinds
    `AddonInstalled`, `AddonUpdated`, `AddonRemoved`, `AddonDataDeleted`, `AddonPublisherTrusted`,
    `AddonPublisherUntrusted`, `AddonRepositoryAdded`, `AddonRepositoryRemoved`, `AddonUnsignedConfirmed`.
16. **WebUI admin page** `/admin/addons` (area `addons`, nav group admin): list with status, version, publisher,
    license, source, trust, contributions, reason, pending version and update; enable and disable; restart (password,
    when allowed); install from a URL (with hash) or from a repository's entries: the inspection with the full-rights
    warning (ADDONS.md 8), publisher, license, source, trust and contributions comes before the commit, unsigned needs
    the explicit checkbox; confirm an awaiting addon; apply an update (inspect, then commit); remove and undo; delete
    data (type the addon id, password); repositories and trusted keys with fingerprints (a new repository offers each
    key for trust, never silently; removing a key warns about the addons it signs). Problem and notice texts as
    `errors.addon.*` in `locales/<lang>/addons.json` (the three existing addon notices included) through a new
    `addons` section of the web contract; texts in de and en per `docs/sprache.md`; the matching screen in the design
    canvas.

## Out of scope

- First-party packages, their CI build and signing, the built-in trusted key for `snugshelf.*`, lifting the
  `snugshelf.*` refusal in the installer and in `AddonManifestParser`, and the signing tool for publishers: plan
  "First-party addons `snugshelf.video` and `snugshelf.youtube`".
- Deleting import sources (they are archived only, D44); archived sources of a removed addon stay with their history.
- Loading or unloading at runtime (ADDONS.md 4.2 stays: everything takes effect at the next start).
- Addon settings forms (wave 3 plan), changes to D173 problem texts, WebUI changes outside the addon admin page and its
  navigation entry.
- A built-in repository or any repository URL in the code.
- The D173 TESTPLAN section (roadmap backlog, 2026-12-23).

## Acceptance criteria

- [ ] Migration `AddonInstallation` (both providers) adds `AddonRepository`, `AddonPublisherKey` and the `AddonState`
      columns of scope item 4; `tools/check-migrations.sh` green; an existing row reads `UnsignedConfirmed` true and a
      new row inserted through EF with `false` reads back `false`; `awaiting-confirmation` round trips (tests on both
      providers).
- [ ] Inspection refuses, each with its code and its reason key, leaving nothing below `/config/addons` except a staging
      folder removed at the next start: a hash mismatch, an invalid signature, an absolute path, a `..` entry, a link
      entry, a duplicate name, an oversize package file, an oversize extracted total, a manifest failing 4.1, an
      incompatible contract, a `snugshelf.*` id, a downgrade, a pending removal (tests).
- [ ] Inspect then commit: the inspection answers publisher, license, source, trust and contributions before anything
      is installed; an unsigned package commits only with `confirmUnsigned`; an expired token answers
      `addon.inspection_not_found`; a commit without or with a wrong password answers 400 and 403 (tests).
- [ ] A signed package by a trusted key installs and loads at the next start with `TrustedPublisherKey` = its
      fingerprint; one changed or added file after the install refuses it at load with the "files changed" reason;
      after its key is untrusted it becomes `awaiting-confirmation` at the next start (tests).
- [ ] An interrupted install (stop between extraction and switch through a test seam) never loads and its staging
      folder is gone after the next start (test).
- [ ] Rollback: a pending version that fails its load check leaves the previous version loaded in the same start with
      `PendingVersion` null and notice `addon.update_failed`; a pending version whose start ends before
      the host started is discarded at the next start with the previous version loaded (and promoted instead when
      its store upgrade committed); a pending version whose folder is missing is discarded; a pending version that loads and completes the
      start replaces the previous one and its old folder is gone after the next start; an unconfirmed pending version
      leaves the installed version loading (tests).
- [ ] Volume packages (the combined test of pre-load and loader is owned by T8a): a signed package is installed and its file deleted; an unsigned one shows
      `awaiting-confirmation`, loads only after `POST {id}/confirm` and a restart, and its file is deleted then; a
      refused one keeps its file with notice `addon.package_refused` (tests).
- [ ] Reinstall: a removed addon reinstalled with the same version loads with its `AddonData` rows; a `failed` row
      accepts the same version as a repair (tests).
- [ ] Downloads: `http` and a redirect to `http` refused, loopback and link-local refused, a private address allowed
      for an admin-entered URL and for a package URL on the index host, refused for a package URL on another host
      (tests with an injected connect check).
- [ ] Concurrency: a taken `addon-install:{id}` lock answers `addon.busy` for commit, confirm, remove, enable and
      delete data; a held `backup` lock answers `server.busy` for the commit; `JobLockKeys.Rank(AddonInstall(...))` is 15 (tests).
- [ ] Repositories and keys: adding a repository returns its keys with fingerprints untrusted; trust, untrust, remove
      and their audit kinds; an invalid index is refused; removing a repository clears update columns pointing to it
      (tests).
- [ ] Update check: a newer compatible entry sets `UpdateVersion` and raises `addon.update_available`; an incompatible
      contract or `minServerVersion`, an entry not newer than a pending version and a row with `RemovePending` do
      not; an unreachable repository raises `addon.repository_unreachable`; `POST {id}/update` answers the inspection
      of `UpdateVersion`; the timer enqueues nothing without repositories (tests).
- [ ] Remove and delete data: remove takes effect at the next start and keeps the data; delete data is refused while
      the addon is installed and while a library of its type or a non-archived import source of it exists; the job
      fails with `addon.data_in_use` (`deletion_running`) and deletes nothing of a service an executing
      `DeleteViaManager` candidate names; otherwise it deletes exactly the rows of scope item 13 including open pending
      actions (rows of another addon and built-in rows untouched, archived import sources kept), an armed
      manager-dependent rule is DryRun afterwards, `Sent` requests become `Failed` with `addon.data_deleted`, stay so
      after a request sync run, no longer block a new request of the title and cannot be approved or retried, an
      unsent request uses the default target; a rerun after a failure in step 1 completes the deletion; audit
      `AddonDataDeleted` (tests on both providers).
- [ ] Backup and restore: a backup contains `addons/<id>/<version>/` and not `packages/` or `.staging`; a restore
      brings back the addon set of its time and keeps `packages/`; an archive with `addons: true` and no addons empties
      the folder; an archive without the flag keeps it; a restored row without its folder is `missing`; the backup
      before the migration on a database before `AddonInstallation` holds no `addons/` entry (tests).
- [ ] Every new problem code has its inventory line and de/en texts, every addon notice code its web contract entry
      and WebUI text; `docs/api/openapi.json` and `web/src/api/schema.gen.ts` regenerated, `npm run api:check` green.
- [ ] WebUI `/admin/addons` with every action of scope item 16, de and en texts, unit tests per component, Playwright specs against `page.route` stubs of the addon API (a loaded and a failed addon in the list, remove and
      undo, inspect and commit, a hash mismatch refusal; the real install path is covered by the host tests); design
      canvas screen synced.
- [ ] Docs: ADDONS.md 2.1 (folder read-only), 4.2, 4.3, 6.2, 7 (golden digest), 8 "as built", D174 in OPEN_QUESTIONS,
      DATA_MODEL rows, DATABASE archive format, ARCHITECTURE section 9 (settings: `Addons:Repositories` removed,
      `Addons:MaxPackageMiB` range and extraction limit; lock catalog row; step 8a
      order), DEPLOYMENT (volume packages, repositories in the admin page, backup size, older images), README routing
      rows of both job kinds, TESTPLAN section "Addon installation", unit CLAUDE files; roadmap task ticked.
- [ ] Green `VERIFY_LEVEL=quick node .claude/verify.js` on the plan branch for exactly the merged tree.

## Post-merge checks

- origin/main pipeline after the developer's push fully green (qualified CI: IntegrationTests on pg18, e2e, publish).
- `:edge` starts with the new migration; `GET /api/v1/addons` answers with the new fields; the WebUI page lists no
  addon and offers install, repositories and keys.

## Open questions

None. Answered 2026-12-23 in the second round: password for install commit, confirm, trust key and delete data
(scope item 15); archived import sources do not block delete data (item 13); repository package URLs reach private
addresses only on the index host (item 6); sent requests of a deleted service end with `addon.data_deleted`, unsent
ones use the default target, armed manager-dependent rules go to DryRun (item 13; third round); marked requests
become `Failed` (item 13; fourth round); WebUI E2E through `page.route` stubs (fifth round).
