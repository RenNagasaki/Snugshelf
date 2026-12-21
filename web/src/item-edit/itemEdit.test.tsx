import { itemSlotProps } from '../item/slots';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import { itemKeys, type ItemDetail } from '../ui/items';
import { addTerm, draftFromItem, isEmptyPatch, patchFromDraft, rebaseDraft } from './form';
import { ItemEditAction } from './ItemEditor';
import { withLibraryApi } from '../ui/testLibraryTypes';

const movie = {
  id: 'item-1',
  kind: 'movie',
  title: 'Big Buck Bunny',
  sortTitle: 'Big Buck Bunny',
  originalTitle: null,
  year: 2008,
  releaseDate: '2008-05-20',
  summary: 'A rabbit.',
  rating: 65,
  contentRating: null,
  genres: ['Animation'],
  tags: [],
  episodeOrdering: null,
  lockedFields: ['title'],
  version: 3,
  externalIds: {},
} as unknown as ItemDetail;

describe('form', () => {
  it('sendet nur geänderte Felder, Listen ohne Reihenfolge, mit Version und Freigaben', () => {
    const draft = { ...draftFromItem(movie), title: '  Bunny ', genres: ['Comedy', 'Animation'] };
    const { patch, errors } = patchFromDraft(movie, draft, new Set(['title']));
    expect(errors).toEqual([]);
    expect(patch).toMatchObject({ title: 'Bunny', sortTitle: null, year: null, summary: null, genres: ['Comedy', 'Animation'], tags: null, unlock: ['title'], version: 3 });
    expect(patchFromDraft(movie, { ...draftFromItem(movie), genres: ['Animation'] }, new Set()).patch.genres).toBeNull();
    expect(isEmptyPatch(patchFromDraft(movie, draftFromItem(movie), new Set()).patch)).toBe(true);
  });

  it('leere Pflichtfelder und Zahlen außerhalb der Grenzen sind Fehler, leerer Originaltitel löscht', () => {
    const draft = { ...draftFromItem(movie), title: ' ', year: '1700', rating: '', originalTitle: '' };
    expect(patchFromDraft(movie, draft, new Set()).errors).toEqual([
      { field: 'title', reason: 'required' },
      { field: 'year', reason: 'range' },
      { field: 'rating', reason: 'required' },
    ]);
    const withOriginal = { ...movie, originalTitle: 'Old' } as ItemDetail;
    expect(patchFromDraft(withOriginal, { ...draftFromItem(withOriginal), originalTitle: '' }, new Set()).patch.originalTitle).toBe('');
  });

  it('Episodenordnung nur bei Serien', () => {
    const show: ItemDetail = { ...movie, kind: 'show' };
    expect(patchFromDraft(show, { ...draftFromItem(show), episodeOrdering: 'file' }, new Set()).patch.episodeOrdering).toBe('file');
    expect(patchFromDraft(movie, { ...draftFromItem(movie), episodeOrdering: 'file' }, new Set()).patch.episodeOrdering).toBeNull();
  });

  it('rebaseDraft: eigene Eingaben bleiben, unberührte Felder kommen frisch', () => {
    const fresh = { ...movie, summary: 'Changed elsewhere.', genres: ['Drama'], version: 4 } as ItemDetail;
    const draft = { ...draftFromItem(movie), title: 'Mine', genres: ['Animation'] };
    const rebased = rebaseDraft(movie, fresh, draft);
    expect(rebased).toMatchObject({ title: 'Mine', summary: 'Changed elsewhere.', genres: ['Drama'] });
    expect(patchFromDraft(fresh, rebased, new Set()).patch).toMatchObject({ title: 'Mine', summary: null, genres: null, version: 4 });
  });

  it('addTerm trimmt und lässt Doppel weg', () => {
    expect(addTerm(['Drama'], ' drama ')).toEqual(['Drama']);
    expect(addTerm(['Drama'], '  ')).toEqual(['Drama']);
    expect(addTerm(['Drama'], ' Crime ')).toEqual(['Drama', 'Crime']);
  });
});

