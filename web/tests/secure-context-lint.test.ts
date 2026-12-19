// @vitest-environment node
// Gegenprobe zur Lint-Regel aus D36: navigator.locks außerhalb von secure.ts muss scheitern.
// Die Probe läuft per lintText mit einem filePath unter src/, ohne Datei auf der Platte: Eine echte
// Datei unter src/ sähe ein parallel laufendes verify.js beim Linten und würde rot. Der projectService
// der typgestützten Konfiguration kennt nur Dateien auf der Platte, deshalb ist die Typinfo für die
// Probe abgeschaltet. Die geprüften Regeln sind Kernregeln ohne Typinfo, Globs und Ausnahme für
// secure.ts kommen weiter aus eslint.config.js.
import { ESLint } from 'eslint';
import { fileURLToPath } from 'node:url';
import tseslint from 'typescript-eslint';
import { describe, expect, it } from 'vitest';

const cwd = fileURLToPath(new URL('..', import.meta.url));
const eslint = new ESLint({
  cwd,
  overrideConfig: { files: ['**/*.ts'], ...tseslint.configs.disableTypeChecked },
});

const forbidden = `export async function f(): Promise<void> {
  await navigator.locks.request('x', () => Promise.resolve());
}
export const share = window.navigator.share;
`;

async function restrictedErrors(filePath: string): Promise<string[]> {
  const results = await eslint.lintText(forbidden, { filePath: `${cwd}/${filePath}` });
  return results
    .flatMap((r) => r.messages)
    .filter((m) => m.severity === 2)
    .map((m) => m.ruleId ?? `parse: ${m.message}`)
    .filter((r) => r.startsWith('no-restricted') || r.startsWith('parse'));
}

describe('Lint-Regel für Secure-Context-APIs', () => {
  it('scheitert außerhalb von secure.ts', async () => {
    const found = await restrictedErrors('src/__secure_context_probe__.ts');
    expect(found).toContain('no-restricted-properties');
    expect(found).toContain('no-restricted-syntax');
  });

  it('erlaubt die APIs in secure.ts', async () => {
    expect(await restrictedErrors('src/platform/secure.ts')).toEqual([]);
  });
});
