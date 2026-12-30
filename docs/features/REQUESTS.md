# Requests from Discover into Sonarr/Radarr

> Part of [../ARCHITECTURE.md](../ARCHITECTURE.md). Decision D146 in [../OPEN_QUESTIONS.md](../OPEN_QUESTIONS.md), request
> targets and instance ownership in D145, the library sync in D148, request backends on the addon contract in D170, Sonarr
> and Radarr as the addon `snugshelf.arr` in D180. Modules `Snugshelf.Integrations` (service, sync), `Snugshelf.Addons.Arr`
> (sending) and `Snugshelf.Metadata` (titles, availability,
> watchlist).

Since contract 1.5.0 (D170) a request goes to a **request backend** (ADDONS.md 1.1): Sonarr and Radarr of the
first-party addon `snugshelf.arr` (D180) or another addon's. The workflow below (rights, quotas, duplicate and presence checks, locks, states, events, notices) is
core and the same for every backend; the backend sends, reports entry states, the download queue and the titles its
services hold. Where this document names Sonarr/Radarr, it describes the backend of `snugshelf.arr`.

Users request movies and series from Discover, or from the page of a title already on the shelf (the same request
button, offering the quality or seasons the shelf lacks). A request goes to the default request target of its kind and quality, or waits in the
approval queue when the user lacks the auto-approve right. Every title shows its state per quality.

## Rights and quotas

| Right (per user) | Allows |
|---|---|
| `canRequest` | requesting in standard quality |
| `canRequest4K` | requesting in 4K |
| `canRequestAdvanced` | choosing the request target, quality profile, root folder and tags (otherwise the default request target of kind and quality decides) |
| `autoApprove` / `autoApprove4K` | sending at once in that quality, without the approval queue |

- Admins (effective role) have every right and no quota. An API key of an admin row acts as a user and has that
  row's user rights (D138).
- Guests and disabled users have no right. Giving a guest a right answers 400 `user.guest_no_requests`.
- Defaults: the migration `AddMediaRequests` and every invite give non-guests `canRequest`; nothing else is on.
- Requests ignore the age rating. An admin who wants to see what a limited user requests leaves auto-approve off.
- Quotas per kind: `movieQuota` / `showQuota` `{ limit 1..1000, days 1..365 }`, `null` = unlimited;
  `clearMovieQuota` / `clearShowQuota: true` remove one. Other values: 400 `user.quota_invalid`.
  - Movies count requests, shows count requested seasons.
  - Counted: requests of the last `days` days with status `Pending`, `Approved`, `Sent` or `Available`.
    Declined and failed requests do not count.
  - A request that would exceed the quota answers 409 `media_request.quota_exceeded` with the remaining count.

## Request flow

`POST /requests` `{ kind, catalogueId, is4K, seasons?, targetId?, qualityProfileId?, rootFolderPath?, tags? }` (catalogue id `tmdb:603`, D166; a malformed id answers 400 `discover.id_invalid`, a provider no catalogue serves 404 `discover.not_found`):

1. Rights.
2. The title through the catalogue registry (D169 (5)): the catalogue provider of the id answers title, year, poster,
   alternate ids (tvdb), seasons with aired episodes and the anime flag. Without any active catalogue provider (ADDONS.md
   9.2, for example no TMDB key and no addon catalogue) 409 `feature.unavailable` (an unconfigured TMDB answered 503
   before D169); a provider of this id that is not active 404 `discover.not_found`; the provider down: 503
   `metadata.provider_unavailable`.
3. Requestable (D169 (5), D170 (10), `RequestableTitles`): only active request backends count (ADDONS.md 9.2: the
   row has the point, the addon is available, the kind is registered, `IsActive`; the *arr backend is active
   while a `sonarr`/`radarr` service with a target of the content kind exists). Without any active backend 409
   `feature.unavailable`; with backends but none whose catalogue support accepts the title's catalogue provider for its
   content kind (*arr: `tmdb` for movies and series) 409 `media_request.no_target`. Discover titles carry the
   additive `requestable` (`discoverTitle`, computed by the same helper), so views and the WebUI leave the request
   action out for both cases (the request sheet shows the forbidden state).
4. Shows: `seasons` lists season numbers the catalogue knows (400 `media_request.season_invalid`). Season 0 counts only
   when listed; "all" in the dialog and the quick request mean every season above 0 at request time, future seasons need a new request.
