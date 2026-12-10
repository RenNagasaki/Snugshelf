import { describe, expect, it, vi } from 'vitest';

// Vitest turns every CSS import into an empty module (also `?raw`), so the files are read from disk.
const fs = await vi.importActual<{ readFileSync(path: URL, encoding: 'utf8'): string }>('node:fs');
const read = (path: string) => fs.readFileSync(new URL(path, import.meta.url), 'utf8');
const styles = read('../styles.css');
const media = read('./media.css');
const sidebar = read('./sidebar/sidebar.css');

/**
 * Contrast over the app-wide backdrop (D151): every corner of the RGB cube (white and black included) through the
 * per-mode image filter, then two stacked layers with the layer opacity during a cross-fade, the scrim of
 * `.page-backdrop::after` at its top, and in the sidebar column also its translucent surface. Every value is read
 * from the CSS; a missing one fails.
 */

type Rgb = readonly [number, number, number];
type Tokens = Record<string, string>;

function block(css: string, selector: string): string {
  const escaped = selector.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const match = new RegExp(`(?:^|[}\\s])${escaped}\\s*\\{([^}]*)\\}`).exec(css);
  if (match?.[1] === undefined) throw new Error(`missing rule ${selector}`);
  return match[1];
}

function blocks(css: string, selector: string): string[] {
  const escaped = selector.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  return [...css.matchAll(new RegExp(`(?:^|[}\\s])${escaped}\\s*\\{([^}]*)\\}`, 'g'))].map((m) => m[1] ?? '');
}

function properties(body: string): Tokens {
  return Object.fromEntries([...body.matchAll(/(--[\w-]+)\s*:\s*([^;]+);/g)].map((m) => [m[1] ?? '', (m[2] ?? '').trim()]));
}

function declaration(body: string, name: string): string {
  const match = new RegExp(`(?:^|[;\\s])${name}\\s*:\\s*([^;]+);`).exec(body);
  if (match?.[1] === undefined) throw new Error(`missing ${name}`);
  return match[1].trim();
}

