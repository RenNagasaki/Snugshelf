---
tagline: A self-hosted media server for your movies and series, with a web interface and an open API.
summary: Snugshelf serves your own movies and series in the browser, with transcoding, users, live TV channels and automatic deletion rules. An alternative to Plex.
---

## problem

A home media server tends to fill up with titles nobody watches anymore, keeps your watch history locked inside one product, and leaves cleanup, requests and channels to a pile of extra tools around it.

## solution

Snugshelf brings libraries, playback, users, requests to Sonarr and Radarr, live TV channels and rule-based cleanup into one server. It can import the watch history of an existing Plex server and run next to it while you move over.

## features

- **Libraries:** Movies and series from several folders, scanned on a schedule and on file changes, with metadata from TMDB and NFO files.
- **Playback in the browser:** Direct play, remux or transcoding to HLS, with NVENC, VAAPI or QSV hardware encoding, subtitles and preferred languages.
- **Several users:** Invitations, permissions per library, age limits, guest accounts and session management.
- **Live TV channels:** Simulated 24/7 channels from your own library with fillers, a program guide and an M3U/XMLTV export for IPTV clients.
- **Requests:** Request titles from the discover pages straight into Sonarr or Radarr, with a standard and a 4K target per kind.
- **Automatic deletion:** Rules with a preview, a dry run, a grace period, keep marks and a trash, deleting through Sonarr or Radarr where they manage the files.

## how-it-works

1. **Start the container:** Snugshelf runs as one Docker container with PostgreSQL or SQLite.
2. **Add libraries:** Point it at your media folders and it scans them and fetches the metadata.
3. **Invite people:** Everyone watches in the browser, and your own apps can use the same public API.

## install

1. Build the image from the repository, since there is no published image yet:

   ```sh
   docker buildx build --load -t snugshelf:local .
   ```

2. Create a `.env` file next to `deploy/docker-compose.yml`:

   ```sh
   SNUGSHELF_IMAGE=snugshelf:local
   POSTGRES_PASSWORD=<long random password>
   ```

3. Set your media path in the Compose file and start it:

   ```sh
   docker compose up -d
   ```

4. Take the setup token from the log and open port 8420 in your browser:

   ```sh
   docker compose logs snugshelf
   ```

## requirements

- A Linux host with Docker, amd64 or arm64
- Your movies and series as files in folders
- Optional: an NVIDIA, Intel or AMD GPU for hardware transcoding
- Optional: Sonarr and Radarr for requests and deletion through them

## faq

### Is there a ready-made image?

Not yet. Until the first release you build the image from the repository yourself, as in the install steps.

### Can I keep my Plex server while I try it?

Yes. Snugshelf imports the watch history from Plex read-only and can run next to it on the same media folders.

### Do I need PostgreSQL?

PostgreSQL is the default. For a small single installation SQLite works as well, with its own Compose example.

### Are there native apps?

Not yet. The web interface uses only the public REST API under `/api/v1`, which is documented as OpenAPI and open for your own apps.
