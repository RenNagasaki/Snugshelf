import { spawnSync } from 'node:child_process';
import { cpSync, mkdtempSync, rmSync } from 'node:fs';
import { networkInterfaces, tmpdir } from 'node:os';
import { join } from 'node:path';
import { defineConfig, devices } from '@playwright/test';
import { e2eFfmpeg, livetvMediaFolder } from './e2e/livetv';

/**
 * E2E (M0 T14, ARCHITECTURE §8): derselbe Ablauf zweimal, einmal mit BaseUrl-Präfix (127.0.0.1, Secure Context)
 * und einmal über http:// auf einer Nicht-Loopback-Adresse (kein Secure Context, D36).
 * Lokal startet Playwright zwei Server (e2e/serve.mjs). Die CI setzt E2E_PREFIX_URL und E2E_LAN_URL auf
 * Container des geprüften Images, dann startet hier kein Server.
 * Die Admin-Abläufe (admin.spec.ts, M1) laufen je Lauf nach der Ersteinrichtung (Projekte `<lauf>-admin` mit
 * `dependencies`), weil sie den Admin aus onboarding.spec.ts brauchen. Abläufe auf den Medien der Admin-Abläufe
 * (item-state.spec.ts, search.spec.ts, M2) laufen danach in `<lauf>-items`, weil sie die dort gescannte Bibliothek brauchen.
 * Zuletzt `<lauf>-library-tabs` (Feedback I T13), `<lauf>-browse`, `<lauf>-playback` (M3, Player und Admin „Aktivität“/Limits), `<lauf>-media` (echte Medien),
 * `<lauf>-import` und `<lauf>-cleanup` (M4, Lösch-Regeln).
 * Devices (M5): `<run>-devices` after `<run>-admin`, next to `<run>-items` (own user).
 * Integrations (arr-web): <run>-integrations after <run>-admin, next to <run>-items.
 * Backdrop (Look E, D151): <run>-backdrop after <run>-items, next to the browse chain (own user and library).
 * Random carousel (Home F, D152): <run>-home-random after <run>-items, next to the browse chain (own user and libraries).
 * Live TV (M6 wave 0d): `<run>-livetv-setup`, `<run>-livetv` and `<run>-livetv-webkit` after `<run>-cleanup`.
 * Lokal läuft vom Lauf `lan` nur die Ersteinrichtung (D36 als Rauchtest, die Kette dahinter prüft nichts Eigenes zum
 * Secure Context und verdoppelte die Dauer). Die CI und `E2E_LAN_FULL=1` fahren beide Ketten ganz.
 */
function lanAddress(): string {
  for (const list of Object.values(networkInterfaces())) {
    for (const entry of list ?? []) {
      if (entry.family === 'IPv4' && !entry.internal) return entry.address;
    }
  }
  throw new Error('E2E: keine Nicht-Loopback-IPv4-Adresse gefunden (für den Lauf ohne Secure Context nötig)');
}

// macOS sperrt dem mitgelieferten Chromium Verbindungen zu LAN-Adressen (Datenschutz „Lokales Netzwerk“, die
// Freigabe gibt es nur für installierte Apps). Lokal auf dem Mac läuft der LAN-Lauf deshalb mit Google Chrome.
const lanChannel = process.env.E2E_LAN_CHANNEL ?? (process.platform === 'darwin' ? 'chrome' : undefined);

// Ports der lokalen Server: verify.js wählt je Lauf zwei freie (mehrere Worktrees zugleich), sonst die Standardwerte.
const prefixPort = process.env.E2E_PREFIX_PORT ?? '18421';
const lanPort = process.env.E2E_LAN_PORT ?? '18422';

