import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import { SourceItems } from './SourceItems';
import { source } from './testData';
import { json, problem, route, setup, sourceItem } from './testHarness';

const job = (id: string) => ({
  id, kind: 'import-rematch', state: 'queued', targetType: null, targetId: null, progress: null, createdAt: '', startedAt: null, finishedAt: null, error: null, result: null,
});
const item = (id: string, title: string, year: number) => ({ id, libraryId: 'lib-1', kind: 'movie', title, year });
const card = (id: string, title: string, kind: string, libraryId: string) =>
  ({ id, libraryId, kind, title, year: 1999, indexNumber: null, parentIndexNumber: null, showId: null, showTitle: null, poster: null, userState: {} });

const first = {
  items: [
    sourceItem('s1', { suggestions: ['i1'] }),
    sourceItem('s2', { title: 'Beta', status: 'matched', matchedBy: 'manual', itemId: 'i2', sourceChanged: true }),
  ],
  next: 's2',
};
const second = { items: [sourceItem('s3', { title: 'Gamma', suggestions: ['i1', 'i2'] })], next: null };

function api(extra: (request: Request, body: unknown) => Response | undefined = () => undefined) {
  return (request: Request, body: unknown) => {
    const url = new URL(request.url);
    if (route(request, 'GET', '/api/v1/import/sources/src-1/items')) return json(url.searchParams.get('cursor') === 's2' ? second : first);
    if (route(request, 'GET', '/api/v1/items/i1')) return json(item('i1', 'Omega', 1999));
    if (route(request, 'GET', '/api/v1/items/i2')) return json(item('i2', 'Beta', 2001));
    if (request.method === 'GET' && url.pathname.startsWith('/api/v1/jobs/')) return json(job(url.pathname.split('/').pop() ?? ''));
    return extra(request, body);
  };
}

/** Visible text and drawn path of an icon button (D153): no text, the listed symbol. */
const look = (button: HTMLElement) => [button.textContent, button.querySelector('path')?.getAttribute('d')];

