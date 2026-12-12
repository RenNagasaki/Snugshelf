> German version, snapshot of 2026-11-30, section "Symbol-Knöpfe" updated 2026-12-12. The English [sprache.md](sprache.md) is the source.

# Sprache der Oberfläche

Gilt für alle sichtbaren Texte der WebUI (`web/src/i18n/locales/de/`), auch für Fehler, Leerzustände, Dialoge,
Tooltips und neue Features. Englisch (`locales/en/`) folgt demselben Bild, Glossar am Ende.

## Bild und Tonfall

Die Sammlung ist ein Regal. Titel stehen darin, werden eingeräumt, herausgenommen, gewünscht. Man stöbert und greift zu.

- Du-Form, ruhig, freundlich, knapp. Kurze Hauptsätze, aktive Verben.
- Knöpfe sagen in zwei bis vier Wörtern, was passiert.
- Kein Ausrufezeichen, keine Emojis, keine Werbesprache, kein erzwungener Witz.
- Ein Bild pro Satz. Die Metapher nicht stapeln.
- Leerzustände bleiben im Bild und sind kurz: „Dieses Regal ist leer.“, „In diesem Fach steht noch nichts.“
- Laden bleibt ohne Bild: „Wird geladen …“.

## Grenzen

- **Verwaltung (Admin-Bereich) ist technisch formuliert.** Dort heißt es Bibliothek, Scan, Metadaten, Aufgabe,
  Verwaltung. Das Regal-Bild gilt nur in der Oberfläche für Nutzer („Für dich“, Regale, Detailseiten, Listen).
- Technisches und Sicherheit bleiben wörtlich: Transcoding, Netzwerk, Port, HTTPS, Passwort, Zwei-Faktor, Audio,
  Untertitel, Qualität, Rolle, Rechte.
