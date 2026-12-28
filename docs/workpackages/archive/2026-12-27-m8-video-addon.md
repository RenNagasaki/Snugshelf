# First-party addon snugshelf.video (M8)

Implementation plan: [2026-12-27-m8-video-addon](../plans/2026-12-27-m8-video-addon.md)

## Goal

The library types movies, shows and clips leave the host and become the first-party addon `snugshelf.video`: types,
kinds, parsers, settings checks, item views, texts and the tvthemes theme source, all through the addon contract and
without a reference to `Snugshelf.Data` or any other solution project except `Snugshelf.Addons.Abstractions`. It is the
first package in the first-party bundle (D175). Users and clients see no difference while the addon is enabled; while
it is disabled the behaviour of ADDONS.md 9.2 holds and is proven by host tests.

## Starting point

- Binding: `docs/features/ADDONS.md` (4, 5, 7.5, 9), `docs/features/VIEWS.md` 8.2, D165, D168, D169, D175.
- `src/Snugshelf.LibraryTypes.Video` holds four built-in `ILibraryType` implementations (movies, shows, clips, youtube).
  It references `Snugshelf.Data` (`ClipRules`) and Core (`ItemKind`, `LibraryTypeNames`, `EpisodeOrderingRules`,
  `ItemErrors`).
- `src/Snugshelf.Server/Views/Kinds/Video` builds the item views from host services (play target, extras, reviews,
  keep state, similar titles). Contract 1.6.0 offers an addon only the item JSON and `IItemQuery` summaries, so these
  views cannot be built through it.
- `ShelfLibraryViewBuilder` (Start, Browse, Shelf, Collections, Genres) names no video term, but
  `ContractViews.LibraryView` uses it for built-in types only.
- tvthemes is a host theme source (`snugshelf:tvthemes`, `Snugshelf.Metadata/Themes/TvThemesSource.cs`).
- The bundle is empty: `FirstPartyAddon` has no item. Test hosts see an empty bundle.
- Differences between built-in and addon types that a client would notice today: problem codes get the prefix
  `<addonId>.` (`ContractLibraryTypeHandler.Problem`), own settings keys keep the casing sent
  (`LibraryService.CanonicalSettings`), addon types come after the built-ins in `GET /library-types`, and
  `library/{id}/shelf|collections|genres` answer 404.
- The loader handles addons in id order, and a metadata provider naming a kind no loaded type provides refuses its
  addon. `org.*` sorts before `snugshelf.video`, so a third-party provider for `movie` would stop loading.
- A bundled package with the installed version and another digest is replaced in place, without a rollback (D175 (6)).

## Scope

Developer decisions of 2026-12-27 are marked (developer), the rest are plan determinations. Together they become
decision D176 in `docs/OPEN_QUESTIONS.md`.

1. **Addon project (plan):** `src/Snugshelf.Addons.Video`, id `snugshelf.video`, references only
   `Snugshelf.Addons.Abstractions` (architecture test). It contributes the library types `movies`, `shows`, `clips` in
   this order, the kinds `movie`, `show`, `season`, `episode`, `clip` with today's descriptors, the item views of these
   kinds, the settings checks (`Anime`, `DefaultAgeRating`), the theme source `tvthemes`, and its texts in de and en.
   `storeSchemaVersion` 0. `src/Snugshelf.LibraryTypes.Video` is deleted.
2. **YouTube stays built in (plan):** `YouTubeType` moves to `src/Snugshelf.Integrations/YouTube` with its own refusal
   of `Anime` and `DefaultAgeRating`, registered by the integrations module. Its own addon is a later plan.