// Medienordner der E2E (D66 Punkt 9): leere .mkv aus e2e/fixtures/media (`movies/` für admin.spec.ts, `browse/` für
// browse.spec.ts, `player/` für player.spec.ts, `cleanup/<lauf>/` je Lauf getrennt für cleanup.spec.ts, D115). Lokal kopiert die Konfiguration sie einmal in einen Temp-Ordner und setzt E2E_MEDIA_PATH, das erben
// die Server (serve.mjs) und die Worker (die die Konfiguration erneut laden, mit gesetzter Variable aber nichts mehr
// anlegen). Beide Läufe teilen ihn (getrennte DBs).
// Die CI kopiert die Fixture per docker cp nach /media in die App-Container und setzt E2E_MEDIA_PATH=/media.
if (process.env.E2E_MEDIA_PATH === undefined) {
  const media = mkdtempSync(join(tmpdir(), 'snugshelf-e2e-media-'));
  cpSync(join(import.meta.dirname, 'e2e/fixtures/media'), media, { recursive: true });
  // Echte Testmedien (Nachzug M3) mit jellyfin-ffmpeg oder ffmpeg aus dem PATH. Ohne ffmpeg überspringt
  // playback-media.spec.ts (der Server bräuchte es für Scan, Remux und Transcode ohnehin).
  const made = spawnSync('sh', [join(import.meta.dirname, 'e2e/make-media.sh'), e2eFfmpeg(), join(media, 'playback')], { encoding: 'utf8' });
  if (made.status !== 0) console.warn(`E2E: keine Testmedien (${made.error?.message ?? made.stderr.trim()}), playback-media.spec.ts übersprungen`);
  process.env.E2E_MEDIA_PATH = media;
  process.on('exit', () => {
    rmSync(media, { recursive: true, force: true });
    rmSync(livetvMediaFolder(media), { recursive: true, force: true });
  });
}

const external = process.env.E2E_PREFIX_URL !== undefined && process.env.E2E_LAN_URL !== undefined;
const lanChain = external || process.env.E2E_LAN_FULL === '1';
const prefixUrl = process.env.E2E_PREFIX_URL ?? `http://127.0.0.1:${prefixPort}/snug/`;
const lanUrl = process.env.E2E_LAN_URL ?? `http://${lanAddress()}:${lanPort}/`;

// Ergebnisse (Traces, JUnit): verify.js setzt je Lauf ein eigenes Verzeichnis, damit sich zwei Läufe im selben Checkout
// nicht die Traces löschen. Die CI nimmt den Standard (Artefakte unter web/e2e-results).
const results = process.env.E2E_RESULTS_DIR ?? 'e2e-results';