const admin: AuthState = { status: 'signedIn', userId: 'u1', role: 'admin', deviceId: 'd1' };
const json = (body: unknown, status = 200) => Promise.resolve(new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }));

function renderAction(fetch: (request: Request) => Promise<Response>, auth: AuthState = admin, item: ItemDetail = movie) {
  const session = { subscribe: () => () => undefined, getState: () => auth } as unknown as AuthSession;
  const services: AppServices = { baseUrl: '/base', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={client}>
        <ItemEditAction {...itemSlotProps(item)} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return client;
}

afterEach(() => {
  cleanup();
});

describe('ItemEditAction', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });

  it('nur für Admins', () => {
    renderAction(() => json({}), { status: 'signedIn', userId: 'u2', role: 'user', deviceId: 'd2' });
    expect(screen.queryByRole('button', { name: 'Edit metadata' })).toBeNull();
  });

  it('speichert Titel und Genre, übernimmt die Antwort und schließt', async () => {
    const bodies: unknown[] = [];
    const client = renderAction(async (request) => {
      bodies.push(await request.json());
      return json({ ...movie, title: 'Bunny', genres: ['Animation', 'Comedy'], version: 4 });
    });
    const iconOf = (button: HTMLElement) => [button.textContent, button.getAttribute('data-tip'), button.querySelector('path')?.getAttribute('d')];
    expect(iconOf(screen.getByRole('button', { name: 'Edit metadata' }))).toEqual(['', 'Edit metadata', iconPaths.edit]);
    fireEvent.click(screen.getByRole('button', { name: 'Edit metadata' }));
    const dialog = screen.getByRole('dialog', { name: 'Edit metadata: Big Buck Bunny' });
    expect(within(dialog).getByText('Locked.')).toBeDefined();
    expect(iconOf(within(dialog).getByRole('button', { name: 'Add to Genres' }))).toEqual(['', 'Add to Genres', iconPaths.plus]);
    fireEvent.change(within(dialog).getByLabelText(/^.*Title$/, { selector: 'input' }), { target: { value: 'Bunny' } });
    const genre = within(dialog).getByLabelText('Genres', { selector: 'input' });
    fireEvent.change(genre, { target: { value: 'Comedy' } });
    fireEvent.keyDown(genre, { key: 'Enter' });
    expect(iconOf(within(dialog).getByRole('button', { name: 'Remove Comedy' }))).toEqual(['', 'Remove Comedy', iconPaths.cross]);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(screen.queryByRole('dialog')).toBeNull();
    });
    expect(bodies).toEqual([expect.objectContaining({ title: 'Bunny', genres: ['Animation', 'Comedy'], version: 3, sortTitle: null, unlock: null })]);
    expect(client.getQueryData<ItemDetail>(itemKeys.detail('item-1'))?.version).toBe(4);
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Edit metadata' }));
  });

  it('Konflikt: Hinweis, neu laden behält die Eingaben und speichert mit der neuen Version', async () => {
    const bodies: { version?: unknown; title?: unknown; summary?: unknown }[] = [];
    renderAction(async (request) => {
      if (request.method === 'GET') return json({ ...movie, summary: 'Changed elsewhere.', version: 7 });
      const body = (await request.json()) as { version?: unknown; title?: unknown; summary?: unknown };
      bodies.push(body);
      return body.version === 3
        ? json({ code: 'item.conflict', status: 409, title: 'Conflict' }, 409)
        : json({ ...movie, title: 'Mine', version: 8 });
    });
    fireEvent.click(screen.getByRole('button', { name: 'Edit metadata' }));
    const dialog = screen.getByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText(/^.*Title$/, { selector: 'input' }), { target: { value: 'Mine' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    expect(await within(dialog).findByText(/changed in the meantime/)).toBeDefined();
    fireEvent.click(within(dialog).getByRole('button', { name: 'Reload' }));
    await waitFor(() => {
      expect(within(dialog).queryByRole('button', { name: 'Reload' })).toBeNull();
    });
    expect(within(dialog).getByLabelText<HTMLInputElement>(/^.*Title$/, { selector: 'input' }).value).toBe('Mine');
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(screen.queryByRole('dialog')).toBeNull();
    });
    expect(bodies.map((b) => b.version)).toEqual([3, 7]);
    // Die Zusammenfassung des anderen Clients bleibt: unberührt, also nicht im zweiten Patch.
    expect(bodies[1]).toMatchObject({ title: 'Mine', summary: null });
  });

  it('Sperre lösen sendet unlock, Escape schließt ohne Speichern', async () => {
    const bodies: { unlock?: unknown }[] = [];
    renderAction(async (request) => {
      bodies.push((await request.json()) as { unlock?: unknown });
      return json(movie);
    });
    fireEvent.click(screen.getByRole('button', { name: 'Edit metadata' }));
    let dialog = screen.getByRole('dialog');
    fireEvent(dialog, new Event('cancel', { cancelable: true }));
    await waitFor(() => {
      expect(screen.queryByRole('dialog')).toBeNull();
    });
    expect(bodies).toEqual([]);

    fireEvent.click(screen.getByRole('button', { name: 'Edit metadata' }));
    dialog = screen.getByRole('dialog');
    const unlock = within(dialog).getByRole('button', { name: 'Unlock Title' });
    expect([unlock.textContent, unlock.getAttribute('data-tip'), unlock.querySelector('path')?.getAttribute('d')]).toEqual(['', 'Unlock Title', iconPaths.unlock]);
    fireEvent.click(unlock);
    expect(within(dialog).getByText(/Will be unlocked on save/)).toBeDefined();
    const keep = within(dialog).getByRole('button', { name: 'Keep locked: Title' });
    expect([keep.textContent, keep.getAttribute('data-tip'), keep.querySelector('path')?.getAttribute('d')]).toEqual(['', 'Keep locked: Title', iconPaths.lock]);
    fireEvent.click(within(dialog).getByRole('button', { name: 'Save' }));
    await waitFor(() => {
      expect(bodies).toHaveLength(1);
    });
    expect(bodies[0]?.unlock).toEqual(['title']);
  });

  describe('per-series ordering (decision 8)', () => {
    const show = { ...movie, id: 'show-1', kind: 'show', title: 'Cosmos', libraryId: 'lib-shows' };
    const library = (settings: Record<string, unknown>) => ({
      id: 'lib-shows', name: 'Shows', type: 'shows', ratingCountry: 'DE', scanSchedule: null, historyBaselineAt: null, folders: [], deletingAt: null,
      deleteJobId: null, settings, arrKind: null, typeAvailable: true,
    });
    const openOrdering = async (settings: Record<string, unknown>, episodeOrdering: string | null = null) => {
      renderAction(withLibraryApi(() => json({}), [library(settings)]), admin, { ...show, episodeOrdering });
      fireEvent.click(screen.getByRole('button', { name: 'Edit metadata' }));
      const select = within(screen.getByRole('dialog')).getByLabelText('Episode ordering');
      await waitFor(() => {
        expect(select.querySelectorAll('option').length).toBeGreaterThan(2);
      });
      return [...select.querySelectorAll('option')].map((o) => [o.value, o.textContent]);
    };

    it('offers file and the orderings of the providers in the library list, labelled by the provider', async () => {
      expect(await openOrdering({})).toEqual([
        ['', 'As set for the library'],
        ['file', 'As numbered in the files'],
        ['tmdb.aired', 'TMDB, aired order'],
      ]);
    });

    it('keeps a stored ordering of a provider the library no longer lists, marked as not available', async () => {
      expect(await openOrdering({ MetadataProviders: ['nfo'] }, 'tmdb.aired')).toEqual([
        ['', 'As set for the library'],
        ['file', 'As numbered in the files'],
        ['tmdb.aired', 'tmdb.aired (not available)'],
      ]);
    });
  });
});
