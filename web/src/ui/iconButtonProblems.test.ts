import { describe, expect, it } from 'vitest';
import { iconButtonProblems, type IconButtonRecord } from './iconButtonProblems';

const clean: IconButtonRecord = { selector: 'button.icon-button "Edit A"', label: 'Edit A', tip: 'Edit A', text: '', hiddenSvgs: 1, path: 'M1 1', width: 44, height: 44 };
const sel = clean.selector;

describe('iconButtonProblems', () => {
  it('accepts a clean icon button', () => {
    expect(iconButtonProblems([clean])).toEqual([]);
    expect(iconButtonProblems([{ ...clean, width: 48, height: 44.5 }])).toEqual([]);
  });

  it('accepts an empty list', () => {
    expect(iconButtonProblems([])).toEqual([]);
  });

  it.each<[string, Partial<IconButtonRecord>, string]>([
    ['no name', { label: null, tip: null }, 'has no accessible name'],
    ['a blank name', { label: '  ', tip: '  ' }, 'has no accessible name'],
    ['a name that differs from the tooltip', { label: 'Edit', tip: 'Edit A' }, 'name "Edit" differs from tooltip "Edit A"'],
    ['a missing tooltip', { tip: null }, 'name "Edit A" has no tooltip (data-tip)'],
    ['visible text', { text: ' Edit ' }, 'shows text "Edit"'],
    ['no svg', { hiddenSvgs: 0, path: null }, 'has 0 hidden svg instead of 1'],
    ['two svgs', { hiddenSvgs: 2 }, 'has 2 hidden svg instead of 1'],
    ['an empty path', { path: '' }, 'has an empty icon path'],
    ['no path', { path: null }, 'has an empty icon path'],
    ['a narrow box', { width: 43 }, 'is 43 x 44 px, below 44 x 44'],
    ['a low box', { height: 43 }, 'is 44 x 43 px, below 44 x 44'],
    ['a fractionally small box', { width: 43.99 }, 'is 43.99 x 44 px, below 44 x 44'],
  ])('reports %s', (_, change, message) => {
    expect(iconButtonProblems([{ ...clean, ...change }])).toEqual([`${sel}: ${message}`]);
  });

  it('reports every problem of every button in order', () => {
    const other = { ...clean, selector: 'a.icon-button "Manage channels"' };
    expect(iconButtonProblems([{ ...clean, text: 'Edit', width: 36, height: 36 }, other, { ...other, label: null, hiddenSvgs: 0 }])).toEqual([
      `${sel}: shows text "Edit"`,
      `${sel}: is 36 x 36 px, below 44 x 44`,
      'a.icon-button "Manage channels": has no accessible name',
      'a.icon-button "Manage channels": has 0 hidden svg instead of 1',
    ]);
  });
});
