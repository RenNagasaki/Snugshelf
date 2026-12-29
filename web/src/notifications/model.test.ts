import { describe, expect, it } from 'vitest';
import { badgeText, groupNotifications, relativeTime, type NotificationView } from './model';

const view = (id: string, kind: string, createdAt: string, extra: Partial<NotificationView> = {}): NotificationView => ({
  id,
  kind,
  createdAt,
  read: false,
  title: 'Dark',
  target: { itemId: null, libraryId: null, kind: null, catalogueId: null },
  details: {},
  ...extra,
});

const shelf = (id: string, createdAt: string, show: string, read = false) =>
  view(id, 'episode-on-shelf', createdAt, { read, target: { itemId: `ep-${id}`, libraryId: 'lib', kind: null, catalogueId: null }, details: { showId: show, season: '1', episode: id } });

describe('groupNotifications', () => {
  it('groups the episodes of one show on one local day and keeps the order of the newest entry', () => {
    const items = [
      shelf('3', '2026-12-12T09:00:00Z', 'dark'),
      view('r', 'request-available', '2026-12-12T08:00:00Z', { target: { itemId: null, libraryId: null, kind: 'movie', catalogueId: 'tmdb:603' } }),
      shelf('2', '2026-12-12T07:00:00Z', 'dark', true),
      shelf('x', '2026-12-12T06:00:00Z', 'andor'),
      shelf('1', '2026-12-11T09:00:00Z', 'dark'),
    ];

    const groups = groupNotifications(items, 'UTC');

    expect(groups.map((g) => [g.kind, g.entries.map((e) => e.id), g.read])).toEqual([
      ['episode-on-shelf', ['3', '2'], false],
      ['request-available', ['r'], false],
      ['episode-on-shelf', ['x'], false],
      ['episode-on-shelf', ['1'], false],
    ]);
    expect(groups.map((g) => g.link)).toEqual([
      { to: 'item', id: 'dark' },
      { to: 'discover', kind: 'movie', catalogueId: 'tmdb:603' },
      { to: 'item', id: 'ep-x' },
      { to: 'item', id: 'ep-1' },
    ]);
  });

  it('takes the day in the given zone: 23:30 UTC belongs to the next day in Berlin', () => {
    const items = [shelf('2', '2026-03-10T23:30:00Z', 'dark'), shelf('1', '2026-03-10T22:00:00Z', 'dark')];

    expect(groupNotifications(items, 'UTC').map((g) => g.entries.length)).toEqual([2]);
    expect(groupNotifications(items, 'Europe/Berlin').map((g) => g.entries.length)).toEqual([1, 1]);
  });

  it('groups aired episodes by show and air date, leading to the local show or the Discover title', () => {
    const aired = (id: string, airDate: string, catalogueId: string, showId?: string) =>
      view(id, 'episode-aired', '2026-12-12T05:00:00Z', {
        target: { itemId: showId ?? null, libraryId: null, kind: 'show', catalogueId },
        details: { season: '2', episode: id, airDate, ...(showId === undefined ? {} : { showId }) },
      });

    const groups = groupNotifications([aired('2', '2026-12-10', 'tmdb:95396', 'local'), aired('3', '2026-12-10', 'tmdb:95396', 'local'), aired('1', '2026-12-09', 'tmdb:95396', 'local'), aired('9', '2026-12-10', 'tmdb:200')]);

    expect(groups.map((g) => [g.entries.map((e) => e.id), g.link])).toEqual([
      [['2', '3'], { to: 'item', id: 'local' }],
      [['1'], { to: 'item', id: 'local' }],
      [['9'], { to: 'discover', kind: 'show', catalogueId: 'tmdb:200' }],
    ]);
  });

  it('keeps entries of other kinds and entries without a show on their own, without a target they lead nowhere', () => {
    const items = [view('a', 'recommendation', '2026-12-12T05:00:00Z'), view('b', 'episode-on-shelf', '2026-12-12T05:00:00Z'), view('c', 'episode-on-shelf', '2026-12-12T05:00:00Z')];

    const groups = groupNotifications(items, 'UTC');

    expect(groups.map((g) => [g.key, g.link])).toEqual([
      ['a', null],
      ['b', null],
      ['c', null],
    ]);
  });
});

describe('badgeText', () => {
  it.each([
    [0, null],
    [-1, null],
    [1, '1'],
    [99, '99'],
    [100, '99+'],
  ])('%i unread shows %s', (unread, text) => {
    expect(badgeText(unread)).toBe(text);
  });
});

