# CLAUDE.md: video library types `Snugshelf.LibraryTypes.Video`

Handlers of the library types movies, shows, clips and YouTube (`VideoLibrariesModule`). Library type contract: `docs/ARCHITECTURE.md`, `src/Snugshelf.Core/Libraries/ILibraryTypeHandler.cs`.

- **YouTube (Feedback I, D155 (i)):** `YouTubeHandler` (`youtube`): `HasFolders` and `HasItems` false, no path parsing, settings never affect identity; the library shows each user's linked YouTube account live (D164, `src/Snugshelf.Integrations/YouTube/CLAUDE.md`), never scanned, refreshed or part of hubs, search, deletion rules or import.
- **Anime switch (Feedback I, D155 (j)):** `AnimeSettingsValidator` checks the library setting `Anime` (`true`/`false`, `null` = absent) of movie and show libraries; it only adds the Discover list of the current anime season to the library's Stoebern tab and the daily anime mapping (`src/Snugshelf.Metadata/Anime/CLAUDE.md`); nothing filters by it.
