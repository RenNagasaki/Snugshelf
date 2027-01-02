# First-party addon snugshelf.plex (M8)

Implementation plan: [2026-12-30-m8-plex-addon](../plans/2026-12-30-m8-plex-addon.md)

## Goal

Plex runs as the first-party addon `snugshelf.plex` on the addon contract: watch history import, watchlists, invitation profiles and self-import. Sources, mappings,
schedules, imported history and playlists stay as they are, an import reads the same data as before, and the image can be rolled back without a restore. It is the last
built-in integration, so afterwards no first-party code outside an addon talks to a media service.

## Starting point

- `PlexSource` and the three classes of `PlexCapabilities.cs` implement contract 1.6.0 (D171) but live in `Snugshelf.Import/Plex` (about 1500 lines) as a built-in: no failure
  guard, no time limit, no check of returned values, Core types inside, the database for the client identifier.
- The consumers (source service, run, history sync, self-import, schedule) use the registry only; ADDONS.md 9.2 for import sources is built and tested with fixtures.
- Contract 1.10.0; `snugshelf.arr`, `.nfo`, `.tmdb`, `.video` and `.youtube` are live; bundle, data copy at the first start (`IFirstPartyDataCopy`) and setting fallbacks exist.
- What breaks if the code only moves:
  - **Type name.** An addon source is stored as `<addonId>:<name>`; every stored source, job, URL and the unique index use `plex`. `ImportSourceService.LabelKey` cuts the addon id
    off the type and would throw for `plex`; the data deletion check counts sources by the prefix only.
  - **Time limits.** One call to Plex may take 100 seconds up to its headers today (a stalled body has no limit), a member any number of them. An addon gets 10 s for a test, 30 s per step of a list, 15 s for a watchlist, 10 s for a self-import
    call, 5 s for sessions and profiles. The first state of an account comes only after every library list and the whole history were read (about 90 pages for the measured server with 43,500 items); a
    watchlist asks one more request per title it does not know yet. A history sync for many deletion candidates asks the history once per item and account before the first state.
  - **plex.tv down.** The accounts are read before plex.tv is asked, and a failing plex.tv only makes accounts `Unavailable`. With one limit around both, a hanging plex.tv would lose the owner too and fail the run.
  - **Value checks.** The host refuses a returned value outside `ImportRules` and fails the whole run. Today such an entry reaches the matcher or the database.
  - **Codes.** An addon outage becomes `snugshelf.plex.<code>`: the 429 status of the self-import, the admin wording and all texts hang on the codes `import.source_*` and `plex.rate_limited`.
  - **Broken answer.** An error while reading the body (`HttpRequestException`, `IOException`) is not caught today, neither is a time or number out of range; in an addon it would be `addon.handler_failed`.
  - **Client identifier.** `ServerSettings.PlexClientIdentifier` is out of reach for an addon.

## Scope

Points marked (developer) were decided on 2026-12-30; the developer confirms the rest with the OK.

1. **One addon project** `src/Snugshelf.Addons.Plex` (`snugshelf.plex`, contract `>=1.11 <2`, `storeSchemaVersion` 1) with the import source `plex` and its watchlists, account profiles and self-import; it
   references only `Snugshelf.Addons.Abstractions`. Keys of items, plays, accounts and playlists, instance keys, orderings and requests to Plex and plex.tv do not change.
2. **The stored type stays `plex`** (D171 (3)): a table `ReservedImportSources` in Core maps addon `snugshelf.plex`, name `plex` to the bare type. Paths `/self-import/plex/...`, label key `types.plex` and
   every row stay; no migration. The data deletion check counts reserved types of the addon. Rejected: rewriting the rows to `snugshelf.plex:plex` (breaks an image rollback and the URLs).
3. **Contract 1.11.0, additive:** `ImportFailureReason` (`Unreachable`, `Unauthorized`, `BadResponse`, `RateLimited`), a constructor of `ImportSourceUnavailableException` with it and the nullable property
   `Reason`. With a reason the host reports `import.source_unreachable`, `import.source_unauthorized`, `import.source_bad_response` or the new `import.source_rate_limited` (429 for a self-import) with the
   host's texts; without one it stays `<addonId>.<code>` (developer). `ImportRules` gains `MaxPathLength` (1024) and `MaxOpaqueLength` (4096), the values the host already checks.
4. **Neutral codes instead of `plex.*`** (developer; the roadmap said "prefixed"), because the core raises them for every source:

   | Today | New |
   |---|---|
   | `plex.rate_limited` | `import.source_rate_limited` |
   | `plex.token_expired` | `import.sign_in_expired` |
   | `plex.session_not_found` | `import.sign_in_not_found` |
   | `plex.server_not_configured` | `import.server_not_configured` |
   | `plex.account_mapped_elsewhere` | `import.account_mapped_elsewhere` |
   | `plex.account_skipped` | `import.account_skipped` |
   | `plex.account_not_on_server` | `import.account_not_on_server` |

   Statuses stay. Stored jobs and run reports keep the old code, and the WebUI keeps its texts for them.
