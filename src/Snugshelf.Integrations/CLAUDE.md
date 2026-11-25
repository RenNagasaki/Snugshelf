# CLAUDE.md: Snugshelf.Integrations (*arr, Plan m1-arr)

Sonarr/Radarr-Anbindung (D20). Überblick in `docs/ARCHITECTURE.md` §5 „Umsetzung *arr“, Routen in §7 „Integrationen“.

## Aufbau (`Arr/`)
- `ArrInstanceService`: CRUD, Verbindungstest, Webhook-Secret, `LoadTargetAsync` (Instanz + entschlüsselte Verbindung + Mappings + Ordner ihrer Bibliotheken ohne `DeletingAt`). Fehlercodes in `ArrErrors`.
- `ArrApi`: einziger HTTP-Zugriff auf *arr, benannter `HttpClient` `ArrApi.HttpClientName` (Tests ersetzen den Handler per `AddHttpClient(...).ConfigurePrimaryHttpMessageHandler`). Nur lesend; schreibende Aufrufe (`DeleteViaArr`, M4) kommen hierher, nie `deleteFiles=true` auf `/movie` oder `/series` (D20).
- `ArrClient` (`IArrClient`, M4 Welle 0b-2, D107): lädt je Aufruf das Ziel über `LoadTargetAsync`, bildet `ArrApiException` (`HttpStatus` 404 → `arr.entry_not_found`) auf `ArrCallStatus` ab, wirft nie wegen der Instanz. Schreibende Methoden bis `m4-arr-delete` `NotSupportedException`. Lesend seit M4 Welle 0b der Welle 1 auch `GetEpisodesAsync` (Sonarr `episode?seriesId=`, `episodeFileId` 0 → `null`) und `ListEntriesAsync` (Radarr `GET /movie`, Sonarr `GET /series`, ein Aufruf je Instanz, externe IDs 0/leer → `null`).
- `ArrPathMapper` (`IPathMapper`) und `ArrPaths` (seit M4 Welle 0b in `Core/Paths`, auch für die Pfadprüfung der Lösch-Regeln; lokale Pfade: absolut, `/`-getrennt, ohne `.`/`..`). Bibliotheksordner prüft der Aufrufer mit `ArrPaths.IsUnder`, nie per `StartsWith`.
- `ArrDateAdded` (`IArrDateAdded`): Radarr ein Aufruf `GET /movie`, Sonarr `GET /series` + `GET /episodefile?seriesId=` je Serie mit Dateien unter einem Bibliotheksordner (ohne `seriesId` antwortet Sonarr 400). Fehler der Instanz → leeres Ergebnis, kein Wurf.
- `ArrWebhookReceiver` + `ArrScanDebouncer` (Hosted Service, Optionen `ArrWebhookOptions`): Payload → Teil-Scan-Ordner → ein `scan` je Bibliothek über `IJobScheduler` (Welle-0-Vertrag, nicht der Scanner).
- `ArrSecrets`: API-Key per Data Protection (Zweck nie ändern), Webhook-Secret als SHA-256. Anlegen und Neusetzen des Secrets schreiben `SecurityAuditKind.ArrWebhookSecretIssued` in derselben Transaktion (`Detail.renewed`), deshalb nehmen `CreateAsync`/`RenewWebhookSecretAsync` Handelnden und IP. Tests: der Test-Admin muss als User-Zeile existieren (FK `ActorId`, `ArrTests.Running.AddAdminAsync`).

## Regeln und Stolpersteine
- Das Projekt hat `FrameworkReference Microsoft.AspNetCore.App` (Data Protection, `IHttpClientFactory`, Hosting, `StatusCodes`), keine Zusatzpakete.
- API- und Payload-Felder vor Änderungen gegen die Quelle prüfen (D34): `src/Sonarr.Api.V3/openapi.json`, `src/Radarr.Api.V3/openapi.json`, `src/NzbDrone.Core/Notifications/Webhook/` (beide Repos, `eventType` als Text, camelCase).
- Abfragen auf Bibliotheken + Ordner nicht per `SelectMany` über die Navigation: SQLite kann kein `APPLY` (über `db.LibraryFolders` mit `Any` filtern).
- Instanz löschen, solange eine Bibliothek sie nutzt → 409 `arr.instance_in_use` (Review E-10, D12). Der FK `SET NULL` bleibt nur als Netz.
- Fixtures: `tests/fixtures/arr/` (Form nach Quelle, Werte erfunden). Unit-Tests in `tests/Snugshelf.Integrations.Tests`, Host-Tests in `tests/Snugshelf.IntegrationTests/Arr` (`FakeArrHandler`, zählt Anfragen).
- Neue Fehlercodes für die WebUI (Welle 2, `errors.<code>` in beiden Locales): `arr.not_found`, `arr.name_invalid`, `arr.kind_invalid`, `arr.url_invalid`, `arr.api_key_required`, `arr.path_mapping_invalid`, `arr.instance_in_use`, `arr.unreachable`, `arr.unauthorized`, `arr.bad_response`, `arr.kind_mismatch`, `arr.api_key_unreadable`, `arr.webhook_unauthorized`, `arr.webhook_payload_invalid`, `arr.unmonitor_pending` (M4: Löschen der Instanz mit offenen `ArrUnmonitorPending`), `arr.entry_not_found` (M4, `IArrClient`). Texte in `libraries.json`.
