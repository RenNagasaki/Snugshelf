# *arr request targets and per-path instance ownership

Implementation plan: [2026-12-07-arr-request-targets](../plans/2026-12-07-arr-request-targets.md)

## Goal

Operators often run two instances per kind: Sonarr for everything below 4K and Sonarr 4K for 4K (the same for Radarr).
Both write into the same Snugshelf library, sometimes into the same title folder. Today a library carries exactly one
*arr instance (`Library.ArrInstanceId`, D20), so deletion via *arr, `inArrMonitored`, `dateAdded` and the webhook only
see one of them.

This plan does two things:

1. **Request targets** in the Seerr style, as the base for requests from Discover (plan 2 of M7). An `ArrInstance` stays
   the connection only. A new `ArrRequestTarget` holds what a request sends. Each target is standard or 4K, and each
   (kind, quality) pair has at most one default.
2. **Ownership by file and path instead of by library.** For every file, the owning instance and its owning entry
   (*arr movie or series) are resolved:
   - first by an exact file match against the files the instances report;
   - otherwise through the deepest *arr entry path that contains the file;
   - all paths are mapped through the instance's path mappings.

   This works when one title (One Piece) lives in Sonarr and in Sonarr 4K, when several instances fill one library,
   and when both use the same title folder. `Library.ArrInstanceId` is removed.

## Starting point

- `Library.ArrInstanceId` (nullable FK, `SET NULL`). The library form offers one instance per library.
- `ArrInstanceService.LoadTargetAsync` returns the instance with the folders of the libraries that reference it.
- Consumers of that link:
  - webhook: `ArrWebhookReceiver`.
  - `dateAdded`: `ArrDateAdded` and `LibraryScanner`.
  - `inArrMonitored`: `CleanupMatcher.ArrLookup` finds the entry by external ids in the library's instance.
  - `DeleteViaArrAction`:
    - one instance per candidate;
    - `CheckArmAsync` gives `cleanup.rule.arr_missing`;
    - `VerifyAsync` reconciles all local files against that one instance.
  - Unmonitor duties: `CleanupFileRemovals.RecordAsync` creates one duty per candidate, `UnmonitorAsync` reads the
    first one, and `CleanupStepLoop.UnmonitoredAsync` deletes all of them.
  - `LibraryService`: on an instance change it takes `cleanup-run` before its transaction and puts `DeleteViaArr`
    rules into DryRun with `cleanup.rule.arr_changed` (review M-5c).
  - `ArrInstanceService.DeleteAsync`: 409 `arr.instance_in_use`.
  - WebUI: `cleanup/ruleForm.ts` and `pages/integrations.tsx`.
- *arr data already read:
  - `ArrApi` reads `ArrMovie.Path` and `ArrSeries.Path`.
  - Radarr `GET /movie` carries `movieFile.path`; Sonarr files come per series through `GET /episodefile?seriesId=`.
  - Quality profiles and tags are not read yet.
- `CleanupCandidate.FilesDeleted` (JSON, `varchar(100000)`) records the *arr file id per deleted file, without an
  instance.
- Build: `TreatWarningsAsErrors` everywhere.
- The latest migration is `AddChannelAudioPins`. The highest decision is D144.

## Scope

### Request targets
- Entity `ArrRequestTarget`, both providers:
  - `Id`, `ArrInstanceId` (FK `CASCADE`), `Kind` (copied from the instance; a test asserts that it equals the
    instance kind), `Name` (unique per instance, `arr.target_name_taken`), `Is4K`, `IsDefault`.
  - Request values: `QualityProfileId`, `RootFolderPath`, `Tags` (JSON int list).
  - Radarr: `MinimumAvailability` (`announced|inCinemas|released`, default `released`).
  - Sonarr: `SeriesType` (`standard|daily|anime`, default `standard`), `SeasonFolders` (default `true`),
    `AnimeQualityProfileId?`, `AnimeRootFolderPath?`, `AnimeTags` (JSON int list).
  - `SearchOnAdd` (default `true`), `CreatedAt`, `Version`.
  - Partial unique index `(Kind, Is4K) WHERE IsDefault`, with filter SQL valid in both providers.