5. **Time limits for every import addon, by who waits** (pattern of D180 (3)):

   | Call | Addon today | New | The addon ends at |
   |---|---|---|---|
   | Step of items or states; watchlist of an account; own watchlist; playlists (jobs only) | 30, 15, 10 s | 15 min | 14 min |
   | Step of accounts (job, history sync, admin page); test (starts every run, admin page); active sessions (job) | 30, 10, 5 s | 2 min | 105 s, the plex.tv part after 60 s or 5 s before the end of the step, whichever comes first |
   | PIN, PIN check, identity, servers, profile | 10, 5 s | 15 s | 14 s |
   | Picture | 10 s | unchanged | 9 s, then no picture |

   One HTTP call ends after 100 seconds, body included. For more than 200 rating keys a history sync reads the whole history of the account once and filters, instead of one request per key. A slow Plex is an outage and never `addon.handler_failed`. A job can be cancelled at any time. A step limit counts from one returned element to the
   next. Locks held meanwhile are those of today (`import:{source}`, for the history sync also `cleanup-run`); today no limit exists there at all.
6. **One bad entry never fails a run.** The addon checks what it returns with `ImportRules`: control characters are removed from titles and names; a path stays as it is; a title or name too long is cut at a character boundary within 500 characters; a path
   that is too long or holds U+0000 becomes no path and the item stays; an entry whose own key or library key is invalid is left out, with one log warning per library that names only the number; an invalid external id is left out; a number that does not fit is
   clamped or absent, a time out of range is no time; a play without a valid key or time counts as skipped; of two libraries with one key the first counts; a picture that breaks off is no picture.
7. **Client identifier:** the data copy at the first start takes `ServerSettings.PlexClientIdentifier` into the addon store; without one the addon creates it on first use, race-free. The column stays for a rollback and is dropped later (roadmap item).
8. **Stays in the core:** `Import:Plex:Token(_FILE)` with `ImportSourceConnections` (it depends on the rows of all sources and replaces the token before the addon is called), the WebUI page `/account/plex` and the link of
   `settings/self-import` to it, playlist import keys `plex:...` already stored.
9. **Self-import hidden without a source** (developer): new operation `listSelfImportTypes` (`GET /self-import/types`, signed in) lists the available types with the self-import capability. While `plex` is not in it, the WebUI hides
   the link and the settings tab of the server views is absent; `/account/plex` and `settings/self-import` opened directly say that the import is not available now. The admin import page shows the source as not available (today it ignores `typeAvailable`) and offers no new Plex source.
10. **No built-in source is left** but the E2E source `test`. A mention test replaces `ImportLiterals` and keeps Plex names outside the addon inside a grouped file list. An architecture test covers every `src/Snugshelf.Addons.*` project: no reference to
    `Snugshelf.Data`, another `Snugshelf.*` project than the abstractions, or EF Core, direct or through a package.
11. **Packaging:** `FirstPartyAddon` item, restore line in the `Dockerfile`, the id in `smoke-addons.mjs`.

**Values that change in public answers:** the codes of (4); 502 `import.source_unreachable` instead of a 500 for a cut answer; the new operation; an admin can switch Plex off.

### Old and new

| Situation | What happens | Evidence |
|---|---|---|
| Previous image, then new image | sources, tokens, mappings, schedules, records, playlists and the client identifier go on unchanged; the next run imports nothing twice | T11 |
| New image, then previous image | the previous code reads every row and uses its column; when the identifier was first created on the new image, it creates its own and plex.tv sees one more device; a job that failed on the new image shows its new code without a text | T11 (rows), by hand (real image) |
| "Delete data" on the `missing` row | on the previous image it deletes only the copied client identifier, sources stay, and the next start of the new image copies it again; on a new image without the package it is refused with 409 `addon.data_in_use` while a Plex source is not archived | T11 (new code, copy again), by hand (previous image) |
| Previous image again, then new image | as the first row; the identifier in the addon store is kept | T11 |
| The addon is off or fails to load | sources stay and are `typeAvailable: false`, runs are refused, scheduled runs skipped, the history sync reports the source unreachable, so candidates of a parallel-mode library stay pending and nothing is deleted | T12 |
| Self-import job queued on the previous image | the sign-in lives in memory, so the job fails with `import.sign_in_expired`, as after every restart | T11 |
| Restore of a backup of the previous image | the copy runs again at the next start | T11 |
| API client that reads `plex.*` codes | gets the new code with the same status | T4; named in D181 and TESTPLAN 45 |
| Old open WebUI tab, new server | paths and schemas unchanged; a renamed code shows the general message until a reload | T4 |
| Third-party addon for contract 1.6 to 1.10 | loads and works, its code stays `<addonId>.<code>`, its slow calls may take longer | T1 |

