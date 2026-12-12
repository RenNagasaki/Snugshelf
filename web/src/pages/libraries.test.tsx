import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import type { LibraryView } from '../ui/libraries';
import { AdminLibrariesPage } from './libraries';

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

function renderPage() {
  const fetch = (request: Request) => {
    const path = new URL(request.url).pathname;
    if (path === '/api/v1/libraries') return Promise.resolve(json(libraries));
    if (path === '/api/v1/libraries/rating-countries') return Promise.resolve(json({ countries: [{ code: 'US' }, { code: 'DE' }] }));
    if (path === '/api/v1/users') return Promise.resolve(json([]));
    return Promise.resolve(json({}, 501));
  };
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <AdminLibrariesPage />
      </QueryClientProvider>
    </ServicesProvider>,
  );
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

  it('the type select of a new library offers Filler and YouTube', async () => {
    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Add library' }));
    const type = screen.getByLabelText<HTMLSelectElement>('Type');
    expect(optionTexts(type)).toEqual(['Movies', 'Shows', 'Filler', 'YouTube']);
    fireEvent.change(type, { target: { value: 'clips' } });
    expect(screen.getByLabelText('Default age rating')).toBeDefined();
  });

  it('a YouTube library asks for no folders, language or scan schedule', async () => {
    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Add library' }));
    const labels = ['Folders', 'Metadata language', 'Scan schedule (cron, optional)'];
    expect(labels.filter((label) => screen.queryByLabelText(label) !== null)).toEqual(labels);
    fireEvent.change(screen.getByLabelText<HTMLSelectElement>('Type'), { target: { value: 'youtube' } });
    expect(labels.filter((label) => screen.queryByLabelText(label) !== null)).toEqual([]);
  });
});