- Default switch:
  - The old default of the same (kind, quality) is cleared with `ExecuteUpdateAsync` in the same transaction before
    the new one is saved.
  - A unique violation answers 409 `arr.target_conflict`. A stale `version` answers 409 `item.conflict`.
- Limitation, recorded in D145: a standard and a 4K target on the same instance share one *arr entry per title. Such
  an instance holds only one quality of a title at a time. Plan 2 must treat a 4K request for a title held by the
  same instance as a profile change and must never report both qualities from it. The target editor says so in an
  info text when an instance gets a second-quality target.
- API (policy `admin`):
  - Targets are embedded in `ArrInstanceView`, ordered by quality, then default first, then name.
  - `POST /integrations/arr/{id}/targets`, `PUT /integrations/arr/targets/{targetId}` (with `version`),
    `DELETE /integrations/arr/targets/{targetId}`.
  - Before saving, the API checks against the instance that the profile, root folder and tags (also the anime ones)
    exist.
  - Errors:
    - `arr.target_not_found`, `arr.target_name_invalid`, `arr.target_name_taken`;
    - `arr.target_profile_invalid`, `arr.target_root_invalid`, `arr.target_tag_invalid`;
    - `arr.target_field_invalid` (a field that does not fit the kind);
    - `arr.target_conflict`;
    - 502 `arr.unreachable`/`arr.unauthorized`.
  - A root folder whose mapped path lies under no library folder is accepted. The view then carries
    `warnings: ["arr.target_root_outside_libraries"]`.
- Connection test (`ArrTestResult`) additionally returns:
  - quality profiles (id, name), tags (id, label) and root folders (as today);
  - an ownership summary from one bulk call: entries, entries under a library folder, entries without a matching
    mapping.