5. Request target: the chosen one (advanced right) or the default of kind and quality, resolved among the targets of
   active backends that serve the kind and the title's catalogue provider. None: 409 `media_request.no_target`; a
   chosen one of another kind or quality, or of a backend not serving the title: 409 `media_request.target_invalid`; a
   chosen one on a service that is not active: 409 `feature.unavailable`. A title without an alternate id the target's
   backend requires (Sonarr: `tvdb`): 409 `media_request.no_tvdb` (the generic "required alternate id missing"
   answer keeps today's code). Advanced fields (`qualityProfileId`, `rootFolderPath`, `tags`) are packed into one JSON
   object the target's backend validates and normalizes (stored in `TargetSettings`); a backend without advanced
   options answers 400 `media_request.advanced_unsupported`, a refusal of the backend 400 with its code prefixed
   `<addonId>.` and its text at the refused field (Sonarr and Radarr: `snugshelf.arr.overrides_invalid`, D180;
   `request.invalid` before).
6. Duplicates and presence per quality, over every library (a title in a library the requester cannot see is not
   downloaded again):
   - movies: an open request (`Pending`, `Approved`, `Sent`) of the same quality: 409 `media_request.duplicate`; a
     local version in that quality: 409 `media_request.already_available`; held in Sonarr/Radarr in that quality
     ("Library sync"): 409 `media_request.duplicate`;
   - shows: present seasons, then seasons of open requests and seasons held in Sonarr/Radarr in that quality are
     dropped. Nothing left: `duplicate` when an open request or a held season caused a drop, otherwise
     `already_available`. The answer lists the seasons actually requested;
   - a season is present in a quality when every aired episode (TMDB air date up to today) has a local version in
     that quality. A season without aired episodes is never present.
7. Quota, on the seasons actually requested.
8. With the auto-approve right of the quality the request is stored as `Approved` and sent at once, otherwise it
   is `Pending`.
9. The title goes onto the requester's watchlist (the item when one is visible, otherwise a Discover watchlist
   entry); an existing entry stays.

Two users never hold two open requests for the same title, quality and season, also across services: the create
step runs under the locks `media-request-user:{userId}`, `request-title:{kind}:{catalogueId}` and
`request-send:{serviceId}:{catalogueId}` of the target's service (ARCHITECTURE section 9, D167).

Lock protocol (D167): every operation resolves its request target and that target's service without a lock, takes its
locks and re-resolves before any write.

- Create: the three keys above together; the target is re-resolved right after acquiring, before the checks. When the
  service differs, the locks are released and the create starts over; after 3 rounds it answers 409 `item.conflict`
  and writes nothing. Without a resolvable target it takes `media-request-user` and `request-title` only and answers
  `media_request.no_target`.
