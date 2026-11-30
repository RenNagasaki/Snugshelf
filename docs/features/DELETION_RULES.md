# Automatic deletion: rules and exceptions

> Part of [../ARCHITECTURE.md](../ARCHITECTURE.md). Module `Snugshelf.Cleanup`. Goal: the feature set of Maintainerr, with clear rules and without surprises.

## Principles

1. **Nothing is deleted without being announced first.** Every candidate goes through a **grace period**. During it, the candidate is visible to everyone and can be kept.
2. **Every rule has a preview** (`Diese Regel würde jetzt 37 Items / 412 GB treffen` (This rule would now hit 37 items / 412 GB)) with the list of items, before it is armed.
3. **Exceptions beat rules.** A keep mark always prevents the deletion.
4. **Everything is logged.** Who, what, when, which rule, how many bytes. A trash is optional on top.
5. **No history rule without history (D19).** Rules that evaluate history (`lastPlayed*`, `watched*`, `playCount`) can be armed in a library only once `Library.HistoryBaselineAt` is set. That happens through a completed import for this library or through an explicit admin confirmation `es gibt keine Vor-Historie` (there is no prior history). Until then such rules run only as DryRun.

## Rule structure

```
CleanupRule
  Id, Name, Enabled, libraries (table CleanupRuleLibrary)
  UserSet:      Automatic | Explicit   (counting set for watchedBy, D27; selection or exclusions in CleanupRuleUser)
  ExcludeGuests: bool (default true)   (guests do not count towards the counting set)
  ActivePlaybackDays: default 7   (exception "active in playback")
  Scope:        Movie | Show | Season | Episode | MediaVersion   (what a unit is; MediaVersion only below Movie/Episode)
  Conditions:   tree of AND/OR groups of conditions
  Action:       DeleteFiles | DeleteViaArr | MoveToTrash | NotifyOnly
  GraceDays:    e.g. 7
  Schedule:     cron (default daily 04:00, i.e. after the nightly chain from Jobs:NightlyCron, in the server time zone SNUGSHELF__Server__TimeZone)
  Limits:       MaxItemsPerRun, MaxBytesPerRun
  DryRun:       bool (default true for new rules)
```

### Conditions (phase 1)

| Field | Operators | Example |
|---|---|---|
| `addedDaysAgo` | `>`, `<` | added > 90 days ago |
| `lastPlayedDaysAgo` (any user) | `>`, `<`, `never` | watched by nobody for > 60 days. Source: `UserItemState.LastPlayedAt` (D28) |
| `watchedBy` | `allUsers`, `anyUser`, `noUser` | watched by all users of the counting set. Always refers to the counting set of the rule, individual users are chosen via `UserSet: Explicit` |
| `watchedDaysAgo` | `>` | > 14 days since the watched time. Counts from the **latest** watched time of the users who satisfy the `watchedBy` condition (without `watchedBy`: of all users of the counting set) |
| `playCount` | `=`, `<`, `>` | `UserItemState.PlayCount` (D31), after `ReactivatedAt` only events after it |
| `rating` (TMDB/user) | `<`, `>` | scale 0-100 ([DATA_MODEL.md](DATA_MODEL.md)) |
| `releaseYear` | `<`, `>` | |
| `resolution` / `sizeGb` | `=`, `>` | 4K version > 40 GB (with scope `MediaVersion` only this version is deleted) |
| `hasNewerVersion` | bool | a better version exists (duplicates) |
| `diskFreePercent` (library volume) | `<` | **Trigger**: rule runs only when less than 10 % is free |
| `genre`, `tag`, `collection` | `in`, `notIn` | |
| `inArrMonitored` | bool | still monitored at Sonarr/Radarr |

After a reactivation (`Item.ReactivatedAt`), `addedDaysAgo` counts from `max(AddedAt, ReactivatedAt)` and history conditions count only events after it: `watched` only if `WatchedChangedAt > ReactivatedAt`, `LastPlayedAt` only if > `ReactivatedAt` ([DATA_MODEL.md](DATA_MODEL.md)).

With scope `Show` or `Season` the children are aggregated. Example: "A season counts as watched when all episodes are watched." `lastPlayed` then becomes the maximum of the children. During aggregation, for each user only the children that user may see count (`VisibleItemsFor`). If the user sees none, the user drops out of the counting set for this candidate (D27).