- Fehlermeldungen sagen zuerst, was passiert ist, dann was man tun kann. Das Bild höchstens im Substantiv.
- Etablierte Begriffe bleiben: Playlist, Watch Party, Live TV, Staffel, Folge, Trailer.
- Destruktives wird nicht verniedlicht: löschen, abmelden, Server neu starten. „Herausnehmen“ nur, wo nichts gelöscht wird.
- Ist ein Regal-Begriff mehrdeutig, gilt das klare Wort.
- **Symbol-Knöpfe (D153, verschärft durch Feedback I T15).** Ein Bedienelement zeigt nur ein Symbol (`IconButton`,
  `IconLink`, für eine Dateiwahl `IconFileInput`), außer seine Aktion hat kein allgemein verständliches Symbol. Der Text
  bleibt der zugängliche Name und ist der Tooltip, Wort für Wort (Verb plus Objekt für neue Namen, z. B. „Filme
  bearbeiten“; bestehende Namen bleiben, z. B. „Löschen“ in der Benutzertabelle). Es gilt die erste passende Regel:

  1. Inhalt statt Aktion (Titel, Name, Kanal, Karte, Vorschaubild, Avatar, Optionswert einer Auswahl, eines Chips
     oder Menüs, Zeile eines Suchergebnisses): außerhalb der Regel, bleibt wie er ist.
  2. Bestätigungsschritt einer zweistufigen Aktion („Ja, löschen“, „{name} endgültig löschen“): Text.
  3. Ein Symbol der Tabelle unten hat genau diese Bedeutung: dieses Symbol.
  4. Schließt oder bricht einen Dialog, ein Formular, ein Panel oder einen Bestätigungsschritt ab: `cross`. Lehnt eine
     Anfrage, ein Gerät oder einen Lauf ab: `ban`.
  5. Legt ein neues Objekt an oder fügt eine Zeile oder einen Eintrag hinzu: `plus`. Nimmt an (genehmigen,
     bestätigen, anwenden, fertig, Kandidat übernehmen): `check`. Speichert ein Formular, wie es ist: `save`. Lädt
     neu, aktualisiert oder wiederholt: `refresh`. Kehrt zu einem gespeicherten oder früheren Stand zurück: `restore`.
     Klappt ein Panel oder eine Liste auf oder zu: `chevronDown` / `chevronUp` mit `aria-expanded`. Führt zurück zur
     übergeordneten Seite: `back` (Link). Sucht oder schlägt nach: `search`. Exportiert oder importiert eine Datei:
     `download` / `upload`.
  6. Zwei verschiedene Aktionen derselben Art stehen nebeneinander: Text.
  7. Der sichtbare Text zeigt einen aktuellen Wert, den man braucht (Player „Qualität: 1080p“): Text.
  8. Sonst (Fachverben, Rollen- und Kontoänderungen, Erststart- und Anmeldeschritte, „Anfragen“): Text.

  Ein Symbol, eine Bedeutung (`cross` löscht nie, `ban` lehnt nur ab, `play` startet nur die Wiedergabe,
  `previous` / `next` blättern nur, `back` führt nur zurück):

  | Symbol | Bedeutung |
  |---|---|
  | `airplay` | AirPlay-Auswahl des Systems öffnen (im Stil der App gezeichnet, nie Apples Grafik) |
  | `archive` | archivieren (erster Schritt) |
  | `back` | zurück zur übergeordneten Seite |
  | `ban` | ablehnen (Anfrage, Geräte-Anmeldung, Lösch-Lauf) |
  | `bell` | Benachrichtigungen öffnen |
  | `bookmark` | Merkregal |
  | `calendar` | Sendeplan |
  | `check` | annehmen: genehmigen, bestätigen, anwenden, fertig, als gelesen markieren, Kandidat übernehmen, gesehen |
  | `checkAll` | alles als gelesen markieren |
  | `chevronDown` / `chevronUp` | mehr zeigen, mehr laden, Panel aufklappen / weniger zeigen, zuklappen |
  | `collection` | zu einer Kollektion hinzufügen |
  | `comment` | Rezensionen (reserviert) |
  | `copy` | kopieren |
  | `cross` | schließen, abbrechen, aus einer Liste herausnehmen, aus einem Feld entfernen, Empfehlung ausblenden |
  | `details` | Detailseite des gezeigten Titels öffnen |
  | `dice` | Überrasch mich |
  | `download` | herunterladen, exportieren |
  | `edit` | bearbeiten, aktuelle Wahl ändern (Quelle, Ausgabegerät) |
  | `filter` | filtern (reserviert) |
  | `grip` | Ziehgriff |
  | `heart` | Lieblingsregal |
  | `keep` | behalten |
  | `list` | Senderliste zeigen |
  | `lock` / `unlock` | Feld oder Admin-Sperre sperren, entsperren |
  | `menu` | Menü öffnen |
  | `next` / `previous` | Seite, Bild, Karussell, Zeitfenster |
  | `pause` / `play` | anhalten / Wiedergabe starten oder fortsetzen (Titel, Karussell) |
  | `person` | Person oder Profil (reserviert) |
  | `playlist` | zu einer Playlist hinzufügen, die Liste im Player |
  | `plus` | neues Objekt anlegen, Zeile oder Eintrag hinzufügen, einem Kanal folgen |
  | `refresh` | neu laden, aktualisieren, erneut versuchen |
  | `restore` | wiederherstellen, ungespeicherte Änderungen verwerfen, zurücksetzen |
  | `save` | Formular speichern, wie es ist |
  | `search` | suchen, nachschlagen |
  | `select` | mehrere Titel auswählen |
  | `send` | empfehlen |
  | `shield` | schützen (Admin-Sperre) |
  | `shuffle` | neue Zufallsauswahl |
  | `sliders` | Sender verwalten |
  | `speaker` | Audio-Ausgabegerät (reserviert) |
  | `start` | zum Anfang der Sendung springen |
  | `stop` | Wiedergabe stoppen |
  | `trash` | endgültig löschen (erster Schritt des zweistufigen Löschens) |
  | `up` / `down` | verschieben |
  | `upload` | Datei importieren, Bild auswählen |

  Text bleibt (kein allgemein verständliches Symbol):

  | Bedienelement | Grund |
  |---|---|
  | Bestätigungsschritte („Ja, löschen“, „Ja, entfernen“, „Anfrage ablehnen“, „Neuen Server bestätigen“, „Ja, die Historie ist vollständig“, …) | der Schritt nennt die Folge |
  | „Bedingung zu {group} hinzufügen“ / „Gruppe zu {group} hinzufügen“ (Lösch-Regel) | zwei Hinzufügungen nebeneinander |
  | „Clientschlüssel entfernen“ / „API-Key entfernen“ (YouTube-Einstellungen) | zwei Entfernungen nebeneinander |
  | „Scharf schalten“, „Zurück in den Probelauf“, „Jetzt ausführen“, „Aufgabe starten“, „Import starten“, „Probelauf starten“, „Testen und hinzufügen“, „Reaktivieren“, „Sendeplan zurücksetzen“ | Fachverben; `play` heißt Wiedergabe |
  | „Scannen“, „Vorschaubilder erzeugen“, „Korrigieren“ (Zuordnung), „Stattdessen eine ID eingeben“, „Bewusst ohne Treffer“, „Manuelle Zuordnung lösen“ | Fachverben, kein Symbol |
  | „Verbindung testen“, „Secret erneuern“, „Widerrufen“, „Reset-Code“ | kein allgemeines Symbol |
  | „Sperren“ / „Entsperren“, „Zum Admin machen“ / „Zum Benutzer machen“, „Als neuen Benutzer einladen“ / „Erneut einladen“ | Rollen- und Kontoänderungen |
  | „Anmelden“, „Admin anlegen“, „Weiter“, „Konto anlegen“, „Passwort setzen“, „Passwort ändern“, „Bei Plex anmelden“, „Erneut anmelden“, „Von Plex abmelden“, „Abmelden“, „Abmelden auf allen Geräten“ | Anmelde-, Erststart- und Abmeldeschritte |
  | „Anfragen“ und der Menüeintrag „Eigene“ | kein allgemeines Symbol für Anfragen |
  | „Für alle Geräte veröffentlichen“ (Erscheinungsbild) | kein allgemeines Symbol für Veröffentlichen |
  | „Aus YouTube übernehmen“ | übernimmt Abos aus einem Konto, keine Datei |
  | „{{count}} Kanälen folgen“ (YouTube-Import) | die Zahl zählt vor dem Klick |
  | „Keine Vor-Historie für {library} bestätigen“, „Lese-Lücken bestätigen“, „Eindeutige Vorschläge der Auswahl bestätigen“, „Auswahl als ohne Treffer markieren“ | Bestätigungen und Bedingungen; `check` läse sich als genehmigen |
  | „Aus Vorlage: {name}“, „Füllmaterial-Vorlagen“, „Tags für Füllmaterial“, „Audiospur“ (je Titel), „Anderer Titel“, „Andere Serie“, „Jetzt“ (Programmführer), „Zurück zu Live“, „Stöbern gehen“ (Leerzustand) | Namen, Unterseiten oder ein Sprung ohne allgemeines Symbol |
  | Player „Qualität: {quality}“ | zeigt den aktuellen Wert |

