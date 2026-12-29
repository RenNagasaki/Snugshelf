# Language of the interface

Applies to all visible texts of the WebUI (`web/src/i18n/locales/de/`), including errors, empty states, dialogs,
tooltips and new features. English (`locales/en/`) follows the same imagery, glossary at the end.

## Image and tone

The collection is a shelf. Titles stand on it, are put in, taken out, wished for. You browse and reach for things.

- Informal "du" form, calm, friendly, brief. Short main clauses, active verbs.
- Buttons say in two to four words what happens.
- No exclamation marks, no emojis, no advertising language, no forced joke.
- One image per sentence. Do not stack the metaphor.
- Empty states stay in the image and are short: `Dieses Regal ist leer.` (This shelf is empty.), `In diesem Fach steht noch nichts.` (Nothing in this section yet.)
- Loading stays without an image: `Wird geladen …` (Loading ...).

## Limits

- **Server-localized texts (D159):** view documents, labels of typed values and problem `detail` are written by the
  server and follow this file like the WebUI texts. Addon translations follow it too; first-party addon texts are
  checked by the same tests, third-party addons are asked to follow it in the addon documentation.

- **Administration (admin area) is worded technically.** There it says `Bibliothek`, `Scan`, `Metadaten`, `Aufgabe`,
  `Verwaltung`. The shelf imagery applies only in the interface for users (home page, shelves, detail pages, lists).
- Technical and security terms stay literal: `Transcoding`, `Netzwerk`, `Port`, `HTTPS`, `Passwort`, `Zwei-Faktor`, `Audio`,
  `Untertitel`, `Qualität`, `Rolle`, `Rechte`.