Added with the developer's OK on 2027-01-01 (audit finding F6): the folder overview in `README.md` names all six first-party addons and what the core projects do since the addons moved out.

## Out of scope

- Settings forms, the TMDB key in the WebUI, a WebUI for addon import sources (the admin type choice stays a fixed list).
- New Plex features, more import sources, writing to Plex.
- Dropping `ServerSettings.PlexClientIdentifier` and the old YouTube tables; removing the WebUI texts of the old codes.
- The cleanup rule items of the Backlog.

## Acceptance criteria

- [x] `Snugshelf.Addons.Plex` references only `Snugshelf.Addons.Abstractions`; the architecture test of scope 10 covers all six first-party addons and is red for the fixture `Leaky` (negative control); `src/Snugshelf.Import/Plex` is gone; the mention test is green with a negative control.
- [x] Contract 1.11.0 is additive: `BaselineTests` pin the 1.10 signatures; an addon built for 1.10 loads and its outage without a reason keeps `<addonId>.<code>`.
- [x] The Plex, import, self-import and history sync host tests, rewritten to HTTP and stored data only, are green against the built-in code before the cut and against the addon after it with the same expectations, except the changes listed in the scope; both providers.
- [x] The recorded requests to the fake Plex and plex.tv (method, host, path, query, body, client identifier header) of an admin run with watchlists, a second run, a history sync, an invitation and a self-import with all parts are equal before and after the cut. Nothing but GET, the GraphQL query and the PIN POST is sent. Exception: a history sync for more than 200 rating keys (scope 5).
- [x] The matrix rows that name T11 are host tests on both providers; a run after the update writes no second event for a play imported before.
- [x] `openapi.json` differs only by `listSelfImportTypes` and descriptions; `openapi:breaking` needs no allowlist entry; `npm run api:check` is green.
- [x] Each code of scope 3 and 4 is answered over HTTP or stored in the job in its case, with the de and en server text for problem codes and the WebUI text for job codes; a self-import that meets 429 answers 429.
- [x] On a fake clock: a state list whose first element comes after 10 minutes succeeds; a watchlist of 500 unknown titles at 1 second each is read completely; a hanging plex.tv leaves the owner `Full`, the others `Unavailable`, and the run goes on, also when the account list took 50 seconds; a history sync for 10,000 items stays below 200 history requests per account; a Plex that never answers ends as `import.source_unreachable` without `addon.handler_failed`.
- [x] A library with one entry each of an overlong title with an emoji across the cut, an overlong GUID, an overlong path, a U+0000 in a title, a control character in a key and a play with a time out of range: the run succeeds on both providers, every other entry is imported, and the item with the overlong path is matched by its ids.
- [x] No token (source, account, user, PIN) appears in a log line, problem, job, report or addon store row, also after a 401, a 429 and a cut answer.
- [x] Two parallel first sign-ins use the same client identifier; an identifier of the previous image is used on.
- [x] The addon off at the start (both providers): the 9.2 row for import holds for `plex`; a deletion candidate in a parallel-mode library stays pending and its file on disk; link and settings tab are absent, both direct pages explain it and the admin page shows the source as not available; enabled again everything is back.
- [x] An import run of 40,000 items and 20,000 plays from the fake Plex takes at most 1.2 times as long as before the cut (median of 5 runs, both values and the spread in the report).
- [x] The server build writes six packages; the image builds for amd64 and arm64 on the Docker host; `smoke:image` fails without the Plex package (shown once); `first-party-pack.test.mjs` is green, run on its own.
- [x] By hand before the merge, on a copy of a real `/config` with every deletion rule in DryRun and through a proxy that lets only GET and the GraphQL query through to Plex and plex.tv: connection test and account list succeed; a DryRun import on the previous and the new image gives the same counts of items, unmatched items and new plays; the longest time to the first state of an account is measured and at most 5 minutes, otherwise the limit is raised before the merge; "Delete data" on the previous image leaves the sources; the previous image starts on the same copy afterwards.
- [x] D181, ADDONS.md, IMPORT.md, VIEWS.md, DATA_MODEL.md, ARCHITECTURE.md, DEPLOYMENT.md, TESTPLAN section 45 and the CLAUDE.md files are updated.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the plan branch, all IntegrationTests green in six parts.

## Post-merge checks

- The origin/main pipeline of the merge commit is green, including `gitleaks`, `smoke:image`, `license:check` and `e2e`.
- On the first `:edge`: `/admin/addons` shows six built-in addons as loaded, no new notice; the connection test of the Plex source succeeds; the next run, by hand or scheduled, imports only plays since the last one.
- One self-import sign-in with the watchlist by the developer.

## Open questions

None that block. The developer confirms the scope with the OK, above all the time limits (5), leaving out or cutting bad entries (6) and `Import:Plex:Token` staying in the core (8).
