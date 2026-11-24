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
  },
});
for (const signal of ['SIGINT', 'SIGTERM']) process.on(signal, () => child.kill(signal));
child.on('exit', (code) => {
  rmSync(root, { recursive: true, force: true });
  process.exit(code ?? 1);
});
