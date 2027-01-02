import { useState } from 'react';
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../i18n';
import { AdminImportPage } from '../pages/import';
import type { ImportSourceView } from './model';
import { source } from './testData';
import { json, problem, route, setup, sourceTypes } from './testHarness';

const addHint = 'The addon for Plex is disabled or missing. Enable it under Addons to add a source.';
const reason = 'The addon of this kind of source is disabled or missing. Enable or install it to use the source again.';
const reachable = 'Source reachable (version 1.42, paths Linux/Unix).';
const testView = { sourceInstanceKey: 'abc', version: '1.42', platform: 'posix', instanceMatches: true, libraries: [] };
const other = { type: 'org.example.other:other', addonId: 'org.example.other', labelKey: 'importSources.other', capabilities: [] };

interface Server {
  types: () => Response | Promise<Response>;
  sources: ImportSourceView[];
}

/** Leaves the page and opens it again with the same cache. */
function Toggle() {
  const [open, setOpen] = useState(true);
  return (
    <>
      <button type="button" onClick={() => { setOpen(!open); }}>Toggle page</button>
      {open && <AdminImportPage />}
    </>
  );
}

function openPage(server: Server) {
  return setup((request) => {
    if (route(request, 'GET', '/api/v1/import/source-types')) return server.types();
    if (route(request, 'GET', '/api/v1/import/sources')) return json(server.sources);
    if (route(request, 'POST', '/api/v1/import/sources/src-1/test')) return json(testView);
    if (route(request, 'GET', '/api/v1/import/sources/src-1/accounts')) return json([]);
    if (route(request, 'GET', '/api/v1/import/runs')) return json([]);
    if (route(request, 'GET', '/api/v1/import/sources/src-1/items')) return json({ items: [], next: null });
    return undefined;
  }, <Toggle />);
}

const add = () => screen.queryByRole('button', { name: 'Add source' });
const statusOf = async (name: string) => {
  const row = (await screen.findByRole('rowheader', { name })).closest('tr') as HTMLElement;
  return within(row).getAllByRole('cell')[1]?.textContent;
};
const button = (name: string) => screen.getByRole<HTMLButtonElement>('button', { name });

