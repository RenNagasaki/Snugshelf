# First-party addon snugshelf.youtube (M8)

Implementation plan: [2026-12-29-m8-youtube-addon](../plans/2026-12-29-m8-youtube-addon.md)

## Goal

The YouTube library runs as the first-party addon `snugshelf.youtube` on contract 1.8.0. Clients keep every `/api/v1` path,
answer and problem code, users keep their linked account, bells and watched states, and the image can be rolled back
without a restore.

## Starting point

- Contract 1.8.0 and its host services are live (D177). No addon and no `ILegacyEndpoints` uses them in production yet.
- YouTube is built in: `src/Snugshelf.Integrations/YouTube` (about 2700 lines), `Api/YouTubeEndpoints.cs` (16 operations),
  a built-in library view and settings tab, three core tables, two `ServerSettings` columns, core kinds for the notification,
  the job and three audit entries, an export part, texts, a core lock key and CSP rules.
- `FeedEntryState` rows already carry the source kind `snugshelf.youtube` and need no copy.
- Pattern: `snugshelf.video` (D176), its bundle, test hosts, upgrade and unavailable tests.

## Scope

Points marked (developer) were decided on 2026-12-28 (D177), those marked (plan) by this plan.

1. **Addon project.** `src/Snugshelf.Addons.YouTube` references only `Snugshelf.Addons.Abstractions` and contributes the
   library type `youtube` (no kinds, folders or items; engine `youtube-embed`), the library view, view routes, settings tab,
   notification kind, jobs, timers, audit kinds, lock, housekeeping, user deletion hook, library CSP sources, texts (de, en)
   and the handlers of the 16 operations. Contract `>=1.8 <2`, `storeSchemaVersion` 1.
2. **Operations (developer: codes stay).** The host keeps route, operation id, schemas, authorization, rate limit and
   enriched model in an `ILegacyEndpoints`; the addon answers. Codes `youtube.*` and their core texts stay without prefix. The only
   change in `openapi.json` is an additional 404 where an operation has none today. Without a loaded addon the
   anonymous callback redirects to `/account/youtube?linkError=youtube.oauth_failed` (plan), every other operation answers 404 `addon.not_found`.
3. **Store layout (plan).** User rows: `link` (id, channel id, title, title refresh, feed baseline, client id at link, state,
   reason, linked at, needs-relink since), `mutes` (channel id to time), `seen/<0..f>` (first hex digit of the SHA-256 of the channel id;
   channel id to video id to time, 30 days). User secret `refresh-token`. Global row `oauth-client` (client id), global
   secret `oauth-client-secret`. The copy keeps the id of the old link row; every new link and every relink gets a new id.
   Every change of `link`, `mutes` and `seen/*` writes with `expectedVersion` and repeats on a conflict a bounded number of times;
   only the copy and the callback create `link`, every other writer changes it only while id and expected state still match. Every write
   of `mutes` and `seen/*` checks in the same transaction that `link` still has the id the operation started with, and otherwise writes nothing.
   Before a `seen` row is written, entries over 30 days go; if it still exceeds the value limit, the oldest go until it fits, with a
   log warning. The copy does the same.
4. **Copy at the first load (developer; mechanism by the plan).** Host code copies links, mutes, seen ids and the OAuth
   client, re-encrypts token and client secret, and in the same transaction
   - renames `youtube-video` notifications to `snugshelf.youtube:video` with id, dedupe key, read and deleted marks; on a
     conflict with an existing new row the old one goes,
   - adds `snugshelf.youtube:video` to the switched-off kinds of a user who switched off `youtube-video`; the old name stays
     stored for a rollback,
   - ends queued `youtube-feeds` jobs as `Interrupted`.

   It runs through `AddonStoreUpgradeRunner` as the step from store schema version 0 to 1, after `Configure` and before the
   addon's own upgrade, so version 1 is the marker: once, atomic, repeated after a failure or a restored older database.
   When a later own upgrade fails, the store stays at version 1 and the next start continues from there.
   A failure leaves the addon `failed` for this start and writes nothing. A token that cannot be decrypted gives a link in
   `needs-relink` with `youtube.token_unreadable`; an unreadable client secret counts as not configured, with a log warning.
5. **Old rows (developer: unlink and user deletion clear them).** Tables and columns stay. Old rows of a user are link, mutes,
   seen ids and `youtube-video` notifications.
   - From store schema version 1 on they stay only while the addon store holds a `link` with the id of the old link row (plan).
     The `id` field stays part of the layout in every later schema version until the old tables are dropped. A `link` row that
     exists but cannot be read counts as a match: nothing is deleted, with a log warning.
     The host checks this after `unlinkYouTubeAccount` and after the OAuth callback, and every night for all users, which
     repairs an interrupted request. So a relink clears them too, and no token of a former account stays behind.
   - User deletion keeps deleting them in `SocialUserDeletionStep`.
   - Retention (plan, stricter than D164 because nothing refreshes the old title any more): seen ids 30 days; title and
     channel id 30 days after `TitleRefreshedAt`, or after `LinkedAt` without one; mutes of links in `needs-relink` for 30
     days. It also runs at version 0: the limits win over a copy that has not happened yet.
   - The old token of an unchanged link and the old client secret stay encrypted until the drop task. Its condition goes into the
     roadmap task: the image of this plan has been live for 30 days without a rollback.
   - Changing the OAuth client in the addon leaves the old columns as they are, so a rolled back image finds links and
     client that belong together.
