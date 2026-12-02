# CLAUDE.md: Watchlist, play and playlists (D122, D123)

Not in `src/Snugshelf.Metadata/CLAUDE.md` for lack of space. Rules and cross-cutting points are in `src/CLAUDE.md`.

## Watchlist and target of "Play" (D122)
- `UserItemState.WatchlistAddedAt` is set only by `Data/Items/UserItemStateService` (`StatePatch.Watchlist`, only the item itself, setting again keeps the timestamp), hub `Home/WatchlistHub` (order 15, without a library, join on `VisibleItemsFor`). Merge in `Data/History/HistoryParticipants` (the earlier timestamp wins).
- `GET /items/{id}/play-target` -> `Items/ItemService.PlayTarget.cs`: rule without DB in `PlayTargetRules.Pick` (unit test `Metadata.Tests/PlayTargetRulesTests`), "playable" only via `ItemQueries.WithPresentFile` (non-removed version with an existing file, also used by playlists). 409 `item.nothing_to_play`.

## Playlists (D123)
- `Playlists/PlaylistService` (singleton, own DB factory, routes `Server/Api/PlaylistEndpoints.cs`, tag `Playlists`). Lives in the metadata module because the cards come from `ItemService.CardsAsync`. Results as `ItemResult<T>`, error codes as constants in the service (`playlist.not_found`, `playlist.entry_not_found`, `playlist.too_large`, `playlist.conflict`, `playlist.order_invalid`, `request.invalid`), items missing -> `item.not_found`.
- Items only via `db.VisibleItemsFor(viewer)` (also admins, so never removed items), never `db.Items`. Series/season are resolved to episodes in `ResolveAsync`, order (specials last, season, episode, missing number last, Id).
- Clips (M6 `m6-clips`): `ResolveAsync` treats a clip id like an invisible one, so adding it gives 404 `item.not_found` (test `IntegrationTests/LiveTv/ClipExclusionTests`).
- Writing only via `ChangeAsync`: loads the own playlist, sets `UpdatedAt` (so `Version` rises and the concurrency token applies), `DbUpdateException` (token or unique `(PlaylistId, ItemId)`) -> 409 `playlist.conflict`. Renaming additionally compares the `version` sent along.
- Reading: entries by `Position`, cards via `CardsAsync` (filters invisible ones, order stays), `entryCount` in the list counts only visible ones. Reordering: exactly the visible entries, invisible ones keep their place, afterwards 0 to n-1.
- Participant, delete step and export in `src/Snugshelf.Data/Playlists/` (see `src/Snugshelf.Data/CLAUDE.md` > "Playlists"). Tests `IntegrationTests/Playlists/PlaylistTests` (both providers), watchlist `IntegrationTests/ItemState/WatchlistTests`, target `IntegrationTests/Items/PlayTargetTests`.
