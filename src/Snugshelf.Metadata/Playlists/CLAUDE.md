# CLAUDE.md: Merkliste, Abspielen und Playlists (D122, D123)

Aus Platzgründen nicht in `src/Snugshelf.Metadata/CLAUDE.md`. Regeln und Querschnitt stehen in der Root-`CLAUDE.md`.

## Merkliste und Ziel von „Abspielen“ (D122)
- `UserItemState.WatchlistAddedAt` setzt nur `Data/Items/UserItemStateService` (`StatePatch.Watchlist`, nur das Item selbst, erneutes Setzen behält den Zeitpunkt), Hub `Home/WatchlistHub` (Order 15, ohne Bibliothek, Join auf `VisibleItemsFor`). Merge in `Data/History/HistoryParticipants` (früherer Zeitpunkt gewinnt).
- `GET /items/{id}/play-target` → `Items/ItemService.PlayTarget.cs`: Regel ohne DB in `PlayTargetRules.Pick` (Unit-Test `Metadata.Tests/PlayTargetRulesTests`), „abspielbar“ nur über `ItemQueries.WithPresentFile` (nicht entfernte Version mit vorhandener Datei, auch von Playlists genutzt). 409 `item.nothing_to_play`.

## Playlists (D123)
- `Playlists/PlaylistService` (Singleton, eigene DB-Fabrik, Routen `Server/Api/PlaylistEndpoints.cs`, Tag `Playlists`). Liegt im Metadaten-Modul, weil die Karten aus `ItemService.CardsAsync` kommen. Ergebnisse als `ItemResult<T>`, Fehlercodes als Konstanten im Service (`playlist.not_found`, `playlist.entry_not_found`, `playlist.too_large`, `playlist.conflict`, `playlist.order_invalid`, `request.invalid`), Items fehlen → `item.not_found`.
- Items nur über `db.VisibleItemsFor(viewer)` (auch Admins, also nie entfernte Items), nie `db.Items`. Serie/Staffel werden in `ResolveAsync` zu Episoden aufgelöst, Reihenfolge (Specials zuletzt, Staffel, Folge, fehlende Nummer zuletzt, Id).
- Schreiben nur über `ChangeAsync`: lädt die eigene Playlist, setzt `UpdatedAt` (damit steigt `Version` und der Concurrency Token greift), `DbUpdateException` (Token oder Unique `(PlaylistId, ItemId)`) → 409 `playlist.conflict`. Umbenennen vergleicht zusätzlich die mitgeschickte `version`.
- Lesen: Einträge nach `Position`, Karten über `CardsAsync` (filtert unsichtbare, Reihenfolge bleibt), `entryCount` in der Liste zählt nur sichtbare. Umsortieren: genau die sichtbaren Einträge, unsichtbare behalten ihren Platz, danach 0 bis n-1.
- Teilnehmer, Löschschritt und Export in `src/Snugshelf.Data/Playlists/` (siehe `src/Snugshelf.Data/CLAUDE.md` › „Playlists“). Tests `IntegrationTests/Playlists/PlaylistTests` (beide Provider), Merkliste `IntegrationTests/ItemState/WatchlistTests`, Ziel `IntegrationTests/Items/PlayTargetTests`.
