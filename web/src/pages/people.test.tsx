import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import type { DiscoverEntry } from '../discover/discover';
import { initI18n } from '../i18n';
import { titlesPageSize } from '../people/PersonTitles';
import { iconPaths } from '../ui/icons';
import { me, problem, renderWith, type Handler } from '../requests/testHarness';
import { bioPreviewLength, PersonPage } from './people';

const personPath = '/api/v1/people/p';
const titlesPath = '/api/v1/people/p/titles';

function entry(n: number, over: Partial<DiscoverEntry> = {}): DiscoverEntry {
  return {
    kind: 'movie', catalogueId: `tmdb:${String(n)}`, title: `Title ${String(n)}`, year: 2000, overview: null, posterUrl: null, rating: null, itemId: null,
    watchlist: false, availability: { standard: { state: 'none' }, uhd: { state: 'none' } }, ...over,
  };
}

const shelfCard = {
  id: 'i1', libraryId: 'l1', kind: 'movie', title: 'Shelf Movie', year: 1999, indexNumber: null, parentIndexNumber: null, showId: null, showTitle: null,
  poster: null, userState: { watched: false, playCount: 0, favorite: false, watchlist: false, rating: null, lastPlayedAt: null, positionTicks: 0, unwatchedCount: null },
};

function renderPerson(person: Record<string, unknown>, options: { readonly titles?: DiscoverEntry[]; readonly handler?: Handler } = {}) {
  return renderWith(
    function Page() {
      return <PersonPage id="p" />;
    },
    {
      ...(options.handler === undefined ? {} : { handler: options.handler }),
      routes: {
        [personPath]: { id: 'p', name: 'Keanu Reeves', photoUrl: null, items: [], ...person },
        [titlesPath]: options.titles ?? [],
        '/api/v1/users/me': me(),
      },
    },
  );
}

const titlesList = () => screen.findByRole('list', { name: 'Not on the shelf yet' });
const titleNames = (list: HTMLElement) => within(list).getAllByRole('heading', { level: 3 }).map((h) => h.textContent);

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('Personenseite (D127)', () => {
  it('shows role, life dates and the biography in paragraphs', async () => {
    renderPerson({ knownFor: 'Acting', birthDate: '1952-03-11', deathDate: '2001-05-11', birthPlace: 'Cambridge, England', biography: 'First part.\n\nSecond part.' });
    expect(await screen.findByText('Actor')).toBeDefined();
    expect(screen.getByText('Born March 11, 1952 · in Cambridge, England · Died May 11, 2001 (aged 49)')).toBeDefined();
    expect(screen.getByText('First part.')).toBeDefined();
    expect(screen.getByText('Second part.')).toBeDefined();
    expect(screen.queryByRole('button', { name: 'Show more' })).toBeNull();
  });

  it('shortens a long biography until asked, unknown roles stay raw', async () => {
    const long = 'x'.repeat(bioPreviewLength + 50);
    renderPerson({ knownFor: 'Stunts', biography: long });
    expect(await screen.findByText('Stunts')).toBeDefined();
    const more = screen.getByRole('button', { name: 'Show more' });
    expect([more.textContent, more.getAttribute('data-tip'), more.getAttribute('aria-expanded'), more.querySelector('path')?.getAttribute('d')]).toEqual(['', 'Show more', 'false', iconPaths.chevronDown]);
    expect(screen.getByText(`${'x'.repeat(bioPreviewLength)}…`)).toBeDefined();
    fireEvent.click(more);
    expect(screen.getByText(long)).toBeDefined();
    const less = screen.getByRole('button', { name: 'Show less' });
    expect([less.textContent, less.getAttribute('data-tip'), less.getAttribute('aria-expanded'), less.querySelector('path')?.getAttribute('d')]).toEqual(['', 'Show less', 'true', iconPaths.chevronUp]);
  });

  it('shows nothing extra without details', async () => {
    renderPerson({});
    expect(await screen.findByRole('heading', { name: 'Keanu Reeves' })).toBeDefined();
    expect(screen.queryByText(/Born|Died|TMDB/)).toBeNull();
  });

  it('keeps the page heading in the error state', async () => {
    renderPerson({}, { handler: (call) => (call.path === personPath ? problem(404, 'person.not_found') : undefined) });
    expect(await screen.findByRole('heading', { level: 2, name: 'Person not found' })).toBeDefined();
    expect(screen.getByText('This person does not appear in anything you can see.')).toBeDefined();
  });

  it('names a failed load other than 404 as unavailable', async () => {
    renderPerson({}, { handler: (call) => (call.path === personPath ? problem(500, 'server.error') : undefined) });
    expect(await screen.findByRole('heading', { level: 2, name: 'This person cannot be loaded right now' })).toBeDefined();
  });
});