6. **Names (developer).** Notification `snugshelf.youtube:video`; jobs `snugshelf.youtube:feeds` and
   `snugshelf.youtube:notification-check`; audit `snugshelf.youtube:account-linked`, `-relinked`, `-unlinked`; an addon lock per user. The three old audit
   names stay readable in the core because stored entries are parsed by name (plan); nothing writes them any more.
7. **Export (developer: under `addons.snugshelf.youtube`).** `link`, `mutes` and `seen/*` appear there as user rows, never a
   token. Seen ids, feed baseline and client id at link are new in the export and change D164 on purpose (plan): the store exports every
   user row. The part `youTube` goes. Watched states move to `feeds.states` with their source kind like those of every
   other feed addon, so the core exception `TransitionalFeeds` goes (plan).
8. **Views (plan, following VIEWS.md 8.2 and ADDONS.md 5.1).** `library/{id}` stays and is answered by the addon.
   Its sub-pages become `addon/snugshelf.youtube/library/{libraryId}/videos`, `.../channel/{channelId}` and
   `.../playlist/{playlistId}`, because an addon library view has no sub-routes. `settings/youtube` becomes
   `addon/snugshelf.youtube/settings/youtube` with key `addon:snugshelf.youtube:youtube`, listed after the built-in tabs. The old
   routes answer 404 `view.not_found`; the WebUI uses none of them. The library view gives YouTube at most 4 seconds in
   total, because an addon view call is cut at 5 seconds; a list without an answer shows the "unreachable" text, which is
   never cached. Notification details have 3 seconds and then answer without a title.
9. **Notification check (plan).** The step that asks YouTube for vanished videos calls the network, which a housekeeping
   transaction must not do. It becomes a job started by a daily timer, first 15 minutes after the start.
   While the addon is not loaded its own retention pauses; its first run afterwards catches up.
10. **Core gates without the name YouTube (plan).** CSP rules move to `AddLibraryCspSource` with an equal header. The
    import refuses every library whose type has no listed kind, a type not registered now included, with the same status and
    code; clips keep their text, every other type gets a neutral one. The rule message of the cleanup names no type any more. `LibraryTypeNames.YouTube`, `JobKinds.YouTubeFeeds`, `NotificationKinds.YouTubeVideo` and lock rank 36 go.
11. **WebUI (plan).** The YouTube pages stay in `web/src/youtube`. The notification box knows the new kind for icon and
    link to the video; its line and the label of its switch come from the server.
    While the operations answer `addon.not_found` the settings card is hidden and the account page says that YouTube is switched off.
12. **Packaging.** A second `FirstPartyAddon` item, restore layer in the `Dockerfile`, `smoke:image` checks both addons and
    `youtube=snugshelf.youtube`. Type order stays movies, shows, clips, youtube.

**Values that change in public answers:** `addonId` of `youtube` in `GET /library-types` (`null` before), the notification, job and
audit kinds, the export (7), the view routes (8).

### Old and new

| Situation | What happens | Evidence |
|---|---|---|
| Previous image, then new image | copy of scope 4; links work without a new consent | T11 |
| New image, second start | nothing copied, no row changed | T11 |
| New image, then previous image | built-in code reads the old tables: links, mutes and seen ids as of the upgrade, without users who unlinked, relinked or were deleted since; after 30 days also without seen ids and account title. Watched states are shared and current. Bells, links and client changes made in the new image are missing. The YouTube notifications of the box are not listed; videos published in the last 7 days may be notified again. A switched-off kind stays off | T11 (old rows and old names), by hand (real image) |
| Previous image again, then new image | no second copy: the store as it was before the rollback counts. An account unlinked meanwhile turns to `needs-relink` at its next use; a link made meanwhile has to be made again and its old row goes at night. Watched states stay. `youtube-video` notifications of that time stay hidden until unlink, the nightly check (for a user whose old rows go) or the 90 day retention, a queued `youtube-feeds` job fails without a handler. There is no way to take over the other state of the previous image; "Delete data" there must not be used, it deletes the shared watched states | T11 |
| Restore of a backup from before the upgrade | no addon row, so the copy runs again | T11 |
| Later version with store schema 2 straight from the previous image | copy to version 1, then the addon's own upgrade | T1 |
| Old open WebUI tab, new server | paths and codes unchanged; a new notification shows its server text and links to the library; with `youtube-video` switched off, saving notification switches answers 400 until the tab is reloaded | T9d |