## Glossar

| Begriff | Bedeutung | Nicht verwenden |
|---|---|---|
| Regal | eine Bibliothek aus Sicht der Nutzer (Filme, Serien) | Bibliothek (außer in der Verwaltung), Sammlung |
| Bibliothek | dasselbe in der Verwaltung (anlegen, Ordner, Scan) | Regal (in der Verwaltung) |
| Fach | ein Baustein von „Für dich“ | Modul, Widget, Kachel |
| Fächer / Regal umräumen | Seite und Knopf zum Ein- und Ausblenden der Fächer | Startseite anpassen, Module |
| Für dich | die Seite `/`: Eintrag der Seitenleiste, Seitentitel und jede Erwähnung in Texten und Doku (D155) | Start, Startseite („Start“ ist nur der Reiter einer Bibliothek) |
| Regale | Überschrift der Hauptliste der Seitenleiste; der Stift „Seitenleiste anpassen“ sitzt am Ende ihrer Zeile (D155) | Bibliotheken, Navigation, Menü |
| Start (Reiter) | erster Reiter einer Bibliothek (`/library/$id`): ihre Fächer aus „Für dich“ (Karussell, Griffbereit, Frisch eingeräumt, Nächste Folge, Bald gelöscht) plus „Ungesehen“ und „Überrasch mich“; nie die Seite `/` | Startseite, Übersicht |
| Stöbern (Reiter) | Reiter `/library/$id/browse`: die Stöbern-Listen des Bereichs der Bibliothek (Filme, Serien, Anime) | Entdecken, Discover |
| Regal (Reiter) | Reiter `/library/$id/shelf`: oben die Empfehlungen der Bibliothek, darunter das Raster mit seinen Filtern | Raster, Alle Titel, Bibliothek |
| Kollektion / Kollektionen | eine Auswahl von Titeln einer Bibliothek, auch der Reiter: „Automatisch“ (TMDB oder NFO), „Von Hand“ oder „Smart“ (gespeicherter Filter), „Für alle“ (von Admins angelegt) oder „Nur für dich“ | Collection, Sammlung, Set, Liste |
| Überrasch mich | Fach auf „Für dich“ und im Reiter Start, das einen zufälligen passenden Titel öffnet (Knopf „Los“) | Zufall, Zufallstitel, Würfeln |
| Ungesehen | Titel, die man noch nicht gesehen hat: Reihe im Reiter Start, Filter im Raster, „Nur Ungesehenes“ | Ungeschaut, Neu |
| Aktuelle Season | Stöbern-Liste von Anime-Bibliotheken: die Anime der laufenden Season | Aktuelle Staffel (eine Staffel gehört zu einer Serie), Saison |
| Benachrichtigungen | die Glocke neben dem Profil, ihr Panel und der Abschnitt in den Einstellungen, der jede Art schaltet; „Hinweise“ bleiben die Admin-Hinweise | Mitteilungen, Hinweise, Nachrichten |
| Empfehlung / Empfehlen | ein Titel, den jemand anderen empfiehlt, mit optionaler Notiz; Fach „Empfohlen für dich“ | Tipp, Vorschlag; nicht „Steht gleich daneben“ (ähnliche Titel) |
| Rezension | der Text eines Nutzers zu einem Film oder einer Serie, mit seinen Sternen | Kritik, Review, Kommentar |
| Merkregal | eigene Merkliste | Merkliste, Watchlist |
| Lieblingsregal | eigene Favoriten | Favoriten, Favorit |
| Ins Merkregal / Steht im Merkregal | Umschalter auf Detailseite und Karte | Merken, Auf die Merkliste |
| Ins Lieblingsregal / Im Lieblingsregal | Umschalter auf der Detailseite | Als Favorit markieren |
| Herausnehmen | Titel aus Merkregal, Lieblingsregal oder Playlist nehmen (nichts wird gelöscht) | Entfernen, Löschen |
| Stöbern | aktuelle Titel bei TMDB ansehen, auch außerhalb der Regale | Entdecken, Discover |
| Steht in deinem Regal / Nicht im Regal | Stand eines Titels beim Stöbern | Vorhanden, In der Bibliothek |
| Frisch eingeräumt | zuletzt hinzugefügte Titel | Zuletzt hinzugefügt, Neu |
| Eingeräumt am | Datum des Hinzufügens | Hinzugefügt am |
| Griffbereit | angefangene Titel | Weiterschauen, Fortsetzen (als Name des Fachs) |
| Fortsetzen | Knopf, der an der gemerkten Stelle weiterspielt | Weiterschauen (als Knopf) |
| Nächste Folge | nächste ungesehene Folge einer Serie | Next up |
| Steht gleich daneben | ähnliche Titel | Ähnliche Titel, Empfehlungen |
| Folge | Episode einer Serie | Episode |
| Titel | ein Film oder eine Serie, auch als Zähler („12 Titel“) | Eintrag, Item, Medium |
| Gesehen / Als gesehen markieren | Gesehen-Status | Angeschaut, Erledigt |
| Bald gelöscht | vorgemerkt von einer Lösch-Regel | Bald weg, Wird aussortiert |
| Scan / Scannen | Bibliotheksordner nach Dateien durchsuchen (Verwaltung) | Durchsehen (in der Verwaltung) |
| Einstellungen | eigenes Konto und eigene Wiedergabe | Konto, Profil (als Seitenname) |
| Verwaltung | Admin-Bereich mit Server, Benutzern, Bibliotheken | Server-Konfiguration, Admin (als Seitenname) |
| Benutzer | Rolle ohne Admin-Rechte | User |
| Nicht zugeordnet | Dateien ohne Treffer bei den Metadaten | Ungematcht |
| Zuordnung korrigieren | manuell einen Metadaten-Treffer wählen | Fix-Match |