3. **Item sections in contract 1.7.0 (developer):** an additive host service gives an item view contributor ready
   sections: header, actions, versions, cast, gallery, reviews, similar titles and a children list, plus the play
   target, the children and the document with the backdrop. The addon picks, orders and titles them and builds
   type-specific blocks (`seasonPicker`) itself.
   - The contract names no video term; season and episode wording comes from the addon's texts.
   - Sections pass through as the same objects, so the host's annotations survive. A host-built section stays host
     content: the addon mark does not replace the host's, and the URL guard judges it like today. Section id and title
     are parameters of the service; a section an addon copies with changes counts as addon content and has no host marks
     (ADDONS.md 5.1 says so).
   - Catalogue-backed parts (extras, similar titles) share one budget of 3 seconds per document, inside the 5-second
     limit of an addon view call, and run in parallel with the database reads. After it the document is built without
     them, and the call runs on so its answer is cached for the next request. Only the
     provider call is shared, per cache key of the title details and of the similar titles; ranking, image signing and the
     visibility filter run per viewer, so nothing of one user reaches another. At most 8 abandoned provider calls run at
     once (further ones are cancelled at the budget), and all end when the host stops. A slow catalogue provider therefore never turns a detail page into a 500.
   - The 5-second limit now covers the database reads of these pages too; built-in views had none. Accepted as a residual
     risk and part of the manual check (first request after a start).
   - The service answers only for the request it was given and never for an item the viewer cannot see.
4. **Shelf view for every type (developer):** `ShelfLibraryViewBuilder` stays in the core and is the default library view
   of every available type with a listed top-level kind that has no library view of its own, built in or addon. Its
   sub-routes stay. Library tabs an addon adds to such a type appear in the shelf's own switcher, never in a second
   one. The plain grid stays for types that are unavailable or have no listed kind.
5. **First-party addons keep the public API (plan):** for library types of `snugshelf.*` addons
   - a problem code with a core text (`problems.<code>` in the server texts, here `item.setting_invalid`) stays without
     prefix and keeps its default text;
   - all settings keys are stored in PascalCase, like today;
   - the types come before the built-ins in the registry and in `GET /library-types`, so the order stays movies, shows,
     clips, youtube.
   `addonId` of the three types changes from `null` to `snugshelf.video`, and their views and sections are also stale on
   `addons-changed`. These are the only intended answer changes.
6. **Load order (plan):** first-party addons load before all others, each group in id order, and `AddonRegistry` keeps
   that order for every consumer. tvthemes therefore stays ahead of third-party theme sources. A third-party addon that
   registers a type of `snugshelf.video`, or a kind of the same name that differs, is refused as before.
7. **Providers of absent kinds (plan):** a metadata provider naming a well-formed kind that no type provides at this
   start no longer refuses its addon. The provider loads, is inert for that kind, and the start logs a warning. Without
   this, disabling `snugshelf.video` would break every third-party provider for movies or shows.
8. **Theme source (plan):** the source is stored as `snugshelf.video:tvthemes`. There is no data migration: the next
   refresh of an item replaces the row, old rows play until then. The download keeps its cache name `{tvdbId}.mp3` for
   the old and the new source name, so neither the upgrade nor a rollback downloads a cached theme again. The refresh
   treats a `Missing` row of the old name as the row of the new one, so shows without a theme cause no new request.
9. **Package version (plan):** `addons pack` gets `--version` and the server build passes its version for every
   first-party package, so every CI image carries another addon version. A version that ends in `dev` or `local` (self-built
   images, local builds) gets a suffix from the content (`0.1.0-dev.c<8 hex digits>`). Changed content is then always a
   pending version with the rollback of ADDONS.md 7.4 and never an in-place repair. Who builds an image with an own
   fixed version of another form keeps the in-place repair; DEPLOYMENT.md says to raise the version per build.
10. **Tests run the real addon (plan):** every test host gets a bundle with the real `snugshelf.video` package, built
    once per test process and signed with a test key. Tests keep `VideoKinds` as a linked test file. No test registers
    the video types as built-ins.
11. **Image check (plan):** `smoke:image` fails when the started image does not list `snugshelf.video` as loaded or
    `GET /library-types` lacks movies, shows or clips. It runs before `publish:edge`, so a package that does not load
    never goes live.