**"All users" (D27).** Every rule defines its **counting set**:
- **Automatic** (default): all active users with access to the library, except guests (`ExcludeGuests`, on by default) and users excluded via `CleanupRuleUser` (`Exclude`). Users with `Include` always count, even if they are inactive or guests (disabled ones never, and only for items they may see, see "Per item"). **Active** = not disabled and `User.LastActivityAt` within the last `Cleanup:ActiveUserDays` (global, default 90). `LastActivityAt` is the maximum of login, token refresh, own progress and PlayEvents of any origin, so also imported ones. It is written through the progress buffer at most once per hour. In addition, every user with an `ImportAccountMap` assignment to a source with `ParallelMode` that is assigned to the library via `ImportSourceLibrary` **always** counts as active, because the user may be watching only on the other server. Without this rule a Plex-only user would silently drop out after `Cleanup:ActiveUserDays`, and movies would be deleted that the user never watched. In return, an assigned user who no longer watches anywhere blocks `allUsers` permanently. Remedy: remove the assignment or use an explicit selection. Disabled users never count, not even in `ParallelMode`. `ExcludeGuests` and `Exclude` apply before the ParallelMode rule. The preview names, per item, the users of the counting set who have not yet watched it (`wartet auf: Anna, Ben` (waiting for: Anna, Ben)), so the admin sees who blocks `allUsers`.
- **Explicit selection:** an explicitly chosen user list. The activity rule does not apply then. Disabled or deleted users drop out, the rule then goes back to DryRun and creates an admin notice (on deletion immediately, a disable is detected by the next run).

**Per item:** The counting set of an item consists only of the users of the rule's counting set for whom the item lies in `VisibleItemsFor` (library access and age rating, [DATA_MODEL.md](DATA_MODEL.md)). This also applies to `Include` and to the explicit selection. `Include` only lifts the activity limit, not the visibility. A child account with `MaxAge=12` therefore does not block an FSK-18 movie, and for rules over several libraries each user counts only in those the user has access to. With scope `Show`/`Season` the visibility of the candidate itself decides (`EffectiveAgeRating`). The preview ("waiting for") names only these users (D27).

**Empty set:** If no user remains (also per item), `watchedBy allUsers` is **false**, not "trivially true" (test case).

**Scope `MediaVersion`:** Conditions such as `resolution`, `sizeGb` and `hasNewerVersion` refer to a single version. Only its files are deleted, the item remains with the other versions. With `DeleteViaArr` the version must be the file that the *arr instance of the library knows (path comparison), otherwise `FAILED`.

## Exceptions (keep)

| Kind | Who | Effect |
|---|---|---|
| **Keep mark** on the item | every user who may see the item (library access + age rating, `VisibleItemsFor`) | on movie, series, season or episode. Applies to **the item and all children**. Optionally with an expiry date (`bis 31.03.` (until 31.03.)) and a note |
| **Admin protection** (UI `Geschützt` (Protected)) | admin only | keep mark with `Locked`, at most one per item, only an admin may remove it (`DELETE /items/{id}/keep?locked=true`) |
| **Tag / collection exclusion** | admin, in the rule | e.g. tag `archiv` is never deleted |
| **Ongoing series** | rule option | exempt series with `Item.SeriesStatus = continuing` (from TMDB, D106) |
| **Active in playback** | automatic | items with an active session (D30, only `ActiveSession.State = Active` from `IActiveSessions`, idle ones not) or progress within the last `ActivePlaybackDays` (rule setting, default 7) are skipped |

A quota for keep marks can be set per user (`User.MaxKeepMarks`) so that not everything gets marked. When it is reached, the API answers with 409 `keep.quota_exceeded`. Guests get 20 on creation (active marks without `Locked`), other users stay empty (unlimited, D39, D106 (9)), changeable via `PATCH /users/{id}`. The help text in the UI says: `0 = unbegrenzt, Behalten verbieten geht nicht.` (0 = unlimited, forbidding keeping is not possible.) The exceptions overview in the admin area (`GET /cleanup/keeps`) shows who keeps what. When a user is deleted, the user's marks disappear with an audit entry (`CleanupAuditEntry`, `KeepRemoved`, D51). If the user is disabled, they no longer count ([../ARCHITECTURE.md](../ARCHITECTURE.md) section 7 user life cycle). **Admin protection (`Locked`) belongs to the server, not to the admin:** It also counts when its admin is disabled. When the admin is deleted it is preserved, `KeepMark.UserId` goes to the system user `deleted`, and the deletion audit entry (`KeepTransferred`) records that it originates from a deleted admin (pseudonym, D37) and who deleted. Any admin can remove it (D37).

