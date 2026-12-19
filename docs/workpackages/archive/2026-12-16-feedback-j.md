# Feedback J: YouTube per user and detail page findings

Implementation plan: [2026-12-16-feedback-j](../plans/2026-12-16-feedback-j.md)

## Goal

Close the developer findings on `:edge` of 2026-12-13 (ROADMAP M7 "Feedback J"). YouTube becomes the user's own
YouTube: a user links the own YouTube account, and the YouTube library shows that account live (subscriptions,
playlists, channel uploads, new videos of the subscriptions) with continuous play and notifications per channel. The
detail page, For You and a few layout details get the fixes the developer asked for. The plan lands before M8 wave 2,
so its YouTube-per-user tables are part of the neutral-table mapping of wave 2 (ADDONS.md section 6). Views a native
client also gets stay in step with the WebUI (server views of D163).

## Starting point

- `main` at cd630c25 (M8 wave 1 server views, D163), not yet pushed.
- YouTube library of Feedback I (D155 (i)): users follow channels by URL or id (`@handle` with an admin Data API key);
  `YouTubeChannel`, `YouTubeFollow`, `YouTubeVideo`, `YouTubeVideoState`; RSS feed ticker every 30 min (`youtube-feeds`)
  with an admin notice after 3 failures; optional one-time subscription import over Google OAuth (token dropped);
  every follower gets `youtube-video` notifications; watch page with the `youtube-nocookie` embed and the postMessage
  protocol (`src/Snugshelf.Integrations/YouTube/CLAUDE.md`, `web/src/youtube/CLAUDE.md`). Server views: YouTube
  library builder `Views/Kinds/YouTube/` with the sub-route `videos`. `docs/DEPLOYMENT.md` describes the Google
  client setup for the import.
- Plex self-import lives on `/account/plex` (nav group `settings`, `web/src/routes/import.tsx`).
- Detail page (`web/src/item/detail/`): `SeasonPicker` always opens the first season; `PlayAction` is an icon-only
  button with the fixed label "Abspielen"/"Play"; the player always resumes from `userState.positionTicks`; the
  poster has no progress bar. `GET /items/{id}/play-target` returns only `{ itemId }`. The server views pick the
  season of the last played episode and show Resume plus From start (`VideoSections`), computed only there;
  `detailHeader` binds only `title, subtitle, meta, overview, poster, backdrop` (`BlockCatalogueV1`).
- Item editor and every other `showModal` dialog lock no background scroll; the only lock is the player window mode.
- `.actions` rows mix 44 px inline-flex icon buttons with inline-block text buttons and the 46 px `.play-action`; the
  integration card footer has no top margin.
- "Ueberrasch mich" on For You is a full filter bar; the server views home section is already compact.

## Scope

Developer decisions of 2026-12-16 are binding (session decisions; recorded as D164 amending D155 (i)):

1. **Linking is the only way.** A YouTube library shows the signed-in user's linked YouTube account. Following by URL,
   id or handle, the tables `YouTubeFollow`, `YouTubeChannel`, `YouTubeVideo`, the admin Data API key and the
   one-time import are removed; the migration drops existing follows. Without a link the library shows only the
   link prompt (or, without a stored Google OAuth client, a hint that the admin has to store one). No Snugshelf-side
   emulation of YouTube data.
2. **Link.** On `/account/youtube` (nav group `settings`, after `/account/plex`): consent with `access_type=offline`,
   `prompt=consent`, scope `youtube.readonly`, PKCE and server-side `state`; the refresh token is stored per user,
   encrypted with Data Protection (purpose `youtube-account`), never returned, logged or exported. The link belongs
   to the user, not to a library: every YouTube library the user can see shows it. Unlink revokes the token at Google
   (best effort) and deletes the link and everything stored for it (mutes, seen ids, watched states). A refresh
   answered with `invalid_grant`, `invalid_client` or `unauthorized_client`, an undecryptable token or a removed or
   changed OAuth client marks the link `needs-relink` with its own reason code; after 30 days in `needs-relink` the
   stored API data of the link (own channel id and title, refreshed daily while active) and the user's mutes are
   deleted. User deletion revokes best effort after the commit. Link, relink and unlink write SecurityAudit entries
   (no token content).
