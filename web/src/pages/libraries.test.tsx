import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import type { LibraryView } from '../ui/libraries';
import { AdminLibrariesPage } from './libraries';
import { withLibraryTypes } from '../ui/testLibraryTypes';

/** Visible text and drawn path of an icon button (D153): no text, the listed symbol. */
const look = (button: HTMLElement) => [button.textContent, button.querySelector('path')?.getAttribute('d')];

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });

function library(over: Partial<LibraryView>): LibraryView {
  return {
    id: 'lib-m',
    name: 'Movies',
    type: 'movies',
    ratingCountry: 'US',
    scanSchedule: null,
    arrKind: null,
    historyBaselineAt: null,
    folders: [{ id: 'f1', path: '/media/movies', initialScanCompletedAt: '2026-12-01T00:00:00Z' }],
    deletingAt: null,
    deleteJobId: null,
    settings: {},
    typeAvailable: true,
    ...over,
  };
}

const libraries = [
  library({}),
  library({
    id: 'lib-c',
    name: 'Ads',
    type: 'clips',
    folders: [{ id: 'f2', path: '/media/ads', initialScanCompletedAt: '2026-12-01T00:00:00Z' }],
    settings: { DefaultAgeRating: 12 } as unknown as LibraryView['settings'],
  }),
];

function renderPage(list: readonly LibraryView[] = libraries, posts: unknown[] = []) {
  const fetch = async (request: Request) => {
    const path = new URL(request.url).pathname;
    if (path === '/api/v1/libraries' && request.method === 'POST') {
      const body = JSON.parse(await request.text()) as Record<string, unknown>;
      posts.push(body);
      return json(library({ id: 'new', name: String(body.name), type: String(body.type) }));
    }
    if (path === '/api/v1/libraries') return Promise.resolve(json(list));
    if (path === '/api/v1/libraries/rating-countries') return Promise.resolve(json({ countries: [{ code: 'US' }, { code: 'DE' }] }));
    if (path === '/api/v1/users') return Promise.resolve(json([]));
    return Promise.resolve(json({}, 501));
  };
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch: withLibraryTypes(fetch) }), events };
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <AdminLibrariesPage />
      </QueryClientProvider>
    </ServicesProvider>,
  );
}

/** "Add library" waits for the library types; the form opens once they are there. */
async function openNewLibrary() {
  const add = await screen.findByRole<HTMLButtonElement>('button', { name: 'Add library' });
  await waitFor(() => {
    expect(add.disabled).toBe(false);
  });
  fireEvent.click(add);
}

const optionTexts = (select: HTMLElement) => within(select).getAllByRole('option').map((o) => o.textContent);

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('clips libraries in the admin libraries page', () => {
  it('editing a clips library shows the default age rating and none of the movie or show settings', async () => {
    renderPage();
    expect(look(await screen.findByRole('button', { name: 'Edit Ads' }))).toEqual(['', iconPaths.edit]);
    expect(look(screen.getByRole('button', { name: 'Delete Ads' }))).toEqual(['', iconPaths.trash]);
    fireEvent.click(screen.getByRole('button', { name: 'Edit Ads' }));
    const form = screen.getByRole('form', { name: 'Edit Ads' });
    const age = within(form).getByLabelText<HTMLSelectElement>('Default age rating');
    expect(optionTexts(age)).toEqual(['Not rated', '0 and up', '6 and up', '12 and up', '16 and up', '18 and up']);
    expect(age.value).toBe('12');
    expect(within(form).getByText("Clips without their own rating get this one. Not rated: each user's setting for titles without a rating applies.")).toBeDefined();
    expect(within(form).queryByLabelText('Episode ordering')).toBeNull();
    expect(within(form).queryByLabelText('Numbering of the files (optional)')).toBeNull();
    expect(within(form).queryByLabelText('Metadata language')).toBeNull();
  });

  it('editing a movies library shows no age select', async () => {
    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Edit Movies' }));
    const form = screen.getByRole('form', { name: 'Edit Movies' });
    expect(within(form).queryByLabelText('Default age rating')).toBeNull();
    expect(within(form).getByLabelText('Metadata language')).toBeDefined();
    await within(form).findByLabelText('Age rating country');
    const selects = within(form).getAllByRole<HTMLSelectElement>('combobox');
    expect(selects.map((select) => select.labels[0]?.textContent)).toEqual(['Type', 'Age rating country', 'Metadata language']);
  });

  it('offers "Build previews" only for the movies library', async () => {
    renderPage();
    expect(await screen.findByRole('button', { name: 'Build previews of Movies' })).toBeDefined();
    expect(screen.getByRole('button', { name: 'Scan Ads' })).toBeDefined();
    expect(screen.queryByRole('button', { name: 'Build previews of Ads' })).toBeNull();
    expect(screen.getByRole('row', { name: /^Ads/ }).textContent).toContain('Filler');
  });

  it('the type select of a new library offers every type of GET /library-types with its label', async () => {
    renderPage();
    await openNewLibrary();
    const type = screen.getByLabelText<HTMLSelectElement>('Type');
    expect(optionTexts(type)).toEqual(['Movies', 'Shows', 'Filler', 'YouTube', 'Books']);
    expect(type.value).toBe('movies');
    fireEvent.change(type, { target: { value: 'clips' } });
    expect(screen.getByLabelText('Default age rating')).toBeDefined();
  });

  it('a YouTube library asks for no folders, language or scan schedule', async () => {
    renderPage();
    await openNewLibrary();
    const labels = ['Folders', 'Metadata language', 'Scan schedule (cron, optional)'];
    expect(labels.filter((label) => screen.queryByLabelText(label) !== null)).toEqual(labels);
    fireEvent.change(screen.getByLabelText<HTMLSelectElement>('Type'), { target: { value: 'youtube' } });
    expect(labels.filter((label) => screen.queryByLabelText(label) !== null)).toEqual([]);
  });
});