## Life cycle of a candidate

```
 [rule run] ──hits──▶ PENDING (grace period runs, DeleteAt = now + GraceDays)
      │                    │  • banner on detail page + hub "Bald gelöscht" + SSE event
      │                    │  • user clicks "Behalten" → KEPT (out)
      │                    │  • rule no longer hits on the next run (e.g. watched again) → RELEASED
      │                    ▼
      │                 DeleteAt reached + rule still hits + no exception
      │                    ▼
      │                 EXECUTING ──▶ DELETED (audit) | FAILED (error, retry, admin notice)
```

The execution **checks again immediately before deleting** rule, exceptions and active sessions (D30). So yesterday's list is not processed blindly.

**EXECUTING is a state machine per candidate** with a stored step (`Step`, `FilesDeleted`, unmonitor done, entry removed). Every step is idempotent. After an abort (SIGTERM, crash, *arr timeout) and on retry, the execution resumes at the stored step. On resuming, it checks again (D21, exceptions, rule) only as long as nothing has been deleted yet; after that the candidate runs to the end without a check (D108). If an action throws three times, the candidate becomes FAILED (`cleanup.candidate_failed`, D109). The unmonitor also runs after a partial failure as soon as at least one file is deleted, otherwise *arr downloads it again. On retry only the remaining files are compared: if exactly those stored as `FilesDeleted` are missing, that does not count as a deviation. If *arr answers a checked file ID with 404 (e.g. an upgrade in between, new ID), the comparison is redone, never continued blindly.

**Changes during a run:** Rule change, `arm` and `disarm` answer with 409 `cleanup.run_in_progress` when the run lock (`IJobLock` `cleanup-run`) is taken, the folder removal with 409 `library.busy` (no waiting in the request, D62, D106 (8)). The library deletion waits as the job `library-delete`, as does the hard deletion `item-purge` (lock order in [DATA_MODEL.md](DATA_MODEL.md), D53). The run releases the lock only between two candidates, so a running candidate is finished or stopped at the stored step.

- **One candidate per item:** If several rules hit the same item, there is only one active candidate. The longest grace period and the gentlest action apply (`NotifyOnly` < `MoveToTrash` < `DeleteViaArr` < `DeleteFiles`). The candidate names all matching rules. `NotifyOnly` never becomes due (no `DeleteAt` on card and event); as the gentlest action, a reporting rule thus also holds back deletion by another rule on the same item. If a gentler rule no longer hits and the action thereby becomes harder, it counts as newly announced: `DeleteAt` at the earliest now plus the longest grace period of the remaining rules.
- **Levels (D106 (4)):** A keep mark also blocks candidates on ancestors (a kept child holds back season and series). Next to an active candidate of an ancestor, none arises on a descendant; a new upper one displaces the lower ones (`RELEASED`, reason `superseded`).
- **Run per rule (D106 (1), (2)):** Every rule runs on its schedule as its own `cleanup-run`, a paused run holds back only its rule. A slot postponed because of backup or scan waits at most until the next one and then drops out with notice `cleanup.schedule_skipped` (D112). A rule in DryRun creates no candidates, its result appears only in the run (admins).
- **Rule changed:** Its row disappears from the PENDING candidates, a candidate without another armed rule becomes RELEASED, otherwise grace period and action of the remaining rules apply. The rule goes back to DryRun and creates new candidates with a fresh grace period after being armed.
- **Last library deleted:** A rule without a library goes to DryRun, with an `AdminNotice` (D53).
- **FAILED** creates an admin notice (`AdminNotice`, SSE event `notice`). So do a paused run and a triggered safety net. Only `cleanup.arr_unavailable` is retried automatically (D111). If all files are deleted and only the unmonitor is missing, the candidate ends as DELETED and the open obligation is made up per run (D110).

