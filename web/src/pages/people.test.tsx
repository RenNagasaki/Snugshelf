import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createMemoryHistory, createRootRoute, createRouter, RouterProvider } from '@tanstack/react-router';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { ItemSlotsContext, collectSlots } from '../item/slots';
import { bioPreviewLength, PersonPage } from './people';

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

function renderPerson(person: Record<string, unknown>) {
  const fetch = () => Promise.resolve(json({ id: 'p', name: 'Keanu Reeves', photoUrl: null, items: [], ...person }));
  const services: AppServices = { baseUrl: '', session: {} as unknown as AuthSession, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
  const root = createRootRoute({
    component: () => (
      <ItemSlotsContext.Provider value={collectSlots([])}>
        <PersonPage id="p" />
      </ItemSlotsContext.Provider>
    ),
  });
  const router = createRouter({ routeTree: root, history: createMemoryHistory({ initialEntries: ['/'] }) });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    </ServicesProvider>,
  );
}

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
    expect(screen.getByText(`${'x'.repeat(bioPreviewLength)}…`)).toBeDefined();
    fireEvent.click(more);
    expect(screen.getByText(long)).toBeDefined();
    expect(screen.getByRole('button', { name: 'Show less' }).getAttribute('aria-expanded')).toBe('true');
  });

  it('shows nothing extra without details', async () => {
    renderPerson({});
    expect(await screen.findByRole('heading', { name: 'Keanu Reeves' })).toBeDefined();
    expect(screen.queryByText(/Born|Died|TMDB/)).toBeNull();
  });
});
