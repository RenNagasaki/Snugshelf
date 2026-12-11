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

- **Administration (admin area) is worded technically.** There it says `Bibliothek`, `Scan`, `Metadaten`, `Aufgabe`,
  `Verwaltung`. The shelf imagery applies only in the interface for users (home page, shelves, detail pages, lists).
- Technical and security terms stay literal: `Transcoding`, `Netzwerk`, `Port`, `HTTPS`, `Passwort`, `Zwei-Faktor`, `Audio`,
  `Untertitel`, `Qualität`, `Rolle`, `Rechte`.
- Error messages first say what happened, then what you can do. The image at most in the noun.
- Established terms stay: `Playlist`, `Watch Party`, `Live-TV`, `Staffel`, `Folge`, `Trailer`.
- Destructive things are not played down: `löschen`, `abmelden`, `Server neu starten`. `Herausnehmen` only where nothing is deleted.
- If a shelf term is ambiguous, the clear word applies.
- A label that joins a state and the action of a toggle separates them with a spaced en dash (`Behalten bis 31.12.2026 – nicht mehr behalten`), as the other sentence breaks in the locales do (D154).
- **Icon buttons (D153).** An action shows only an icon when its symbol is unambiguous and it either repeats (one per
  row, card or panel, or a pair like previous/next) or is a one-off control with a universal symbol (close, menu,
  load more, download, copy). The text stays the accessible name and is the tooltip, word for word (verb plus object
  for new names, e.g. `Filme bearbeiten` in the libraries table; existing names stay as they are, e.g. `Löschen` in the users
  table). One meaning per symbol:

  | Symbol | Meaning |
  |---|---|
  | `edit` | edit |
  | `trash` | delete for good (first step of the two-step delete) |
  | `cross` | take out of a list (`Herausnehmen`), remove from a field, decline, close |
  | `up` / `down` | move |
  | `previous` / `next` | page, image, carousel, time window |
  | `refresh` | refresh or retry in a row |
  | `lock` / `unlock` | lock, unlock |
  | `restore` | restore |
  | `chevronDown` / `chevronUp` | show more, load more / show less |
  | `check` | approve |
  | `stop` | stop playback |
  | `download`, `copy`, `menu` | download, copy, open the menu |
  | `calendar` | schedule |
  | `pause` / `play` | pause or resume the carousel |
  | `details` | open the detail page of the shown title (home carousel, D154) |
  | `shuffle` | draw a new random selection (home carousel, D154) |

  A button keeps its text when it is the primary action of a page or dialog (Play, Resume, Request, Play all),
  submits or cancels a form (Save, Cancel), creates a new object (Add library, New rule), cancels a pending state,
  confirms a step (`Ja, löschen`), sits inside a notice or alert (Reload, Try again), is a disclosure toggle with a
  changing verb (Manage/Close) unless both states have their own unambiguous symbol (lock/unlock, pause/play,
  more/less), or has no unambiguous symbol (Scan, Arm, Revoke, Make admin).

## Glossary

| Term | Meaning | Do not use |
|---|---|---|
| Regal | a library from the users' point of view (movies, series) | Bibliothek (except in administration), Sammlung |
| Bibliothek | the same in administration (create, folders, scan) | Regal (in administration) |
| Fach | a building block of the home page | Modul, Widget, Kachel |
| `Fächer` | settings page for showing and hiding the sections of the home page (D154: in Settings, no header button) | Startseite anpassen, Module, `Regal umräumen` |
| Für dich | the home page `/` in the sidebar | Start, Startseite (as a link name) |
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
Icon buttons follow the rule in "Limits" (D153): the English name is the tooltip, word for word, verb plus object for
new names (`Edit Movies`, `Take Big Buck Bunny out`); existing names stay, so E2E selectors do not change.
`Take out` (cross) is not `Delete` (trash).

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
| Für dich | For you | Home, Start |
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
