---
tagline: Ein selbst gehosteter Medienserver für deine Filme und Serien, mit Weboberfläche und offener API.
summary: Snugshelf spielt deine eigenen Filme und Serien im Browser ab, mit Transcoding, Benutzern, Live-TV-Sendern und automatischen Löschregeln. Eine Alternative zu Plex.
---

## problem

Ein Medienserver zu Hause füllt sich mit Titeln, die keiner mehr schaut, sperrt deinen Wiedergabeverlauf in ein Produkt ein und überlässt Aufräumen, Anfragen und Sender einem Haufen Zusatzwerkzeuge drumherum.

## solution

Snugshelf vereint Bibliotheken, Wiedergabe, Benutzer, Anfragen an Sonarr und Radarr, Live-TV-Sender und regelbasiertes Aufräumen in einem Server. Er übernimmt den Wiedergabeverlauf eines bestehenden Plex-Servers und läuft daneben, während du umziehst.

## features

- **Bibliotheken:** Filme und Serien aus mehreren Ordnern, gescannt nach Zeitplan und bei Dateiänderungen, mit Metadaten von TMDB und aus NFO-Dateien.
- **Wiedergabe im Browser:** Direkt, als Remux oder per Transcoding zu HLS, mit Hardware-Encoding über NVENC, VAAPI oder QSV, Untertiteln und bevorzugten Sprachen.
- **Mehrere Benutzer:** Einladungen, Rechte pro Bibliothek, Altersgrenzen, Gastkonten und Sitzungsverwaltung.
- **Live-TV-Sender:** Simulierte 24/7-Sender aus deiner eigenen Bibliothek mit Füllern, Programmführer und M3U/XMLTV-Export für IPTV-Clients.
- **Anfragen:** Titel direkt aus den Entdecken-Seiten in Sonarr oder Radarr anfragen, mit einem Standard- und einem 4K-Ziel pro Art.
- **Automatisches Löschen:** Regeln mit Vorschau, Probelauf, Schonfrist, Behalten-Markierungen und Papierkorb, gelöscht über Sonarr oder Radarr, wo sie die Dateien verwalten.

## how-it-works

1. **Container starten:** Snugshelf läuft als ein Docker-Container mit PostgreSQL oder SQLite.
2. **Bibliotheken anlegen:** Du gibst deine Medienordner an, Snugshelf scannt sie und holt die Metadaten.
3. **Leute einladen:** Alle schauen im Browser, und eigene Apps nutzen dieselbe öffentliche API.

## install

1. Baue das Image aus dem Repository, denn ein veröffentlichtes Image gibt es noch nicht:

   ```sh
   docker buildx build --load -t snugshelf:local .
   ```

2. Lege neben `deploy/docker-compose.yml` eine Datei `.env` an:

   ```sh
   SNUGSHELF_IMAGE=snugshelf:local
   POSTGRES_PASSWORD=<langes zufälliges Passwort>
   ```

3. Trag deinen Medienpfad in die Compose-Datei ein und starte:

   ```sh
   docker compose up -d
   ```

4. Hol dir das Setup-Token aus dem Log und öffne Port 8420 im Browser:

   ```sh
   docker compose logs snugshelf
   ```

## requirements

- Ein Linux-Host mit Docker, amd64 oder arm64
- Deine Filme und Serien als Dateien in Ordnern
- Optional: eine GPU von NVIDIA, Intel oder AMD für Hardware-Transcoding
- Optional: Sonarr und Radarr für Anfragen und das Löschen über sie

## faq

### Gibt es ein fertiges Image?

Noch nicht. Bis zur ersten Veröffentlichung baust du das Image selbst aus dem Repository, wie in den Installationsschritten.

### Kann ich meinen Plex-Server behalten, während ich es ausprobiere?

Ja. Snugshelf liest den Wiedergabeverlauf aus Plex nur aus und kann daneben auf denselben Medienordnern laufen.

### Brauche ich PostgreSQL?

PostgreSQL ist der Standard. Für eine kleine Einzelinstallation reicht auch SQLite, mit eigenem Compose-Beispiel.

### Gibt es native Apps?

Noch nicht. Die Weboberfläche nutzt nur die öffentliche REST-API unter `/api/v1`, die als OpenAPI dokumentiert und offen für eigene Apps ist.
