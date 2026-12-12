# Feedback I: edge findings of 2026-12-12

Implementation plan: [2026-12-12-feedback-i](../plans/2026-12-12-feedback-i.md)

## Goal

The developer's findings on `:edge` of 2026-12-12 (numbering of that session, 17 excluded), in ONE plan with waves
(developer decision 2026-12-12: one plan, not several):

1. Home carousel "Auf deinem Regal": the backdrop is cropped too high; faces are cut at the top (Django Unchained,
   Halb Tot, Heute ich... morgen Du!).
2. Theme music does not play for movies that clearly have one (Pirates of the Caribbean).
3. Trailers in the user's audio language (playback settings on `/account`) when available.
4. Users set their own avatar, animated GIFs included, cropped on upload.
5. Users write a review in addition to the rating.
6. Users recommend a title to other users; the recipient sees it in its own block on For You and in the
   notification box.
7. Notification box top right next to the profile: recommendations, an available request, a new episode of a show
   on the watchlist (and new YouTube videos, finding 14); each kind switchable per user.
8. Admins fix a match from an admin content overview (switch per library, row click opens the detail page, a
   "Korrigieren" button per row) and from the detail page.
9. The back button of a detail page returns to the previous screen (e.g. search results), not the library page.
10. Plex import also brings Plex users (map to a user or create one) and watchlists; alternatively users import
    their own Plex data after signing in to Plex once.
11. The Discover detail page and the library detail page become one page; only actions and page-specific sections
    differ.
12. The overflow row of "Griffbereit" ("Mehr zum Weiterschauen") looks like a separate block.
13. Live TV never turns a watched item into a partly watched one.
14. YouTube library: follow creators, new videos land in the notification box, watch them in Snugshelf through the
    official embedded player only (no download, no re-serving).
15. Audio output device choice in the player where the browser allows it.
16. Downmix follows the chosen output device (not a separate setting).
18. A server avatar (logo) uploaded by an admin replaces the Snugshelf mark top left (covers the "logo upload" left
    out by D116 (5)).
19. "Ueber" (About) is the last sidebar entry, below the Verwaltung group, visible to everyone.
20. "Fertig" in sidebar customizing becomes a check-mark icon button on the row of "Zuruecksetzen".
21. New rule tightening D153: a button shows an icon unless no universally self-explanatory icon exists; every
    button of the app is checked, the developer approves the list of buttons that keep their text.
22. The sidebar main list gets the heading "Regale" / "Shelves"; the customize pencil sits at the end of that heading
    row.
23. Library tabs Start, Stoebern, Regal, Kollektionen, Genres.
24. "Ueberrasch mich" block on For You and on each library Start tab; the home page is called "For You" everywhere.

Developer decisions 2026-12-12 (this session, recorded as D155 in `docs/OPEN_QUESTIONS.md` by the plan):

- (a) Roadmap: new M7 task; the merge also ticks M5 "Collections" and the backlog item "WebUI home: plan the design
  template elements without function (watchlist, mood tile, surprise me, trailer)". The addon architecture (17) is
  noted under "Afterwards" as its own later milestone.
- (b) 12: the overflow row loses its heading (no rename).
- (c) 2: cause found read-only: a movie gets a theme only from a local `theme.mp3|m4a|ogg` in the folder of its
  first file; the remote source (`tvthemes.plexapp.com`, TVDB id) covers series only and is off by default (D125).
  Movies stay local-only; the lookup also checks the parent folder (collection folder), the scan re-detects a new
  theme file, the admin settings explain it. Rejected: Apple Music/iTunes 30 s previews (licensed only to promote
  store content, "not for entertainment purposes", need a store badge); ThemerrDB (YouTube links, a download breaks
  the YouTube terms).
- (d) 16: when the browser cannot report the channel count of the device, the fallback is stereo (2).
- (e) 7: episode notifications have two kinds, "aired" (TMDB air date) and "on the shelf" (scanned in), each
  switchable.
- (f) 5: a review is visible to every user who can see the title; its author edits and deletes it, admins delete
  it; guests do not write reviews.
- (g) 6: a recommendation carries an optional note (at most 500 characters), goes to one or more users who can see
  the title (library access, age rating), and is possible for Discover titles not on the shelf.