describe('library types of addons in the admin libraries page (m8-ext)', () => {
  it('a books library asks for folders and schedule only and is sent with its type', async () => {
    const posts: unknown[] = [];
    renderPage(libraries, posts);
    await openNewLibrary();
    const form = screen.getByRole('form', { name: 'New library' });
    fireEvent.change(within(form).getByLabelText('Type'), { target: { value: 'books' } });
    const asked = ['Folders', 'Scan schedule (cron, optional)', 'Metadata language', 'Episode ordering', 'Default age rating', 'Anime library'];
    expect(asked.filter((label) => within(form).queryByLabelText(label) !== null)).toEqual(['Folders', 'Scan schedule (cron, optional)']);
    fireEvent.change(within(form).getByLabelText('Name'), { target: { value: 'Comics' } });
    fireEvent.change(within(form).getByLabelText('Folders'), { target: { value: '/media/comics' } });
    fireEvent.click(within(form).getByRole('button', { name: 'Save library' }));
    await waitFor(() => {
      expect(posts).toEqual([{ name: 'Comics', type: 'books', folders: ['/media/comics'], ratingCountry: null, scanSchedule: null, settings: null }]);
    });
  });

  it('marks a library whose type is unavailable and disables what the API refuses', async () => {
    const gone = library({ id: 'lib-g', name: 'Comics', type: 'comics', typeAvailable: false, folders: [{ id: 'f3', path: '/media/comics', initialScanCompletedAt: null }] });
    renderPage([library({}), gone]);
    const row = await screen.findByRole('row', { name: /^Comics/ });
    const marker = within(row).getByText('Addon disabled');
    expect(marker.getAttribute('title')).toBe('The addon of this library type is disabled or missing. The library stays, is hidden from users and cannot be changed or scanned until the addon is back.');
    expect(within(row).getAllByRole('cell')[0]?.textContent).toBe('comics Addon disabled');
    const disabled = (name: string) => within(row).getByRole<HTMLButtonElement>('button', { name }).disabled;
    expect([disabled('Edit Comics'), disabled('Scan Comics'), disabled('Refresh metadata of Comics'), disabled('Delete Comics')]).toEqual([true, true, true, false]);
    expect(within(row).queryByRole('button', { name: 'Build previews of Comics' })).toBeNull();
    const movies = screen.getByRole('row', { name: /^Movies/ });
    expect(within(movies).queryByText('Addon disabled')).toBeNull();
    expect(within(movies).getByRole<HTMLButtonElement>('button', { name: 'Scan Movies' }).disabled).toBe(false);
  });
});