describe('relativeTime', () => {
  const now = new Date('2026-12-12T12:00:00Z');

  it.each([
    ['2026-12-12T11:59:30Z', 'now'],
    ['2026-12-12T12:00:30Z', 'now'],
    ['2026-12-12T11:55:00Z', '5 minutes ago'],
    ['2026-12-12T09:00:00Z', '3 hours ago'],
    ['2026-12-11T12:00:00Z', 'yesterday'],
    ['2026-12-02T12:00:00Z', 'last week'],
    ['2026-11-20T12:00:00Z', '3 weeks ago'],
  ])('%s reads %s', (instant, text) => {
    expect(relativeTime(instant, now, 'en')).toBe(text);
  });

  it('shows the date from four weeks on', () => {
    expect(relativeTime('2026-11-14T12:00:00Z', now, 'en-US')).toBe('11/14/2026');
  });
});

describe('feed-entry notifications (m8-ext-import-feeds)', () => {
  const feed = (id: string, libraryId: string | null) =>
    view(id, 'feed-entry', '2026-12-12T09:00:00Z', { target: { itemId: null, libraryId, kind: null, catalogueId: null }, details: { entryId: `entry-${id}`, sourceTitle: 'Pod Weekly' } });

  it('lead to their library only when this WebUI draws it and are never grouped', () => {
    const groups = groupNotifications([feed('a', 'lib-m'), feed('b', 'lib-casts'), feed('c', null)], 'UTC', new Set(['lib-casts']));

    expect(groups.map((g) => [g.newest.id, g.entries.length, g.link])).toEqual([
      ['a', 1, { to: 'library', id: 'lib-m' }],
      ['b', 1, null],
      ['c', 1, null],
    ]);
  });
});

describe('addon notification kinds (m8-ext)', () => {
  const addon = (id: string, target: Partial<NotificationView['target']>) =>
    view(id, 'org.example.books:new-book', '2026-12-12T09:00:00Z', { target: { itemId: null, libraryId: null, kind: null, catalogueId: null, ...target } });

  it('lead to their item or library target, never into a library this WebUI does not draw', () => {
    const items = [
      addon('i', { itemId: 'book-1', libraryId: 'lib-m' }),
      addon('l', { libraryId: 'lib-m' }),
      addon('h', { itemId: 'book-2', libraryId: 'lib-b' }),
      addon('hl', { libraryId: 'lib-b' }),
      addon('n', {}),
      addon('o', { itemId: 'book-3' }),
    ];
    expect(groupNotifications(items, 'UTC', new Set(['lib-b'])).map((g) => [g.newest.id, g.link])).toEqual([
      ['i', { to: 'item', id: 'book-1' }],
      ['l', { to: 'library', id: 'lib-m' }],
      ['h', null],
      ['hl', null],
      ['n', null],
      ['o', { to: 'item', id: 'book-3' }],
    ]);
  });

  it('are never grouped, even with the details of a core kind', () => {
    const one = view('a', 'org.example.books:new-book', '2026-12-12T09:00:00Z', { details: { showId: 's', airDate: '2026-12-12' } });
    const two = view('b', 'org.example.books:new-book', '2026-12-12T08:00:00Z', { details: { showId: 's', airDate: '2026-12-12' } });
    expect(groupNotifications([one, two], 'UTC').map((g) => g.entries.length)).toEqual([1, 1]);
  });
});

describe('YouTube video notifications', () => {
  const video = (id: string, libraryId: string | null, details: Record<string, string>) =>
    view(id, 'snugshelf.youtube:video', '2026-12-12T09:00:00Z', { target: { itemId: null, libraryId, kind: null, catalogueId: null }, details });

  it('lead to the video, without a video id to the library, without a library nowhere, and are never grouped', () => {
    const items = [
      video('a', 'yt', { videoId: 'abcDEF12345' }),
      video('b', 'yt', {}),
      video('c', 'yt', { videoId: '' }),
      video('d', null, { videoId: 'abcDEF12345' }),
    ];

    expect(groupNotifications(items, 'UTC').map((g) => [g.newest.id, g.link])).toEqual([
      ['a', { to: 'youtubeVideo', libraryId: 'yt', videoId: 'abcDEF12345' }],
      ['b', { to: 'library', id: 'yt' }],
      ['c', { to: 'library', id: 'yt' }],
      ['d', null],
    ]);
  });
});