- (h) 10: both paths. Admin: map a Plex account to a user or create a new user (invite link, name and avatar from
  Plex) and take watchlists along where Plex shows them. Self-import: a user signs in to Plex once (PIN flow) and
  imports their watchlist, playlists, watched state and ratings; the token is discarded afterwards.
- (i) 14: users follow channels by URL or handle without a Google account; new videos come from the channel RSS
  feed (no Data API quota); when an admin stores a Google OAuth client, users can additionally import their
  subscriptions once. Library type `youtube`; channels and watched state per user; official embedded player only.
- (j) 23: "anime" is a content switch on movie and show libraries (no own library type); the current season comes
  from AniList and is matched to TMDB through the community mapping Fribb/anime-lists, with a TMDB title search as
  fallback.
- (k) 23: collections are shared (created by admins, seen by everyone with access) and personal (each user), both
  manual or smart (saved filter); TMDB/NFO collections stay automatic.
- (l) 13: Live TV may move the position of a started item forward, never backward; a watched item stays untouched.
- (m) 21: the audit list of buttons that keep their text is a checkpoint inside the plan; the icon rollout starts
  only after the developer's OK of that list.
- (n) 4/18: the user avatar is square; the server avatar has a free aspect up to 4:1 (logo with lettering); the
  crop runs on the server so animation survives.

Developer decisions after the plan review (2026-12-12):

- (o) 10: "create user" extends the invitation: an invitation can carry a preset name, a preset avatar and the Plex
  account (import source + account key); the user row is created when the invitation is redeemed (the redeemer may
  change the prefilled name), and the redemption sets the account mapping; history and watchlist of that account are
  imported by the next import run. Rejected: creating the user up front with a one-time account code.
- (p) 10: the self-import works only against Plex servers the admin configured as an import source (records hang on
  that source); other servers are listed as not available; the watchlist (held by plex.tv) works always.
- (q) 14: following by channel URL (`/channel/UC...`) or channel id works always; `@handle` and `/@handle` URLs only
  when an admin stored a YouTube Data API key (`channels.list` with `forHandle`, 1 unit). Rejected: reading the
  channel page (scraping, YouTube Developer Policies III.E.6).
- (r) The backlog item on the design template elements is ticked, the mood tile stays as a new backlog line;
  `/config/avatars` joins the nightly backup; AniList (free for non-commercial use) and Fribb/anime-lists (no license
  file, downloaded at runtime by each server, never redistributed) are accepted, the license status is documented with
  its date in `docs/DEPLOYMENT.md`.

- (s) 23: the collection condition of deletion rules matches TMDB/NFO collections and shared admin collections
  (manual and smart); personal collections never act in rules and are never shown to other users (facets, item view,
  rule editor suggestions).

Plan choices settled by the review (no developer decision needed, recorded in D155): retention through housekeeping
steps (core rule); the server logo lives in `Appearance` (D116 (3)/(5)) and is served unsigned and versioned so the
login page shows it; the anime switch is a library setting validated by an `ISettingsValidator` of the video library types (no core column);
"For you" / "Fuer dich" keeps the glossary spelling; Discover seasons come from the existing title endpoint (D149 (1));
the minimum rating of "Ueberrasch mich" filters `Item.Rating` (0-100, TMDB or NFO; the UI offers 0-10).

## Starting point

Read-only analysis of 2026-12-12 (main at 56fa85a):

- **Carousel (1):** `web/src/browse/HomeBlocks.tsx` `StageSlide` renders `<Image ratio="backdrop" className="stage-image">`
  inside `.stage` (27.5rem high, `browse/browse.css`); `.media-img` uses `object-fit: cover` (`ui/media.css`); no
  `object-position` anywhere in `web/src`, so the crop is centered. The same holds for `ui/PageBackdrop.tsx`.
- **Theme (2):** `src/Snugshelf.Metadata/Refresh/MetadataRefresher.cs` `ApplyThemeAsync` (movies: folder of the first
  file; shows: show folder), `src/Snugshelf.Metadata/Themes/ThemeFiles.cs` (`FindLocal`, download only for
  `ItemKind.Show` with `ThemeDownload`), served by `GET /items/{id}/theme`; web `ItemThemeMusic` on every detail page.
  Theme detection runs only during a metadata refresh.
