# CLAUDE.md: first-party addon `snugshelf.video` (`src/Snugshelf.Addons.Video`)

Library types movies, shows and clips as an addon (D176). Behaviour: `docs/features/ADDONS.md` 5.1, 5.2, 7.5, 9; contract: `src/Snugshelf.Addons.Abstractions/CLAUDE.md`.

## Rules

- References only `Snugshelf.Addons.Abstractions` (`ArchitectureTests/Layering.FirstPartyAddons`), and no project references it. What the contract does not offer is a contract change (minor, additive), never a second reference.
- The server build packs it: item `FirstPartyAddon` in `Snugshelf.Server.csproj`, signed into `addons/first-party/`. The `version` in `addon.json` is a placeholder, the build stamps the server version. Everything the addon contributes is listed in `contributes`.
- Its `packages.lock.json` is checked by its own restore in the `Dockerfile`. A new package needs the plan and a license on the allowlist (ADDONS.md 8).
- `storeSchemaVersion` 0: the addon stores nothing. A first stored value would make an image rollback depend on the store schema (D175 (10)).
- Stored names never change: type names `movies`, `shows`, `clips`, the kind names, settings keys (`Anime`, `DefaultAgeRating`, `EpisodeOrdering`, `FileNumbering`), the theme source `tvthemes`. An image rollback runs on the same database.
- The kind descriptors decide what the core does (listed, progress, filler-capable, content kind). The core names no video kind (`ArchitectureTests/ItemKindNames`).

## Layout

| Folder | Holds |
|---|---|
| root | `VideoAddon` (registration order = order of `GET /library-types` and of the type choice in the WebUI), `addon.json` (contract `>=1.7 <2`) |
| `Types/` | `MoviesType`, `ShowsType` (settings impact: `EpisodeOrdering` refreshes and rematches, `FileNumbering` only rematches, D48), `ClipsType`, `VideoKindDescriptors`, `VideoKinds`, `VideoTypeNames`, `VideoSettings` with `AnimeSettingsValidator` and `ClipSettingsValidator` (code `item.setting_invalid`, a core code that stays without prefix) |
| `Parsing/` | `MoviePathParser`, `ShowPathParser`, `ClipPathParser`, shared `VideoNames`; a new name form is a row in `tests/fixtures/scanning/parser-table.tsv` |
| `Views/` | item views `MovieView`, `ShowView`, `SeasonView`, `EpisodeView` (episode and clip) over the host's `IItemSections`; only `seasonPicker` is built here |
| `Themes/` | `TvThemesSource`: shows with a numeric TVDB id, one candidate without language, no network call of its own (the host downloads) |
| `translations/` | `en.json`, `de.json`: type labels `libraryTypes.<name>` and the view texts (`VideoViewTexts`) |

## Views

- Ask for gallery and similar titles first and await them last: they share 3 seconds with the trailer of the actions and run beside the database reads.
- Return host sections as the same objects. A `with` copy becomes addon content and loses the host's marks; id and title are options of the service.
- There is no library view here: the core's shelf is the default (`src/Snugshelf.Server/Views/contributions.CLAUDE.md`). Clips have no listed kind, so their libraries have no pages.
- A changed document changes `tests/Snugshelf.IntegrationTests/Views/Golden/Fixtures`: only on purpose, with the reason in the commit.

## Tests

- Unit: `tests/Snugshelf.Addons.Video.Tests` (types, parser table, settings, item views over `FakeItemSections`, texts, theme source).
- Host: every test host loads the real package (`tests/fixtures.CLAUDE.md`); `IntegrationTests/Addons/VideoUpgrade` (upgrade, rollback, restore), `Addons/VideoUnavailable` (addon disabled, ADDONS.md 9.2).
