import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import { AdminImportPage } from '../pages/import';
import { AccountMapping } from './Accounts';
import type { ImportAccountView, ImportRunView, ImportSourceView } from './model';
import { RunReport } from './Report';
import { ImportRuns } from './Runs';
import { SourceCreateForm, SourceSettings } from './SourceForms';
import { report, run, source } from './testData';
import { json, problem, route, setup } from './testHarness';

const testView = {
  sourceInstanceKey: 'abc',
  version: '1.42',
  platform: 'posix',
  instanceMatches: true,
  libraries: [
    { key: '1', name: 'Filme', kind: 'movie', mappedLibraryId: 'lib-1' },
    { key: '2', name: 'Serien', kind: 'show', mappedLibraryId: null },
  ],
};

/** Visible text and drawn path of an icon button (D153): no text, the listed symbol. */
const look = (button: HTMLElement) => [button.textContent, button.querySelector('path')?.getAttribute('d')];

describe('Import-Seite', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });
  afterEach(cleanup);

  it('legt eine Quelle in Schritt 1 an (Typ, Name, URL, Token)', async () => {
    const done = vi.fn<(created: ImportSourceView | null) => void>();
    const { calls } = setup((request) => (route(request, 'POST', '/api/v1/import/sources') ? json(source, 201) : undefined), <SourceCreateForm types={['plex']} onDone={done} />);
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: ' Plex ' } });
    fireEvent.change(screen.getByLabelText('Server URL'), { target: { value: 'http://plex:32400' } });
    fireEvent.change(screen.getByLabelText('Token'), { target: { value: 't0k' } });
    fireEvent.click(screen.getByRole('button', { name: 'Test and add' }));
    await waitFor(() => { expect(done).toHaveBeenCalledWith(source); });
    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ type: 'plex', name: 'Plex', url: 'http://plex:32400', token: 't0k', parallelMode: false });
  });

  it('zeigt einen Fehler beim Anlegen über ErrorText', async () => {
    setup((request) => (route(request, 'POST', '/api/v1/import/sources') ? problem('import.source_unreachable', 400) : undefined), <SourceCreateForm types={['plex']} onDone={vi.fn()} />);
    fireEvent.change(screen.getByLabelText('Name'), { target: { value: 'Plex' } });
    fireEvent.change(screen.getByLabelText('Server URL'), { target: { value: 'http://plex:32400' } });
    fireEvent.click(screen.getByRole('button', { name: 'Test and add' }));
    expect((await screen.findByRole('alert')).textContent).toBe('The source is not reachable. Check the address.');
  });

  it('Schritt 2: testet, ordnet Bibliotheken zu und speichert nur Änderungen', async () => {
    const saved = vi.fn<(s: ImportSourceView) => void>();
    const { calls } = setup((request, body) => {
      if (route(request, 'POST', '/api/v1/import/sources/src-1/test')) return json(testView);
      if (route(request, 'PUT', '/api/v1/import/sources/src-1')) return json({ ...source, libraries: (body as { libraries: unknown }).libraries });
      return undefined;
    }, <SourceSettings source={source} onSaved={saved} />);
    expect(await screen.findByText('Source reachable (version 1.42, paths Linux/Unix).')).toBeDefined();
    const shows = await screen.findByLabelText('Serien (Shows)');
    await waitFor(() => { expect(within(shows).queryByRole('option', { name: 'Shows' })).not.toBeNull(); });
    fireEvent.change(shows, { target: { value: 'lib-2' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => { expect(saved).toHaveBeenCalled(); });
    expect(calls.find((c) => c.method === 'PUT')?.body).toEqual({
      clearSchedule: false,
      acceptNewInstance: false,
      libraries: [
        { sourceLibraryKey: '1', libraryId: 'lib-1' },
        { sourceLibraryKey: '2', libraryId: 'lib-2' },
      ],
    });
  });

  it('offers no clips library and no library of an addon type as mapping target', async () => {
    setup((request) => {
      if (route(request, 'POST', '/api/v1/import/sources/src-1/test')) return json(testView);
      if (route(request, 'GET', '/api/v1/libraries')) {
        return json([
          { id: 'lib-1', name: 'Movies', type: 'movies', deletingAt: null },
          { id: 'lib-c', name: 'Filler', type: 'clips', deletingAt: null },
          { id: 'lib-b', name: 'Books', type: 'books', deletingAt: null },
        ]);
      }
      return undefined;
    }, <SourceSettings source={source} onSaved={vi.fn()} />);
    const shows = await screen.findByLabelText('Serien (Shows)');
    await waitFor(() => { expect(within(shows).queryByRole('option', { name: 'Movies' })).not.toBeNull(); });
    expect(within(shows).getAllByRole('option').map((o) => o.textContent)).toEqual(['Do not import', 'Movies']);
  });

  it('zeigt import.schedule_invalid am Feld Zeitplan', async () => {
    setup((request) => {
      if (route(request, 'POST', '/api/v1/import/sources/src-1/test')) return json(testView);
      if (route(request, 'PUT', '/api/v1/import/sources/src-1')) return problem('import.schedule_invalid', 400);
      return undefined;
    }, <SourceSettings source={source} onSaved={vi.fn()} />);
    const schedule = screen.getByLabelText('Schedule (cron)');
    fireEvent.change(schedule, { target: { value: 'jeden Tag' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    await waitFor(() => { expect(schedule.getAttribute('aria-invalid')).toBe('true'); });
    const describedBy = schedule.getAttribute('aria-describedby') ?? '';
    expect(document.getElementById(describedBy)?.textContent).toBe('The schedule is not a valid cron expression with five fields.');
  });

  it('fragt bei import.source_instance_mismatch nach und schickt dann acceptNewInstance', async () => {
    let attempts = 0;
    const { calls } = setup((request) => {
      if (route(request, 'POST', '/api/v1/import/sources/src-1/test')) return json({ ...testView, instanceMatches: false });
      if (route(request, 'PUT', '/api/v1/import/sources/src-1')) {
        attempts += 1;
        return attempts === 1 ? problem('import.source_instance_mismatch', 409) : json(source);
      }
      return undefined;
    }, <SourceSettings source={source} onSaved={vi.fn()} />);
    expect(await screen.findByText('A different server answers at this address.')).toBeDefined();
    fireEvent.change(screen.getByLabelText('Server URL'), { target: { value: 'http://neu:32400' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Confirm the new server' }));
    await waitFor(() => { expect(attempts).toBe(2); });
    const puts = calls.filter((c) => c.method === 'PUT').map((c) => c.body as { acceptNewInstance: boolean; url: string });
    expect(puts.map((p) => p.acceptNewInstance)).toEqual([false, true]);
    expect(puts[1]?.url).toBe('http://neu:32400');
  });

  it('archivierte Quelle zeigt nur Pfad-Mapping und Zuordnung, ohne Test', async () => {
    const archived = { ...source, url: null, archivedAt: '2026-11-24T11:00:00Z' };
    const { calls } = setup(() => undefined, <SourceSettings source={archived} onSaved={vi.fn()} />);
    expect(screen.getByText('This source is archived. Only path mappings and library mappings can be changed.')).toBeDefined();
    expect(screen.queryByLabelText('Server URL')).toBeNull();
    expect(screen.queryByLabelText('Schedule (cron)')).toBeNull();
    expect(screen.getByLabelText('Source library 1')).toBeDefined();
    expect(screen.getByLabelText('Source path 1')).toBeDefined();
    expect(look(screen.getByRole('button', { name: 'Remove mapping 1' }))).toEqual(['', iconPaths.cross]);
    await waitFor(() => { expect(calls.some((c) => c.path === '/api/v1/libraries')).toBe(true); });
    expect(calls.some((c) => c.path.endsWith('/test'))).toBe(false);
  });

  it('Accounts: Vorschlag vorbelegt, Zugang sichtbar, Speichern schickt die Zuordnung', async () => {
    const accounts: ImportAccountView[] = [
      { sourceAccountKey: 'acc-1', name: 'Anna', access: 'full', mapped: false, userId: null, suggestedUserId: 'u1' },
      { sourceAccountKey: 'acc-2', name: 'Kind', access: 'historyOnly', mapped: true, userId: null, suggestedUserId: null },
      { sourceAccountKey: 'acc-3', name: 'Gast', access: 'unavailable', mapped: false, userId: null, suggestedUserId: null },
    ];
    const { calls } = setup((request) => {
      if (route(request, 'GET', '/api/v1/import/sources/src-1/accounts')) return json(accounts);
      if (route(request, 'PUT', '/api/v1/import/sources/src-1/accounts')) return json(accounts);
      return undefined;
    }, <AccountMapping source={source} />);
    const anna = await screen.findByLabelText<HTMLSelectElement>('User for Anna');
    await waitFor(() => { expect(anna.value).toBe('u1'); });
    expect(screen.getByText('Suggestion: anna')).toBeDefined();
    expect(screen.getByLabelText<HTMLSelectElement>('User for Kind').value).toBe('skip');
    expect(screen.getByText('read gap: only the history can be read, you confirm it at the run')).toBeDefined();
    expect(screen.getByText('not readable today, the next run tries again')).toBeDefined();
    fireEvent.change(screen.getByLabelText('User for Gast'), { target: { value: 'u2' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save mapping' }));
    expect(await screen.findByText('Mapping saved.')).toBeDefined();
    expect(calls.find((c) => c.method === 'PUT')?.body).toEqual({
      accounts: [
        { sourceAccountKey: 'acc-1', userId: 'u1' },
        { sourceAccountKey: 'acc-2', userId: null },
        { sourceAccountKey: 'acc-3', userId: 'u2' },
      ],
    });
  });

  it('Bericht: Tabellen, Quote, Hinweise und unmatchedItems mit Grund', async () => {
    const full: ImportRunView = run('r1', {
      report: {
        ...report,
        users: [{ sourceAccountKey: 'acc-1', userId: 'u1', imported: 12, unchanged: 3, unmatched: 1, conflicts: 0, plays: 40, parkedPlays: 2 }],
        libraries: [{ sourceLibraryKey: '1', libraryId: 'lib-1', items: 200, unmatched: 5, conflicts: 1, unmatchedRatio: 0.03, sourceLibraryName: 'Filme' }],
        accountNames: { 'acc-1': 'Anna (Plex)', 'acc-3': 'Gast' },
        sourceResetSuspected: true,
        playsWithoutSourceItem: 2,
        accountsWithReadGaps: ['acc-2', 'acc-3'],
        accountsUnavailable: ['acc-3'],
        unmatchedItems: [
          { sourceItemKey: '1:a', sourceLibraryKey: '1', kind: 'movie', title: 'Alpha', year: 2001, status: 'unmatched', candidates: [], reason: 'noMatch' },
          { sourceItemKey: '1:b', sourceLibraryKey: '1', kind: 'movie', title: 'Beta', year: 2002, status: 'conflict', candidates: ['i1', 'i2'], reason: 'multiple' },
          { sourceItemKey: '1:c', sourceLibraryKey: '1', kind: 'episode', title: null, year: null, status: 'unmatched', candidates: [], reason: 'orderingMismatch' },
          { sourceItemKey: '1:d', sourceLibraryKey: '1', kind: 'movie', title: 'Delta', year: null, status: 'unmatched', candidates: [], reason: 'somethingNew' },
        ],
        unmatchedItemsTruncated: true,
      },
    });
    const accounts: ImportAccountView[] = [{ sourceAccountKey: 'acc-2', name: 'Kind', access: 'historyOnly', mapped: true, userId: null, suggestedUserId: null }];
    setup((request) => (route(request, 'GET', '/api/v1/import/runs/r1') ? json(full) : undefined), <RunReport runId="r1" latestExecutedId="r1" accounts={accounts} />);
    expect(await screen.findByText('Source reset? Known history entries came back with a different time.')).toBeDefined();
    expect(screen.getByText('2 plays have no source item (e.g. deleted in the source) and were skipped.')).toBeDefined();
    const users = screen.getByRole('table', { name: 'Per user' });
    await waitFor(() => { expect(within(users).getByRole('rowheader').textContent).toBe('anna'); });
    expect(within(users).getAllByRole('cell').map((c) => c.textContent)).toEqual(['Anna (Plex)', '12', '3', '1', '0', '40', '2']);
    const libs = screen.getByRole('table', { name: 'Per library' });
    expect(within(libs).getByRole('rowheader').textContent).toBe('Filme');
    expect(within(libs).getByText(/3\.0\s?%/)).toBeDefined();
    expect(within(libs).getByText(/above 2 %/)).toBeDefined();
    expect(screen.getByText('Kind – read gap: only the history can be read, you confirm it at the run')).toBeDefined();
    // Name aus dem Bericht, obwohl die Quelle den Account heute nicht meldet (D100).
    expect(screen.getByText('Gast – not readable today, the next run tries again')).toBeDefined();
    // Vorübergehend nicht lesbar: kein Bestätigen (D19).
    expect(screen.queryByRole('button', { name: 'Confirm read gaps' })).toBeNull();
    const unmatched = screen.getByRole('table', { name: 'Unmatched items' });
    const rows = within(unmatched).getAllByRole('row').slice(1).map((r) => within(r).getAllByRole('cell').map((c) => c.textContent));
    expect(rows.map((r) => r[2])).toEqual(['Filme', 'Filme', 'Filme', 'Filme']);
    expect(rows.map((r) => r[4])).toEqual(['No match', 'Several candidates', 'Episode ordering does not match', 'somethingNew']);
    expect(rows[1]?.[5]).toBe('2');
    expect(within(unmatched).getByRole('rowheader', { name: '1:c' })).toBeDefined();
    expect(screen.getByText('Only the first 4 items are shown. The CSV contains all of them.')).toBeDefined();
    expect(screen.getByText('Match them by hand under “Source items” below.')).toBeDefined();
  });

  it('Bericht: Bestätigen der Lese-Lücken nur am jüngsten ausgeführten Lauf, CSV über den Client', async () => {
    const createUrl = vi.fn(() => 'blob:csv');
    const revokeUrl = vi.fn();
    Object.assign(URL, { createObjectURL: createUrl, revokeObjectURL: revokeUrl });
    const click = vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(() => undefined);
    const { calls } = setup((request) => {
      const url = new URL(request.url);
      if (route(request, 'GET', '/api/v1/import/runs/r1') && url.searchParams.get('format') === 'csv') {
        return new Response('a;b\n', { status: 200, headers: { 'Content-Type': 'text/csv' } });
      }
      if (route(request, 'GET', '/api/v1/import/runs/r1')) return json(run('r1', { report }));
      if (route(request, 'POST', '/api/v1/import/runs/r1/confirm-baseline')) return json([{ libraryId: 'lib-1', historyBaselineAt: '2026-11-24T12:00:00Z' }]);
      return undefined;
    }, <RunReport runId="r1" latestExecutedId="r1" accounts={[]} />);
    fireEvent.click(await screen.findByRole('button', { name: 'Confirm read gaps' }));
    fireEvent.click(screen.getByRole('button', { name: 'Yes, the history is complete' }));
    expect(await screen.findByText(/^Confirmed: Movies/)).toBeDefined();
    expect(look(screen.getByRole('button', { name: 'Download CSV' }))).toEqual(['', iconPaths.download]);
    fireEvent.click(screen.getByRole('button', { name: 'Download CSV' }));
    await waitFor(() => { expect(click).toHaveBeenCalled(); });
    expect(calls.some((c) => c.search === '?format=csv')).toBe(true);
    expect(revokeUrl).toHaveBeenCalledWith('blob:csv');
    click.mockRestore();
  });

  it('Bericht eines älteren Laufs bietet kein Bestätigen', async () => {
    setup((request) => (route(request, 'GET', '/api/v1/import/runs/r1') ? json(run('r1', { report })) : undefined), <RunReport runId="r1" latestExecutedId="r2" accounts={[]} />);
    expect(await screen.findByText('No mapped user was read.')).toBeDefined();
    expect(screen.queryByRole('button', { name: 'Confirm read gaps' })).toBeNull();
  });

  it('Bericht: Merkregal-Schritt mit Zahlen, privaten Accounts, übersprungenen Einträgen und Abbruchcode', async () => {
    const withWatchlist = run('r1', {
      report: {
        ...report,
        accountsWithReadGaps: [],
        accountNames: { 'acc-1': 'Anna (Plex)', 'acc-2': 'Bert (Plex)' },
        watchlist: {
          onShelf: 4,
          wishes: 2,
          unchanged: 7,
          privateAccounts: ['acc-2', 'acc-9'],
          skipped: [
            { sourceAccountKey: 'acc-1', title: 'Ohne ID', year: 1999, kind: 'movie' },
            { sourceAccountKey: 'acc-1', title: 'Serie ohne ID', year: null, kind: 'show' },
          ],
          skippedCount: 1203,
          error: 'plex.rate_limited',
        },
      },
    });
    const accounts: ImportAccountView[] = [{ sourceAccountKey: 'acc-9', name: 'Gast heute', access: 'full', mapped: true, userId: 'u9', suggestedUserId: null }];
    setup((request) => (route(request, 'GET', '/api/v1/import/runs/r1') ? json(withWatchlist) : undefined), <RunReport runId="r1" latestExecutedId="r1" accounts={accounts} />);

    const counts = await screen.findByRole('table', { name: 'To-watch shelves' });
    expect(within(counts).getAllByRole('columnheader').map((c) => c.textContent)).toEqual(['Put on the to-watch shelf', 'Kept as a wish', 'Already there', 'Skipped (no TMDB ID)']);
    expect(within(counts).getAllByRole('cell').map((c) => c.textContent)).toEqual(['4', '2', '7', '1,203']);
    expect(screen.getByRole('alert').textContent).toBe('The to-watch shelf step stopped early: Plex refuses further requests for now. Try again in a few minutes.');
    expect(screen.getByText('Accounts whose to-watch shelf the source keeps private:')).toBeDefined();
    // Name from the report first, then today's account list (D100).
    expect(screen.getByText('Bert (Plex)')).toBeDefined();
    expect(screen.getByText('Gast heute')).toBeDefined();
    expect(screen.getByText('Only the first 2 of 1,203 skipped entries are shown.')).toBeDefined();
    const skipped = screen.getByRole('table', { name: 'Skipped to-watch shelf entries' });
    const rows = within(skipped).getAllByRole('row').slice(1).map((r) => [within(r).getByRole('rowheader').textContent, ...within(r).getAllByRole('cell').map((c) => c.textContent)]);
    expect(rows).toEqual([
      ['Ohne ID', '1999', 'Movies', 'Anna (Plex)'],
      ['Serie ohne ID', '–', 'Shows', 'Anna (Plex)'],
    ]);
  });

  it('Bericht: ohne Merkregal-Schritt kein Abschnitt, ein unbekannter Abbruchcode erscheint als Code', async () => {
    const watchlist = { onShelf: 0, wishes: 0, unchanged: 0, privateAccounts: [], skipped: [], skippedCount: 0, error: 'plex.something_new' };
    setup((request) => {
      if (route(request, 'GET', '/api/v1/import/runs/r1')) return json(run('r1', { report: { ...report, watchlist: null } }));
      if (route(request, 'GET', '/api/v1/import/runs/r2')) return json(run('r2', { report: { ...report, watchlist } }));
      return undefined;
    }, <><RunReport runId="r1" latestExecutedId="r2" accounts={[]} /><RunReport runId="r2" latestExecutedId="r2" accounts={[]} /></>);

    expect(await screen.findByText('The to-watch shelf step stopped early: plex.something_new')).toBeDefined();
    expect(screen.getAllByRole('table', { name: 'To-watch shelves' })).toHaveLength(1);
    expect(screen.queryByText('Accounts whose to-watch shelf the source keeps private:')).toBeNull();
    expect(screen.queryByRole('table', { name: 'Skipped to-watch shelf entries' })).toBeNull();
  });

  it('Läufe: DryRun ist Standard, Fortschritt aus import-progress, Bericht erst beim Öffnen', async () => {
    const runs = [run('r1', { status: 'running', jobId: 'job-r1', finishedAt: null }), run('r0', { dryRun: true })];
    const { calls, send } = setup((request) => {
      if (route(request, 'GET', '/api/v1/import/runs')) return json(runs);
      if (route(request, 'POST', '/api/v1/import/runs')) return json({ jobId: 'job-new' }, 202);
      if (route(request, 'GET', '/api/v1/import/sources/src-1/accounts')) return json([]);
      if (route(request, 'GET', '/api/v1/import/runs/r0')) return json(run('r0', { dryRun: true, report }));
      return undefined;
    }, <ImportRuns source={source} />);
    expect(await screen.findByRole('table', { name: 'Runs' })).toBeDefined();
    expect(calls.find((c) => c.path === '/api/v1/import/runs')?.search).toBe('?importSourceId=src-1');
    // Kein Abbrechen (D94).
    expect(screen.queryByRole('button', { name: /cancel|abort/i })).toBeNull();

    send('import-progress', { jobId: 'job-r1', runId: 'r1', importSourceId: 'src-1', phase: 'write', progress: 0.25, counters: { 'import.imported': 7 } });
    send('import-progress', { jobId: 'job-x', runId: 'rx', importSourceId: 'other', phase: 'match', progress: 0.9, counters: {} });
    expect(screen.getByRole('progressbar', { name: 'Import progress' }).getAttribute('value')).toBe('25');
    expect(screen.getByText('Imported: 7')).toBeDefined();
    expect(screen.getAllByRole('progressbar')).toHaveLength(1);

    expect(screen.getByLabelText<HTMLInputElement>('Dry run (report only, writes nothing)').checked).toBe(true);
    fireEvent.click(screen.getByRole('button', { name: 'Start dry run' }));
    expect(await screen.findByText('Dry run started.')).toBeDefined();
    expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ importSourceId: 'src-1', dryRun: true, watchlist: true });

    expect(calls.some((c) => c.path === '/api/v1/import/runs/r0')).toBe(false);
    const row = screen.getAllByRole('row').find((r) => within(r).queryByText('Dry run') !== null);
    fireEvent.click(within(row as HTMLElement).getByRole('button', { name: /Open report/ }));
    expect(await screen.findByRole('heading', { name: 'Report' })).toBeDefined();
    await waitFor(() => { expect(calls.some((c) => c.path === '/api/v1/import/runs/r0')).toBe(true); });
  });

  it('Seite: Liste der Quellen, Archivieren mit Bestätigung im UI', async () => {
    const { calls } = setup((request) => {
      if (route(request, 'GET', '/api/v1/import/sources')) return json([source]);
      if (route(request, 'DELETE', '/api/v1/import/sources/src-1')) return json(undefined, 204);
      return undefined;
    }, <AdminImportPage />);
    fireEvent.click(await screen.findByRole('button', { name: 'Manage Plex' }));
    fireEvent.click(await screen.findByRole('button', { name: 'Archive source' }));
    expect(calls.some((c) => c.method === 'DELETE')).toBe(false);
    fireEvent.click(screen.getByRole('button', { name: 'Archive Plex now' }));
    await waitFor(() => { expect(calls.find((c) => c.method === 'DELETE')?.search).toBe(''); });
  });

  it('Seite: archivierte Quelle mit purge (Bestätigungstext) und Reaktivieren mit Token nach import.token_required', async () => {
    const archived = { ...source, url: null, archivedAt: '2026-11-24T11:00:00Z' };
    let reactivations = 0;
    const { calls } = setup((request) => {
      if (route(request, 'GET', '/api/v1/import/sources')) return json([archived]);
      if (route(request, 'DELETE', '/api/v1/import/sources/src-1')) return json({ jobId: 'job-purge' }, 202);
      if (route(request, 'GET', '/api/v1/jobs/job-purge')) return json({ id: 'job-purge', kind: 'import-purge', state: 'queued', targetType: null, targetId: null, progress: null, createdAt: '', startedAt: null, finishedAt: null, error: null, result: null });
      if (route(request, 'POST', '/api/v1/import/sources/src-1/reactivate')) {
        reactivations += 1;
        return reactivations === 1 ? problem('import.token_required', 400) : json(source);
      }
      return undefined;
    }, <AdminImportPage />);
    fireEvent.click(await screen.findByRole('button', { name: 'Manage Plex' }));
    expect(screen.queryByRole('heading', { name: 'Accounts' })).toBeNull();

    fireEvent.click(screen.getByRole('button', { name: 'Delete import data permanently' }));
    expect(screen.getByText(/no longer take part in any re-match/)).toBeDefined();
    fireEvent.click(screen.getByRole('button', { name: 'Delete import data of Plex' }));
    expect(await screen.findByText(/Deleting import data of Plex/)).toBeDefined();
    expect(calls.find((c) => c.method === 'DELETE')?.search).toBe('?purge=true');

    const form = screen.getByRole('form', { name: 'Reactivate Plex' });
    expect(within(form).queryByLabelText('Token')).toBeNull();
    fireEvent.change(within(form).getByLabelText('Server URL'), { target: { value: 'http://plex2:32400' } });
    fireEvent.click(within(form).getByRole('button', { name: 'Reactivate' }));
    const token = await within(form).findByLabelText('Token');
    expect(within(form).getByRole('alert').textContent).toBe('This source needs a token.');
    fireEvent.change(token, { target: { value: 'neu' } });
    fireEvent.click(within(form).getByRole('button', { name: 'Reactivate' }));
    await waitFor(() => { expect(reactivations).toBe(2); });
    expect(calls.filter((c) => c.path.endsWith('/reactivate')).map((c) => c.body)).toEqual([
      { url: 'http://plex2:32400', token: null, acceptNewInstance: false },
      { url: 'http://plex2:32400', token: 'neu', acceptNewInstance: false },
    ]);
  });
});