- **Trailers (3):** only on Discover: `TmdbClient.GetTitleDetailsAsync` (`TmdbClient.DiscoverDetails.cs`) requests
  `include_video_language={server language},null,en`; `DiscoverService` caches 30 min per (kind, tmdbId, language);
  the language is the server language. The user's audio language is `PlaybackPrefs.AudioLang`
  (`Core/Playback/PlaybackModels.cs`, JSON column `User.PlaybackPrefs`).
- **Avatars and logo (4, 18):** none. `ProfileMenu` (`web/src/routes/root.tsx`) shows initials; `BrandMark` is a fixed
  SVG plus the server name. Images: SkiaSharp in `Snugshelf.Metadata` (`Images/ImageStore.cs`); an upload pattern
  exists for channel logos (`PUT /channels/{id}/logo`, `ChannelLogoFiles.cs`: temp file then move, signed URLs).
  FFmpeg is installed in the image (jellyfin-ffmpeg).
- **Ratings (5):** `UserItemState.Rating` (0-100), `PUT /items/{id}/state`, stars in `web/src/item-state/`. No reviews.
- **Notifications (6, 7):** only admin notices (`AdminNotice`, `/admin/notices`, SSE `notice`). Watchlist:
  `UserItemState.WatchlistAddedAt` (D122) and `WatchlistWish` (D127). Requests: `Integrations/Sync/RequestSync.cs`
  sets `Sent -> Available` and publishes `RequestChangedClientEvent`.
- **Fix match (8):** `POST /items/{id}/match`, `GET /items/{id}/match/candidates`, `GET /libraries/{id}/unmatched`;
  UI `FixMatch` and `AdminUnmatchedPage` in `web/src/pages/metadata.tsx` (`/admin/unmatched`). No content overview,
  no entry on the item page.
- **Detail pages (9, 11):** `web/src/item/detail/ItemDetailView.tsx` (facts, slots, seasons/episodes, credits,
  versions; `BackToShelf` links to `/library/$id`) and `web/src/discover/DiscoverDetailPage.tsx` (back link to
  `/discover`, request, watchlist, TMDB rating, trailers carousel, gallery, cast and crew; no seasons).
