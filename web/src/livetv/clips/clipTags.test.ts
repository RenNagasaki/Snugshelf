import { describe, expect, it } from 'vitest';
import { formatClipRuntime, manualTags, normalizeTag, withoutTag, withTag, type ClipTagView } from './clipTags';

const folder = (tag: string): ClipTagView => ({ tag, source: 'folder' });
const manual = (tag: string): ClipTagView => ({ tag, source: 'manual' });

describe('normalizeTag (like ClipTags.Normalize)', () => {
  it('trims, folds whitespace runs to one space and lowers the case', () => {
    expect(normalizeTag('  Intro  Night ')).toBe('intro night');
    expect(normalizeTag('Late\t\n Show')).toBe('late show');
  });

  it('composes to NFC', () => {
    const decomposed = 'Cafe\u0301';
    expect(normalizeTag(decomposed)).toBe('caf\u00e9');
    expect(normalizeTag(decomposed)?.length).toBe(4);
  });

  it('refuses empty and whitespace-only tags', () => {
    expect(normalizeTag('')).toBeNull();
    expect(normalizeTag('   \t ')).toBeNull();
  });

  it('accepts 100 characters after normalizing and refuses 101', () => {
    expect(normalizeTag(`  ${'a'.repeat(100)}  `)).toBe('a'.repeat(100));
    expect(normalizeTag('a'.repeat(101))).toBeNull();
    expect(normalizeTag(`${'a'.repeat(50)}    ${'b'.repeat(49)}`)).toBe(`${'a'.repeat(50)} ${'b'.repeat(49)}`);
    expect(normalizeTag(`${'a'.repeat(50)}    ${'b'.repeat(50)}`)).toBeNull();
  });
});

describe('withTag', () => {
  const tags = [folder('bumper'), manual('night'), manual('intro')];

  it('adds the normalized tag to the manual tags only', () => {
    expect(withTag(tags, '  Intro  Night ')).toEqual({ kind: 'add', manual: ['night', 'intro', 'intro night'] });
  });

  it('adds nothing for a tag equal to a folder tag after normalizing', () => {
    expect(withTag(tags, ' BUMPER ')).toEqual({ kind: 'present', tag: 'bumper' });
  });

  it('ignores a duplicate of a manual tag after normalizing', () => {
    expect(withTag(tags, 'Night')).toEqual({ kind: 'present', tag: 'night' });
  });

  it('refuses an empty tag and one longer than 100 after normalizing', () => {
    expect(withTag(tags, '  ')).toEqual({ kind: 'refused', reason: 'empty' });
    expect(withTag(tags, 'x'.repeat(101))).toEqual({ kind: 'refused', reason: 'tooLong' });
    expect(withTag(tags, ` ${'x'.repeat(100)} `)).toEqual({ kind: 'add', manual: ['night', 'intro', 'x'.repeat(100)] });
  });

  it('accepts the 100th manual tag and refuses the 101st', () => {
    const ninetyNine = Array.from({ length: 99 }, (_, i) => manual(`t${String(i)}`));
    const hundredth = withTag([folder('bumper'), ...ninetyNine], 'new');
    expect(hundredth.kind === 'add' ? hundredth.manual.length : null).toBe(100);
    expect(withTag([folder('bumper'), ...ninetyNine, manual('t99')], 'new')).toEqual({ kind: 'refused', reason: 'tooMany' });
  });

  it('still answers present for a known tag when the clip is full', () => {
    const full = Array.from({ length: 100 }, (_, i) => manual(`t${String(i)}`));
    expect(withTag(full, 'T5')).toEqual({ kind: 'present', tag: 't5' });
  });
});

describe('manualTags and withoutTag', () => {
  it('keep folder tags out of the body', () => {
    const tags = [manual('a'), folder('b'), manual('c')];
    expect(manualTags(tags)).toEqual(['a', 'c']);
    expect(withoutTag(tags, 'a')).toEqual(['c']);
    expect(withoutTag(tags, 'b')).toEqual(['a', 'c']);
  });
});

describe('formatClipRuntime', () => {
  it('formats minutes and seconds, hours from one hour, nothing without a runtime', () => {
    expect(formatClipRuntime(null)).toBeNull();
    expect(formatClipRuntime(0)).toBe('0:00');
    expect(formatClipRuntime('59600')).toBe('1:00');
    expect(formatClipRuntime(125_000)).toBe('2:05');
    expect(formatClipRuntime(3_725_000)).toBe('1:02:05');
  });
});
