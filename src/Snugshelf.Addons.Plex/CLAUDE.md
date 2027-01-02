# CLAUDE.md: first-party addon `snugshelf.plex` (`src/Snugshelf.Addons.Plex`)

Import source `plex` with watchlists, account profiles and self-import (D181). Contract: `src/Snugshelf.Addons.Abstractions/CLAUDE.md`; rules every first-party addon follows (references, packing, lock file): `src/Snugshelf.Addons.Video/CLAUDE.md`. Runs, matching, merge rules, schedule, history sync and the self-import job are core: `src/Snugshelf.Import/CLAUDE.md`. Measured facts about Plex: `docs/features/IMPORT.md` "Plex source" and "Advance investigation".

## Rules

- References only `Snugshelf.Addons.Abstractions`; contract `>=1.11 <2`; `storeSchemaVersion` 1.
- The stored type is the bare `plex`, not `snugshelf.plex:plex` (`ReservedImportSources` in Core). Keys of items, plays, accounts and playlists and the instance key are part of stored rows and never change; the image before D181 reads the same rows after a rollback.
- **Read-only towards Plex:** only `GET`, plus the GraphQL query on `community.plex.tv` and the PIN `POST` on plex.tv. A new call goes into the path list of `Import/Plex/PlexReadOnlyTests`.
- A token goes only into the header `X-Plex-Token`, never into a URL, log, exception, cache key (SHA-256 there) or the store. An unreadable answer has no inner exception, because a parser may quote it. PIN ids are masked in messages.
- Every request goes through `PlexClient` (named client `addon:snugshelf.plex:plex`). Check endpoints against the official spec first (D34).
- **Outages carry a reason** (`ImportFailureReason`), the host makes its `import.source_*` code of it: no connection, no answer within 100 s or a body that breaks off = `Unreachable`; 401, 403 or an unusable token = `Unauthorized`; 429 after the third try = `RateLimited`; everything else = `BadResponse`.
- **Time (`PlexBudget`):** each member ends shortly before the host's limit (`ImportCallLimits`): job calls 14 of 15 min, accounts, test and sessions 105 s of 2 min, calls a user waits for 14 of 15 s, a picture 9 of 10 s. A slow Plex is an outage and never `addon.handler_failed`. In a list the time starts anew with each element; pass `step.Token` to everything. Only the account list uses `step.RunPlexTvAsync` (60 s, or 5 s before the end of the step), so a hanging plex.tv costs the other accounts and never the owner.
- **Values (`PlexValues`, `PlexJson`):** one value outside `ImportRules` fails the whole run in the host, so the addon makes it fit: titles and names lose control characters and are cut at a character boundary; a path is kept or dropped, never changed; an entry with an invalid key is left out with one warning per library that names only the number; an invalid external id is dropped; a time out of range is no time; a play without a valid key or time counts as skipped.
- 429: 3 tries, the setting `Addons:snugshelf.plex:retry-delay` (2 s, doubled per try) or a shorter `Retry-After`, at most 60 s.

## Layout

| Folder | Holds |
|---|---|
| `Client/` | `PlexClient`, `PlexCall`, `PlexBudget`, `PlexRetry`, `PlexValues`, `PlexJson`, `PlexMapping` (pure: D90 to D93, GUIDs, platform, rating), `PlexConnectionCache`, `PlexGuidCache` (24 h, no tokens), `PlexClientIdentity`, `PlexNames` |
| `History/` | `PlexSource`: test, libraries, accounts, items, sessions; `PlexSource.States.cs`: states and history |
| `Account/` | `PlexTvApi` (plex.tv, discover, metadata, community), `PlexWatchlists`, `PlexAccountProfiles`, `PlexSelfImport` |

## Reading a server

- Items: movies `sections/{id}/all?includeGuids=1`, series `sections/{id}/allLeaves?includeGuids=1` plus per series `metadata/{id}?includePreferences=1&includeGuids=1` (series ids, `showOrdering`, `""` means `sections/{id}/prefs`).
- States: the history always through the owner (`accountID`, `viewedAt>`), the own state from the lists with the account's token and only in its shared libraries. An unknown `ratingKey` reloads the map once, then counts as skipped. Account `0` is left out.
- A history sync asks per `metadataItemID` up to `MaxHistoryRequests` (200) rating keys; for more it reads the whole history of the account once and filters.
- `PlexSource` has no state of its own. `PlexConnectionCache` holds the account tokens and the map `ratingKey` to item key per library for 1 h; a map is stored only after a complete read.
- plex.tv answers `shared_servers` with XML, the client reads XML and JSON. Any error there makes every account but the owner `Unavailable`, with a warning. The token of a full account missing after a fresh `shared_servers` is an outage, never fewer plays.

## plex.tv

- Accounts: `api/v2/user` (key `1`), `api/v2/friends`, `api/home/users` (XML; its failure is ignored, except no connection and the last 429). Own watchlist through discover (404 = private), a friend's through GraphQL `GetWatchlistHub` with the owner token (403, 404, GraphQL errors, no user or an account plex.tv does not list = private).
- **Client identifier:** key `client-identifier` in the addon store, created on first use, race-free. `PlexDataCopy` in the host takes `ServerSettings.PlexClientIdentifier` over at the first load (store schema 0 to 1); afterwards the store wins and the column is never written. Only requests of a signed-in user carry it; Plex servers and the admin watchlists get the constant `snugshelf-import`, as before D181.
- Servers with an invalid machine id and playlists with a key above 38 characters are left out without a log line.

## Tests

- `tests/Snugshelf.Addons.Plex.Tests`: fake server from `tests/Shared/Plex` (`PlexFakeServer`, `PlexScenario`), fake clock.
- With the real package: `IntegrationTests/Import/Plex`. **`PlexSeams.cs` is the only file there that knows where Plex lives** (client name, retry setting, store key). `Recorded/` compares every request (method, host, path, query, body, client identifier) in exact order with files recorded from the built-in code; `SNUGSHELF_UPDATE_FIXTURES=1` rewrites them, and a changed file is a changed request.
- `Addons/PlexUpgrade` (upgrade, rollback, restore), `Addons/PlexUnavailable` (ADDONS.md 9.2, deletion safety), `Benchmarks/PlexImportBenchmark` (`tools/bench.sh --filter-class '*PlexImportBenchmark'`).
- A test that registers its own built-in of type `plex` needs a bundle without this addon, otherwise the start aborts with "registered twice".
- Fixtures `tests/fixtures/plex/`: add new ones only anonymized (names, mails, tokens, `machineIdentifier`, addresses per RFC 5737, titles). `accounts/shared-servers.xml` and `accounts/status-sessions.json` are real responses (home user `1001` without e-mail, friend `1002`, further friends from `1004` without an entry in `/accounts`).
- **Double episodes (D97):** in `real-anonymized/linux-episodes-owner.json` two pairs lie on one file (`S01E23-Nebel.mkv`, `S06E01-Moor.mkv`). Plex writes one history entry per episode; `history-double-episodes.json` has them with the same `viewedAt` and 4 s apart.
- **Exit criterion < 2 % unmatched (N-9):** the paths in `real-anonymized/` fit a generated library with the mappings `/data/movies` and `/data/tv` (library keys `1` and `2`). The external ids there are invented, so hits come only through the path.