describe('admin import page by available source types', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });
  afterEach(cleanup);

  it('plex available: a source can be added, the choice has only Plex even when another addon offers a type', async () => {
    openPage({ types: () => json([other, ...sourceTypes]), sources: [] });

    fireEvent.click(await screen.findByRole('button', { name: 'Add source' }));

    expect(within(screen.getByLabelText('Type')).getAllByRole('option').map((o) => o.textContent)).toEqual(['Plex']);
    expect(screen.queryByText(addHint)).toBeNull();
  });

  it.each([
    ['no type', []],
    ['only a type of another addon', [other]],
  ])('plex missing (%s): no button to add a source, a hint says why', async (_, types) => {
    openPage({ types: () => json(types), sources: [] });

    expect(await screen.findByText(addHint)).toBeDefined();
    expect(add()).toBeNull();
  });

  it('types loading: neither button nor hint before the answer', async () => {
    let answer: (response: Response) => void = () => undefined;
    const pending = new Promise<Response>((resolve) => { answer = resolve; });
    openPage({ types: () => pending, sources: [source] });

    expect(await statusOf('Plex')).toBe('Active');
    expect(add()).toBeNull();
    expect(screen.queryByText(addHint)).toBeNull();

    answer(json(sourceTypes));
    expect(await screen.findByRole('button', { name: 'Add source' })).toBeDefined();
  });

  it('types failed: the error instead of button and hint, the sources stay', async () => {
    openPage({ types: () => problem('server.unavailable', 503), sources: [source] });

    expect((await screen.findByRole('alert')).textContent).toBe('The server is not available right now. Try again later.');
    expect(await statusOf('Plex')).toBe('Active');
    expect(add()).toBeNull();
    expect(screen.queryByText(addHint)).toBeNull();
  });

  it('available source: status active, tested on opening, test and run can be started', async () => {
    const { calls } = openPage({ types: () => json(sourceTypes), sources: [source] });
    expect(await statusOf('Plex')).toBe('Active');

    fireEvent.click(button('Manage Plex'));

    expect(await screen.findByText(reachable)).toBeDefined();
    expect(button('Test again').disabled).toBe(false);
    expect(button('Start dry run').disabled).toBe(false);
    expect(screen.getByRole('heading', { name: 'Accounts' })).toBeDefined();
    expect(screen.queryByText(reason)).toBeNull();
    expect(calls.filter((c) => c.path.endsWith('/test'))).toHaveLength(1);
  });

  it('unavailable source: status, reason, no test and no accounts request, test and run disabled', async () => {
    const { calls } = openPage({ types: () => json([]), sources: [{ ...source, typeAvailable: false }] });
    expect(await statusOf('Plex')).toBe('Not available');

    fireEvent.click(button('Manage Plex'));

    expect(await screen.findByText('No runs yet.')).toBeDefined();
    expect(await screen.findByText('No source items for this filter.')).toBeDefined();
    expect(screen.getByText(reason)).toBeDefined();
    expect(button('Test again').disabled).toBe(true);
    expect(button('Start dry run').disabled).toBe(true);
    fireEvent.click(button('Test again'));
    fireEvent.click(button('Start dry run'));
    fireEvent.click(screen.getByLabelText('Dry run (report only, writes nothing)'));
    expect(button('Start import').disabled).toBe(true);
    expect(screen.queryByRole('heading', { name: 'Accounts' })).toBeNull();
    expect(button('Archive source').disabled).toBe(false);
    expect(calls.filter((c) => c.method === 'POST' || c.path.endsWith('/accounts'))).toEqual([]);
  });

  it('unavailable archived source: archived and not available, with the reason in its settings', async () => {
    const { calls } = openPage({ types: () => json([]), sources: [{ ...source, url: null, archivedAt: '2026-11-24T11:00:00Z', typeAvailable: false }] });
    expect(await statusOf('Plex')).toMatch(/^Archived since .+ \(Not available\)$/);

    fireEvent.click(button('Manage Plex'));

    expect(await screen.findByText(reason)).toBeDefined();
    expect(calls.filter((c) => c.method === 'POST')).toEqual([]);
  });

  it('switched off while another page was open: opening the page again asks the server, not the cache', async () => {
    const server: Server = { types: () => json(sourceTypes), sources: [source] };
    openPage(server);
    expect(await screen.findByRole('button', { name: 'Add source' })).toBeDefined();
    expect(await statusOf('Plex')).toBe('Active');
    fireEvent.click(button('Toggle page'));

    server.types = () => json([]);
    server.sources = [{ ...source, typeAvailable: false }];
    fireEvent.click(button('Toggle page'));

    expect(await screen.findByText(addHint)).toBeDefined();
    await waitFor(async () => { expect(await statusOf('Plex')).toBe('Not available'); });
  });

  it('switched off while the page is open: the form to add closes, status and controls follow', async () => {
    const server: Server = { types: () => json(sourceTypes), sources: [source] };
    const { calls, send } = openPage(server);
    fireEvent.click(await screen.findByRole('button', { name: 'Manage Plex' }));
    expect(await screen.findByText(reachable)).toBeDefined();
    fireEvent.click(await screen.findByRole('button', { name: 'Add source' }));
    expect(screen.getByRole('form', { name: 'Add import source' })).toBeDefined();

    server.types = () => json([]);
    server.sources = [{ ...source, typeAvailable: false }];
    send('addons-changed', { addonId: 'snugshelf.plex', enabled: false });

    expect(await screen.findByText(addHint)).toBeDefined();
    expect(screen.queryByRole('form', { name: 'Add import source' })).toBeNull();
    await waitFor(async () => { expect(await statusOf('Plex')).toBe('Not available'); });
    expect(screen.queryByText(reachable)).toBeNull();
    expect(screen.getByText(reason)).toBeDefined();
    expect(button('Test again').disabled).toBe(true);
    expect(button('Start dry run').disabled).toBe(true);
    expect(calls.filter((c) => c.path.endsWith('/test'))).toHaveLength(1);
  });
});