**After a restore (D52):** The archive knows no playbacks since the archive time, and its candidates and `TrashEntry` rows are older than the file system. The follow-up of the restore ([../ARCHITECTURE.md](../ARCHITECTURE.md) section 9) therefore resets every candidate in `EXECUTING` to `PENDING` (only `Step` is reset, rule and exceptions are checked again before deletion anyway) and creates, per rule with armed candidates, a paused run with `PausedReason=Restore` (job `cleanup-run` in `WaitingForApproval`, which the scheduler never picks up, not even after a restart). If the archive already contains a paused run (e.g. `Limits`), it gets `PausedReason=Restore`, a second one is not created (D105). `FilesDeleted` is preserved. For open unmonitors (`ArrUnmonitorPending`, D106 (3)) the follow-up immediately enqueues a `cleanup-run` with trigger `UnmonitorOnly`, which only executes the unmonitor of these candidates, evaluates nothing and deletes nothing, even while the run is paused. Otherwise *arr would download the file again until approval. If it fails, the approved run makes up the step before any new evaluation (D105). While the run of a rule is paused, no further one starts for this rule, so its candidates are not deleted (D106 (1)). Rules without candidates get no paused run, they create candidates with a fresh grace period only after the restore. Only `POST /cleanup/runs/{id}/approve` releases it (job back to `Queued`), then it evaluates anew. This applies after every restore, also with `--keep-logins`. The admin notice names the archive time so that the admin can catch up an import beforehand. Before emptying, `trash-purge` compares `TrashEntry` against `.snugshelf-trash`: rows without a file get `PurgedAt`, files without a row are never deleted but reported via `AdminNotice`.

**Parallel operation (D21):** If an import source with `ParallelMode` is active for the library, users may be watching on the other server right now. EXECUTING therefore first checks whether a successful import is younger than `ImportSource.MaxImportAgeHours` (default 6). Otherwise an **incremental import** runs for the candidates via `IHistorySync.SyncItemsAsync` (Core, implementation in `Import` with the same merge logic as the full import). The run never takes the source's lock itself: `IHistorySync` checks the age, takes the lock and waits up to 30 min if another import run holds it. Before that, the run releases the run lock (D106 (8)), calls `SyncItemsAsync` once per run with all due items, takes the run lock again and reads rules and candidates fresh; if the source reports `Busy`, the candidate stays PENDING (notice `cleanup.source_unreachable` per source). Afterwards Snugshelf queries the running sessions of the source (active sessions in the result of `IHistorySync.SyncItemsAsync`, for Plex `/status/sessions`). If the source is not reachable, the candidate stays PENDING and is not deleted, and there is an admin notice. **Not reachable** also means: not every assigned account could be read (e.g. the Plex server answers, plex.tv for the home users does not). If several sources with `ParallelMode` are assigned to the library, each is checked individually (with its own `MaxImportAgeHours`), and each must be reachable. Whoever shuts down the old server switches `ParallelMode` off. Only then does the check no longer apply.

## Actions

| Action | Behavior |
|---|---|
| `NotifyOnly` | candidate list and notice only, nothing is deleted |
| `MoveToTrash` | move files to `<Bibliotheksordner der Datei>/.snugshelf-trash/<Datum>/…`, namely into the folder the file lies in (a library can have several folders on different disks). Moving is done only via `rename`. If that fails with EXDEV (e.g. two bind mounts of the same host volume), the result is `FAILED`, it never copies. Every move is a `TrashEntry`. The trash is emptied after `Cleanup:TrashRetentionDays` (default 30), can be restored in the UI and emptied immediately item by item. Emptying a single entry is also the job `trash-purge` (D54, `202 { jobId }`). Restore and `trash-purge` share the `IJobLock` `trash`: while an emptying runs, restoring answers with 409 `cleanup.trash_busy`, so a file that is just being deleted is never restored. The restore never overwrites: if a file now lies at the original path (e.g. *arr downloaded it again), it answers with 409 `cleanup.trash_target_exists` and a hint. **Not selectable** for rules with a `diskFreePercent` trigger, because the trash does not free any space |
| `DeleteFiles` | delete files and empty folders, without a missing grace period. The item gets `RemovedAt` as soon as no file is left; with scope `MediaVersion` only the version is removed (`MediaVersion.RemovedAt`, [../ARCHITECTURE.md](../ARCHITECTURE.md) section 5). The watch history is preserved |
| `DeleteViaArr` | delete and *unmonitor* through the **Sonarr/Radarr API**. That way *arr does not download the file again right away. The one instance of the library is responsible (D20). Deletion is always at file level, for flow and checks see safety nets. Afterwards a partial scan of the folder. If the file is really missing there, it counts as removed immediately (`RemovedAt` per the rule in section 5), the missing grace period does not apply to `FilesDeleted` ([../ARCHITECTURE.md](../ARCHITECTURE.md) section 5). **Default for *arr-managed libraries (D12)**, Snugshelf needs only read-only access for this |