describe('Quell-Items und manuelle Zuordnung', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });
  afterEach(cleanup);

  it('lädt mit Filter in PascalCase, zeigt Treffer, „Quelle geändert“ und lädt per Cursor weiter', async () => {
    const { calls } = setup(api(), <SourceItems source={source} />);
    const table = await screen.findByRole('table', { name: 'Source items' });
    expect(calls.find((c) => c.path.endsWith('/items'))?.search).toBe('?limit=100&status=Unmatched');
    expect(within(table).getByRole('rowheader', { name: 'Omega (1999)' })).toBeDefined();
    expect(within(table).getByText('Manual match, source changed since.')).toBeDefined();
    expect(await within(table).findByText('Item: Beta (2001)')).toBeDefined();
    fireEvent.click(screen.getByRole('button', { name: 'Load more' }));
    expect(await within(table).findByRole('rowheader', { name: 'Gamma (1999)' })).toBeDefined();
    expect(screen.queryByRole('button', { name: 'Load more' })).toBeNull();

    fireEvent.change(screen.getByLabelText('Matched by'), { target: { value: 'manual' } });
    await waitFor(() => { expect(calls.some((c) => c.search === '?limit=100&status=Unmatched&matchedBy=Manual')).toBe(true); });
  });

  it('bestätigt einen Vorschlag, zeigt Job und Fortschritt ohne Lauf', async () => {
    const { calls, send } = setup(
      api((request) => (route(request, 'PUT', '/api/v1/import/sources/src-1/items/s1/match') ? json({ jobId: 'j1' }, 202) : undefined)),
      <SourceItems source={source} />,
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Match Omega (1999)' }));
    const panel = screen.getByRole('region', { name: 'Match Omega (1999)' });
    expect(look(within(panel).getByRole('button', { name: 'Close' }))).toEqual(['', iconPaths.cross]);
    fireEvent.click(await within(panel).findByRole('button', { name: 'Confirm Omega (1999)' }));
    expect(await screen.findByText('Re-match started.')).toBeDefined();
    expect(calls.find((c) => c.method === 'PUT')?.body).toEqual({ itemId: 'i1' });
    send('import-progress', { jobId: 'j1', runId: null, importSourceId: 'src-1', phase: 'write', progress: 0.5, counters: { 'import.assignments-applied': 1 } });
    expect(screen.getByRole('progressbar', { name: 'Import progress' }).getAttribute('value')).toBe('50');
    expect(screen.getByText('Assignments applied: 1')).toBeDefined();
  });

  it('sucht ein Item gleicher Art, ordnet zu, markiert ohne Treffer und löst eine manuelle Zuordnung', async () => {
    const { calls } = setup(
      api((request) => {
        if (route(request, 'GET', '/api/v1/search')) {
          return json({ items: [card('i7', 'Omega', 'movie', 'lib-1'), card('i8', 'Omega', 'show', 'lib-1'), card('i9', 'Omega', 'movie', 'lib-2')] });
        }
        if (request.method === 'PUT') return json({ jobId: 'j2' }, 202);
        if (route(request, 'DELETE', '/api/v1/import/sources/src-1/items/s2/match')) return json({ jobId: 'j3' }, 202);
        return undefined;
      }),
      <SourceItems source={source} />,
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Match Omega (1999)' }));
    let panel = screen.getByRole('region', { name: 'Match Omega (1999)' });
    expect(within(panel).getByLabelText<HTMLInputElement>('Search title').value).toBe('Omega');
    fireEvent.click(within(panel).getByRole('button', { name: 'Search' }));
    const results = await within(panel).findByRole('list', { name: 'Search results' });
    expect(within(results).getAllByRole('listitem')).toHaveLength(1);
    fireEvent.click(within(results).getByRole('button', { name: 'Assign Omega (1999)' }));
    await waitFor(() => { expect(calls.find((c) => c.method === 'PUT')?.body).toEqual({ itemId: 'i7' }); });
    expect(calls.find((c) => c.path === '/api/v1/search')?.search).toBe('?q=Omega&limit=50');

    fireEvent.click(screen.getByRole('button', { name: 'Match Omega (1999)' }));
    fireEvent.click(screen.getByRole('button', { name: 'No match (deliberately)' }));
    await waitFor(() => { expect(calls.filter((c) => c.method === 'PUT').map((c) => c.body)).toEqual([{ itemId: 'i7' }, { itemId: null }]); });

    fireEvent.click(screen.getByRole('button', { name: 'Match Beta (1999)' }));
    panel = screen.getByRole('region', { name: 'Match Beta (1999)' });
    expect(within(panel).queryByRole('button', { name: 'No match (deliberately)' })).not.toBeNull();
    fireEvent.click(within(panel).getByRole('button', { name: 'Release manual match' }));
    await waitFor(() => { expect(calls.some((c) => c.method === 'DELETE')).toBe(true); });
  });

  it('Sammel-Route: eindeutige Vorschläge der Auswahl, Fehler je Eintrag aus errors', async () => {
    let posts = 0;
    const { calls } = setup(
      api((request) => {
        if (!route(request, 'POST', '/api/v1/import/sources/src-1/items/match')) return undefined;
        posts += 1;
        return posts === 1
          ? json({ status: 400, code: 'import.batch_invalid', errors: [{ sourceItemId: 's1', code: 'import.item_not_eligible' }] }, 400)
          : json({ jobId: 'j4' }, 202);
      }),
      <SourceItems source={source} />,
    );
    fireEvent.click(await screen.findByRole('checkbox', { name: 'Select all loaded' }));
    expect(screen.getByText('2 selected')).toBeDefined();
    fireEvent.click(screen.getByRole('button', { name: 'Confirm single suggestions of the selection' }));
    expect((await screen.findByRole('alert')).textContent).toBe('At least one assignment is invalid, none was applied.');
    expect(screen.getByText('The item is not in a mapped library or has been removed.')).toBeDefined();
    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ items: [{ sourceItemId: 's1', itemId: 'i1' }] });

    fireEvent.click(screen.getByRole('button', { name: 'Mark selection as no match' }));
    expect(await screen.findByText('Re-match started.')).toBeDefined();
    expect(calls.filter((c) => c.method === 'POST')[1]?.body).toEqual({ items: [{ sourceItemId: 's1', itemId: null }, { sourceItemId: 's2', itemId: null }] });
    expect(screen.getByText('0 selected')).toBeDefined();
  });

  it('zeigt Fehler der Liste über ErrorText', async () => {
    setup((request) => (route(request, 'GET', '/api/v1/import/sources/src-1/items') ? problem('import.source_not_found', 404) : undefined), <SourceItems source={source} />);
    expect((await screen.findByRole('alert')).textContent).toBe('This import source does not exist.');
  });
});