// Eng gefasst (H-5): `playback-admin.spec.ts` gehört nicht in die Admin-Projekte.
const adminSpec = /(^|\/)admin\.spec\.ts$/;
// account.spec.ts (M3, m3-direct) braucht nur den Admin der Ersteinrichtung und läuft deshalb ebenfalls hier (H-8).
const itemSpec = /(a11y|account|age|appearance|avatar|discover-detail|collections|item-edit|item-state|search|sidebar|social|surprise|layout|detail-play)\.spec\.ts$/;
// browse.spec.ts (M2) legt eigene Bibliotheken an und meldet sich an: erst nach admin.spec.ts (leere Bibliotheksliste,
// Limit `auth` der Ersteinrichtung) und nach den Item-Specs, deren Treffer die eigenen Bibliotheken sonst verändern.
const browseSpec = /browse\.spec\.ts$/;
// Library tabs (Feedback I T13): scans the browse fixture folders like browse.spec.ts, so it runs between `<run>-items`
// and `<run>-browse`; inside `<run>-items` its libraries came and went under sidebar.spec.ts, whose reset then kept them.
const libraryTabsSpec = /(^|\/)library-tabs\.spec\.ts$/;
// Player und Admin-Seiten der Wiedergabe (M3 Welle 2, H-5): zuletzt, eigene Bibliothek auf `fixtures/media/player`, eine
// Anmeldung je Datei; player-queue.spec.ts (unified-player) mit eigenen Bibliotheken auf `fixtures/media/player-queue`. Braucht den User `bob` aus admin.spec.ts.
const playbackSpec = /(player|player-queue|playback-admin)\.spec\.ts$/;
// Echte Medien (Nachzug M3): nach `<lauf>-playback`, damit die echten Sessions die leere Aktivität dort nicht stören.
const mediaSpec = /playback-media\.spec\.ts$/;
// Admin-Seite Import (Nachzug M3.5): ganz zuletzt, ein DryRun gegen die Quelle vom Typ `test` (D103) mit eigener Bibliothek.
const importSpec = /(^|\/)import\.spec\.ts$/;
// Lösch-Regeln (M4, m4-web): nach dem Import, weil Kandidaten Home und Karten der übrigen Specs verändern würden.
const cleanupSpec = /(^|\/)cleanup\.spec\.ts$/;
// Live TV (M6 wave 0d): the setup creates one library over real media in a sibling of E2E_MEDIA_PATH (e2e/livetv.ts),
// the specs (stitch: m6-stitch, live HLS: m6-livehls) only create channels. Serial at the very end of the chain after
// `<run>-cleanup`, so nothing else runs next to them; WebKit after Chromium on the same server.
const livetvSetup = /(^|\/)livetv\.setup\.ts$/;
const livetvSpec = /(^|\/)livetv-[^/]*\.spec\.ts$/;
// Devices (M5 `m5-devices`): own user, devices and API keys, so it only needs the admin and may run next to `<run>-items`.
const devicesSpec = /(^|\/)devices\.spec\.ts$/;
// Integrations (`arr-web`): only its own *arr instance, removed in `afterAll`, so it needs nothing but the admin.
const integrationsSpec = /(^|\/)integrations\.spec\.ts$/;
// App-wide backdrop (Look E, D151): own restricted user and library, after the item specs so appearance and age specs are done.
const backdropSpec = /(^|\/)backdrop\.spec\.ts$/;
// Random carousel (Home F, D152): own user with access to its own two libraries only, so parallel scans never reach it.
const homeRandomSpec = /(^|\/)home-random\.spec\.ts$/;
// YouTube library (Feedback I T12): its own youtube library (the served CSP is the real one), stubbed frames; only needs the admin.
const youtubeSpec = /(^|\/)youtube\.spec\.ts$/;
// Addons (m8-addon-install): stubbed addon API, needs only the admin of the initial setup.
const addonsSpec = /(^|\/)addons(-install)?\.spec\.ts$/;
const otherSpecs = [addonsSpec, youtubeSpec, adminSpec, browseSpec, libraryTabsSpec, itemSpec, playbackSpec, mediaSpec, importSpec, cleanupSpec, livetvSetup, livetvSpec, devicesSpec, integrationsSpec, backdropSpec, homeRandomSpec];
const prefixUse = { ...devices['Desktop Chrome'], baseURL: prefixUrl, permissions: ['clipboard-read', 'clipboard-write'] };
const lanUse = { ...devices['Desktop Chrome'], baseURL: lanUrl, ...(lanChannel ? { channel: lanChannel } : {}) };
// The media spec again in WebKit (plan player-playback-fixes, Safari stalls): after `<lauf>-media` on the same server, and
// `<lauf>-import` waits for it so that the two never run at the same time.
const prefixWebkitUse = { ...devices['Desktop Safari'], baseURL: prefixUrl };
const lanWebkitUse = { ...devices['Desktop Safari'], baseURL: lanUrl };