**Who writes after deletion (D106 (6)):** No run writes `MediaFile`, `MediaVersion` or `Item`. Every action reports deleted or moved files (`FilesDeleted`) and enqueues a partial scan with these file IDs. The scanner takes them as removed immediately, also an already running scan and the partial scan of an *arr webhook (it reads them from the DB). A file restored from the trash clears `RemovedAt` without `ReactivatedAt` (D106 (7)). With `DeleteViaArr`, once the first file is deleted, the unmonitor is stored in `ArrUnmonitorPending` until it has succeeded, even if the candidate is RELEASED afterwards or the item is hard-deleted.

**Which action applies by default?** If a Sonarr/Radarr instance is assigned to a library (library setting), the rule editor suggests `DeleteViaArr`. `DeleteFiles` and `MoveToTrash` can be chosen there only with an explicit warning, because *arr would otherwise download the file again. Libraries without *arr use `MoveToTrash` as the suggestion.

## Safety nets (cannot be switched off)

- Only paths below the library folders are deleted, checked canonically and without symlinks.
- Files deleted by Snugshelf itself are noted as `FilesDeleted` and do not count towards the mass-loss protection in the following scan.
- `MaxItemsPerRun` and `MaxBytesPerRun` are observed. When exceeded, the run is paused (`PausedReason=Limits`, job in `WaitingForApproval`) and requires an admin confirmation. `approve` resumes it (with `Restore`, in contrast, it evaluates anew). `discard` rejects it without approval, the candidates stay `PENDING` (D105).
- If a library folder is missing during the run or is empty, the run aborts, also in DryRun (run `Failed`, notice `cleanup.mount_missing` per library with the folders). A newly created, still empty folder blocks on purpose until it has content.
- New or changed rules start in **DryRun** and must be armed deliberately.
- If the mount is read-only, a rule with `DeleteFiles` or `MoveToTrash` cannot be activated (clear message in the UI). `DeleteViaArr` and `NotifyOnly` work with read-only.
- `DeleteViaArr` without a reachable or matching *arr instance (no ID assignment) leads to `FAILED` with an admin notice, never to a fallback to direct deletion.

**Additionally for `DeleteViaArr` (D20).** Here *arr deletes, Snugshelf otherwise never sees the path. Endpoints checked against the `openapi.json` of Sonarr and Radarr (API v3, as of 2026-11-17):

1. **Comparison before deleting:** Snugshelf fetches the file entries for the target from *arr (`GET /api/v3/moviefile?movieId=`, `GET /api/v3/episodefile?seriesId=`) and maps their `path` to Snugshelf paths via the `PathMapping` of the instance. Every *arr file to be deleted must correspond to a `MediaFile` of the candidate (path **and** `size`) and lie below a library folder. On any deviation -> `FAILED`, no deletion. That way a wrong match (wrong TMDB/TVDB ID) can never delete a different movie.
2. **Only at file level:** `DELETE /api/v3/moviefile/{id}` or `/episodefile/{id}`, only for the checked IDs. `DELETE /movie/{id}` or `/series/{id}` with `deleteFiles=true` is forbidden. With Sonarr that deletes the whole series, even if only one season was meant.
3. **Then unmonitor, matching the scope:** Movie: `monitored=false` via GET -> change -> `PUT /api/v3/movie/{id}`. Episode/season: `PUT /api/v3/episode/monitor` (`episodeIds`, `monitored=false`). With scope season additionally the season flag via GET -> change -> `PUT /api/v3/series/{id}`, always with the **complete** `seasons` array (a partial array removes the other seasons). Series: series `monitored=false`. Scope `MediaVersion`: afterwards unmonitor the movie or episode, otherwise *arr downloads the version again.
4. **Optionally remove the entry** (`ArrInstance.RemoveEntryAfterDelete`, default off, only with scope movie/series): Only when all files are deleted, `DELETE /movie/{id}?deleteFiles=false&addImportExclusion=true` (Radarr) or `DELETE /series/{id}?deleteFiles=false&addImportListExclusion=true` (Sonarr) follows. If the entry stays, import lists do not create it again because it already exists, and it is not downloaded because it is unmonitored. Verified against the source code (2026-11-25, `ImportListSyncService`, Radarr `develop` commit `131bf15254`, Sonarr branch `v5-develop`, unchanged on 2026-11-26 in `develop` commit `03f822c782`): Radarr rejects every list entry whose TMDB ID is already in the DB ("Rejected, Movie Exists in DB") before it sets `Monitored`. Sonarr rejects it likewise ("Rejected, series exists in database") and only copies the tags of the list to the series, `Monitored` stays unchanged. If the entry is removed instead, only the exclusion list prevents it from being created again (both check `ImportListExclusion` before adding), hence always with `addImportExclusion`/`addImportListExclusion=true`. Independently of that, the *arr setting "Clean Library Level" (`ListSyncLevel`) can unmonitor or remove entries that are on no list any more (Radarr also `removeAndDelete` with files). That does not concern Snugshelf, but belongs in the notice next to the switch. If a user requests it again via Overseerr or similar, it becomes monitored again and is downloaded. That is intended.
5. `MaxItemsPerRun`/`MaxBytesPerRun` count the bytes reported by *arr (`size`).

