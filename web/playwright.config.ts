import { networkInterfaces } from 'node:os';
import { defineConfig, devices } from '@playwright/test';

/**
 * E2E (M0 T14, ARCHITECTURE §8): derselbe Ablauf zweimal, einmal mit BaseUrl-Präfix (127.0.0.1, Secure Context)
 * und einmal über http:// auf einer Nicht-Loopback-Adresse (kein Secure Context, D36).
 * Lokal startet Playwright zwei Server (e2e/serve.mjs). Die CI setzt E2E_PREFIX_URL und E2E_LAN_URL auf
 * Container des geprüften Images, dann startet hier kein Server.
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

const external = process.env.E2E_PREFIX_URL !== undefined && process.env.E2E_LAN_URL !== undefined;
const prefixUrl = process.env.E2E_PREFIX_URL ?? 'http://127.0.0.1:18421/snug/';
const lanUrl = process.env.E2E_LAN_URL ?? `http://${lanAddress()}:18422/`;

export default defineConfig({
  testDir: 'e2e',
  fullyParallel: false,
  workers: 2,
  retries: 0,
  forbidOnly: process.env.CI !== undefined,
  reporter: process.env.CI === undefined ? 'list' : [['list'], ['junit', { outputFile: 'e2e-results/junit.xml' }]],
  outputDir: 'e2e-results/artifacts',
  timeout: 60_000,
  use: { trace: 'retain-on-failure', locale: 'en-US' },
  projects: [
    { name: 'prefix', use: { ...devices['Desktop Chrome'], baseURL: prefixUrl, permissions: ['clipboard-read', 'clipboard-write'] } },
    { name: 'lan', use: { ...devices['Desktop Chrome'], baseURL: lanUrl, ...(lanChannel ? { channel: lanChannel } : {}) } },
  ],
  webServer: external
    ? []
    : [
        { command: 'node e2e/serve.mjs prefix 18421 /snug', url: 'http://127.0.0.1:18421/health/live', timeout: 120_000, reuseExistingServer: false },
        { command: 'node e2e/serve.mjs lan 18422', url: 'http://127.0.0.1:18422/health/live', timeout: 120_000, reuseExistingServer: false },
      ],
});