- Approve: the same with the decision's target; `request-title` only when the seasons change. The service check
  happens before any write. Approve and retry of a request whose service (the stored `ServiceId` once sent, before
  that the explicit target's service or the default resolved among active backends) is not active answer 409
  `feature.unavailable` and write nothing (checked after the D169 (5) catalogue rule); the sync's resend and an
  auto-approved send leave such a request `Approved`.
- Retry, the sync's resend and the send after approve or auto-approve: `request-send` of the re-resolved service,
  the service check before the retry's write. The send goes out only when the re-resolved service equals the locked
  one; otherwise the row stays `Approved` for the next resend and *arr is not called. Without a resolvable target:
  `media_request.no_target` without a send lock.
- Cancel: `request-send` of the resolved service, no lock without a resolvable target (nothing can be sent).
  Decline takes no lock (version check only).
- Accepted window: an admin deleting a target or moving a default between the re-resolve and the send; the
  conditional version updates detect it. A movie and a show with the same catalogue id on one service only serialize
  more.

Quality: a version is 4K when its width is at least 3200 or its height at least 2000 (`VideoQuality.Is4K`). A
version without dimensions is standard.

### Quick request (WebUI)

The request button opens a small menu: "Standard", "4K" and "Custom". Standard and 4K request at once; Custom opens
the request dialog (seasons, advanced choices, quota), and its submit sends the same way.

- Entries: Standard with the request right, 4K with the 4K right, Custom always. Once the title detail
  (`GET /discover/{kind}/{catalogueId}`) is loaded, 4K disappears without a 4K default request target, and a quality with
  nothing left (present or already requested) is disabled with the reason.
- A quick request reads the title detail, then sends `POST /requests` `{ kind, catalogueId, is4K }` to the default request
  target; a show also sends every open season above 0 of that quality. The client checks the draft first (rights,
  presence, duplicates, quota) and sends nothing when the check refuses. The API is unchanged: a native app composes
  the same two calls.
- The button shows the outcome: a spinner beside its text while sending, a check with "Waiting for approval" for a
  `Pending` request and with "Requested" for every other created status, a check with "Already requested" for 409
  `media_request.duplicate` and with "Already on your shelf" for 409 `media_request.already_available` (these mean
  the title is already there or on its way, not an error), and a cross with the error text below the button for
  every other error, including a created `Failed` request. The state is part of the button's accessible name.
- The button keeps its outcome while the page is open, also when the title no longer offers a request; its menu then
  lists what is left. With nothing left it stays inert.
- The page of a movie or show on the shelf uses the same button: a movie offers a quality without a local version of
  it, a show both qualities (missing seasons).
- A show whose only open season is 0 (specials) answers `media_request.season_invalid` on a quick request; Custom
  covers it.

### Actions

| Action | Who | Allowed in |
|---|---|---|
| approve `POST /requests/{id}/approve` `{ version, targetId?, qualityProfileId?, rootFolderPath?, tags?, seasons? }` | admin | `Pending`, `Failed` |
| decline `POST /requests/{id}/decline` `{ version, reason? }` | admin | `Pending`, `Failed` |
| retry `POST /requests/{id}/retry` | admin | `Failed` |
| cancel `DELETE /requests/{id}` | owner: `Pending`, `Failed`; admin: every status | |

- Other states answer 409 `media_request.invalid_state`; a stale `version` 409 `item.conflict`. Of two parallel
  approvals exactly one sends.
- A foreign request answers 404 `media_request.not_found` to a user.
- When the chosen request target was deleted, sending uses the default of the quality without the stored overrides,
  and the view shows `targetFallback`.
- Cancel waits for a send in flight and never calls the backend: a cancelled `Sent` request leaves the entry on its
  service.

### Statuses

`Pending` (waits for approval), `Approved` (approved, sending or to be repeated), `Sent` (the backend reported the
entry with its entry key; *arr: the entry exists and is monitored), `Available`, `Declined`, `Failed` (with
`failureCode`; a failure code of an addon backend is stored as `<addonId>.<code>`, at most 200 characters). Every change publishes the client event
`request-changed` to the owner and the admins; a cancel publishes the status `cancelled` (the row is gone).

## Sending to Sonarr/Radarr

The request backend of `snugshelf.arr` (`Snugshelf.Addons.Arr/Requests`, kinds `sonarr` and `radarr`). Every
backend's send is idempotent: it looks the title up first and never adds it twice, so a repeat after a lost answer
returns the same entry key. Supported: Sonarr v4 and Radarr v5 (API v3). Sonarr v3 refuses `POST series` without a language profile; the request
then fails with `snugshelf.arr.refused`.

Every route and field was checked against the `openapi.json` and the controllers and services of branch `develop`
(D34): Radarr `68dd818a7a`, Sonarr `5c6c271fda`, checked 2026-12-07.

- The existing entry comes first (Radarr `GET movie?tmdbId=`, Sonarr `GET series?tvdbId=`), so a repeated send never
  adds a title twice. A `POST` that times out after *arr created the entry is found by a second lookup.
- An existing entry is changed only through field-level endpoints: Radarr `PUT movie/editor`, Sonarr
  `PUT series/editor`, `POST seasonpass` and `PUT episode/monitor`, never by reading the whole entry and writing it
  back. A concurrent
  cleanup unmonitor of other seasons or fields survives.
- Radarr, new title: `movie/lookup/tmdb`, then `POST movie` with the request target's quality profile, root folder,
  tags, minimum availability, `monitored: true` and `addOptions.searchForMovie` = "search on add".
- Sonarr, new title: `series/lookup?term=tvdb:`, then `POST series` with only the requested seasons monitored, the
  season folder flag and the series type (anime when TMDB has genre 16 with Japanese original language; anime titles
  use the request target's anime profile, root folder and tags). `addOptions.monitor` is omitted on purpose:
  `none` would unmonitor every season.
- Sonarr, existing series: the requested seasons are monitored through `seasonpass`; `seasonpass` leaves the episodes
  as they are, so the unmonitored episodes of those seasons are monitored through `PUT episode/monitor`. Then a
  `SeasonSearch` per newly monitored season with "search on add". The series keeps its series type. A season Sonarr does not know (TVDB
  numbering differs from TMDB) fails with `snugshelf.arr.season_unknown` before any write.
- Shared instance (one instance with a standard and a 4K request target, D145): a 4K request for an entry on the
  standard profile raises the profile to the 4K one (`moveFiles=false`, the root folder never moves). The change goes
  only upward; a standard request for a title with a sent or available 4K request on the same instance answers `media_request.already_available` (judged from the requests, not from the entry's profile in *arr). A title the library sync holds as 4K on that instance answers the same (D148).
- Errors (D180, stored with the addon's prefix): unreachable or 5xx `snugshelf.arr.unreachable`, refused (4xx)
  `snugshelf.arr.refused`, target's service gone `snugshelf.arr.instance_gone`. Requests that failed before D180 keep
  `media_request.arr_unreachable`, `.arr_refused`, `.season_unknown` and `.arr_instance_gone` with their texts. A failed
  request raises the admin notice `media_request.send_failed` until an admin dismisses it.
- Time limit: 2 minutes per send. An approval in a web request can wait that long for its send plus the sends before it; an
  aborted one leaves the request `Approved` and the sync sends it. An entry *arr added after the limit is found by the
  lookup of the retry, never added twice.

### User tag

A request target with "tag requests with the user" (`tagRequestsWithUser`) adds the tag
`snugshelf-<slug of the user name>-<last 8 hex of the user id>` to the entry (lowercase ASCII, other characters
become `-`, at most 40 characters for the slug, `user` when empty; both apps accept only `^[a-z0-9-]+$`). The tag is
looked up by its exact label and created once. After a rename, new requests get a new tag.

Deleting a user never touches *arr: the user's tag stays on the entries. Remove it in Sonarr/Radarr by hand if it
should go.

## Sync and status per quality

- The sync (timer `request-sync`) runs every 2 minutes while `Approved` or `Sent` requests or held entries ("Library
  sync") exist, and shortly after a backend's `QueueChanged` event (15 s quiet, at most 1 min; *arr: the webhook
  events `Grab` and `Download` of a known instance).
- `Approved` requests left over (for example after a restart) are sent again, with the lookup first.
- Per service of an active backend with `Sent` requests: one entry state call with one query per (entry key, content
  kind, requested seasons). Per service with `Sent` requests or held entries: one queue call for those entry keys. The
  download progress (estimated completion) lives in memory only; after a restart the next run rebuilds it. A failed
  service keeps its last snapshot for up to 10 minutes and changes no status; a service that is not active is skipped
  and its requests keep their state.
- Entry states: `Gone`, `Incomplete` (present, the requested content not fully held) or `Complete` (a movie has its
  file; every requested season is fully held; *arr: `episodeFileCount >= episodeCount > 0`). `Sent` becomes `Available`
  only for `Complete` and the title present locally in the requested quality; complete but not yet scanned locally is
  checked at most once an hour.
- `Gone`: `Failed` `media_request.arr_entry_gone`; a deleted service: `Failed` `media_request.arr_instance_gone` (codes
  kept, D170 (6)).
- **Addon data deleted (D174):** "Delete data" of a removed addon ([ADDONS.md](ADDONS.md) 4.3) deletes its services; in
  the same transaction as each service row, the service's `Sent` requests become `Failed` with `FailureCode`
  `addon.data_deleted` (event `request-changed` after the commit). They no longer count as open, so the user can request
  the title again. The sync does not touch `Failed` rows, so it never resends or revives them; approve and retry answer
  409 `addon.data_deleted` before any other check (also in the re-read under the locks), the sync's resend leaves them
  unchanged. Finished requests stay as they are; requests not sent yet only lose their target (`TargetId` null by the
  foreign key) and use the default target like after any target deletion.
- The view of a request carries `visibleToYou`: whether the requester can see the title in a library, so an
  available request in a library the user lacks access to explains itself.

Discover cards, the detail `GET /discover/{kind}/{catalogueId}` and the movie/series page show per quality (standard and
4K) one of `none`, `partial` (some seasons), `requested`, `downloading` (with progress) and `available`:

- `available`/`partial` come from local versions in the libraries the viewer can see. Cards of shows use a simpler
  rule without TMDB episode data (every local episode has a version in that quality); the detail, the request flow
  and the sync use the aired-episode rule.
- `requested`/`downloading` come from open requests of any user and from titles held in Sonarr/Radarr ("Library
  sync"). On a shared instance they are reported only for the requested or derived quality.

## Library sync

Decision D148. Titles that a request backend's services already hold are not offered for request, also when another
request tool or an operator added them directly in Sonarr or Radarr.

- **For every backend (D170 (7)):** the holdings sync (timer `arr-library-sync`, name kept) asks every service of an
  active backend that has a request target for its holdings (entry key, content kind, catalogue ids, quality key, held
  seasons) and stores them per service, ordered by entry key (ordinal); a backend triggers it with `HoldingsChanged`.
  A service that does not answer keeps its rows, an inactive one is not asked and its rows are ignored on read.
  Holdings match a title by (provider, key) of its catalogue id and of the alternate ids the service's backend declares
  for the content kind; the quality is the backend's `HoldingQuality` on read. A held title answers like the rules
  below. The bullets below are the rules of the *arr backend.

- **Held:** a movie that is monitored or has a file. A season when series and season are monitored, or when it is
  complete (`totalEpisodeCount > 0` and `episodeFileCount >= totalEpisodeCount`). A show when at least one season is
  held. Unheld entries are not stored.
- **Timer `arr-library-sync`:** the first run right after the start, then every 15 minutes, and shortly after webhook
  bursts (15 s quiet, at most 1 min) of `MovieAdded`, `SeriesAdd`, `Download`, `MovieDelete`, `SeriesDelete`,
  `MovieFileDelete` and `EpisodeFileDelete`, and after a request target was created, changed or deleted. Only instances
  with at least one request target are read: one bulk entry list each (Radarr `GET /movie`, Sonarr `GET /series`).
- **Storage:** table `ExternalHolding` with one `ExternalHoldingCatalogueId` row per catalogue id (`tmdb`, `tvdb`;
  a series without a TMDB id is found by its tvdb id, D167), rows diffed per instance in one transaction; when the ids
  of an entry change, its catalogue id rows are rewritten. An instance that does not answer
  keeps its rows; rows older than 24 hours are ignored. A change of base URL or path mappings deletes the instance's
  rows, an instance without request targets loses them, deleting an instance deletes them.
- **Quality:** derived when read, from the request targets of the instance. An instance with targets of one quality
  gives that quality. On an instance with standard and 4K targets an entry is 4K when its quality profile is the
  profile or anime profile of a 4K target there, or the profile of a sent or available 4K request on it; a profile
  used by both qualities counts as 4K; otherwise standard.
- **State:** a held title counts like an open request of its quality: `requested` (per season only the held seasons),
  `downloading` with progress while the *arr queue holds its entry. `available` and `partial` stay bound to local
  versions the viewer can see; a title complete in *arr but not visible locally stays `requested`.
- **Matching:** Discover cards match by the catalogue id (TMDB), the detail and `POST /requests` also by the
  alternate ids the backend declares (TVDB for Sonarr).
- **Webhook setup:** for the triggers above the *arr webhook needs On Grab, On Import, On Rename, On Delete (with the file
  deletes) and On Movie Added / On Series Add. Without them changes show up with the next timer run.
- **Known limits:** season numbers are Sonarr's (TVDB numbering), where TMDB numbers differently the per-season state can
  be off, like `snugshelf.arr.season_unknown`. A 4K profile that neither a target nor a request names counts as standard
  on a shared instance. Changing only the monitored flag in *arr sends no webhook, the change shows with the next run.

## Errors

`media_request.*`: `not_found`, `forbidden`, `advanced_forbidden`, `advanced_unsupported`, `quota_exceeded`,
`season_invalid`, `no_tvdb`, `no_target`, `target_invalid`, `duplicate`, `already_available`, `invalid_state`,
`arr_unreachable`, `arr_refused`, `season_unknown`, `arr_entry_gone`, `arr_instance_gone`, notice `send_failed`; the
failure code `addon.data_deleted` (409 on approve and retry; text in `problems.requests.json`, WebUI text in the
`requests` area, D174). An
addon backend's send failure is stored as `<addonId>.<code>`; a failing addon backend gives `addon.handler_failed`.
`no_target` also answers a title of a catalogue provider no active request backend serves (D169 (5), D170). Without
any active catalogue provider or without any active request backend `createRequest` of a Discover title answers 409
`feature.unavailable` (ADDONS.md 9.2); approve, retry and resend of stored requests continue from the stored request
data without a catalogue provider, and the request sync skips its title lookups; approve and retry of a request whose
service is not active answer 409 `feature.unavailable`. Users API: `user.quota_invalid`,
`user.guest_no_requests`. `request.*` stays the generic HTTP layer.
Since D180 the addon `snugshelf.arr` stores `snugshelf.arr.unreachable`, `.refused`, `.season_unknown` and
`.instance_gone`; of the codes above only `arr_entry_gone` and `arr_instance_gone` are still written, by the core sync. A
retry of a request whose target was deleted has no service it belongs to: while no backend is active it answers 409
`media_request.no_target` and writes nothing.

## Data, export and deletion

- Table `MediaRequest` (DATA_MODEL): no item reference, a request names a catalogue title, so purging or merging items
  does not touch it.
- The user export (D101) carries the part `requests` (scope full).
- Deleting a user deletes their requests; requests they decided stay without the decider.

## Native apps in an app store

Decision D147. Apps in Apple's App Store (iOS, iPadOS, tvOS, macOS) let users request titles but never show how a title
arrives (App Store review, guideline 5.2.3):

- No download progress, percentages, estimated completion or the word "download".
- No word of Sonarr, Radarr or "*arr": no request targets, quality profiles, root folders, tags, instance names, and no
  failure code or text that points to them.

| API value | Apple app shows |
|---|---|
| quality state `requested`, `downloading` | requested |
| quality state `available`, `partial` | available (`partial` with the available seasons) |
| request status `Pending`, `Approved`, `Sent` | requested |
| request status `Available` | available |
| request status `Declined` | declined |
| request status `Failed` | failed, with a generic text instead of `failureCode` |

**Store policy on the server (D159 (7)):** the app does not map these values itself. It reports store policy `apple`
in its catalogue, and the server applies the table above to every view document and to every raw operation called
with that catalogue hash (`Snugshelf-Catalogue`): `progress`, `failureCode` and every request target
field `null`, quality state `downloading`/`partial` sent as `requested`/`available`, the request `status` value kept
with the D147 text in `labels.status`, no text naming Sonarr, Radarr or "*arr" or saying "download" ([VIEWS.md](VIEWS.md) section 6.4). An admin
in the app gets the user view of requests. Without the header the API is unchanged: it keeps `downloading`, the
progress and the *arr details. The
WebUI shows `downloading` as "being added" ("Wird hinzugefügt"), never as "downloading".

**As built (M8 server views, D163):**

- **Raw 409 scope:** only the enriched raw operations (among them `listRequests`, `getRequest`, `createRequest`,
  `approveRequest`, `declineRequest`, `retryRequest`, `discover`, `discoverTitle`, `discoverTitleDetails`,
  `listWishes`) answer an unknown catalogue hash with 409 `catalogue.unknown`; every other operation ignores the
  header, so a stale hash never locks the app out of sign-in, images, streams or events.
- **Admin field rule:** independent of the store policy, `targetId`, `targetName`, `qualityProfileId`,
  `rootFolderPath` and `tags` are `null` and `targetFallback` is `false` unless the user is an admin AND the catalogue
  reports the admin capability, in view documents and in raw operations with the header. An admin in the Apple app
  (which never reports the capability) therefore sees no request targets on any policy; without the header nothing
  changes. Under `apple` `targetFallback` is `false` too (a boolean, not `null`), and `RequestView` has no estimated
  completion field.
- **Cancel in `view.actions`:** with the header every `RequestView` carries `view.actions.cancel`
  (`{ url }` of `cancelRequest`) exactly when the caller may cancel it now: an own request in `Pending` or `Failed`, or
  any request for an admin in a client with the admin capability. The `requests` view binds its cancel button to it
  (confirm, then refresh) ([VIEWS.md](VIEWS.md) section 4.4).
- In the request sheet of the views the advanced fields (target, profile, root folder, tags) are admin-only and hidden
  under `apple`, so a non-admin with `canRequestAdvanced` sees none of them in a described view.

## Release consequence

The migration `AddMediaRequests` goes live with the next green `main` on `:edge`. It adds the table and the user
columns and gives every non-guest user `canRequest`. After going live it is reversible only through a restore of a
backup taken before.