## UI

- **Admin > deletion rules:** editor with condition tree, live preview (count, GB, list), history of the runs and trash. A preview exists only for saved rules (`POST /cleanup/rules/{id}/preview`, an unsaved draft goes as the body via the saved rule): A new rule is first created (always in DryRun), then refined in the preview.
- **For all users:** hub `Bald gelöscht` (Up for deletion) on home, badge `wird am 24.11. gelöscht` (will be deleted on 24.11.) on the poster (the API delivers `deleteAt` as UTC, the client formats locally), keep button on detail pages and a separate list `Meine Behalten-Markierungen` (My keep marks).
- **Admin notices** from M0 via `AdminNotice`. **Notification** (later) through the same channel: daily digest by mail, Discord webhook or push in the apps.

## Tests (mandatory, high coverage)

Rule evaluation as a pure function `(Item-Snapshot, UserStates, KeepMarks, Now) → Match + Begründung`, tested table-driven. Integration test with a real temporary file system: pending -> keep -> no deletion, pending -> delete, mount missing -> abort, path traversal -> abort. `DeleteViaArr` against recorded Sonarr/Radarr responses: scope season deletes only `episodefile`s and sends the complete `seasons` array, path or size deviation -> FAILED, never a `deleteFiles=true` on `/movie` or `/series`. Restoring a trash entry during `trash-purge` -> 409 `cleanup.trash_busy`, `DELETE /cleanup/trash/{id}` -> job (D54). Restore, then rule run -> no `EXECUTING` without approval, archive with `Limits` run -> exactly one paused run with `Restore`, candidate with `FilesDeleted` -> unmonitor before approval, discarding a paused run -> candidates `PENDING`, next run starts, `TrashEntry` without a file -> `PurgedAt`, file without `TrashEntry` -> stays, `AdminNotice` (D52). Parallel operation: source not reachable -> PENDING, running session in the source -> no deletion. History rule without `HistoryBaselineAt` -> cannot be armed. `watchedBy allUsers` with an empty user set -> false. Plex-only user (assigned, never signed in to Snugshelf, has not watched) in `ParallelMode` -> `watchedBy allUsers` false. User with permanent refresh without login for 120 days -> counts as active. Explicit selection with a disabled user -> rule back to DryRun. Guest with `ExcludeGuests` -> does not count. Disabled user with an assignment in `ParallelMode` -> does not count. Reactivated item with `Watched=true` from before `ReactivatedAt` -> `watched` false. Two `ParallelMode` sources, one not reachable -> PENDING. Two rules on one item -> one candidate with the longest grace period. `MoveToTrash` with EXDEV -> FAILED. Keep mark on an invisible item -> 404. Quota reached -> 409. Abort after `DELETE episodefile` and before the unmonitor -> restart resumes at the unmonitor. 404 from *arr for a checked file ID -> new comparison. Reactivated movie (deletion, *arr downloads again) hits "never watched + 30 days" only 30 days after `ReactivatedAt`. Restore to an occupied path -> 409. `watchedDaysAgo` with `allUsers` counts from the last user who finished. Child account `MaxAge=12`, all others have watched the FSK-18 movie -> `allUsers` true, the preview does not name the child account. `Include` user without access to one of the libraries of the rule -> does not count for its items. Item visible to nobody in the counting set -> `allUsers` false. `Include` user, inactive for 200 days, has not watched -> `allUsers` false. Disabled `Include` user -> does not count. `Include` guest with `ExcludeGuests` -> counts. FSK-12 series with one FSK-16 episode, child account `MaxAge=12` has watched all others -> counts as watched for scope `Show`, the preview does not name it. Admin protection of a disabled admin -> item stays exempt. Admin protection of a deleted admin -> stays with `deleted`, item stays exempt. A second admin sets protection on a protected item -> still exactly one `Locked` entry.