12. **Every listed top-level kind on the shelf (developer, added 2026-12-27 during wave 1):** `listItems` and
   `getItemFacets` get the optional query parameter `topLevel` (boolean, default absent = today's answer); `true` keeps only
   the listed top-level kinds. The shelf and genre tabs of a type with several such kinds use it, so no item of a second
   kind is missing there. A type with exactly one keeps `kind=` and its documents byte for byte. The description of
   `GET /library-types` names the order of scope 5.

### Old and new

| Who meets whom | Result | Evidence |
|---|---|---|
| New image, `/config` of the previous image | the row `snugshelf.video` is created (audit `AddonInstalled`), the addon loads in the same start; libraries, items, states, rules and channels are unchanged, no rule goes to DryRun | T10 upgrade test: seed with the types' stored values, start, compare |
| New image, second start | no new audit row, no write to the addon row | T10 |
| New image, package fails on a fresh row | no earlier version to fall back to: the server starts, video libraries are hidden from non-admins, armed rules on them go to DryRun and stay there (D145 (4)), notice `addon.*` | scope 11 stops such an image before it is published; behaviour covered by the 9.2 tests |
| Next image, package fails as an update | rollback to the installed version, notice `addon.update_failed` | D175 tests, scope 9 |
| Rollback to the previous image (D175, empty bundle) | row becomes `missing`, the image uses its built-in types; everything is visible again, `item.*` codes and settings are the same; theme rows go back at the next refresh | T10 test with the bundle removed for the row state; by hand on a copy of `/config` before the push for the whole image |
| Rollback between two images that both carry the addon | the lower version becomes pending and loads in the same start | T10 |
| A start that ends after the package was taken and before the host is up | the pending version is dropped and its digest held back until the notice is acknowledged or another image comes; the server runs with the earlier addon version | D175 tests |
| Rollback to an image with an empty bundle, "Delete data" on the `missing` row, then forward | the addon stores nothing, so nothing is lost; the start installs the package again | T10 |
| Self-built image, rebuilt with other content | another version by the content suffix, so pending with rollback | T5 |
| Rollback to an image with D174 but without D175 | the row is not loaded (the bundle key is unknown to it: awaiting confirmation, never confirm it); built-in types work | read in the loader before D175, not run, residual risk |
| Rollback to an image before D174 | other database schema, needs a restore as before this plan | D50 |
| Forward again after a rollback | the `missing` row is reinstalled | D175 tests |
| Open WebUI tab or app of the old image | same routes, codes and keys; `addonId` set where it was `null` | `openapi:breaking` without an allowlist entry, e2e |
| Third-party addon with a provider for `movie` or `show` | loads as before, also while `snugshelf.video` is disabled | T2 for the rule, T11 with the real addon and the Full fixture |
| Backup of the old image restored by the new one | rows without the addon row; the start installs the package | D175 restore tests, T10 |

Rollback procedure: start the previous image on the same `/config`. There is no migration in this plan, so no restore
is needed. Rules that went to DryRun while the addon was absent must be armed again by hand.

## Out of scope

- `snugshelf.youtube`, `snugshelf.tmdb`, `snugshelf.nfo`, `snugshelf.arr`, `snugshelf.plex`.
- A warning in the WebUI before an admin disables `snugshelf.video`.
- New blocks, routes or visual changes; the WebUI's own pages stay as they are.
- Arming rules again automatically when the addon is back (D145 (4) stays).
- The open manual items of TESTPLAN section 38 and the e2e trace hang.

## Acceptance criteria

- [x] `Snugshelf.Addons.Video` references only `Snugshelf.Addons.Abstractions`, `src/Snugshelf.LibraryTypes.Video` is
  gone, and `Layering` and `ItemKindNames` are green without the two old exceptions. The built-in metadata providers keep
  their kind names.
- [x] Contract 1.7.0 is additive: `BaselineTests` green, an addon built for 1.6 still loads (Full fixture).
- [x] The built-in item views built on the new sections answer byte-equal golden documents before the cut (T1 changes no
  file under `Views/Golden/Fixtures`).
- [x] After the cut the golden documents differ only by `addons-changed` in `staleOn` of item and library views of the
  three types; every changed file is listed with that reason in the commit.
- [x] A catalogue provider that does not answer leaves the movie view at 200 without gallery, trailer and similar titles
  within 5 seconds, and the next request after its answer shows them; two requests meanwhile cause one provider call
  per operation (host test with a held provider). Two users with different libraries who share such a call each get only
  their own similar titles and their own signed image URLs.
- [x] A third-party type with a listed kind and no own library view answers `library/{id}` and its `shelf`,
  `collections` and `genres` sub-routes; an extra library tab appears once, in the same switcher.
- [x] A type with two listed top-level kinds shows the items of both on `library/{id}/shelf` and `library/{id}/genres`, without
  its groups and entries, and the `listItems` and `getItemFacets` URLs of the document answer the same ids and counts.
  `topLevel` is additive (`openapi:breaking` without an allowlist entry); without it both operations answer as before.
- [x] API: `POST /libraries` with a wrong `Anime` answers 400 `item.setting_invalid` with today's de and en texts;
  `anime: true` is stored as `Anime`; `GET /library-types` lists movies, shows, clips, youtube in this order with
  `addonId` `snugshelf.video` for the first three; `openapi:breaking` needs no allowlist entry.
- [x] A third-party provider for `movie` loads with the real `snugshelf.video` enabled and disabled (T11).
- [x] Theme: a refresh stores `snugshelf.video:tvthemes` with the cache file `{tvdbId}.mp3`; with an old
  `snugshelf:tvthemes` row, downloaded or missing, it replaces the row without a request to the theme host. A
  third-party theme source ranks after tvthemes.
- [x] Upgrade, second start, rollback row state and restore behave as in the matrix (host tests, both providers).
- [x] ADDONS.md 9.2 with `snugshelf.video` disabled, one host test per row it concerns, both providers: libraries hidden
  and marked, scan, refresh and preview refused; armed rules in DryRun with notice; channels without fillers with
  notice; metadata refresh skipped and default provider list empty; theme rows removed for nobody while the library is
  not refreshed; requests and Discover still work; an import run succeeds and leaves items of the absent types
  unmatched. After enabling and a restart the libraries, items and states are back. Between disabling and the restart
  the item page is the core default, the library page stays, and nothing answers 500.
- [x] A server build writes `snugshelf.video.snugaddon` with the server version into the bundle, and the image builds for
  amd64 and arm64 on the Docker host; `smoke:image` contains the check of scope 11 and fails on an image without the package
  (shown once locally).
- [x] The full `Snugshelf.IntegrationTests` run takes at most 15 % longer than on `main`, measured before and after on
  the same machine with the same split, and its peak memory grows by at most 15 %.
- [x] By hand before the push: an image of the plan branch on a copy of an existing `/config` shows all libraries and
  no open notice, also on the first detail page after the start; the previous image on the same copy afterwards does
  too, and neither start downloads a cached theme again.
- [x] D176, ADDONS.md, VIEWS.md, ARCHITECTURE.md, DATA_MODEL.md, DEPLOYMENT.md, a new TESTPLAN section and the CLAUDE.md
  files are updated.
- [x] `VERIFY_LEVEL=quick node .claude/verify.js` green on the plan branch.

## Post-merge checks

- The origin/main pipeline of the merge commit is green, including `smoke:image` and `e2e` against the image.
- On the first `:edge`: `/admin/addons` shows `snugshelf.video` as loaded and built in, no open notice, every library
  visible for a non-admin, no rule newly in DryRun, a detail page and a library page open.

## Open questions

None.