## Out of scope

- Dropping the old tables and columns and the readers of old names (own roadmap task).
- A second copy or a merge after a rollback; `snugshelf.tmdb`, `.nfo`, `.arr`, `.plex`; settings forms; Backlog items
  (hiding subscriptions included); a contract change. If a task needs one, it stops and reports.

## Acceptance criteria

- [x] `Snugshelf.Addons.YouTube` references only `Snugshelf.Addons.Abstractions` (`Layering` green), `src/Snugshelf.Integrations/YouTube`
  is gone. An architecture test finds "YouTube" in any case in identifiers and string literals (not in comments) only in the
  files of an explicit list: the addon; the host operations with schemas, codes and registration; `Views/Enrichment/**` and
  `ModelRoutes`; the engine name in contract and host; the data copy and old-rows check; old entities with configuration,
  `SnugshelfDbContext`, user deletion and migrations; old audit names; core texts of the codes; `WebUiPages`; `LogMasking`; trailers
  (`ExternalLinks`, their view builders, settings, CSP, Metadata); OpenAPI descriptions of other operations, which stay because of the next criterion.
  T9b fixes the list; an entry outside these groups is reported to the developer.
- [x] `openapi.json` before and after differs only by added 404 responses of YouTube operations; `openapi:breaking` needs no
  allowlist entry; `npm run api:check` is green.
- [x] The YouTube host tests, rewritten to use only HTTP and stored data, are green against the built-in code before the cut
  and against the addon after it with the same expectations, except the changes of scope 6 to 9; both providers.
- [x] Copy (both providers): every link field, mute, seen id and the OAuth client arrive with their values; the copied token
  refreshes access without a new consent; unreadable token, unreadable secret, queued job, switched-off kind and
  notification conflict behave as in scope 4; a copy that throws leaves every row unchanged and the next start repeats it.
- [x] The matrix rows that name T1 or T11 are host tests on both providers.
- [x] Concurrent writers lose nothing: title refresh against needs-relink, client change against callback, two bell toggles, toggle against
  pruning, a late write after unlink and link, a state write against unlink.
- [x] Unlink deletes store rows, secret, states, notifications and the old rows and revokes the token; a busy or failed unlink deletes no
  old row; the nightly check removes old rows left by an interrupted unlink; a relink clears them. Deleting a user does the same and revokes after the commit.
- [x] The retention of scope 5 holds on old rows, checked one day before and after each limit, also at version 0 and without `TitleRefreshedAt`.
- [x] No answer, log line, audit entry or export contains a refresh token, access token or client secret (existing checks
  extended to the addon paths and the copy).
- [x] Golden documents change only by the routes and the settings tab of scope 8, the notification kind and `addons-changed` in
  `staleOn`; each changed file is listed with its reason in the commit.
- [x] With a YouTube that does not answer, `library/{id}` answers 200 within 5 seconds with the "unreachable" texts,
  and the notification list answers with the generic line.
- [x] One user with 1000 subscribed channels finishes the first and the second feed run on both providers without a transaction timeout;
  the times are in the report.
- [x] The `Content-Security-Policy` header is byte-equal to before with and without a YouTube library and trailers.
- [x] ADDONS.md 9.2, row YouTube, with the addon disabled at the start (both providers): links, mutes, seen ids and states
  stay, nothing calls YouTube, the library is hidden from non-admins, operations answer 404 `addon.not_found`, the callback redirects;
  enabled again everything is back.
- [x] A server with an empty bundle starts and lists no library types.
- [x] The server build writes both packages; the image builds for amd64 and arm64 on the Docker host; `smoke:image` fails
  without the YouTube package (shown once); `first-party-pack.test.mjs` is green, run on its own.
- [x] `youtube.spec.ts` and the notification web tests are green.
- [x] By hand before the push: an image of the plan branch on a copy of an existing `/config` with a linked account shows
  subscriptions and new videos without a new consent and no open notice; the previous image on the same copy does so too. Nobody unlinks on the
  copy: that would revoke the real token.
- [x] D178, ADDONS.md, VIEWS.md, DATA_MODEL.md, ARCHITECTURE.md, DEPLOYMENT.md, a TESTPLAN section and the CLAUDE.md files
  are updated.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the plan branch, all IntegrationTests green in four parts.

## Post-merge checks

- The origin/main pipeline of the merge commit is green, including `smoke:image`, `license:check` and `e2e`.
- On the first `:edge`: `/admin/addons` shows `snugshelf.youtube` as loaded and built in, no open notice; the linked account
  shows its subscriptions; the next `snugshelf.youtube:feeds` run succeeds; unlink and link once.

## Open questions

None that block. The points marked (plan) are proposals the developer confirms with the OK, above all the one-time copy after a
rollback (matrix, row 4), clearing the old rows also on a relink (5), the new view routes and tab position (8), and the export of
seen ids and of the watched states under `feeds.states` (7).