### Ownership
- **Pure resolver** `ArrOwnershipResolver` (Core, unit tests in `Snugshelf.Core.Tests`). Input per instance:
  - its state (`Ok`, `Unreachable`, `KeyUnreadable`);
  - its entries: id, mapped entry path or `null` without a mapping, monitored, external ids;
  - the mapped file paths known so far.

  For each query (local file path and the item's external ids), first collect the candidates: the entries of all
  instances whose mapped path contains the file at the deepest depth, found by walking the parent chain against a
  dictionary (O(depth)). Then:

  1. **Exactly one instance reports the exact file path:** `Owned`.
  2. **Otherwise, exactly one candidate,** every instance of the kind is `Ok`, and the candidate's external ids do not
     contradict the item's: `Owned`.
  3. **Several candidates** without a single file match: `Ambiguous`.
  4. **No candidate:**
     - `Unknown` when an instance is not `Ok`;
     - `Unknown` when an unmapped entry carries one of the item's external ids, or when the item has no external ids
       and the kind has any unmapped entry;
     - otherwise `None`.
  5. **Any other case** (contradicting ids, or an instance not `Ok` without an exact file match): `Unknown`.
- **Loader** `IArrOwnership` (Core contract, Integrations implementation):
  - One bulk `GET /movie` or `GET /series` per instance of the kind for each snapshot. Radarr files come from the
    same response.
  - Sonarr episode files are fetched lazily and cached in the snapshot, only for series entries that are candidates
    of a query without an exact file match.
  - Snapshot lifetime:
    - matcher: one per run and kind;
    - `DeleteViaArr`: one per run and kind, shared by the candidates of the run before step `FilesDeleted`; the
      per-file re-checks call only the owning instance;
    - test result: one per call.
  - `GetLibraryCoverageAsync`: per library, the instances of its kind whose mapped root folders lie under or contain
    one of its folders, plus `Complete` (`false` when an instance of the kind did not answer). A library is **\*arr-managed** for kind K when it has at least one covering instance of K
    (replaces the D12 library setting).
  - Admin read endpoint `GET /integrations/arr/libraries`.
- **Kind per library type:** `ILibraryTypeHandler.ArrKind` (movies: Radarr, shows: Sonarr, clips: `null`), the only
  mapping. `LibraryView` exposes `arrKind`.

### Consumers
- **Webhook:**
  - Folders below a library of the instance's kind count, never clips and never libraries with `DeletingAt`.
  - Ownership is not needed for this.
- **`dateAdded`:**
  - New `IArrDateAdded.GetByPathAsync(ArrKind, IReadOnlyList<string> libraryFolders, ...)`. It asks every instance of
    the kind and returns the earliest date any instance reports for a file path (D19 minimum).
  - The scanner calls it for libraries whose handler has an `ArrKind` when an instance of that kind exists.
- **`inArrMonitored`:**
  - The owners of the unit's present files decide (version, episode, season, movie, show): monitored if any owning
    entry is monitored at the unit's level.
  - `None` for all files gives `false`.
  - When no owner is monitored and some file resolves `Unknown` or `Ambiguous`: unknown, so the condition does not
    match.
- **`DeleteViaArr`:**
  - Before `FilesDeleted`:
    - owners come from the candidate's snapshot;
    - `Unknown` gives `cleanup.arr_unavailable` (retryable);
    - `None` or `Ambiguous` gives `cleanup.arr_mismatch`;
    - all files of one version must share one owner, otherwise `cleanup.arr_mismatch` (multi-part, D88).
  - `VerifyAsync` runs per instance on the files that instance owns.
  - Every step loops over the instances in instance-id order and is idempotent per instance.
  - From `FilesDeleted` on, owners are never re-resolved. The instance set and the *arr entry per instance come from
    `FilesDeleted` (`instanceId`, `arrEntryId`) plus the open duties. A missing entry (`EntryGone`, a GET answering
    404) counts as done per instance.
  - A non-terminal candidate with a `FilesDeleted` element without `instanceId` (an over-long row the migration
    could not rewrite) fails through the normal step failure path with `cleanup.arr_mismatch` (audited), and the
    admin finishes it in *arr by hand.
  - `FilesDeleted -> Unmonitored` only when every instance has no open file.
  - Unmonitor duties:
    - `CleanupDeletedFile` gains `Guid? InstanceId = null, int? ArrEntryId = null`.
    - `RecordAsync` creates a duty per candidate **and instance**.
    - `CleanupStepResult.Unmonitor` becomes a list, `UnmonitorDone` becomes `UnmonitoredInstances`, and the step loop
      deletes and audits only those duties.
    - An unmonitor failure of one instance leaves its duty open (D110 completes the candidate, the processor finishes
      the rest).
  - `RemoveEntryAfterDelete` is read per instance.
  - Arm check: `cleanup.rule.arr_missing` when a rule library is not *arr-managed for its kind.
- **Instance changes:**
  - Contract `IArrInstanceChangeParticipant` in `Data/Integrations`:
    - `LockKeys(ArrInstanceChange)`;
    - `ApplyAsync(SnugshelfDbContext, ArrInstanceChange, DateTimeOffset, CancellationToken) -> string?`.
  - `ArrInstanceService` takes the keys of all participants with `TryAcquireAsync` in rank order before its explicit
    transaction (taken: 409 `cleanup.run_in_progress`) and holds them until after the commit. This mirrors
    `IItemPurgeParticipant`.
  - The Cleanup participant reacts to these changes: create, delete, a change of base URL or path mappings, or a
    change of `RemoveEntryAfterDelete`. It puts armed `DeleteViaArr` rules, and rules with an `inArrMonitored`
    condition, into DryRun with `cleanup.rule.arr_changed`, but only rules with a library of the instance's kind.
  - Delete answers 409 `arr.instance_busy` (constant in Core, because Cleanup may not reference Integrations) while an
    `Executing` candidate has a `FilesDeleted` element for the instance.
  - `arr.unmonitor_pending` stays. Targets go by cascade. `arr.instance_in_use` is removed.
- **Library API and WebUI form:** without an instance (`library.arr_instance_not_found` is removed), with `arrKind`.

### Migration and upgrade
- The migration adds `ArrRequestTarget` and the marker column `ServerSettings.ArrOwnershipCheckedAt` (null), and
  removes `Library.ArrInstanceId`.
- Before the drop, provider SQL rewrites `FilesDeleted` of non-terminal `DeleteViaArr` candidates (`Executing`,
  `Failed`; `Deleted` rows stay as history):
  - it adds `instanceId` (the library's old instance) to every element, in the same order;
  - Postgres: `jsonb_array_elements ... WITH ORDINALITY`, `jsonb_agg(... ORDER BY ordinality)`;
  - SQLite: `json_group_array(... ORDER BY key)` over `json_each` (needs SQLite >= 3.44; the migration test asserts
    the bundled `sqlite_version()`);
  - a row whose result would exceed the column length stays unchanged (no state change in SQL); the runtime rule
    above handles it.
- A one-time start step in slot 12 (Cleanup, before the resume of `Executing` candidates) runs while
  `ArrOwnershipCheckedAt` is null:
  - it puts every armed `DeleteViaArr` rule, and every armed rule with an `inArrMonitored` condition, into DryRun with
    `cleanup.rule.arr_changed` (admin notice per rule);
  - then it sets the marker.
- Existing instances get no target: a target needs a profile and root folder that only the instance knows. The WebUI
  warns while no default exists.
- `Down` cannot restore the library links. Rollback = pin the old image and `db restore` the backup the start wrote before the migration (TESTPLAN line).

### WebUI (admin page `Integrationen`, rule form)
- One card per instance:
  - badges `Standard`, `Standard (Default)`, `4K` and `4K (Default)`, with texts per `docs/sprache.md`;
  - address, the list of targets, and the buttons edit, test and delete.
- Banners: no default for a kind that has instances; no 4K default (info only, when any 4K target exists).
- Target editor in the instance dialog:
  - the dropdowns stay disabled until a successful test;
  - Radarr and Sonarr fields per kind;
  - the info text of the one-instance limitation.
- The ownership summary appears in the test result.
- The rule form derives its *arr warnings from `GET /integrations/arr/libraries`.
- The library form has no instance select.

### Docs
- D145 in OPEN_QUESTIONS (written in T1, amended at the end):
  - supersedes "at most one *arr instance per library" of D20 and the library setting of D12;
  - D106 (3) becomes one duty per candidate and instance.
- ARCHITECTURE sections 5 and 7, DATA_MODEL, DELETION_RULES, DEPLOYMENT (B7), TESTPLAN, and the unit and area
  CLAUDE.md files.

## Out of scope

- Everything of plan 2 of M7:
  - requests from Discover, the approval queue, the request rights;
  - the season dialog, status per quality in Discover;
  - 4K from the ffprobe resolution;
  - any `POST /movie` or `/series`.
- Seerr's "tag requests with the user", external URL, "enable scan" and override rules (plan 2 decides).
- Showing the owning instance on the item page.
- A persisted item-instance link table (see the decisions below).
- Sonarr v3 language profiles: checked against `openapi.json` in T2, recorded in the Integrations CLAUDE.md.
- Changing the instance kind after creation.

## Acceptance criteria

- [x] `ArrRequestTarget` exists in both providers. Switching the default keeps exactly one default per
      (kind, quality), deleting an instance deletes its targets, and `Kind` equals the instance kind (tests per
      provider).
- [x] The target API rejects an unknown profile, root folder or tag, a field of the other kind, a duplicate name, and
      a stale version, each with its code (host tests against `FakeArrHandler`).
- [x] The resolver unit tests cover each case with concrete paths:
      - exact file match in the same folder for two instances;
      - deepest entry wins (`/media/tv/One Piece` beats `/media/tv`), while `/media/tv2` is not under `/media/tv`;
      - equal entry paths without a file match give `Ambiguous`;
      - no candidate gives `None`, or `Unknown` with an unreachable instance or an unmapped entry with the same tmdb
        id;
      - contradicting ids give `Unknown`.
- [x] Radarr and Radarr 4K share the movie folder `Dune (2021)` with `Dune (2021) - 1080p.mkv` and
      `Dune (2021) - 2160p.mkv`:
      - `DeleteViaArr` scope `MediaVersion` on the 2160p version sends exactly one `DELETE /moviefile/{id}`, to
        `radarr4k.test`, and unmonitors only there;
      - `inArrMonitored` follows the owner of each version.
- [x] A merged movie (scope `Movie`) and a series (scope `Show`) with files in two instances: deletion and unmonitor
      in both, each only its own files. A restart after instance A's `RemoveEntry` sends no DELETE to A (a GET
      answering 404 is allowed) and finishes B. When B's unmonitor fails, the candidate is `Deleted`, exactly B's duty stays open, and only A is audited as
      `Unmonitored`.
- [x] Safety:
      - a Radarr entry without a path mapping, with a `MoveToTrash` rule on `inArrMonitored = false`, gives no
        candidate;
      - with Radarr 4K unreachable, `DeleteViaArr` on a Radarr-owned version fails `cleanup.arr_unavailable` with
        zero DELETE requests.
- [x] `dateAdded` is the earliest date any instance reports for the path. The webhook of any instance schedules a
      partial scan for a folder of a library of its kind and never for clips (tests without any library link).
- [x] Instance changes:
      - creating, deleting, or changing an instance (base URL, mappings, `RemoveEntryAfterDelete`) puts the armed
        rules of libraries of its kind into DryRun with `cleanup.rule.arr_changed`, and leaves rules of the other
        kind armed;
      - the change answers 409 `cleanup.run_in_progress` while a run holds the lock;
      - delete answers 409 `arr.instance_busy` while an `Executing` candidate references the instance.
- [x] Arming `DeleteViaArr` on a library that no instance covers answers `cleanup.rule.arr_missing`.
      `GET /integrations/arr/libraries` reports the covering instances.
- [x] Upgrade (test per provider, migrating from `AddChannelAudioPins`):
      - `FilesDeleted` of `Executing`/`Failed` `DeleteViaArr` candidates gains `instanceId` in order, and `Deleted`
        rows stay unchanged;
      - an over-long row stays unchanged and later fails with `cleanup.arr_mismatch`;
      - the start step puts armed `DeleteViaArr` and `inArrMonitored` rules into DryRun exactly once.
- [x] `Library.ArrInstanceId`, `ArrInstanceView.LibraryIds`, `arr.instance_in_use` and
      `library.arr_instance_not_found` are gone from code, OpenAPI, `schema.gen.ts`, WebUI and texts.
- [x] The WebUI shows badges, default banners and the target editor with dropdowns from the test. The library form
      has no instance select. Vitest covers the badge derivation, banners, editor validation and rule-form warnings.
      Texts exist in de and en. The web contract lists the new codes.
- [x] D145 is recorded, and ARCHITECTURE, DATA_MODEL, DELETION_RULES, DEPLOYMENT (B7), TESTPLAN and the CLAUDE.md files
      named in the plan are updated. The TESTPLAN has new manual items for two instances per kind, the shared
      folder and the rollback.
- [x] A green `VERIFY_LEVEL=quick node .claude/verify.js` covers exactly the final tree.

## Post-merge checks

- The origin/main pipeline after the developer's push is green, including `test:server:pg18` and `e2e`.
- On `:edge`, with two Sonarr and two Radarr instances, the test shows the expected ownership summary, and armed rules
  are in DryRun with an admin notice after the upgrade (manual TESTPLAN items).

## Open questions

None. Decided on 2026-12-07:
- **Ownership is resolved per snapshot, not stored.** A stored link table would need its own sync job and can go
  stale between a *arr move and the next sync. Snapshots cost one bulk call per instance per run (matcher), per
  candidate execution (`DeleteViaArr`) or per call (test), plus lazy episode files for ties.
- **The 4K state of a version from its resolution** belongs to plan 2, where it is first used.