3. **Live data.** Subscriptions (`subscriptions.list mine=true`), own playlists (`playlists.list mine=true`,
   `playlistItems.list`), channel uploads (the channel's uploads playlist from `channels.list part=contentDetails`)
   and video details (`videos.list`) come from the Data API with the user's access token at request time, held in
   bounded memory caches (subscriptions and playlists 10 min, uploads and video details 1 h; access token until 60 s
   before expiry). Nothing of it is written to the database.
4. **New videos.** The feed "new videos of my subscriptions" and the notifications read the free RSS feed of each
   subscribed channel (no Data API quota), cached in memory 30 min per channel with conditional requests. A ticker
   every 30 min reads the subscriptions of every active link (snapshot refreshed at most every 6 h) and the feeds,
   and creates a `youtube-video` notification for every new video of a channel whose bell is on, published after
   the link, after subscribing and within the last 7 days. Only seen video ids are stored (per user, for
   deduplication, kept while the feed lists them and 30 days after). Notification texts (title, channel,
   thumbnail) are resolved at read time from the cache or `videos.list`; a video YouTube no longer knows is hidden
   and deleted, a transient failure shows a generic text, and the unread count stays a plain count. Channel
   avatars come from YouTube's image hosts, which the CSP allows while a YouTube library exists.
5. **Bell per channel.** Every subscription notifies by default; a Snugshelf bell per channel switches it off and on
   again (stored as a per-user mute). The global switch "YouTube-Videos" in the notification settings stays.
6. **Channel page and playlists.** A page per subscribed channel with all uploads (newest first by video publish
   time, paged) and a page per own playlist; both play in the embedded player.
7. **Continuous play.** The watch page knows its source list (feed, channel, playlist). When a video ends, the next
   one of the same list starts after a 5 s countdown that can be cancelled (feed and channel: the next older video
   not watched; playlist: the next position). The server answers the next video, so native clients get the same order.
8. **Watched state** and position per video stay Snugshelf data per user (resume, next not watched).
9. **Detail page.** The series detail page opens the season of the last played episode (else the season of the play
   target, else the first). The primary play button shows icon and text: "Abspielen"/"Play", or "Fortsetzen"/"Resume"
   when the target has a position and is not watched; beside Resume a text button "Von vorn"/"From start" starts at
   0. The detail poster shows a progress bar of the target; for a show or season, season and episode of the target
   stand below the poster. One server computation (play target with season, numbers, resume state, position,
   runtime, season to open) feeds the WebUI and the server views.
10. **Compact "Ueberrasch mich".** On For You and the library Start tab a rectangular tile (larger than one row):
    title, hint line, dice button, filter button opening a popover with today's filters, active filters as chips.
    The server views section keeps its compact shape with the same hint text.
11. **Layout fixes.** Opening the item editor (and every other modal dialog) locks the background scroll until it
    closes; one shared dialog hook replaces the repeated `showModal` effects. The integration card footer gets space
    above it. Icon and text buttons in one action row share the centre line and the 44 px height.
12. **Neutral-table mapping.** ADDONS.md section 6 maps the new YouTube tables and drops the rows of the removed ones.

## Out of scope

- M8 wave 2 (addon installation, neutral tables, `IViewContributor`), the M8 task "Server-localized problem
  details", the WebKit backlog.
- Watch Later and watch history (the Data API does not expose them), liked videos, comments, likes, uploads, any
  write to the YouTube account (scope stays `youtube.readonly`); downloading or re-serving YouTube media; background
  or picture-in-picture play; YouTube for users without a link.
- A per-user setting to switch the countdown off; editing playlists in Snugshelf.

## Acceptance criteria

- [x] Link: start, callback and the encrypted refresh token per user on both providers; no answer, log line
  (`CapturingSink`) or export contains the token; unlink calls revoke once and leaves 0 rows of the user in
  `YouTubeAccountLink`, `YouTubeChannelMute`, `YouTubeSeenVideo`, `YouTubeVideoState`; a failed revoke still deletes;
  each failure class sets `needs-relink` with its reason code; link, relink and unlink write their SecurityAudit kind; a client id change marks every link `needs-relink`;
  after 30 days in `needs-relink` the channel title is gone (tests with a fake Google and a fake clock).
- [x] Removal: following by URL, the follow, channel and video tables, the admin API key and the one-time import are
  gone from code, API (listed in `docs/api/breaking-allowed.txt`), WebUI, views and docs; the migration drops the
  tables and the key column on both providers (upgrade test).
- [x] Live data: subscriptions, playlists, playlist entries, channel uploads and video details come from the fake
  Data API with the bearer token, a repeated request inside the cache time makes no HTTP call, after it one;
  private and deleted playlist entries are skipped by `status.privacyStatus`; `quotaExceeded` answers
  `youtube.quota_exceeded` and makes no further Data API call until the next reset (fake clock).
- [x] New videos and bell: a ticker run with two subscriptions, one muted, creates notifications only for the
  unmuted channel's new videos, none for videos already seen (also after 30 days while still in the feed), none for
  entries published before the link or the subscription; the bell toggles per channel; a notification whose video
  YouTube no longer knows is hidden and deleted, during `quotaExceeded` it is listed with the generic text
  (integration tests on both providers).
- [x] Watch page and continuous play: a video of the feed, a channel page or an own playlist opens, stores position
  and watched state; the next-video endpoint answers the right entry for feed, channel and playlist, 204 at the end
  or when the current video is not in the list, 404 for a foreign source; the page counts down 5 s, can be cancelled,
  and navigates with `autoplay=1` (web test, E2E with the stubbed player).
- [x] Server views: the YouTube library view shows the link prompt without a link, otherwise subscriptions with the
  bell toggle, new videos and playlists; sub-routes `library/{id}/channel/{channelId}` and
  `library/{id}/playlist/{playlistId}`; the `youtube-embed` action carries `from`; `settings/youtube` describes the
  link with a `handoff` for the consent and `call` unlink (ViewTestKit tests).
- [x] Play target: `GET /items/{id}/play-target` answers season id, season and episode number, resume state,
  position, runtime and the season to open; `VideoSections` uses the same service; tests for movie, show (last played
  season, play target season, specials only, no playable episode), season and episode.
- [x] Detail page: series open the season to open; the play button reads "Abspielen" or "Fortsetzen" with "Von vorn"
  by state and "Von vorn" starts the player at 0; the poster shows the progress bar and, for shows and seasons,
  season and episode below (web tests, E2E); the server view `detailHeader` carries the same progress and caption
  (catalogue props, fallback, ViewTestKit).
- [x] Compact "Ueberrasch mich": tile with dice, filter popover and chips on For You and the library Start tab, filters
  remembered per user and place (web tests, E2E); the home view section shows the same hint.
- [x] Layout: the background does not scroll while the item editor or another modal dialog is open, nested dialogs
  and the player window mode keep their locks independently (hook test, E2E); the integration card footer has at
  least 16 px above it; icon and text buttons in one action row share the centre line within 1 px (E2E on the detail
  page and an integration card).
- [x] Docs: D164 in `docs/OPEN_QUESTIONS.md` (the `_DE` snapshot ends at D156 and is not maintained); ADDONS.md section 6 and 2.2, DATA_MODEL.md, ARCHITECTURE.md
  section 7, DEPLOYMENT.md (link setup, publishing status, privacy policy content, quota estimate), `docs/sprache.md`
  (bell symbols, new terms, obsolete texts), VIEWS.md 6.3, 6.4, 6.5, 6.6, 7.2, 8.2, 8.3, 9, `docs/README.md` routing,
  TESTPLAN section "Feedback J" and the unit `CLAUDE.md` files describe the new shape; `npm run api:check` green.
- [x] Design canvas: detail page, For You, YouTube library, channel page and account page updated;
  `design-cli status` reports synced.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the final plan tree; migrations exist for both providers.

## Post-merge checks

- After the developer's push: the origin/main pipeline of the merge commit is green (qualified CI); red means a fix
  commit on `main`.
- `docs/release/TESTPLAN.md` status reported for the migration (release check): the manual Google items stay open
  until run against a real client.

## Open questions

None. (Settled with the developer on 2026-12-16: linking only, live data, RSS for new videos, bell per channel as a
Snugshelf mute, watched state stays, unlink deletes everything, notifications hide only permanently gone videos,
YouTube image hosts allowed in the CSP, the policy reading recorded in D164, SecurityAudit for link changes. The bell symbols `bellRing`/`bellOff` beside the
reserved `bell` are part of the plan OK.)
