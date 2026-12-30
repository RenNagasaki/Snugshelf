# CLAUDE.md: first-party addon `snugshelf.nfo` (`src/Snugshelf.Addons.Nfo`)

Metadata provider `nfo` (D179): Kodi NFO files and local artwork. Contract: `src/Snugshelf.Addons.Abstractions/CLAUDE.md`; rules every first-party addon follows (references, packing, lock file): `src/Snugshelf.Addons.Video/CLAUDE.md`.

- References only `Snugshelf.Addons.Abstractions`; contract `>=1.8 <2`; `storeSchemaVersion` 0, no settings, no network.
- `NfoMetadataProvider`: movie, show, season, episode; `ReadsFiles`, no search, orderings or identity keys. Its ids and person keys are TMDB keys, so `KeyOwner` is `tmdb`; that owner is reserved and counts also while `snugshelf.tmdb` is off.
- `NfoReader`: without DTD, at most 1 MB. `LocalFiles`: the image convention (`poster`, `fanart`, `clearlogo`, `seasonNN-poster`, `<file>-thumb`).
- The scanner reads `<dateadded>` itself (`Snugshelf.Scanning`), also while this addon is off.
- Tests: `tests/Snugshelf.Addons.Nfo.Tests`; behaviour while off: `IntegrationTests/Addons/TmdbNfoUnavailable`.
