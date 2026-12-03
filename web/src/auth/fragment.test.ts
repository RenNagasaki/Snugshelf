import { describe, expect, it } from 'vitest';
import { codeLink, parseCodeFragment, peekPendingCode, takeCodeFromLocation } from './fragment';

describe('Code im Fragment', () => {
  it('erkennt Einladung und Reset, sonst nichts', () => {
    expect(parseCodeFragment('#/invite?code=ABCD-EFGH')).toEqual({ kind: 'invite', code: 'ABCD-EFGH' });
    expect(parseCodeFragment('#/reset?code=x')).toEqual({ kind: 'reset', code: 'x' });
    expect(parseCodeFragment('#/invite?code=')).toBeUndefined();
    expect(parseCodeFragment('#/other?code=x')).toBeUndefined();
    expect(parseCodeFragment('')).toBeUndefined();
  });

  it('baut den Link mit Präfix und übernimmt ihn beim Start ohne Code in der Adresse', () => {
    const link = codeLink('http://192.168.1.5:8420', '/snug', 'invite', 'AB CD');
    expect(link).toBe('http://192.168.1.5:8420/snug/#/invite?code=AB%20CD');

    const url = new URL(link);
    const replaced: string[] = [];
    const kind = takeCodeFromLocation(
      { hash: url.hash } as Location,
      { replaceState: (_d: unknown, _t: string, to: string) => replaced.push(to) } as unknown as History,
      '/snug',
    );

    expect(kind).toBe('invite');
    expect(peekPendingCode('invite')).toBe('AB CD');
    expect(replaced).toEqual(['/snug/invite']);
  });
  it('turns the device code links into /link and keeps the user code in memory only', () => {
    const replaced: string[] = [];
    const history = { replaceState: (_d: unknown, _t: string, to: string) => replaced.push(to) } as unknown as History;

    expect(takeCodeFromLocation({ hash: '#/link?code=ABCD-EFGH' } as Location, history, '/snug')).toBe('link');
    expect(peekPendingCode('link')).toBe('ABCD-EFGH');
    expect(takeCodeFromLocation({ hash: '#/link' } as Location, history, '')).toBe('link');
    expect(takeCodeFromLocation({ hash: '#/links' } as Location, history, '')).toBeUndefined();
    expect(replaced).toEqual(['/snug/link', '/link']);
  });
});
