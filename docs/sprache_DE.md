> German version, snapshot of 2026-11-30. The English [sprache.md](sprache.md) is the source.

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
  Verwaltung. Das Regal-Bild gilt nur in der Oberfläche für Nutzer (Startseite, Regale, Detailseiten, Listen).
- Technisches und Sicherheit bleiben wörtlich: Transcoding, Netzwerk, Port, HTTPS, Passwort, Zwei-Faktor, Audio,
  Untertitel, Qualität, Rolle, Rechte.
- Fehlermeldungen sagen zuerst, was passiert ist, dann was man tun kann. Das Bild höchstens im Substantiv.
- Etablierte Begriffe bleiben: Playlist, Watch Party, Live TV, Staffel, Folge, Trailer.
- Destruktives wird nicht verniedlicht: löschen, abmelden, Server neu starten. „Herausnehmen“ nur, wo nichts gelöscht wird.
- Ist ein Regal-Begriff mehrdeutig, gilt das klare Wort.

## Glossar

| Begriff | Bedeutung | Nicht verwenden |
|---|---|---|
| Regal | eine Bibliothek aus Sicht der Nutzer (Filme, Serien) | Bibliothek (außer in der Verwaltung), Sammlung |
| Bibliothek | dasselbe in der Verwaltung (anlegen, Ordner, Scan) | Regal (in der Verwaltung) |
| Fach | ein Baustein der Startseite | Modul, Widget, Kachel |
| Fächer / Regal umräumen | Seite und Knopf zum Ein- und Ausblenden der Fächer | Startseite anpassen, Module |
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
