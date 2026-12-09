# Requests from Discover into Sonarr/Radarr

> Part of [../ARCHITECTURE.md](../ARCHITECTURE.md). Decision D146 in [../OPEN_QUESTIONS.md](../OPEN_QUESTIONS.md), request
> targets and instance ownership in D145. Modules `Snugshelf.Integrations` (service, sender, sync) and
> `Snugshelf.Metadata` (titles, availability, watchlist).

Users request movies and series from Discover, or from the page of a title already on the shelf (request in 4K,
request missing seasons). A request goes to the default request target of its kind and quality, or waits in the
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

`POST /requests` `{ kind, tmdbId, is4K, seasons?, targetId?, qualityProfileId?, rootFolderPath?, tags? }`:

1. Rights.
2. The TMDB title (title, year, poster, tvdb id, seasons with aired episodes, anime flag). TMDB down: 503
   `metadata.provider_unavailable`.
3. Shows: `seasons` lists season numbers TMDB knows (400 `media_request.season_invalid`). Season 0 counts only when
   listed; "all" in the dialog means every TMDB season above 0 at request time, future seasons need a new request. A
   show without tvdb id: 409 `media_request.no_tvdb`.
4. Request target: the chosen one (advanced right) or the default of kind and quality. None: 409
   `media_request.no_target`, a chosen one of another kind or quality: 409 `media_request.target_invalid`.
5. Duplicates and presence per quality, over every library (a title in a library the requester cannot see is not
   downloaded again):
   - movies: an open request (`Pending`, `Approved`, `Sent`) of the same quality: 409 `media_request.duplicate`; a
     local version in that quality: 409 `media_request.already_available`;
   - shows: present seasons and seasons of open requests in that quality are dropped. Nothing left: `duplicate`
     when an open request caused a drop, otherwise `already_available`. The answer lists the seasons actually
     requested;
   - a season is present in a quality when every aired episode (TMDB air date up to today) has a local version in
     that quality. A season without aired episodes is never present.
6. Quota, on the seasons actually requested.
7. With the auto-approve right of the quality the request is stored as `Approved` and sent at once, otherwise it
   is `Pending`.
8. The title goes onto the requester's watchlist (the item when one is visible, otherwise a Discover watchlist
   entry); an existing entry stays.

Two users never hold two open requests for the same title, quality and season: the create step runs under the
locks `media-request-user:{userId}` and `arr-request:{kind}:{tmdbId}` (ARCHITECTURE section 9).

Quality: a version is 4K when its width is at least 3200 or its height at least 2000 (`VideoQuality.Is4K`). A
version without dimensions is standard.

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
- Cancel waits for a send in flight and never touches *arr: a cancelled `Sent` request leaves the *arr entry.

### Statuses

`Pending` (waits for approval), `Approved` (approved, sending or to be repeated), `Sent` (the *arr entry exists and
is monitored), `Available`, `Declined`, `Failed` (with `failureCode`). Every change publishes the client event
`request-changed` to the owner and the admins; a cancel publishes the status `cancelled` (the row is gone).

## Sending to Sonarr/Radarr

Supported: Sonarr v4 and Radarr v5 (API v3). Sonarr v3 refuses `POST series` without a language profile; the request
then fails with `media_request.arr_refused`.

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
  numbering differs from TMDB) fails with `media_request.season_unknown` before any write.
- Shared instance (one instance with a standard and a 4K request target, D145): a 4K request for an entry on the
  standard profile raises the profile to the 4K one (`moveFiles=false`, the root folder never moves). The change goes
  only upward; a standard request for a title with a sent or available 4K request on the same instance answers `media_request.already_available` (judged from the requests, not from the entry's profile in *arr).
- Errors: unreachable or 5xx `media_request.arr_unreachable`, refused (4xx) `media_request.arr_refused`. A failed
  request raises the admin notice `media_request.send_failed` until an admin dismisses it.

### User tag

A request target with "tag requests with the user" (`tagRequestsWithUser`) adds the tag
`snugshelf-<slug of the user name>-<last 8 hex of the user id>` to the entry (lowercase ASCII, other characters
become `-`, at most 40 characters for the slug, `user` when empty; both apps accept only `^[a-z0-9-]+$`). The tag is
looked up by its exact label and created once. After a rename, new requests get a new tag.

Deleting a user never touches *arr: the user's tag stays on the entries. Remove it in Sonarr/Radarr by hand if it
should go.

## Sync and status per quality

- The sync runs every 2 minutes while `Approved` or `Sent` requests exist, and shortly after the webhook events
  `Grab` and `Download` of a known instance.
- `Approved` requests left over (for example after a restart) are sent again, with the lookup first.
- Per instance with `Sent` requests: one bulk entry list and the paged download queue. The download progress
  (`size`/`sizeleft`, estimated completion) lives in memory only; after a restart the next run rebuilds it. A failed
  instance keeps its last snapshot for up to 10 minutes and changes no status.
- `Sent` becomes `Available` when *arr reports the content complete (movie has a file; every requested season has
  `episodeFileCount >= episodeCount > 0`) and the title is present locally in the requested quality. Complete in
  *arr but not yet scanned locally is checked at most once an hour.
- An entry gone from *arr: `Failed` `media_request.arr_entry_gone`; a deleted instance: `Failed`
  `media_request.arr_instance_gone`.
- The view of a request carries `visibleToYou`: whether the requester can see the title in a library, so an
  available request in a library the user lacks access to explains itself.

Discover cards, the detail `GET /discover/{kind}/{tmdbId}` and the movie/series page show per quality (standard and
4K) one of `none`, `partial` (some seasons), `requested`, `downloading` (with progress) and `available`:

- `available`/`partial` come from local versions in the libraries the viewer can see. Cards of shows use a simpler
  rule without TMDB episode data (every local episode has a version in that quality); the detail, the request flow
  and the sync use the aired-episode rule.
- `requested`/`downloading` come from open requests of any user. On a shared instance they are reported only for the
  requested quality.

## Errors

`media_request.*`: `not_found`, `forbidden`, `advanced_forbidden`, `quota_exceeded`, `season_invalid`, `no_tvdb`,
`no_target`, `target_invalid`, `duplicate`, `already_available`, `invalid_state`, `arr_unreachable`, `arr_refused`,
`season_unknown`, `arr_entry_gone`, `arr_instance_gone`, notice `send_failed`. Users API: `user.quota_invalid`,
`user.guest_no_requests`. `request.*` stays the generic HTTP layer.

## Data, export and deletion

- Table `MediaRequest` (DATA_MODEL): no item reference, a request names a TMDB title, so purging or merging items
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

The API is unchanged: it keeps `downloading`, the progress and the *arr details; the app maps the values itself. The
WebUI shows `downloading` as "being added" ("Wird hinzugefügt"), never as "downloading".

## Release consequence

The migration `AddMediaRequests` goes live with the next green `main` on `:edge`. It adds the table and the user
columns and gives every non-guest user `canRequest`. After going live it is reversible only through a restore of a
backup taken before.
