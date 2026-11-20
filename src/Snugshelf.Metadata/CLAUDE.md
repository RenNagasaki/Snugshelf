# Metadaten und harte Löschung (M1 Welle 1, Plan `m1-metadata`)

Vor Arbeit hier lesen: ARCHITECTURE §5 „Umsetzung (M1 Welle 1)“, D48, D53, DATA_MODEL „Harte Löschung“.

## Aufbau
- **DI:** `MetadataModule.AddSnugshelfMetadata` registriert alles, auch die harte Löschung aus `Data/Items` (`AddSnugshelfItemPurge`): Der Host ruft nur Modul-Methoden auf. Wiederaufnahmen aus Modulen über `IModuleJobRecovery` (Core/Jobs), `IJobStartupRecovery` liegt im Host.
- **Purger** (`Data/Items/ItemPurger`): Locks `scan:{lib}` + `cleanup-run` (+ `trash` bei `library-delete`) über `AcquireAllAsync`, `import-source:{id}` kommt mit M3.5. `LibraryBatchSize` 500 (A-1). Bilddateien löscht er über `IImageFiles` nach dem Commit. Jobs `item-purge`/`library-delete` und `LibraryDeleteRecovery` in `Data/Items/ItemPurgeJobs.cs`. Neue Bestandteile eines Items brauchen FK `CASCADE` am Item, sonst scheitert die Löschung.
- **Refresh** (`Refresh/`): `MetadataRefreshJobHandler` (hält `scan:{lib}`, je Item der obersten Ebene eine Transaktion, `ItemIdentityChanged` nach allen), `MetadataRefresher` (Kette lokal → TMDB → NFO-URLs, Feste Felder, Episodenordnung), `MetadataLinks` (externe IDs, Genre, Tag, Credit, Sammlung; auch vom Editor genutzt). `ItemsScannedSubscriber` stellt nur Jobs ein.
- **Provider** (`Providers/`): `NfoReader` (ohne DTD, 1 MB), `LocalFiles` (Bilder-Konvention), `TmdbClient` (Key aus `Metadata:TmdbApiKey`, v4-Token als Bearer). Tests ersetzen `ITmdbClientProvider` und `SafeDownloader` per DI (`tests/Snugshelf.IntegrationTests/Metadata/FakeProviders.cs`).
- **Bilder** (`Images/`, `Http/SafeDownloader`): SkiaSharp (ImageSharp verworfen: 3.x mit offenen Advisories, 4.x verlangt einen Lizenzschlüssel), Native-Lib aus `SkiaSharp.NativeAssets.Linux.NoDependencies` (braucht im Image nur libc/libstdc++, `smoke:image` prüft sie je Plattform per `ldd`). Pfade nur über `ImageStore.RelativePathFor`, `FullPath` lehnt alles außerhalb des Caches ab. Bild-URLs relativ zu `Http:BaseUrl` (`api/v1/images/{id}?st=…`), Prüfung in `ImageService` (Token gegen aktuelle Generation, Zugriff je Bibliothek).
- **Aufräumen** (`Housekeeping/OrphanMetadataStep`, Schritt `metadata-orphans` im Job `housekeeping`): verwaiste `Genre`/`Tag`/`Person`/`Collection` per `ExecuteDeleteAsync` unter `scan:{lib}` aller Bibliotheken (kurze Wartezeit, sonst `metadata-orphans-skipped`). Ein Refresh im Fenster bis zum Commit scheitert am FK und wiederholt (`MetadataRefreshJobHandler`).
- **Items-API** (`Items/ItemService`, Routen in `Server/Api/ItemEndpoints.cs`): in M1 nur Admins. Fix-Match-Kandidaten (D64) über `MatchCandidatesAsync` → `TmdbClient.SearchCandidatesAsync` (ohne Bild-URLs, 503 `metadata.provider_unavailable` ohne Key oder bei Ausfall). Schreibend auf Items einer Bibliothek mit `DeletingAt` → 409 `library.deleting`.
- **Einstellungen:** `LibrarySettingKeys` (`EpisodeOrdering`, `FileNumbering`, `Language`), Ordnungen `tmdb.aired`/`file` (`EpisodeOrderings`), Prüfung `MetadataSettingsValidator` (`ISettingsValidator`). `LibraryService` schreibt Schlüssel in PascalCase. Ob ein Wechsel die Identität betrifft, sagt nur der Typ-Handler (D48).

## Fehlercodes für die WebUI (Texte vorhanden, `web/src/i18n/locales/<sprache>/metadata.json` bzw. `libraries.json`)
`item.not_found`, `item.not_removed`, `item.purge_required`, `item.ordering_unavailable`, `item.setting_invalid`, `item.field_invalid`, `item.match_invalid`, `item.conflict`, `item.cursor_invalid`, `library.not_deleting`, `library.settings_invalid`, `library.delete_failed` (Hinweis), `library.delete_resumed` (Hinweis), `metadata.provider_unavailable`/`metadata.ordering_failed` (Hinweise), `image.not_found`, `image.format_invalid`, `image.width_invalid`, `media.token_invalid`, `media.token_expired`.

## Offen
- Reaktivierung über externe ID (DATA_MODEL „Entfernte Items“, Review GAP-8) ist nicht umgesetzt: Der Match legt keine IDs auf entfernte Items zusammen (Plan `m1-reactivate`, Welle 2.2).
- NFO-`dateadded` für `AddedAt` liest der Scanner (`m1-scan`), nicht der Refresh.
- Altersfreigabe (`AgeRating` aus `ContentRating`), `VisibleItemsFor` und der Cache für `/images`: Welle 2. TMDB-Key per WebUI in der DB: Welle 2.
