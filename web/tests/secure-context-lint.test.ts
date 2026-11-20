// @vitest-environment node
// Gegenprobe zur Lint-Regel aus D36: navigator.locks außerhalb von secure.ts muss scheitern.
// Die Probe ist eine echte Datei unter src/, damit die typgestützte Lint-Konfiguration sie kennt.
import { ESLint } from 'eslint';
import { rmSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { afterAll, describe, expect, it } from 'vitest';

const cwd = fileURLToPath(new URL('..', import.meta.url));
const probe = 'src/__secure_context_probe__.ts';
const eslint = new ESLint({ cwd });

async function restrictedErrors(filePath: string): Promise<string[]> {
  const results = await eslint.lintFiles([filePath]);
  return results
    .flatMap((r) => r.messages)
    .filter((m) => m.severity === 2)
    .map((m) => m.ruleId ?? `parse: ${m.message}`)
    .filter((r) => r.startsWith('no-restricted') || r.startsWith('parse'));
}

afterAll(() => {
  rmSync(`${cwd}/${probe}`, { force: true });
});

// Der erste lintFiles-Aufruf baut das TypeScript-Programm der typgestützten Konfiguration auf
// (allein ~3 s, unter Last mehrerer verify-Läufe über 5 s), deshalb ein eigenes Timeout.
describe('Lint-Regel für Secure-Context-APIs', { timeout: 30_000 }, () => {
  it('scheitert außerhalb von secure.ts', async () => {
    writeFileSync(
      `${cwd}/${probe}`,
      `export async function f(): Promise<void> {
  await navigator.locks.request('x', () => Promise.resolve());
}
export const share = window.navigator.share;
`,
    );
    const found = await restrictedErrors(probe);
    expect(found).toContain('no-restricted-properties');
    expect(found).toContain('no-restricted-syntax');
  });

  it('erlaubt die APIs in secure.ts', async () => {
    expect(await restrictedErrors('src/platform/secure.ts')).toEqual([]);
  });
});
