import { describe, expect, it } from 'vitest';
import type { HomeView, ItemCard } from '../ui/items';
import { continueCards, filterFresh, freshCards, freshFilters, otherHubs, pickStageCard, remainingMinutes } from './home';

type Hub = HomeView['hubs'][number];

const card = (id: string, kind: ItemCard['kind']): ItemCard => ({
  id,
  libraryId: 'lib',
  kind,
  title: id,
  year: null,
  indexNumber: null,
  parentIndexNumber: null,
  showId: null,
  showTitle: null,
  poster: null,
  userState: { watched: false, playCount: 0, favorite: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null },
});

const hub = (key: string, libraryId: string | null, items: ItemCard[]): Hub => ({ key, libraryId, items });

describe('freshCards', () => {
  it('merges the recently added hubs of all libraries, each item once, in server order', () => {
    const hubs = [
      hub('recently-added', 'a', [card('m1', 'movie'), card('m2', 'movie')]),
      hub('continue-watching', null, [card('c1', 'movie')]),
      hub('recently-added', 'b', [card('s1', 'show'), card('m2', 'movie')]),
    ];

    expect(freshCards(hubs).map((c) => c.id)).toEqual(['m1', 'm2', 's1']);
  });

  it('is empty without a recently added hub', () => {
    expect(freshCards([hub('next-up', null, [card('e1', 'episode')])])).toEqual([]);
  });
});

describe('freshFilters and filterFresh', () => {
  const cards = [card('m1', 'movie'), card('s1', 'show'), card('e1', 'episode'), card('x1', 'season')];

  it('offers the filter only when movies and shows are both present', () => {
    expect(freshFilters(cards)).toEqual(['all', 'movies', 'shows']);
    expect(freshFilters([card('m1', 'movie')])).toEqual([]);
    expect(freshFilters([card('e1', 'episode')])).toEqual([]);
    expect(freshFilters([])).toEqual([]);
  });

  it('counts seasons and episodes as shows', () => {
    expect(filterFresh(cards, 'shows').map((c) => c.id)).toEqual(['s1', 'e1', 'x1']);
    expect(filterFresh(cards, 'movies').map((c) => c.id)).toEqual(['m1']);
    expect(filterFresh(cards, 'all').map((c) => c.id)).toEqual(['m1', 's1', 'e1', 'x1']);
  });
});

describe('pickStageCard', () => {
  it('takes the newest movie or show and skips seasons and episodes', () => {
    const hubs = [hub('recently-added', 'a', [card('e1', 'episode'), card('x1', 'season'), card('s1', 'show'), card('m1', 'movie')])];

    expect(pickStageCard(hubs)?.id).toBe('s1');
  });

  it('is null when nothing qualifies', () => {
    expect(pickStageCard([hub('recently-added', 'a', [card('e1', 'episode')])])).toBeNull();
    expect(pickStageCard([])).toBeNull();
  });
});

describe('continueCards and otherHubs', () => {
  const hubs = [
    hub('recently-added', 'a', [card('m1', 'movie')]),
    hub('continue-watching', null, [card('c1', 'movie'), card('c2', 'episode')]),
    hub('next-up', null, [card('n1', 'episode')]),
    hub('soon-deleted', null, [card('d1', 'movie')]),
  ];

  it('splits the hubs into their blocks', () => {
    expect(continueCards(hubs).map((c) => c.id)).toEqual(['c1', 'c2']);
    expect(otherHubs(hubs).map((h) => h.key)).toEqual(['next-up', 'soon-deleted']);
  });

  it('has no continue cards without the hub', () => {
    expect(continueCards([])).toEqual([]);
  });
});

describe('remainingMinutes', () => {
  const ticks = (seconds: number) => seconds * 10_000_000;

  it('rounds the rest up to whole minutes', () => {
    expect(remainingMinutes(ticks(3600), 3600 + 18 * 60)).toBe(18);
    expect(remainingMinutes(ticks(3600), 3600 + 18 * 60 + 1)).toBe(19);
  });

  it('shows at least one minute shortly before the end', () => {
    expect(remainingMinutes(ticks(3599), 3600)).toBe(1);
  });

  it('is null without runtime or at the end', () => {
    expect(remainingMinutes(ticks(10), null)).toBeNull();
    expect(remainingMinutes(ticks(10), 0)).toBeNull();
    expect(remainingMinutes(ticks(3600), 3600)).toBeNull();
    expect(remainingMinutes(ticks(4000), 3600)).toBeNull();
  });

  it('accepts numbers as strings (int64 from the API)', () => {
    expect(remainingMinutes(String(ticks(0)), '600')).toBe(10);
  });
});