function hex(value: string | undefined): Rgb {
  if (value === undefined || !/^#[0-9a-f]{6}$/i.test(value)) throw new Error(`not a #rrggbb color: ${String(value)}`);
  return [1, 3, 5].map((i) => parseInt(value.slice(i, i + 2), 16)) as unknown as Rgb;
}

function percent(value: string | undefined): number {
  const match = /^(\d+(?:\.\d+)?)%$/.exec(value ?? '');
  if (match?.[1] === undefined) throw new Error(`not a percentage: ${String(value)}`);
  return Number(match[1]) / 100;
}

function token(tokens: Tokens, name: string): string {
  const value = tokens[name];
  if (value === undefined) throw new Error(`missing ${name}`);
  return value;
}

/** Source-over in sRGB, as browsers composite. */
function over(top: Rgb, below: Rgb, alpha: number): Rgb {
  return [top[0] * alpha + below[0] * (1 - alpha), top[1] * alpha + below[1] * (1 - alpha), top[2] * alpha + below[2] * (1 - alpha)];
}

function luminance(color: Rgb): number {
  const channel = (c: number) => {
    const s = c / 255;
    return s <= 0.04045 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * channel(color[0]) + 0.7152 * channel(color[1]) + 0.0722 * channel(color[2]);
}

function ratio(a: Rgb, b: Rgb): number {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x) as [number, number];
  return (hi + 0.05) / (lo + 0.05);
}

const darkBase = properties(block(styles, ':root,\n.theme-scope'));
const lightBase = Object.assign({}, ...blocks(styles, ":where(:root, .theme-scope)[data-mode='light']").map(properties)) as Tokens;
const accents = [...styles.matchAll(/\[data-accent='([a-z]+)'\]/g)].map((m) => m[1] ?? '').filter((a, i, all) => all.indexOf(a) === i);

function tokensFor(mode: 'dark' | 'light', accent: string | null): Tokens {
  const result = { ...darkBase, ...(mode === 'light' ? lightBase : {}) };
  if (accent !== null) {
    Object.assign(result, properties(block(styles, `:where(:root, .theme-scope)[data-accent='${accent}']`)));
    if (mode === 'light') Object.assign(result, properties(block(styles, `:where(:root, .theme-scope)[data-mode='light'][data-accent='${accent}']`)));
  }
  return result;
}

const imageRule = block(media, '.page-backdrop .page-backdrop-image');
const filterChain = declaration(imageRule, 'filter');
const opacityValue = declaration(imageRule, 'opacity');
const scrim = /^linear-gradient\(to bottom, color-mix\(in srgb, var\(--bg\) var\((--[\w-]+)\), transparent\) 0%, var\(--bg\) \d+%\)$/.exec(
  declaration(block(media, '.page-backdrop::after'), 'background'),
);
const column = /^color-mix\(in srgb, var\(--sidebar\) var\((--[\w-]+)\), transparent\)$/.exec(
  declaration(block(styles, ':root[data-backdrop] .app-shell::before'), 'background'),
);
const sidebarIconColors = [block(sidebar, 'button.icon-button.sidebar-edit,\nbutton.icon-button.sidebar-step'), block(sidebar, 'button.sidebar-handle')].map((body) => {
  const match = /^var\((--[\w-]+)\)$/.exec(declaration(body, 'color'));
  if (match?.[1] === undefined) throw new Error('sidebar icon color is not a token');
  return match[1];
});

/** `var(--x)` resolved against the tokens of a mode, a plain number as it is. */
function resolve(value: string, tokens: Tokens): number {
  const name = /^var\((--[\w-]+)\)$/.exec(value.trim())?.[1];
  const raw = name === undefined ? value.trim() : token(tokens, name);
  const number = raw.endsWith('%') ? percent(raw) : Number(raw);
  if (!Number.isFinite(number) || raw === '') throw new Error(`not a number: ${value}`);
  return number;
}

type Channels = [number, number, number];
const clamp = (c: Channels): Channels => [Math.min(1, Math.max(0, c[0])), Math.min(1, Math.max(0, c[1])), Math.min(1, Math.max(0, c[2]))];

/** CSS filter functions in order, per channel in sRGB 0..1, clamped after each (Filter Effects 1). Blur keeps a flat area. */
function applyFilter(chain: string, tokens: Tokens, pixel: Channels): Channels {
  let c = pixel;
  for (const match of chain.matchAll(/([a-z-]+)\(((?:[^()]|\([^()]*\))*)\)/g)) {
    const name = match[1];
    const argument = match[2] ?? '';
    if (name === 'blur') continue;
    if (name !== 'saturate' && name !== 'contrast' && name !== 'brightness') throw new Error(`filter ${String(name)} is not modelled`);
    const amount = resolve(argument, tokens);
    if (name === 'saturate') {
      const s = amount;
      c = clamp([
        (0.213 + 0.787 * s) * c[0] + (0.715 - 0.715 * s) * c[1] + (0.072 - 0.072 * s) * c[2],
        (0.213 - 0.213 * s) * c[0] + (0.715 + 0.285 * s) * c[1] + (0.072 - 0.072 * s) * c[2],
        (0.213 - 0.213 * s) * c[0] + (0.715 - 0.715 * s) * c[1] + (0.072 + 0.928 * s) * c[2],
      ]);
    } else if (name === 'contrast') c = clamp([c[0] * amount + 0.5 - 0.5 * amount, c[1] * amount + 0.5 - 0.5 * amount, c[2] * amount + 0.5 - 0.5 * amount]);
    else c = clamp([c[0] * amount, c[1] * amount, c[2] * amount]);
  }
  return c;
}

const corners: Channels[] = [0, 1].flatMap((r) => [0, 1].flatMap((g) => [0, 1].map((b): Channels => [r, g, b])));

/** Main area and sidebar column for every corner pixel of one mode and accent. */
function composites(tokens: Tokens): { main: Rgb; column: Rgb }[] {
  if (scrim?.[1] === undefined || column?.[1] === undefined) throw new Error('scrim or column rule changed its shape');
  const bg = hex(token(tokens, '--bg'));
  const opacity = resolve(opacityValue, tokens);
  const scrimShare = percent(token(tokens, scrim[1]));
  const columnShare = percent(token(tokens, column[1]));
  return corners.map((corner) => {
    const filtered = applyFilter(filterChain, tokens, corner);
    const pixel: Rgb = [filtered[0] * 255, filtered[1] * 255, filtered[2] * 255];
    const twoLayers = over(pixel, over(pixel, bg, opacity), opacity);
    const main = over(bg, twoLayers, scrimShare);
    return { main, column: over(hex(token(tokens, '--sidebar')), main, columnShare) };
  });
}

const textTokens = ['--text', '--text-2', '--muted', '--accent-text'];
const cases = (['dark', 'light'] as const).flatMap((mode) => [null, ...accents].map((accent) => ({ mode, accent: accent ?? 'default', tokens: tokensFor(mode, accent) })));

describe('backdrop contrast (D151)', () => {
  it('reads every value it needs from the CSS', () => {
    expect(accents).toEqual(['mint', 'sky', 'coral', 'honey', 'pink']);
    for (const mode of [tokensFor('dark', null), tokensFor('light', null)]) {
      expect(resolve(opacityValue, mode)).toBeGreaterThan(0);
      expect(resolve(opacityValue, mode)).toBeLessThanOrEqual(1);
      expect(applyFilter(filterChain, mode, [0.5, 0.5, 0.5]).every((c) => c >= 0 && c <= 1)).toBe(true);
    }
    expect(scrim?.[1]).toBe('--backdrop-scrim');
    expect(column?.[1]).toBe('--sidebar-backdrop');
    expect(sidebarIconColors).toEqual(['--muted', '--muted']);
    expect(percent(darkBase['--sidebar-backdrop'])).toBeLessThan(1);
  });

  it('keeps the blur at 20px with an inset of at least twice the radius', () => {
    expect(declaration(imageRule, 'filter')).toMatch(/^blur\(20px\)/);
    const inset = /^-(\d+(?:\.\d+)?)rem$/.exec(declaration(imageRule, 'inset'));
    expect(Number(inset?.[1]) * 16).toBeGreaterThanOrEqual(40);
  });

  it.each(cases)('text >= 4.5:1 in the main area and the sidebar ($mode, $accent)', ({ mode, tokens }) => {
    for (const { main, column: side } of composites(tokens)) {
      for (const name of textTokens) {
        const color = hex(token(tokens, name));
        expect(ratio(color, main), `${name} main (${mode})`).toBeGreaterThanOrEqual(4.5);
        expect(ratio(color, side), `${name} sidebar (${mode})`).toBeGreaterThanOrEqual(4.5);
      }
    }
  });

  it.each(cases)('focus ring, sidebar icon buttons and drag handle >= 3:1 ($mode, $accent)', ({ mode, tokens }) => {
    for (const { main, column: side } of composites(tokens)) {
      for (const name of ['--focus', ...sidebarIconColors]) {
        const color = hex(token(tokens, name));
        expect(ratio(color, main), `${name} main (${mode})`).toBeGreaterThanOrEqual(3);
        expect(ratio(color, side), `${name} sidebar (${mode})`).toBeGreaterThanOrEqual(3);
      }
    }
  });

  it.each(cases)('danger icon >= 3:1 on --surface and on its hover surface ($mode, $accent)', ({ mode, tokens }) => {
    const danger = hex(token(tokens, '--danger'));
    expect(ratio(danger, hex(token(tokens, '--surface'))), `--danger on --surface (${mode})`).toBeGreaterThanOrEqual(3);
    expect(ratio(danger, hex(token(tokens, '--danger-surface'))), `--danger on --danger-surface (${mode})`).toBeGreaterThanOrEqual(3);
  });

  // The hero surface stays dark in the light mode too, where hero buttons take --on-hero (detail.css).
  it.each(cases.filter((c) => c.mode === 'dark'))('danger icon >= 3:1 on --hero-2 ($mode, $accent)', ({ tokens }) => {
    expect(ratio(hex(token(tokens, '--danger')), hex(token(tokens, '--hero-2')))).toBeGreaterThanOrEqual(3);
  });

  const expectChannels = (actual: Channels, expected: Channels) => {
    actual.forEach((c, i) => {
      expect(c).toBeCloseTo(expected[i] ?? Number.NaN, 9);
    });
  };

  it('models the filter functions like the Filter Effects spec', () => {
    const none: Tokens = {};
    expectChannels(applyFilter('saturate(1.4)', none, [0.3, 0.3, 0.3]), [0.3, 0.3, 0.3]);
    expectChannels(applyFilter('saturate(2)', none, [1, 0, 0]), [1, 0, 0]);
    expectChannels(applyFilter('contrast(0.5)', none, [0, 0.5, 1]), [0.25, 0.5, 0.75]);
    expectChannels(applyFilter('brightness(2)', none, [0.2, 0.4, 0.6]), [0.4, 0.8, 1]);
    expectChannels(applyFilter('contrast(var(--c)) brightness(var(--b))', { '--c': '0.5', '--b': '2' }, [0, 0, 0]), [0.5, 0.5, 0.5]);
    expect(() => applyFilter('hue-rotate(90deg)', none, [0, 0, 0])).toThrow('not modelled');
  });

  it('computes the WCAG ratio of known pairs', () => {
    expect(ratio([255, 255, 255], [0, 0, 0])).toBeCloseTo(21, 5);
    expect(ratio(hex('#767676'), [255, 255, 255])).toBeCloseTo(4.54, 2);
  });
});