export default defineConfig({
  testDir: 'e2e',
  fullyParallel: false,
  workers: 2,
  retries: 0,
  forbidOnly: process.env.CI !== undefined,
  reporter: process.env.CI === undefined ? 'list' : [['list'], ['junit', { outputFile: join(results, 'junit.xml') }]],
  outputDir: join(results, 'artifacts'),
  timeout: 60_000,
  use: { trace: 'retain-on-failure', locale: 'en-US' },
  projects: [
    { name: 'prefix', testIgnore: otherSpecs, use: prefixUse },
    { name: 'lan', testIgnore: otherSpecs, use: lanUse },
    { name: 'prefix-addons', testMatch: addonsSpec, dependencies: ['prefix'], use: prefixUse },
    { name: 'lan-addons', testMatch: addonsSpec, dependencies: ['lan'], use: lanUse },
    { name: 'prefix-admin', testMatch: adminSpec, dependencies: ['prefix'], use: prefixUse },
    { name: 'lan-admin', testMatch: adminSpec, dependencies: ['lan'], use: lanUse },
    { name: 'prefix-items', testMatch: itemSpec, dependencies: ['prefix-admin'], use: prefixUse },
    { name: 'lan-items', testMatch: itemSpec, dependencies: ['lan-admin'], use: lanUse },
    { name: 'prefix-devices', testMatch: devicesSpec, dependencies: ['prefix-admin'], use: prefixUse },
    { name: 'lan-devices', testMatch: devicesSpec, dependencies: ['lan-admin'], use: lanUse },
    { name: 'prefix-integrations', testMatch: integrationsSpec, dependencies: ['prefix-admin'], use: prefixUse },
    { name: 'lan-integrations', testMatch: integrationsSpec, dependencies: ['lan-admin'], use: lanUse },
    { name: 'prefix-youtube', testMatch: youtubeSpec, dependencies: ['prefix-admin'], use: prefixUse },
    { name: 'lan-youtube', testMatch: youtubeSpec, dependencies: ['lan-admin'], use: lanUse },
    { name: 'prefix-backdrop', testMatch: backdropSpec, dependencies: ['prefix-items'], use: prefixUse },
    { name: 'lan-backdrop', testMatch: backdropSpec, dependencies: ['lan-items'], use: lanUse },
    { name: 'prefix-home-random', testMatch: homeRandomSpec, dependencies: ['prefix-items'], use: prefixUse },
    { name: 'lan-home-random', testMatch: homeRandomSpec, dependencies: ['lan-items'], use: lanUse },
    { name: 'prefix-library-tabs', testMatch: libraryTabsSpec, dependencies: ['prefix-items'], use: prefixUse },
    { name: 'lan-library-tabs', testMatch: libraryTabsSpec, dependencies: ['lan-items'], use: lanUse },
    { name: 'prefix-browse', testMatch: browseSpec, dependencies: ['prefix-library-tabs'], use: prefixUse },
    { name: 'lan-browse', testMatch: browseSpec, dependencies: ['lan-library-tabs'], use: lanUse },
    { name: 'prefix-playback', testMatch: playbackSpec, dependencies: ['prefix-browse'], use: prefixUse },
    { name: 'lan-playback', testMatch: playbackSpec, dependencies: ['lan-browse'], use: lanUse },
    { name: 'prefix-media', testMatch: mediaSpec, dependencies: ['prefix-playback'], use: prefixUse },
    { name: 'lan-media', testMatch: mediaSpec, dependencies: ['lan-playback'], use: lanUse },
    { name: 'prefix-media-webkit', testMatch: mediaSpec, dependencies: ['prefix-media'], use: prefixWebkitUse },
    { name: 'lan-media-webkit', testMatch: mediaSpec, dependencies: ['lan-media'], use: lanWebkitUse },
    { name: 'prefix-import', testMatch: importSpec, dependencies: ['prefix-media-webkit'], use: prefixUse },
    { name: 'lan-import', testMatch: importSpec, dependencies: ['lan-media-webkit'], use: lanUse },
    { name: 'prefix-cleanup', testMatch: cleanupSpec, dependencies: ['prefix-import'], use: prefixUse },
    { name: 'lan-cleanup', testMatch: cleanupSpec, dependencies: ['lan-import'], use: lanUse },
    { name: 'prefix-livetv-setup', testMatch: livetvSetup, dependencies: ['prefix-cleanup'], use: prefixUse },
    { name: 'lan-livetv-setup', testMatch: livetvSetup, dependencies: ['lan-cleanup'], use: lanUse },
    { name: 'prefix-livetv', testMatch: livetvSpec, dependencies: ['prefix-livetv-setup'], use: prefixUse },
    { name: 'lan-livetv', testMatch: livetvSpec, dependencies: ['lan-livetv-setup'], use: lanUse },
    { name: 'prefix-livetv-webkit', testMatch: livetvSpec, dependencies: ['prefix-livetv'], use: prefixWebkitUse },
    { name: 'lan-livetv-webkit', testMatch: livetvSpec, dependencies: ['lan-livetv'], use: lanWebkitUse },
  ].filter((project) => lanChain || !project.name.startsWith('lan-')),
  webServer: external
    ? []
    : [
        {
          command: `node e2e/serve.mjs prefix ${prefixPort} /snug`,
          url: `http://127.0.0.1:${prefixPort}/health/live`,
          timeout: 120_000,
          reuseExistingServer: false,
        },
        { command: `node e2e/serve.mjs lan ${lanPort}`, url: `http://127.0.0.1:${lanPort}/health/live`, timeout: 120_000, reuseExistingServer: false },
      ],
});
