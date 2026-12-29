# CLAUDE.md: first-party addon `snugshelf.youtube` (`src/Snugshelf.Addons.YouTube`)

Library type `youtube` (D164): every user links their own Google account once, every YouTube library the user sees shows that account live. No folders, no items, no channel, follow or video rows, no API key. Contract: `src/Snugshelf.Addons.Abstractions/CLAUDE.md`; rules every first-party addon follows (references, packing, lock file): `src/Snugshelf.Addons.Video/CLAUDE.md`.

## Rules

- References only `Snugshelf.Addons.Abstractions`; contract `>=1.8 <2`. Everything contributed is listed in `contributes` of `addon.json`.
- Names in `YouTubeNames` are stored by the host as `snugshelf.youtube:<name>` and never change.
- `storeSchemaVersion` 1. Row formats: `src/Snugshelf.Data/YouTube/YouTubeStoreLayout.cs` (host side, written by the data copy of the first load) and `Store/YouTubeStoreKeys.cs`; both read and write the same JSON. The member `id` of `link` stays until the old tables are dropped, `YouTubeOldRows` compares it.
- The 16 operations under `/api/v1/youtube` are declared by the host (`src/Snugshelf.Server/Api/YouTubeLegacyEndpoints.cs`: route, role, schema) and answered here through `HandleLegacy`; problem codes stay `youtube.*` without the addon prefix.
- Never call YouTube inside a transaction. A write that belongs to a link goes through `YouTubeLinkedWrites`: the link is locked in the row store first and compared by id, so a write for a replaced or removed link does nothing.

## Layout

| Folder | Holds |
|---|---|
| root | `YouTubeAddon` (registration, CSP sources), `YouTubeNames`, `YouTubeOperations`, `YouTubeTexts`, `addon.json` |
| `Types/` | `YouTubeType`: no folders, refuses `Anime` and `DefaultAgeRating` |
| `Client/` | `YouTubeApi` (every external call), feed parser, quota gate, memory cache, error codes, id checks |
| `Account/` | link, relink, unlink, OAuth callback, access tokens, OAuth client settings, link lock |
| `Store/` | rows `link`, `mutes`, `seen/0` to `seen/f`, `oauth-client`; secrets `refresh-token` (user), `oauth-client-secret` (global) |
| `Library/` | the library operations over `YouTubeLiveData` |
| `Feeds/` | jobs `feeds` and `notification-check` with their timers, notification kind `video`, housekeeping step `retention` |
| `Views/` | library page, routes videos, channel and playlist, settings tab |
| `translations/` | `en.json`, `de.json` |

## Behaviour

- **External calls only through `YouTubeApi`** (named client `youtube`, 30 s, answers at most 4 MiB): Atom feed `feeds/videos.xml?channel_id=` with `If-None-Match`/`If-Modified-Since`; token exchange and refresh with PKCE S256; revoke; Data API with the bearer token only. `quotaExceeded` closes `YouTubeQuota` until the next midnight Pacific time, feeds go on. `YouTubeFeedParser` prohibits DTDs.
- **Account (lock `account`, rank 100, per user):** start keeps state and PKCE verifier in memory (10 min, one per user). The anonymous callback takes the state once and redirects to `/account/youtube`, on failure with `?linkError=<code>`. No refresh token or a denial: no link; an account without an own channel links with an empty title. Relink keeps mutes and states. Unlink revokes (best effort) and deletes link, mutes, seen ids, states and `video` notifications. `invalid_grant`, `invalid_client`, `unauthorized_client`, an unreadable token, another or a removed client set `needs-relink` with a reason; a network failure leaves the link active. Access tokens live in memory only. Audit kinds `account-linked`, `account-relinked`, `account-unlinked` without token content.
- **Live data:** bounded memory caches: subscriptions and playlists 10 min, uploads and video details 1 h, feeds 30 min shared by all users. Callers that want the same share one load. A changed link drops what the old one loaded.
- **Library:** feed of new videos from the RSS of the subscribed channels (default 30, max 100, at most 20 inline fetches, `partial` when some are missing); a channel not subscribed and a playlist not owned are 404. States are `IAddonFeedStates` rows with the video id.
- **Job `feeds`** (every 30 min, first after 1 min): per active link under its lock, subscriptions snapshot at most 6 h old. One notification per first sighting published after the link baseline, after the subscription and within 7 days; muted channels only record. Sightings are stored before anything is published. Seen times move at most once a day.
- **Job `notification-check`** (daily): deletes notifications whose video YouTube no longer knows, asked with the recipient's link.
- **Step `retention`:** seen ids older than 30 days, states not updated for 180 days, channel id, title and mutes of links 30 days in `needs-relink`. No network.
- **Views:** all lists of one document share 4 seconds (`YouTubeViewBudget`), a list without an answer in time says so.
- **Settings:** the client secret is never returned. The host masks OAuth query values and token shapes in logs (`LogMasking`).
- **CSP:** `frame-src www.youtube-nocookie.com` and the image hosts apply only while a YouTube library exists; their order keeps the header byte-equal.
- **API check:** endpoints, parameters and quota costs read against the YouTube Data API v3 and Google OAuth documentation on 2026-12-16; re-check before a release that widens the use.

## Tests

- Unit: `tests/Snugshelf.Addons.YouTube.Tests` (contract fakes, `FakeYouTube` handler).
- Host: `tests/Snugshelf.IntegrationTests/YouTube` against the real package on both databases, without internals of the addon; `YouTubeBackend` is the one place that knows names and rows. Data copy: `tests/Snugshelf.IntegrationTests/Addons/FirstPartyData`.
- Web `web/src/youtube/`, E2E `web/e2e/youtube.spec.ts`.