## Englisch

Gleiches Bild, gleiche Grenzen, knapp und freundlich, ohne „Please“. Die Verwaltung bleibt technisch
(Library, Scan, Metadata, User, Unmatched, Fix match). E2E sucht englische Texte: Neue Namen sollen keinen anderen
Link- oder Knopfnamen als Teilstring enthalten (sonst sucht der Test mit `exact: true`).

| Deutsch | Englisch | Nicht verwenden |
|---|---|---|
| Regal / Regale | shelf / Shelves | Libraries (außer in der Verwaltung) |
| Fach / Fächer | section / Sections | module, widget |
| Regal umräumen | Rearrange shelf | Customize home |
| Merkregal | To-watch shelf | Watchlist |
| Lieblingsregal | Top shelf | Favorites |
| Ins Merkregal / aus dem Merkregal nehmen | Put … on the to-watch shelf / Take … off the to-watch shelf | Add to watchlist |
| Im Lieblingsregal (Karte) | On the top shelf | Favorite |
| Herausnehmen | Take out | Remove (wo nichts gelöscht wird) |
| Stöbern | Browse | Discover |
| Steht in deinem Regal / Noch nicht im Regal | On your shelf / Not on the shelf yet | In library |
| Frisch eingeräumt | Fresh on the shelf | Recently added |
| Eingeräumt am (Sortierung) | Date shelved | Date added |
| Griffbereit | Within reach | Continue watching |
| Nächste Folge | Next up | |
| Bald gelöscht | Up for deletion | Leaving soon |
| Einstellungen (eigenes Konto) | Settings | Account (als Seitenname) |
| Server-Einstellungen (Verwaltung) | Server settings | Settings |
| Verwaltung | Administration, Knopf „Admin“ | |
| Folge | episode | |
| Für dich | For you | Home, Start, Home page (als Name) |
| Regale (Überschrift der Seitenleiste) | Shelves | Libraries, Navigation |
| Start (Reiter) | Start | Home, Overview |
| Stöbern (Reiter) | Browse | Discover |
| Regal (Reiter) | Shelf | Grid, All titles |
| Kollektion / Kollektionen | collection / Collections („Automatic“, „Hand-picked“, „Smart“, „For everyone“, „Only for you“) | set, list |
| Überrasch mich | Surprise me (Knopf „Go“) | Random, Shuffle |
| Ungesehen | Unwatched („Only unwatched“) | Unseen, New |
| Aktuelle Season | Current season | Current series |
| Benachrichtigungen | Notifications | Alerts, Messages, Notices (Verwaltung) |
| Empfehlung / Empfohlen für dich | recommendation / Recommended for you (Knopf „Recommend“) | suggestion, tip |
| Rezension | review | comment, critique |