- Error messages first say what happened, then what you can do. The image at most in the noun.
- Established terms stay: `Playlist`, `Watch Party`, `Live-TV`, `Staffel`, `Folge`, `Trailer`.
- Destructive things are not played down: `löschen`, `abmelden`, `Server neu starten`. `Herausnehmen` only where nothing is deleted.
- If a shelf term is ambiguous, the clear word applies.
- A label that joins a state and the action of a toggle separates them with a spaced en dash (`Behalten bis 31.12.2026 – nicht mehr behalten`), as the other sentence breaks in the locales do (D154).
- **Icon buttons (D153, tightened by Feedback I T15).** A control shows only an icon (`IconButton`, `IconLink`, for a
  file choice `IconFileInput`) unless its action has no universally self-explanatory icon. The text stays the
  accessible name and is the tooltip, word for word (verb plus object for new names, e.g. `Filme bearbeiten`;
  existing names stay as they are, e.g. `Löschen` in the users table). Apply the first rule that matches:

  1. Content rather than an action (title, name, channel, card, thumbnail, avatar, an option value of a segmented
     choice, chip or menu, a search result row): outside the rule, as is.
  2. The confirm step of a two-step action (`Ja, löschen`, `{name} endgültig löschen`): text.
  3. A symbol in the table below has exactly this meaning: that icon.
  4. Closes or cancels a dialog, form, panel or confirm step: `cross`. Declines a request, a device or a run: `ban`.
  5. Creates a new object or adds a row or entry: `plus`. Accepts (approve, confirm, apply, done, take a candidate):
     `check`. Stores a form as it is: `save`. Reloads, refreshes or retries: `refresh`. Reverts to a saved or earlier
     state: `restore`. Expands or collapses an inline panel or list: `chevronDown` / `chevronUp` with
     `aria-expanded`. Navigates back to the parent page: `back` (link). Searches or looks up: `search`. Exports or
     imports a file: `download` / `upload`.
  6. Two different actions of the same kind sit side by side: text.
  7. The visible text shows a current value the user needs (player `Qualität: 1080p`): text.
  8. Otherwise (domain verbs, role and account changes, first-run and sign-in steps, `Anfragen`): text.

  One meaning per symbol (`cross` never deletes, `ban` only declines, `play` only starts playback, `previous` /
  `next` only page, `back` only navigates back):

  | Symbol | Meaning |
  |---|---|
  | `airplay` | open the system AirPlay picker (drawn in the app's icon style, never Apple's artwork) |
  | `archive` | archive (first step) |
  | `back` | navigate back to the parent page |
  | `ban` | decline (a request, a device sign-in, a cleanup run) |
  | `bell` | open the notifications |
  | `bellRing` / `bellOff` | notify about new videos of this YouTube channel on / off (toggle with `aria-pressed`) |
  | `bookmark` | to-watch shelf |
  | `calendar` | schedule |
  | `check` | accept: approve, confirm, apply, done, mark read, take a candidate, watched |
  | `checkAll` | mark everything read |
  | `chevronDown` / `chevronUp` | show more, load more, open an inline panel / show less, close it |
  | `collection` | add to a collection |
  | `comment` | reviews (reserved) |
  | `copy` | copy |
  | `cross` | close, cancel, take out of a list (`Herausnehmen`), remove from a field, hide a recommendation |
  | `details` | open the detail page of the shown title |
  | `dice` | surprise me |
  | `download` | download, export |
  | `edit` | edit, change the current choice (source, output device) |
  | `filter` | open the filter popover of a block (`Überrasch mich`) |
  | `grip` | drag handle |
  | `heart` | top shelf |
  | `keep` | keep |
  | `list` | show the channel list |
  | `lock` / `unlock` | lock, unlock a field or the admin lock |
  | `menu` | open the menu |
  | `next` / `previous` | page, image, carousel, time window |
  | `pause` / `play` | pause / start or resume playback (titles, carousel rotation) |
  | `person` | person or profile (reserved) |
  | `playlist` | add to a playlist, the queue |
  | `plus` | create a new object, add a row or entry |
  | `refresh` | reload, refresh, retry |
  | `resume` | continue playback at the remembered position (`Fortsetzen`, shown with its text) |
  | `restore` | restore, discard unsaved changes, reset |
  | `save` | store the form as it is |
  | `search` | search, look up |
  | `select` | start selecting several titles |
  | `send` | recommend |
  | `shield` | protect (admin lock) |
  | `shuffle` | draw a new random selection |
  | `sliders` | manage channels |
  | `speaker` | audio output device (reserved) |
  | `start` | jump to the start of the program |
  | `stop` | stop playback |
  | `trash` | delete for good (first step of the two-step delete) |
  | `up` / `down` | move |
  | `upload` | import a file, choose a picture |

  Keep text (no universally self-explanatory icon):

  | Control | Reason |
  |---|---|
  | Confirm steps (`Ja, löschen`, `Ja, entfernen`, `Anfrage ablehnen`, `Neuen Server bestätigen`, `Ja, die Historie ist vollständig`, ...) | the step states the consequence |
  | `Bedingung zu {group} hinzufügen` / `Gruppe zu {group} hinzufügen` (cleanup rule) | two additions side by side |
  | `Scharf schalten`, `Zurück in den Probelauf`, `Jetzt ausführen`, `Aufgabe starten`, `Import starten`, `Probelauf starten`, `Testen und hinzufügen`, `Reaktivieren`, `Sendeplan zurücksetzen` | domain verbs; `play` means playback |
  | `Scannen`, `Vorschaubilder erzeugen`, `Korrigieren` (fix match), `Stattdessen eine ID eingeben`, `Bewusst ohne Treffer`, `Manuelle Zuordnung lösen` | domain verbs, no symbol |
  | `Verbindung testen`, `Secret erneuern`, `Widerrufen`, `Reset-Code` | no universal symbol |
  | `Sperren` / `Entsperren`, `Zum Admin machen` / `Zum Benutzer machen`, `Als neuen Benutzer einladen` / `Erneut einladen` | role and account changes |
  | `Anmelden`, `Admin anlegen`, `Weiter`, `Konto anlegen`, `Passwort setzen`, `Passwort ändern`, `Bei Plex anmelden`, `Erneut anmelden`, `Von Plex abmelden`, `Abmelden`, `Abmelden auf allen Geräten` | sign-in, first-run and sign-out steps |
  | `Anfragen` and the request menu entry `Eigene` | no universal request symbol |
  | `Für alle Geräte veröffentlichen` (appearance) | no universal publish symbol |
  | `YouTube-Konto verknüpfen`, `Erneut verknüpfen`, `Verknüpfung lösen` | account link steps, like the Plex sign-in |
  | `Von vorn` (beside `Fortsetzen`) | two playback starts side by side |
  | `Abbrechen` / `Jetzt` (YouTube countdown) | two actions of the same kind side by side |
  | `Keine Vor-Historie für {library} bestätigen`, `Lese-Lücken bestätigen`, `Eindeutige Vorschläge der Auswahl bestätigen`, `Auswahl als ohne Treffer markieren` | attestations and conditions; `check` would read as approve |
  | `Aus Vorlage: {name}`, `Füllmaterial-Vorlagen`, `Tags für Füllmaterial`, `Audiospur` (per title), `Anderer Titel`, `Andere Serie`, `Jetzt` (guide), `Zurück zu Live`, `Stöbern gehen` (empty state) | names, sub-pages or a jump without a universal symbol |
  | Player `Qualität: {quality}` | shows the current value |