describe('Not on the shelf yet (D149)', () => {
  it('lists only the titles without an item, as links to the Discover detail page', async () => {
    renderPerson({ items: [shelfCard] }, { titles: [entry(1), entry(2, { itemId: 'i1', title: 'Shelf Movie' }), entry(3, { kind: 'show' })] });
    const list = await titlesList();
    expect(titleNames(list)).toEqual(['Title 1', 'Title 3']);
    expect(within(list).getByRole('link', { name: 'Title 3' }).getAttribute('href')).toBe('/discover/show/tmdb%3A3');
    expect(screen.getByRole('list', { name: 'On the shelf' })).toBeDefined();
  });

  it('hides the section when every title is already on the shelf', async () => {
    renderPerson({ items: [shelfCard] }, { titles: [entry(2, { itemId: 'i1' })] });
    expect(await screen.findByRole('list', { name: 'On the shelf' })).toBeDefined();
    await waitFor(() => {
      expect(document.querySelector('[aria-busy="true"]')).toBeNull();
    });
    expect(screen.queryByRole('heading', { name: 'Not on the shelf yet' })).toBeNull();
  });

  it('shows a hint on 503 and keeps the rest of the page', async () => {
    renderPerson({ biography: 'Bio text.', items: [shelfCard] }, { handler: (call) => (call.path === titlesPath ? problem(503, 'metadata.provider_unavailable') : undefined) });
    expect(await screen.findByText('TMDB cannot be reached right now, so the titles not on the shelf yet are missing here.')).toBeDefined();
    expect(screen.getByRole('heading', { level: 2, name: 'Keanu Reeves' })).toBeDefined();
    expect(screen.getByText('Bio text.')).toBeDefined();
    expect(screen.getByRole('list', { name: 'On the shelf' })).toBeDefined();
  });

  it('shows the first page of cards and the rest on request', async () => {
    const titles = Array.from({ length: titlesPageSize * 2 + 1 }, (_, i) => entry(i + 1));
    renderPerson({}, { titles });
    const list = await titlesList();
    expect(within(list).getAllByRole('listitem')).toHaveLength(titlesPageSize);
    const more = screen.getByRole('button', { name: 'Show more' });
    expect([more.textContent, more.getAttribute('data-tip'), more.querySelector('path')?.getAttribute('d')]).toEqual(['', 'Show more', iconPaths.chevronDown]);
    fireEvent.click(more);
    expect(within(list).getAllByRole('listitem')).toHaveLength(titlesPageSize * 2);
    fireEvent.click(screen.getByRole('button', { name: 'Show more' }));
    expect(titleNames(list).at(-1)).toBe(`Title ${String(titlesPageSize * 2 + 1)}`);
    expect(screen.queryByRole('button', { name: 'Show more' })).toBeNull();
  });

  it('shows a Discover-only person with biography and titles, without the shelf list', async () => {
    renderPerson({ biography: 'Only known to TMDB.', items: [] }, { titles: [entry(7, { title: 'Far Away' })] });
    const list = await titlesList();
    expect(titleNames(list)).toEqual(['Far Away']);
    expect(screen.getByText('Only known to TMDB.')).toBeDefined();
    expect(screen.queryByRole('heading', { name: 'On the shelf' })).toBeNull();
  });
});
