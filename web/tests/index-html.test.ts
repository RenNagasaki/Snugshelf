// @vitest-environment node
// No inline script in the source index.html (M0 T9, CSP without unsafe-inline). The built and rendered page is checked
// by SpaHostingTests (.NET); this half moved here so that no .NET test reads web/.
import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';

/** Problems of an HTML page: no script at all, a script without `src` that is not the JSON data block, an `on*=` handler. */
export function inlineScriptProblems(html: string): string[] {
  const scripts = [...html.matchAll(/<script\b(?<attrs>[^>]*)>(?<body>.*?)<\/script\s*>/gis)];
  const problems: string[] = scripts.length === 0 ? ['no script'] : [];
  for (const script of scripts) {
    const attrs = script.groups?.attrs ?? '';
    const isData = attrs.includes('type="application/json"');
    const hasSource = /\bsrc\s*=/i.test(attrs);
    if (!(isData || (hasSource && (script.groups?.body ?? '').trim() === ''))) problems.push(`inline script: ${script[0]}`);
  }
  if (/\son[a-z]+\s*=/i.test(html)) problems.push('event handler attribute');
  return problems;
}

describe('index.html', () => {
  it('has no inline script and no event handler attribute', () => {
    expect(inlineScriptProblems(readFileSync(new URL('../index.html', import.meta.url), 'utf8'))).toEqual([]);
  });

  it('the check reports an inline script, a handler and a page without scripts', () => {
    const data = '<script type="application/json" id="snugshelf-config">{}</script>';
    const module = '<script type="module" src="./main.tsx"></script>';
    expect(inlineScriptProblems(`${data}${module}`)).toEqual([]);
    expect(inlineScriptProblems(`${module}<script>alert(1)</script>`)).toEqual(['inline script: <script>alert(1)</script>']);
    expect(inlineScriptProblems(`${module}<script src="x.js">alert(1)</script>`)).toHaveLength(1);
    expect(inlineScriptProblems(`${module}<div onclick="x()"></div>`)).toEqual(['event handler attribute']);
    expect(inlineScriptProblems('<div></div>')).toEqual(['no script']);
  });
});