## Glossary

| Term | Meaning | Do not use |
|---|---|---|
| Regal | a library from the users' point of view (movies, series) | Bibliothek (except in administration), Sammlung |
| Bibliothek | the same in administration (create, folders, scan) | Regal (in administration) |
| Fach | a building block of the home page | Modul, Widget, Kachel |
| `Fächer` | settings page for showing and hiding the sections of the home page (D154: in Settings, no header button) | Startseite anpassen, Module, `Regal umräumen` |
| `Für dich` | the page `/` (the home page): sidebar entry, page title and every mention in texts and docs (D155) | Start, Startseite (`Start` is only the library tab) |
| Regale | heading of the main list of the sidebar; the pencil `Seitenleiste anpassen` sits at the end of its row (D155) | Bibliotheken, Navigation, `Menü` |
| Start (library tab) | first tab of a library (`/library/$id`): its blocks of `Für dich` (carousel, Griffbereit, `Frisch eingeräumt`, `Nächste Folge`, `Bald gelöscht`) plus `Ungesehen` and `Überrasch mich`; never the page `/` | Startseite, `Übersicht` |
| `Stöbern` (library tab) | tab `/library/$id/browse`: the `Stöbern` lists of the library's area (movies, shows, anime) | Entdecken, Discover |
| Regal (library tab) | tab `/library/$id/shelf`: the library's recommendations on top, the grid with its filters below | Raster, Alle Titel, Bibliothek |
| Kollektion / Kollektionen | a set of titles of one library, also the library tab: `Automatisch` (TMDB or NFO), `Von Hand` or `Smart` (a saved filter), `Für alle` (created by admins) or `Nur für dich` | Collection, Sammlung, Set, Liste |
| `Überrasch mich` | block on `Für dich` and the library Start tab that opens a random title matching its filters (button `Los`) | Zufall, Zufallstitel, `Würfeln` |
| Ungesehen | titles the user has not watched: row on the library Start tab, grid filter, `Nur Ungesehenes` | Ungeschaut, Neu |
| `Aktuelle Season` | `Stöbern` list of anime libraries: the anime of the current season | Aktuelle Staffel (a `Staffel` belongs to one series), Saison |
| Benachrichtigungen | the bell next to the profile, its panel and the settings section that switches each kind; `Hinweise` stay the admin notices | Mitteilungen, Hinweise, Nachrichten |
| Empfehlung / `Empfehlen` | a title one user recommends to others, with an optional note; block `Empfohlen für dich` | Tipp, Vorschlag; not `Steht gleich daneben` (similar titles) |
| Rezension | a user's text about a movie or series, shown with the author's stars | Kritik, Review, Kommentar |
| Seitenleiste anpassen | pencil button of the sidebar, opens the reorder mode (D150) | Navigation bearbeiten, Menü sortieren |
| Merkregal | own watchlist | Merkliste, Watchlist |
| Lieblingsregal | own favorites | Favoriten, Favorit |
| Ins Merkregal / Steht im Merkregal | toggle on detail page and card | Merken, Auf die Merkliste |
| Ins Lieblingsregal / Im Lieblingsregal | toggle on the detail page | Als Favorit markieren |
| Herausnehmen | take a title out of the Merkregal, Lieblingsregal or playlist (nothing is deleted) | Entfernen, `Löschen` |
| `Stöbern` | view current titles at TMDB, also outside the shelves | Entdecken, Discover |
| Steht in deinem Regal / Nicht im Regal | status of a title while browsing | Vorhanden, `In der Bibliothek` |
| `Frisch eingeräumt` | recently added titles | `Zuletzt hinzugefügt`, Neu |
| `Eingeräumt am` | date added | `Hinzugefügt am` |
| Griffbereit | titles in progress | Weiterschauen, Fortsetzen (as the name of the section) |
| Fortsetzen | button that continues playing at the remembered position | Weiterschauen (as a button) |
| Abspielen / `Von vorn` | play button of a title without a position / start a started title from the beginning | Starten, Neu starten |
| YouTube-Konto verknüpfen / Verknüpfung lösen | link the own YouTube account (Settings) / remove the link | Verbinden, Trennen, Import |
| deaktiviert / aktivieren (Addon) | an addon an admin switched off and the way back, also where a feature is gone for that reason (`YouTube ist auf diesem Server deaktiviert.`, D178) | ausgeschaltet, abgeschaltet |
| Abo | a channel the user subscribed to on YouTube | Follow, Kanal folgen |
| Glocke | per-channel switch for notifications about new videos | Benachrichtigungston, Abo-Glocke |
| `Nächste Folge` | next unwatched episode of a series | Next up |
| Steht gleich daneben | similar titles | `Ähnliche Titel`, Empfehlungen |
| Folge | episode of a series | Episode |
| Titel | a movie or a series, also as a counter (`12 Titel`) | Eintrag, Item, Medium |
| Gesehen / Als gesehen markieren | watched status | Angeschaut, Erledigt |
| `Bald gelöscht` | marked by a deletion rule | Bald weg, Wird aussortiert |
| Scan / Scannen | search library folders for files (administration) | Durchsehen (in administration) |
| Einstellungen | own account and own playback | Konto, Profil (as a page name) |
| Verwaltung | admin area with server, users, libraries | Server-Konfiguration, Admin (as a page name) |
| Benutzer | role without admin rights | User |
| Nicht zugeordnet | files without a match in the metadata | Ungematcht |
| Zuordnung korrigieren | choose a metadata match manually | Fix-Match |
| Live-TV | channels with a running program, the area `/livetv` | Live TV, Fernsehen |
| Sender | a Live TV channel | Kanal |
| Sendung | one program of a channel's timeline | Programm, Beitrag |
| Programmübersicht | the guide of all channels over time | EPG, Fernsehprogramm, Guide |
| Senderliste | the channel list `/livetv`, linked from the guide | Kanalliste, Senderübersicht |
| Sender verwalten | the management of own channels, icon link in the guide | Kanäle bearbeiten |
| Sendeplan | the editable schedule of a channel (blocks and entries) | Zeitplan, Programmplan |
| Sendungen | the list button of the live player: the channel's programs around now | Sendeplan, Programm |
| Liste | the list behind the list button of a player (playlist, season, programs), region `Liste: <name>` | Warteschlange, Queue |
| Von Anfang an | live player: back to the start of what can be watched again | Neu starten, Restart |
| Audiospur / Audiospuren | one audio stream of a title (player track menu); a channel editor can fix it per title on a channel (`Audiospur festlegen`) | Tonspur, Audiotrack, Sprachspur |
| Füllmaterial | clips that fill gaps between programs (filler) | Filler, Lückenfüller |
| Block / Sendeblock | a time block of a Sendeplan; `Block` in buttons and headings, `Sendeblock` in running text | Zeitfenster, Abschnitt |
| Sendeplatz | one entry of a block (`entry` in code and docs) | Eintrag, Slot |
| Füllmaterial-Vorlage / Vorlage | reusable filler settings; the full term in headings, `Vorlage` in buttons (`Neue Vorlage`) | Preset, Profil |
| Vor der Sendung / Unterbrechung / Nach der Sendung | filler roles pre-roll, mid-roll, post-roll | Pre-Roll, Werbepause |
| Auffüllen / Ersatz / Senderkennung | filler roles tail (padding up to the next start), fallback, channel ident | Padding, Fallback, Ident |
| Clip-Bibliothek | a library of type clips (Füllmaterial) | Filler-Bibliothek |
| Clip-Tag / Tag | a label on a clip (`das Tag`, plural `Tags`) | Schlagwort, Label, der Tag |
| Sender, Benutzer, Live-TV (administration) | the admin wording on the settings and users pages (`Darf Sender anlegen`) | Kanal, User |
| Gerät / Geräte | an app, browser or API key that signs in (`Device`), page `/devices` and `/admin/devices` | Endgerät, Client, Sitzung |
| API-Schlüssel | a key for scripts and IPTV clients; it is shown once and acts like its own device (D138) | API-Key (only for Sonarr/Radarr), Token, Zugangsschlüssel |
| Gerät verbinden | page `/link` where a signed-in person approves a TV or console by its code (device code, D138) | Gerät koppeln, Pairing |
| Code (on `/link`) | the user code a device shows (`XXXX-XXXX`) | PIN, Gerätecode |
| widerrufen | end a device's sign-in for good (`Widerrufen` as the button) | sperren (that disables a user), abmelden (that is the own sign-out) |
| Integrationen | admin page `/admin/integrations` for Sonarr/Radarr instances | Anbindungen |
| API-Key (Sonarr/Radarr) | the key of an *arr instance, entered on the integrations page, named as Sonarr/Radarr name it | API-Schlüssel (that is Snugshelf's own key) |
| Medien-Manager | a service that owns library files and deletes them for a deletion rule, such as Sonarr/Radarr (ADDONS.md 1.1) | Verwalter, Manager (alone), Downloader |
| Feed / Eintrag / folgen | an external channel a user follows in a feed library, delivered by an addon feed source (podcast, channel; D171); its items are `Einträge` (`Neue Einträge`, `Neue Feed-Einträge`), a user `folgt` a feed (`Deine Feeds`) | Kanal (that is Live TV), Abo, Abonnement, Episode (for an entry), abonnieren |
| Pfadzuordnung | *arr path -> Snugshelf path of the same folder | Pfad-Mapping |
| Webhook-Secret | password of the *arr webhook connection, shown once after creating or renewing | Webhook-Passwort, Token |
| Anfrageziel | what a request sends to an *arr instance: quality profile, root folder, tags, standard or 4K (D145) | Ziel (alone), Profil, Zielordner |
| Vorgabe (`Standard (Vorgabe)`, `4K (Vorgabe)`) | the request target a kind uses by default for one quality | Standard (that is the quality), Default |
| Anfrage / anfragen | a user's wish that Sonarr/Radarr fetches a title (D146); button `Anfragen`, pages `Meine Anfragen` and `Anfragen` (administration) | Request, Wunsch (that is the Merkregal), Bestellung |
| Freigabe (Anfrage) / freigeben | an admin approves a request (`Wartet auf Freigabe`, `Freigeben und senden`, `Anfragen automatisch freigeben`) | Genehmigung; never `Altersfreigabe` |
| Altersfreigabe | the age rating of a title or the age limit of a user; never shortened to `Freigabe` | Freigabe (that is the approval of a request), FSK |
| Kontingent | how many movies or seasons a user may request within a number of days (`Film-Kontingent`, `Staffel-Kontingent`), also the keep mark quota; `Limit` stays for playback limits | Quote, Limit (for requests) |
| Zurückziehen | the owner cancels an own pending or failed request; an admin `löscht` it | Stornieren, Abbrechen |
| Eigene (Anfrage) | the entry of the request menu that opens the request dialog (quality, seasons, more choices); `Standard` and `4K` request at once | Benutzerdefiniert, Erweitert, Individuell |
| Trailer einbetten | the server setting that plays Discover trailers in an embedded player; off = links to YouTube | YouTube-Einbettung, Video-Einbindung |
| Bilder | the image row of a Discover detail page and its large view | Galerie, Fotos |
| Im Regal ansehen | link from a Discover page to the item of a title on the shelf | Zum Item, Öffnen |
| TMDB-Bewertung, Stimmen | the TMDB average and the number of votes on a Discover page; `Bewertung` alone is the user's own stars | Rating, Score, Votes |
| Noch nicht im Regal | section of a person page with the person's titles that are not on the shelf | Weitere Titel, Filmografie |

## English

Same image, same limits, brief and friendly, without "Please". Administration stays technical
(Library, Scan, Metadata, User, Unmatched, Fix match). E2E searches for English texts: new names should not contain another
link or button name as a substring (otherwise the test searches with `exact: true`).
Icon buttons follow the rule in "Limits" (D153, T15): the English name is the tooltip, word for word, verb plus object
for new names (`Edit Movies`, `Take Big Buck Bunny out`); existing names stay, so E2E selectors do not change.
`Take out` (cross) is not `Delete` (trash), `Cancel` (cross) is not `Decline` (ban).

| German | English | Do not use |
|---|---|---|
| Regal / Regale | shelf / Shelves | Libraries (except in administration) |
| Fach / `Fächer` | section / Sections | module, widget |
| Merkregal | To-watch shelf | Watchlist |
| Lieblingsregal | Top shelf | Favorites |
| Ins Merkregal / aus dem Merkregal nehmen | `Put … on the to-watch shelf` / `Take … off the to-watch shelf` | Add to watchlist |
| Im Lieblingsregal (card) | On the top shelf | Favorite |
| Herausnehmen | Take out | Remove (where nothing is deleted) |
| `Stöbern` | Browse | Discover |
| Steht in deinem Regal / `Noch nicht im Regal` | On your shelf / Not on the shelf yet | In library |
| `Auf deinem Regal` (carousel section, D154) | On your shelf (same words as the availability state, accepted) | |
| `Frisch eingeräumt` | Fresh on the shelf | Recently added |
| `Eingeräumt am` (sorting) | Date shelved | Date added |
| Griffbereit | Within reach | Continue watching |
| Fortsetzen / `Von vorn` / Abspielen | Resume / From start / Play | Continue |
| YouTube-Konto verknüpfen / Verknüpfung lösen | Link YouTube account / Unlink | Connect, Import |
| deaktiviert / aktivieren (Addon) | disabled / enable | switched off, turned off |
| Abo / Glocke | subscription / bell | follow |
| `Nächste Folge` | Next up | |
| `Bald gelöscht` | Up for deletion | Leaving soon |
| Einstellungen (own account) | Settings | Account (as a page name) |
| Server-Einstellungen (administration) | Server settings | Settings |
| Verwaltung | Administration, button `Admin` | |
| Folge | episode | |
| Live-TV | Live TV | |
| Sender | channel | station |
| Sendung | program | show (a series is a show) |
| Programmübersicht | Guide | EPG, TV listings |
| Senderliste | Channel list | Channels overview |
| Sender verwalten | Manage channels | |
| Für dich | For you | Home, Start, Home page (as a name) |
| Regale (sidebar heading) | Shelves | Libraries, Navigation |
| Start (library tab) | Start | Home, Overview |
| `Stöbern` (library tab) | Browse | Discover |
| Regal (library tab) | Shelf | Grid, All titles |
| Kollektion / Kollektionen | collection / Collections (`Automatic`, `Hand-picked`, `Smart`, `For everyone`, `Only for you`) | set, list |
| `Überrasch mich` | Surprise me (button `Go`) | Random, Shuffle |
| Ungesehen | Unwatched (`Only unwatched`) | Unseen, New |
| `Aktuelle Season` | Current season | Current series |
| Benachrichtigungen | Notifications | Alerts, Messages, Notices (admin) |
| Empfehlung / `Empfohlen für dich` | recommendation / Recommended for you (button `Recommend`) | suggestion, tip |
| Rezension | review | comment, critique |
| Seitenleiste anpassen | Customize sidebar | Edit menu |
| Sendeplan | schedule | |
| Sendungen (live player list) | Programs | Schedule |
| Liste (player) | List | Queue |
| Von Anfang an | From the start | Restart |
| Audiospur / Audiospuren | audio track / Audio tracks | sound track, audio stream |
| Füllmaterial | filler | |
| Block / Sendeblock | block | time slot |
| Sendeplatz | slot | entry (in the UI) |
| Füllmaterial-Vorlage / Vorlage | filler preset (headings) / preset (buttons, `New preset`) | template, profile |
| Vor der Sendung / Unterbrechung / Nach der Sendung | Before / Break / After | Pre-roll, Mid-roll, Post-roll, ad break |
| Auffüllen / Ersatz / Senderkennung | Padding / Fallback / Channel ident | Tail, Bumper |
| Clip-Bibliothek / Clip-Tag / Tag | clip library / clip tag / tag | label |
| Gerät / Geräte | device / Devices | client, session |
| API-Schlüssel | API key | API token, access key |
| Gerät verbinden | Link device | Pair device |
| Code (on `/link`) | code | PIN |
| widerrufen | revoke (`Revoke` as the button) | block, disable |
| Integrationen | Integrations | Connections |
| API-Key (Sonarr/Radarr) | API key (on the integrations page) | token |
| Medien-Manager | media manager | manager (alone), downloader |
| Feed / Eintrag / folgen | feed / entry / follow (`Your feeds`, `New entries`, `New feed entries`) | channel, subscription, episode (for an entry), subscribe |
| Pfadzuordnung | path mapping | path map |
| Webhook-Secret | webhook secret | webhook password |
| Anfrageziel | request target | target (alone), profile |
| Vorgabe | default (`Standard (Default)`, `4K (Default)`) | preset (that is the filler preset) |
| Anfrage / anfragen | request (`Request`, `My requests`, `Requests`) | order, wish |
| Freigabe (Anfrage) / freigeben | approval / approve (`Waiting for approval`, `Approve and send`) | grant, accept |
| Altersfreigabe | age rating | approval |
| Kontingent | quota (`Movie quota`, `Season quota`) | limit (for requests), allowance |
| Zurückziehen | withdraw (`Withdraw request`); admins `Delete` | cancel (alone), revoke |
| Eigene (Anfrage) | custom (menu entry `Custom`) | advanced, individual |
| Trailer einbetten | embed trailers | YouTube embedding |
| Bilder | images | gallery, photos |
| Im Regal ansehen | view on the shelf | open item |
| TMDB-Bewertung, Stimmen | TMDB rating, votes | score |
| Noch nicht im Regal | not on the shelf yet | more titles, filmography |
