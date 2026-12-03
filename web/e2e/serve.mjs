// Startet den Server für die lokale E2E-Stufe (playwright.config.ts, webServer): Debug-Build aus
// `dotnet build`, WebUI aus `npm run build` (wwwroot), SQLite in einem frischen Ordner je Lauf (mkdtemp).
// Aufruf: node e2e/serve.mjs <name> <port> [baseUrl]. In der CI laufen die Tests stattdessen gegen das Image.
import { spawn } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';

const [name, port, baseUrl = ''] = process.argv.slice(2);
if (name === undefined || port === undefined) throw new Error('usage: serve.mjs <name> <port> [baseUrl]');

const server = resolve(import.meta.dirname, '../../src/Snugshelf.Server');
const dll = join(server, 'bin/Debug/net10.0/Snugshelf.Server.dll');
if (!existsSync(dll)) throw new Error(`${dll} fehlt: erst 'dotnet build Snugshelf.slnx'`);
if (!existsSync(join(server, 'wwwroot/index.html'))) throw new Error('wwwroot fehlt: erst "npm run build" in web/');

// Eigener Ordner je Lauf, damit parallele Läufe in mehreren Worktrees sich nicht die SQLite-Datei teilen.
const root = mkdtempSync(join(tmpdir(), `snugshelf-e2e-${name}-`));
for (const dir of ['config', 'cache', 'transcode']) mkdirSync(join(root, dir), { recursive: true });

const child = spawn('dotnet', [dll], {
  cwd: server,
  stdio: 'inherit',
  env: {
    ...process.env,
    ASPNETCORE_ENVIRONMENT: 'Production',
    SNUGSHELF__Http__Port: port,
    SNUGSHELF__Http__BaseUrl: baseUrl,
    SNUGSHELF__Paths__Config: join(root, 'config'),
    SNUGSHELF__Paths__Cache: join(root, 'cache'),
    SNUGSHELF__Paths__Transcode: join(root, 'transcode'),
    SNUGSHELF__Database__Provider: 'sqlite',
    // Quelle vom Typ test für import.spec.ts (D103), im Image nie gesetzt.
    SNUGSHELF__Import__TestSource: 'true',
    SNUGSHELF__Database__SqlitePath: join(root, 'config/data/snugshelf.db'),
    SNUGSHELF__Setup__Token: process.env.E2E_SETUP_TOKEN ?? 'e2e-setup-token-0123456789',
    // Alle Anmeldungen der Kette laufen von einer IP und wenigen Usern: mit den Standards (auth 10, api 300 je Minute)
    // wartete der Lauf ~3 min auf das nächste Fenster. Die Limits prüfen die RateLimitTests, die progressive
    // Verzögerung bleibt (D69). Gleiche Werte in .gitlab-ci.yml (APP_AUTH_LIMIT, APP_API_LIMIT).
    SNUGSHELF__Http__RateLimits__Auth__PermitLimit: '1000',
    SNUGSHELF__Http__RateLimits__Api__PermitLimit: '100000',
    // Small live HLS profiles bound the FFmpeg cost of livetv-livehls.spec.ts. The keys stay, because the frozen
    // createChannel sends profileKey '1080p'. Same values in .gitlab-ci.yml (job e2e, APP_LIVE_*).
    SNUGSHELF__LiveTv__Profiles__0__Key: '1080p',
    SNUGSHELF__LiveTv__Profiles__0__Width: '320',
    SNUGSHELF__LiveTv__Profiles__0__Height: '180',
    SNUGSHELF__LiveTv__Profiles__0__Fps: '25',
    SNUGSHELF__LiveTv__Profiles__0__VideoBitrate: '600000',
    SNUGSHELF__LiveTv__Profiles__1__Key: '720p',
    SNUGSHELF__LiveTv__Profiles__1__Width: '256',
    SNUGSHELF__LiveTv__Profiles__1__Height: '144',
    SNUGSHELF__LiveTv__Profiles__1__Fps: '25',
    SNUGSHELF__LiveTv__Profiles__1__VideoBitrate: '300000',
    SNUGSHELF__LiveTv__MaxActiveChannels: '2',
  },
});
for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, () => child.kill(signal));
child.on('exit', (code) => {
  rmSync(root, { recursive: true, force: true });
  process.exit(code ?? 1);
});