- **Plex (10):** `src/Snugshelf.Import/Plex/` reads items, history and per-account state; accounts from `/accounts` and
  plex.tv `shared_servers`; `ImportAccountMap` maps accounts to existing users; the import never creates users
  (`docs/features/IMPORT.md`). No watchlist import. Research 2026-12-12: watchlists only through unofficial endpoints
  (`discover.provider.plex.tv` with the user's own token; friends through `community.plex.tv` GraphQL with the owner's
  token, subject to the friend's privacy setting); PIN sign-in through `plex.tv/api/v2/pins`; plex.tv answers 429 and
  may lock out for long periods.
- **Home (12, 23, 24):** `ContinueWatching` puts overflow rows into a `HubRow` titled `home.continueMore`. `IHomeHub`
  (`Data/Home/IHomeHub.cs`): featured, recently-added (per library), continue watching, next up, watchlist, soon
  deleted; only featured and recently-added know libraries; `GET /home` has no library parameter. Section switches
  are browser-local (`browse/shelves.ts`, `pages/sections.tsx`, D129).
- **Live TV progress (13):** live HLS `LiveViewerProgress.cs` and stitch sessions both write through
  `Streaming/Progress/ProgressSink.cs` (`UserItemState`, one `PlayEvent` per session; D140).
- **Audio (15, 16):** `web/src/player/deviceProfile.ts` hard-codes `maxChannels: 6` for aac and ac3, no output device
  code; `PlaybackDecider` (reason `AudioChannelsExceeded`, `audioChannels = Min(source, target)`); `HlsCommand` adds
  only `-ac N` (FFmpeg default downmix). Live channels force stereo (`ProgramCommand`).
- **Sidebar (19, 20, 22):** `web/src/ui/sidebar/SidebarList.tsx` (D150): `.sidebar-tools` row with the pencil, reorder
  mode ends in `.sidebar-reorder-actions` (text buttons Done and Reset); `.sidebar-foot` holds Account, About and the
  Admin button (`routes/root.tsx`).
- **Library page (23):** `pages/browse.tsx` `LibraryPage` -> `browse/LibraryGrid.tsx`, no tabs; filters genre, years,
  watched, resolution; the facets endpoint already returns tags and collections; no person filter. Library types:
  movies, shows, clips. Anime exists only as a Discover category. `Collection`/`ItemCollection`
  (`Core/Entities/Metadata.cs`) are filled from NFO `<set>` and TMDB `belongs_to_collection`, no API or page.
  Discover lists: trending, popular, top rated, now playing (`tv/on_the_air` for shows), upcoming; anime through an
  animation filter.
- **Buttons (21):** D153 rule in `docs/sprache.md` "Icon buttons" (symbol table, list of cases that keep text).
- Seams and rules checked by the review: endpoint groups and module registrations in `src/Snugshelf.Server/SnugshelfHost.cs`;
  item slots in `web/src/item/slots.ts` (`actions`, `panels`, `banner`, `cardActions`, `header`); every client event
  type needs a rule in `Server/Events/EventVisibility.cs`; retention only in housekeeping steps; items only through
  `VisibleItemsFor`; `MetadataLinks.SetCollectionAsync` replaces all collection links of an item and finds collections
  by `NameKey`; `Metadata/Housekeeping/OrphanMetadataStep.cs` deletes collections without links; `LibraryService`
  refuses libraries without folders; `Invitation` holds only presets (role, guest, age, libraries); `ImportRecord`
  hangs on an `ImportSource`; auth is header-only (D17), so a browser redirect carries no user; the backup archive
  holds the DB dump and `keys/`.
- Decisions up to D154 (`docs/OPEN_QUESTIONS.md`); TESTPLAN up to section 23; latest migration
  `20261210105520_AddHomeCarouselChoice`.

## Scope

**Shell and navigation**
- Carousel and page backdrop crop with a focal point in the upper part (`object-position: 50% 25%` as the start
  value, checked on the three named titles at 1440 and 390 px); the same rule for `PageBackdrop`.
- Griffbereit overflow row dropped (developer 2026-12-12: the large entry and the three beside it are enough).
- Sidebar: heading "Regale" / "Shelves" above the main list in the style of the group headings; the pencil at the end
  of that row (`.sidebar-tools` goes away); edit mode shows reset (`restore`) and done (`check`) as icon buttons in the
  same row. "Ueber" becomes the last sidebar entry for everyone, after the Verwaltung entry.
- Notification bell top right next to the profile (count badge for unread, panel with the list, mark read, mark all
  read, delete, open target); user avatar in the profile button; server logo in place of `BrandMark` when set.
- "Fuer dich" / "For you" (glossary spelling) as the name of the home page in every string, title and doc (Navigation D
  renamed the nav entry; remaining mentions follow). Glossary rows for "Regale" (heading of the main sidebar list),
  "Regal" (library tab: the grid) and "Start" (library tab), so they are not read as the library or the home page.

**Detail page (one page, 3, 8, 9, 11)**
- One detail layout for library items (movie, show) and Discover titles: hero, facts (TMDB rating, age rating),
  summary, actions, trailers carousel, gallery, cast and crew, seasons (Discover shows from TMDB seasons, library shows
  with the existing picker and episodes), reviews (library items), page-specific sections (versions, show prefs, keep
  mark for library items; request status for Discover). Library items get trailers and gallery from TMDB through their
  TMDB id (`GET /items/{id}/extras`, cached like Discover details; empty when the item has no TMDB id, TMDB is not
  configured or TMDB fails). Discover show seasons come from the existing title endpoint `GET /discover/{kind}/{tmdbId}`
  (D149 (1)).
- Trailer language: order user audio language (`PlaybackPrefs.AudioLang`, when it names a language), server language,
  English, original language, no language; ranked by that order first, then official, then newest; the cache key
  holds the effective language list.
- Back: history back when the previous entry is inside the app, else the library page (library items) or Discover
  (Discover titles); the label says where it goes when known ("Zurueck").
- Admins see "Korrigieren" on library items; it opens the fix-match dialog.
- Areas contribute to the detail page only through the item slots (`web/src/item/slots.ts`), which accept both page
  kinds (`{ item?, title: { kind, tmdbId, itemId? } }`).

**Social: reviews, recommendations, notifications (5, 6, 7)**
- Reviews: one per user and title (movie or show of a library), text 1..4000 characters, shown with author name,
  avatar, stars of the author's rating and date; newest first; edit and delete by the author, delete by admins;
  guests and disabled users do not write. Table with an item FK (purge and merge participants; merge keeps the newer
  review per user).
- Recommendations: from a library item or a Discover title to one or more users who can see it (library access and
  age rating for items; age rating for Discover titles), optional note up to 500 characters; stored by kind and TMDB id
  (no item FK, resolved to a visible item at read time); For you block "Empfohlen fuer dich" with sender, note and
  dismiss; the library Regal tab shows the library's recommendations on top. A sender cannot recommend the same title
  to the same user twice while the earlier one is not dismissed (filtered unique index). A library item without a TMDB
  id cannot be recommended (button hidden). A recipient who lost access no longer sees a recommendation sent from a library item (column `FromShelf`, developer 2026-12-12).
- Notifications: table per user with kind, dedupe key (unique per user and kind), indexed target columns (item,
  library, kind, TMDB id; no FK), a small payload of ids, created, read; kinds `recommendation`, `request-available`,
  `episode-on-shelf`, `episode-aired`, `youtube-video`; per-user switches (`User.NotificationPrefs`, default all on; deleted entries kept as tombstones until retention so they never return;
  own PUT and own-user client event like D150) under Settings; SSE event `notification` to the own user only; list and
  unread count join the visibility rule on the target columns (an invisible target is neither listed nor counted);
  texts with counts use plural keys; retention 90 days and at most 500 per user (housekeeping step).
  - `request-available`: on `Sent -> Available` to the requesting user.
  - `episode-on-shelf`: a scan creates an episode item (`Item.CreatedAt` within that scan and after the user's
    watchlist date) the user can see, of a show on the user's watchlist; re-scanned existing episodes never notify;
    the panel groups episodes of one show from the same day.
  - `episode-aired`: a daily job reads TMDB season details of shows on watchlists (local shows and `WatchlistWish`
    shows) and notifies every episode whose air date lies in (checked-through date, today in `Server:TimeZone`] and
    not before the user's watchlist date; the first run only sets the checked-through date.
  - `recommendation` and `youtube-video` come from their features.

**Avatars (4, 18)**
- Upload GIF, PNG or JPEG (WebP refused, developer 2026-12-12) up to 10 MiB and 4096 px per side; the client picks a crop rectangle (square for
  users, any aspect from 1:1 to 4:1 for the server logo); the server crops and scales with FFmpeg (512x512 for users,
  height 128 px for the logo), keeps animation (animated WebP when the FFmpeg build has an animated WebP encoder, else
  GIF with a generated palette), caps animated input at 600 frames and width x height x frames at 2.5e9, forces the
  input demuxer, allows only the file protocol, runs one processing at a time with a 30 s timeout, writes into
  `/config/avatars` (temp file then move, the replaced file deleted after commit), which joins the nightly backup;
  orphan files are removed by a housekeeping step. User avatars are served through signed URLs with a version; the
  server logo lives in `Appearance` and is served unsigned and versioned (anonymous like `GET /appearance`, D116 (3)).
  Delete returns to initials or the Snugshelf mark; a missing file falls back the same way. Under
  `prefers-reduced-motion` animated avatars show their first frame. User avatars are shown in the profile button,
  reviews, recommendations, the users list and user detail.

**Admin content overview (8)**
- `/admin/content` (Verwaltung entry "Inhalte"): library switch, search, filter "Ohne Treffer", sortable table
  (poster, title, year, match state, TMDB id, added), paging; row click opens the detail page; "Korrigieren" per row
  opens the fix-match dialog. `/admin/unmatched` redirects to `/admin/content?library=<id>&unmatched=1`; the import
  report links follow.

**Plex (10)**
- Admin mapping page: per Plex account "map to user", "invite as new user" (an invitation with role user, preset name
  from Plex, preset avatar from the Plex thumb through the avatar store, and the account; link shown and copyable;
  redemption creates the user and sets the mapping only when the account is still unmapped; the account shows "waiting
  for redemption" until then, "expired" with "invite again" after the invitation expired) or skip.
- Watchlists: owner account through `discover.provider.plex.tv`; friends through `community.plex.tv` with the owner
  token where Plex shows them; private ones are counted in the report as skipped. Plex GUIDs are resolved to TMDB ids;
  a local item gets `WatchlistAddedAt`, any other title a `WatchlistWish`.
- Self-import: page under Settings "Von Plex uebernehmen": Plex PIN sign-in (a client identifier generated per server
  on first use and stored), optional choice among the user's Plex servers that are configured import sources (others
  listed as not available; without a server only the watchlist runs), import of watchlist, playlists (matched to local items; a repeated import updates the playlist by
  its import key instead of duplicating it), watched state and position, ratings into the signed-in user, same
  conflict rules and records as the admin import of that source, under the source's import lock; the token lives only
  in an in-memory store keyed by the job, never in job parameters, the DB or logs; a job that finds no token (restart)
  fails with `plex.token_expired`. 429 answers back off (3 tries) and end the step with `plex.rate_limited`.
- Unofficial Plex endpoints (discover, metadata, community) are named in `docs/features/IMPORT.md` with the research
  date and a privacy note (friends' watchlists only as far as their Plex privacy setting exposes them to the owner).

**YouTube library (14)**
- Library type `youtube` without folders, created by an admin, access as for other libraries; hidden from search,
  hubs, deletion rules and import like clips.
- Each user follows channels by channel URL or channel id; `@handle` and `/@handle` URLs only with the optional admin
  Data API key (`channels.list` `forHandle`); without the key the UI explains where to find the channel id. A feed
  ticker polls each followed channel's RSS feed every 30 min with conditional requests and stores video id, title,
  channel, published time and thumbnail URL; new videos notify followers (`youtube-video`, payload only ids, title and
  thumbnail resolved at read time, dropped when the video row is gone); video rows older than 30 days are refreshed
  from the feed or deleted by a housekeeping step (YouTube API services policy III.E.4).
- Pages: channel list with follow/unfollow, feed of new videos, per-user watched mark (set at 90 % through the
  player's `postMessage` protocol or by hand), player page with the official embedded player (`youtube-nocookie`,
  `enablejsapi=1`, controls untouched, no overlay, no picture-in-picture or background playback: the iframe unmounts
  on navigation), an error state for removed or private videos.
- Optional: admin stores a Google OAuth client (id, secret encrypted with Data Protection, write-only in the API, only
  `hasSecret` returned) and optionally a Data API key (encrypted the same way) under Integrationen; users then import
  subscriptions once (scope `youtube.readonly`, `subscriptions.list`): the callback validates a server-side `state`
  (user and PKCE verifier, 10 min), discards the token after reading the list, keeps the list in memory under a
  one-time id and redirects to the library page, which fetches it with its own auth header. The UI explains that
  Google needs an https redirect URI.
- CSP: `frame-src` for `youtube-nocookie` and `img-src https://i.ytimg.com` only when a YouTube library exists (flag
  in the settings snapshot, updated by library create/delete); no external `script-src` (no `iframe_api` script).

**Library tabs (23, 24)**
- Routes per library: Start (default `/library/$id`), Stoebern, Regal, Kollektionen, Genres; clips and YouTube
  libraries keep their own pages.
- Start: the home blocks filtered to the library (featured carousel, Griffbereit, Frisch eingeraeumt, Naechste Folge
  for shows, Bald geloescht) plus "Ungesehen" (unwatched titles, random order per seed) and "Ueberrasch mich";
  `GET /home?libraryId=` with every hub honouring the library.
- Stoebern: only the matching Discover area: movies (trending, popular, top rated, now playing, upcoming); shows add
  "Laeuft gerade" (`tv/on_the_air`) and "Heute neu" (`tv/airing_today`); anime libraries add "Aktuelle Season"
  (AniList, current season and year, matched to TMDB through the Fribb/anime-lists mapping, else TMDB search by title
  and year; unmatched titles are not shown).
- Library setting "Anime" (content switch) for movie and show libraries, stored in `Library.Settings` and validated by
  a settings validator of the video library types (never filtered in SQL). AniList seasons: December belongs to WINTER of the next year;
  results deduplicated by (kind, TMDB id); "Heute neu" passes `timezone=<Server:TimeZone>`.
- Regal: recommendations of the library on top, the grid below; new filter by person (cast, director) with a person
  search inside the library.
- Kollektionen: TMDB/NFO collections with items in the library, shared collections (admins) and personal ones
  (owner); manual (ordered members) or smart (saved grid filter of the library, evaluated at read time); create,
  rename, delete, add/remove from the item page and grid, reorder manual ones. Orphan cleanup touches only TMDB/NFO
  collections.
- Genres: genre tiles with counts and a decade timeline with counts; a tile opens Regal with the filter set.
- "Ueberrasch mich": block with filters library, genre, maximum runtime, maximum age rating, only unwatched, minimum
  rating (`Item.Rating`, offered as 0-10); "Los" opens the detail page of a random visible matching title; empty result says so. Filters are
  remembered per browser like the section switches. On For you (section switch in Faecher) and on each library Start
  tab (library preset).

**Playback (13, 15, 16)**
- Live TV progress (stitch and live HLS): a watched item is not touched; a started item only moves forward; an
  unwatched item as today.
- Output device: a player control where the browser supports it (`selectAudioOutput`, else `setSinkId` with
  labelled `enumerateDevices` entries; Safari: AirPlay picker via `webkitShowPlaybackTargetPicker`); hidden otherwise;
  choice remembered per browser.
- Downmix: the device profile reports `maxChannels` per audio codec as min(codec limit, channel count of the chosen
  output: `AudioContext.destination.maxChannelCount`, with `AudioContext.setSinkId` for a chosen sink), fallback 2;
  a device change re-requests the playback decision at the current position. The server downmixes to stereo with a
  dialog-preserving formula (`pan` with centre 1.0, fronts 0.707, surrounds 0.5, LFE dropped, renormalized against
  clipping) and keeps `-ac N` for other targets; Live HLS runs (always stereo) use the same filter through one shared
  helper. Per-browser support (e.g. `AudioContext.setSinkId` only in Chromium) is recorded in `docs/features/PLAYBACK.md`.

**Theme music (2)**
- Movie theme lookup: the movie's folder, then its parent folder when that is not a library root folder; the scan
  publishes a domain event when a theme file appears, changes or disappears in such a folder, and Metadata re-applies
  only the theme of the affected movies; the admin settings hint explains local themes for movies.

**Icon rule (21)**
- Audit of every button of the WebUI against the tightened rule; the developer approves the list of buttons that
  keep their text (with reasons); later tasks apply the approved rule to their new buttons, a delta audit before the
  rollout shows new keep-text candidates to the developer; then every other button becomes an `IconButton`/`IconLink`;
  `docs/sprache.md` and D156 record the rule.

## Out of scope

- 17 addon architecture (only the roadmap note).
- The six open manual `:edge` items of TESTPLAN section 23 (Feedback H).
- E-mail or push notification channels; notifications for other events than the five kinds.
- Remote theme sources for movies (see decision (c)).
- Downloading, caching or re-serving YouTube video or audio; background or picture-in-picture playback of YouTube;
  YouTube comments, likes, uploads; keeping a Google token; resolving handles without the Data API.
- Storing a Plex token; continuous Plex sync; Plex playlists of other users than the signed-in one; self-import from
  Plex servers that are not configured import sources.
- The mood tile of the design template (stays in the backlog).
- Reviews of episodes, seasons or Discover titles not on the shelf; public profiles.
- A library type "anime"; anime detection from content.
- Native apps (the API stays usable for them through `/api/v1`).

## Acceptance criteria

- [x] 1: the carousel and page backdrop use the upper focal point; an E2E check asserts the computed `object-position`
  of `.stage-image` and the page backdrop; checked in the dev server at 1440 and 390 px with portrait-heavy backdrops
  (the `:edge` hand check of the three titles is TESTPLAN 24).
- [x] 2: a `theme.mp3` in a movie's parent (collection) folder is found, one in the library root is not, a new theme
  file is picked up by the next scan without a manual refresh (tests); the admin hint names local themes for movies.
- [x] 3: Discover and library detail pages list trailers in the user's audio language first, then server language,
  English, original (unit test of the ranking with a recorded TMDB answer; integration test with a fake TMDB).
- [x] 4/18: user avatar and server logo upload with crop, animated GIF stays animated, too large or unreadable input is
  refused with a code, delete restores initials and the mark, avatars are in the backup archive, orphan files are
  removed (backend tests on both providers incl. an animated fixture, web tests, E2E upload); the logo replaces the
  mark top left and shows on the login page.
- [x] 5: reviews: create, edit, delete, admin delete, guest refused, visibility follows the item, purge and merge
  participants (tests on both providers); shown on the detail page.
- [x] 6: recommendations to several users, recipients limited to users who can see the title, duplicate refused, note
  limit, dismiss, For you block and Regal tab (tests on both providers, web tests).
- [x] 7: each of the five kinds is created once (dedupe), respects the per-user switch, reaches the bell live (SSE),
  drops invisible targets, is pruned after 90 days or beyond 500 (tests); bell panel with mark read, mark all read,
  delete (web tests, E2E).
- [x] 8: `/admin/content` lists every item per library with search, unmatched filter and paging; "Korrigieren" on a row
  and on the detail page changes the match (E2E); `/admin/unmatched` redirects; non-admins get 403 and see no button.
- [x] 9: back from a detail page opened from search returns to the search with its query; opened directly it goes to
  the library or Discover (E2E).
- [x] 10: Plex: invite a new user from an account (preset name and avatar, mapping set on redemption), watchlist of
  owner and visible friends imported, private ones counted, self-import of watchlist, playlists (no duplicate on
  repeat), watched and ratings into the signed-in user from a configured source only, token never persisted,
  `plex.token_expired` after a restart, 429 backs off (tests against a recorded fake Plex).
- [x] 11: one detail layout serves both page kinds; both show trailers, gallery, cast, seasons (shows); actions differ
  (web tests per kind, E2E of both).
- [x] 12: the Griffbereit block shows only the large entry and the three beside it (no overflow row) and `home.continueMore` is gone from every locale.
- [x] 13: Live TV leaves a watched item unchanged, moves a started item only forward, starts an unwatched one as before
  (tests for stitch and live HLS).
- [x] 14: YouTube library: follow by URL and id (handle only with the API key), feed ticker with conditional requests
  and notifications, 30-day deletion, watched mark, embedded player page without external script, optional OAuth
  subscription import with the token discarded, CSP sources only with a YouTube library (tests with recorded feeds;
  E2E with a stubbed player).
- [x] 15/16: output device control appears only with support (web tests with stubbed APIs); the device profile reports
  the detected channel count or 2; a device change re-requests the decision; a 5.1 source to a stereo target is
  transcoded with the dialog formula (command test), other targets keep `-ac N`.
- [x] 19/20/22: heading "Regale" with the pencil at its end, reset and done as icon buttons in that row, About last for
  every role (web tests, a11y green).
- [x] 21: the button audit list and the delta list are approved by the developer (dates and result recorded in D156); every button outside
  that list is an icon button with tooltip and accessible name; `docs/sprache.md` holds the tightened rule.
- [x] 23: library tabs Start, Stoebern, Regal, Kollektionen, Genres work for movie, show and anime libraries; person
  filter; shared and personal manual and smart collections with rights; personal collections never visible to others
  nor acting in deletion rules, shared ones acting in them; on_the_air, airing_today and the AniList
  season (tests with recorded answers on both providers, E2E per tab).
- [x] 24: "Ueberrasch mich" on For you and the library Start tab opens a random matching visible title, respects every
  filter, reports an empty result (tests); no UI string or doc names the home page `/` "Start" or "Startseite" (the
  library tab "Start" is excluded).
- [x] Schema of this plan in one migration per provider, `tools/check-migrations.sh` green; `docs/features/DATA_MODEL.md`
  rows for every new table and column.
- [x] New external services named in `docs/DEPLOYMENT.md` and the privacy/CSP docs: AniList GraphQL, Fribb/anime-lists,
  YouTube channel RSS and IFrame player, Google OAuth and YouTube Data API v3 (optional), plex.tv PIN, Plex discover,
  metadata and community endpoints, TMDB on_the_air/airing_today.
- [x] D155 (amending D116 (5), D140, D149 (5), D153) and D156 in `docs/OPEN_QUESTIONS.md` (and `_DE`), TESTPLAN section
  24 (and `_DE`) with every manual item, the Claude Design canvas updated for every changed screen (`design-cli status`
  reports synced), docs and indexes updated, the roadmap task, M5 "Collections" and the backlog item on the design
  template elements ticked, the mood tile as a new backlog line.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the final plan tree.

## Post-merge checks

- The origin/main pipeline after the developer's push is green (e2e, test:server:pg18, test:web, publish:edge,
  deploy:trigger); report it, then the CI-backed items of TESTPLAN section 24 can be ticked.

## Open questions

None. Choices made in the plan without an explicit developer decision, listed for the OK: the carousel start value
`50% 25%`; "Ueberrasch mich" minimum rating on `Item.Rating`; its filters remembered per browser; the OAuth
subscription import is one-shot; reviews only for movies and shows on the shelf; notification retention 90 days / 500
entries; Start as the default library tab; `/admin/unmatched` folded into the content overview (route kept as a
redirect).
