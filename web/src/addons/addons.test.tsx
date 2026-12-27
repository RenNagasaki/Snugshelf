import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../i18n';
import { AdminAddonsPage } from '../pages/addons';
import { json, problem, renderWith, writes, type Call, type Handler } from '../requests/testHarness';
import { iconPaths } from '../ui/icons';
import { addonList, addonView } from './testAddons';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const list = '/api/v1/addons';
const lists = (calls: readonly Call[]) => calls.filter((c) => c.method === 'GET' && c.path === list).length;
const cardOf = async (name: string) => screen.findByRole('article', { name });
const dialogOf = async (name: string) => screen.findByRole('dialog', { name });

function render(listView: ReturnType<typeof addonList>, handler?: Handler, Page = AdminAddonsPage) {
  return renderWith(() => <Page />, { role: 'admin', routes: { [list]: listView }, ...(handler === undefined ? {} : { handler }) });
}

function job(over: Record<string, unknown>) {
  return {
    id: 'j1', kind: 'addon-delete-data', state: 'queued', targetType: 'addon', targetId: null, progress: null,
    createdAt: '2026-12-24T10:00:00Z', startedAt: null, finishedAt: null, error: null, result: null, ...over,
  };
}

describe('addon list', () => {
  it('shows facts, contributions, reason, pending version and update of each addon', async () => {
    const failed = addonView({
      id: 'org.example.feeds',
      names: { en: 'Feeds' },
      status: 'failed',
      reason: 'The files changed since the install.',
      trust: 'unsigned',
      keyFingerprint: null,
      publisher: null,
      license: 'GPL-3.0-only',
      source: 'git@example.org:feeds',
      contributes: {},
      contract: null,
    });
    const loaded = addonView({ pendingVersion: '1.5.0', pendingTrust: 'signed', update: { version: '1.6.0', repositoryId: 'r1' } });
    render(addonList([loaded, failed]));

    const books = await cardOf('Books');
    expect(within(books).getByText('Loaded').className).toBe('tag ok');
    expect(within(books).getByText('Signed').className).toBe('tag ok');
    expect(within(books).getByText('org.example.books')).toBeDefined();
    expect(within(books).getByText('1.4.0')).toBeDefined();
    expect(within(books).getByText('Example Publisher')).toBeDefined();
    expect(within(books).getByText('MIT')).toBeDefined();
    expect(within(books).getByRole('link', { name: 'https://example.org/books' }).getAttribute('href')).toBe('https://example.org/books');
    expect(within(books).getByText('Signed by key ab12cd34')).toBeDefined();
    expect(within(books).getByText('>=1.4 <2')).toBeDefined();
    const contributions = within(books).getByLabelText('Contributions');
    expect(within(contributions).getAllByRole('term').map((t) => t.textContent)).toEqual(['Library types', 'Metadata providers']);
    expect(within(contributions).getAllByRole('definition').map((d) => d.textContent)).toEqual(['books', 'bookdb']);
    expect(within(books).getByText('Version 1.5.0 (Signed) loads at the next start.')).toBeDefined();
    expect(within(books).getByText('Update to version 1.6.0 available.')).toBeDefined();
    expect(within(books).getByRole('button', { name: 'Update to 1.6.0' }).textContent).toBe('Update to 1.6.0');

    const feeds = await cardOf('Feeds');
    expect(within(feeds).getByText('Failed').className).toBe('tag danger');
    expect(within(feeds).getByText('Unsigned', { selector: '.tag' }).className).toBe('tag warn');
    expect(within(feeds).getByText('Reason: The files changed since the install.')).toBeDefined();
    expect(within(feeds).getByText('git@example.org:feeds')).toBeDefined();
    expect(within(feeds).queryByRole('link')).toBeNull();
    expect(within(feeds).getByText('Contributes nothing.')).toBeDefined();
    expect(within(feeds).getAllByText('–')).toHaveLength(2);
  });

  it('labels every status', async () => {
    const statuses = ['loaded', 'failed', 'disabled', 'missing', 'installed', 'awaitingConfirmation'] as const;
    render(addonList(statuses.map((status) => addonView({ id: `org.example.${status}`, names: { en: status }, status }))));
    const labels = await Promise.all(statuses.map(async (status) => within(await cardOf(status)).getAllByText(/./, { selector: '.tag' }).at(0)?.textContent));
    expect(labels).toEqual(['Loaded', 'Failed', 'Disabled', 'Missing', 'Installed', 'Waiting for confirmation']);
  });

  it('shows the empty state', async () => {
    render(addonList([]));
    expect(await screen.findByText('No addons are installed.')).toBeDefined();
  });
});

describe('restart banner', () => {
  it('is absent without a pending restart and asks for the container restart when not allowed', async () => {
    render(addonList([addonView()], { restartPending: false, restartAllowed: true }));
    await cardOf('Books');
    expect(screen.queryByText(/Changes wait/)).toBeNull();
    cleanup();
    render(addonList([addonView({ restartPending: true })], { restartPending: true, restartAllowed: false }));
    expect(await screen.findByText('Changes wait for a restart. Restart the server or its container to apply them.')).toBeDefined();
    expect(screen.queryByRole('button', { name: 'Restart server' })).toBeNull();
    expect(within(await cardOf('Books')).getByText('Restart pending')).toBeDefined();
  });

  it('restarts with the password and shows the refusal of a wrong one', async () => {
    let wrong = true;
    const { calls } = render(addonList([addonView()], { restartPending: true, restartAllowed: true }), (call) => {
      if (call.method !== 'POST' || call.path !== '/api/v1/admin/restart') return undefined;
      if (wrong) {
        wrong = false;
        return problem(403, 'auth.invalid_credentials');
      }
      return json(null, 202);
    });
    expect(await screen.findByText('Changes wait for a restart of the server.')).toBeDefined();
    fireEvent.click(screen.getByRole('button', { name: 'Restart server' }));
    const dialog = await dialogOf('Restart server');
    const submit = within(dialog).getByRole('button', { name: 'Restart now' });
    expect((submit as HTMLButtonElement).disabled).toBe(true);
    fireEvent.change(within(dialog).getByLabelText('Your password'), { target: { value: 'wrong' } });
    fireEvent.click(submit);
    expect(await within(dialog).findByText('User name or password is wrong.')).toBeDefined();
    fireEvent.change(within(dialog).getByLabelText('Your password'), { target: { value: 'secret' } });
    fireEvent.click(submit);
    expect(await screen.findByText('The server is restarting. Reload this page in a moment.')).toBeDefined();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(writes(calls)).toEqual([
      { method: 'POST', path: '/api/v1/admin/restart', body: { password: 'wrong' } },
      { method: 'POST', path: '/api/v1/admin/restart', body: { password: 'secret' } },
    ]);
  });
});

describe('addon actions', () => {
  it('disables and enables an addon and reloads the list', async () => {
    const { calls } = render(addonList([addonView(), addonView({ id: 'org.example.off', names: { en: 'Off' }, status: 'disabled', enabled: false })]), (call) =>
      call.method === 'PUT' ? json(addonView()) : undefined,
    );
    fireEvent.click(within(await cardOf('Books')).getByRole('switch', { name: 'Enabled' }));
    await waitFor(() => {
      expect(lists(calls)).toBe(2);
    });
    fireEvent.click(within(await cardOf('Off')).getByRole('switch', { name: 'Enabled' }));
    await waitFor(() => {
      expect(writes(calls)).toEqual([
        { method: 'PUT', path: '/api/v1/addons/org.example.books/enabled', body: { enabled: false } },
        { method: 'PUT', path: '/api/v1/addons/org.example.off/enabled', body: { enabled: true } },
      ]);
    });
  });

  it('removes after the confirm step and undoes a pending removal', async () => {
    const { calls } = render(
      addonList([addonView(), addonView({ id: 'org.example.gone', names: { en: 'Gone' }, removePending: true, restartPending: true })]),
      (call) => (call.method === 'DELETE' ? json(addonView()) : undefined),
    );
    const books = await cardOf('Books');
    const remove = within(books).getByRole('button', { name: 'Remove Books' });
    expect(remove.querySelector('path')?.getAttribute('d')).toBe(iconPaths.trash);
    fireEvent.click(remove);
    expect(within(books).getByText('The addon is removed at the next start. Its data stays.')).toBeDefined();
    fireEvent.click(within(books).getByRole('button', { name: 'Yes, remove' }));

    const gone = await cardOf('Gone');
    expect(within(gone).getByText('Removal pending')).toBeDefined();
    expect(within(gone).getByText('Removed at the next start. Its data stays until you delete it.')).toBeDefined();
    expect(within(gone).queryByRole('switch')).toBeNull();
    const keep = within(gone).getByRole('button', { name: 'Keep Gone' });
    expect(keep.querySelector('path')?.getAttribute('d')).toBe(iconPaths.restore);
    fireEvent.click(keep);
    await waitFor(() => {
      expect(writes(calls)).toEqual([
        { method: 'DELETE', path: '/api/v1/addons/org.example.books', body: null },
        { method: 'DELETE', path: '/api/v1/addons/org.example.gone/removal', body: null },
      ]);
    });
  });

  it('shows the refusal of a busy addon in its card', async () => {
    render(addonList([addonView()]), (call) => (call.method === 'DELETE' ? problem(409, 'addon.busy') : undefined));
    const books = await cardOf('Books');
    fireEvent.click(within(books).getByRole('button', { name: 'Remove Books' }));
    fireEvent.click(within(books).getByRole('button', { name: 'Yes, remove' }));
    expect(await within(books).findByText('Another change to this addon is running. Try again in a moment.')).toBeDefined();
  });

  it('confirms the waiting versions as unsigned with the password', async () => {
    const waiting = addonView({
      status: 'awaitingConfirmation',
      trust: 'unsigned',
      keyFingerprint: null,
      pendingVersion: '1.5.0',
      pendingTrust: 'unsigned',
      pendingAwaitingConfirmation: true,
    });
    const confirmedPending = addonView({ id: 'org.example.ok', names: { en: 'Ok' }, pendingVersion: '2.0.0', pendingTrust: 'unsigned' });
    const { calls } = render(addonList([waiting, confirmedPending]), (call) =>
      call.method === 'POST' ? json({ addonId: waiting.id, installedVersion: '1.4.0', pendingVersion: '1.5.0', lostFingerprint: null }) : undefined,
    );
    expect(within(await cardOf('Ok')).queryByRole('button', { name: 'Confirm as unsigned' })).toBeNull();
    const books = await cardOf('Books');
    expect(within(books).getByText('Version 1.5.0 (Unsigned) waits for your confirmation.')).toBeDefined();
    fireEvent.click(within(books).getByRole('button', { name: 'Confirm as unsigned' }));
    const dialog = await dialogOf('Confirm Books as unsigned');
    expect(within(dialog).getByText(/runs with the full rights of the server/)).toBeDefined();
    expect(within(dialog).getByText('Waiting version: 1.4.0, 1.5.0')).toBeDefined();
    fireEvent.change(within(dialog).getByLabelText('Your password'), { target: { value: 'secret' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Confirm and load at the next start' }));
    await waitFor(() => {
      expect(screen.queryByRole('dialog')).toBeNull();
    });
    expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/addons/org.example.books/confirm', body: { password: 'secret' } }]);
  });

  it('deletes the data of a missing addon after typing its id and follows the job', async () => {
    const missing = addonView({ status: 'missing' });
    const { calls, emit } = render(addonList([missing, addonView({ id: 'org.example.here', names: { en: 'Here' } })]), (call) => {
      if (call.method === 'POST' && call.path === '/api/v1/addons/org.example.books/delete-data') return json({ jobId: 'j1' }, 202);
      if (call.method === 'GET' && call.path === '/api/v1/jobs/j1') return json(job({}));
      return undefined;
    });
    expect(within(await cardOf('Here')).queryByRole('button', { name: 'Delete data' })).toBeNull();
    const books = await cardOf('Books');
    expect(within(books).queryByRole('switch')).toBeNull();
    expect(within(books).queryByRole('button', { name: 'Remove Books' })).toBeNull();
    fireEvent.click(within(books).getByRole('button', { name: 'Delete data' }));
    const dialog = await dialogOf('Delete the data of Books');
    const submit = within(dialog).getByRole<HTMLButtonElement>('button', { name: 'Delete data for good' });
    fireEvent.change(within(dialog).getByLabelText('Your password'), { target: { value: 'secret' } });
    fireEvent.change(within(dialog).getByLabelText('Type org.example.books to confirm'), { target: { value: 'org.example.book' } });
    expect(submit.disabled).toBe(true);
    fireEvent.change(within(dialog).getByLabelText('Type org.example.books to confirm'), { target: { value: 'org.example.books' } });
    expect(submit.disabled).toBe(false);
    fireEvent.click(submit);
    const status = await screen.findByRole('status');
    await waitFor(() => {
      expect(status.textContent).toBe('Delete addon data: Queued');
    });
    const before = lists(calls);
    emit('job', job({ state: 'succeeded', finishedAt: '2026-12-24T10:01:00Z', result: { services: 2, 'addon-state': 1 } }));
    await waitFor(() => {
      expect(status.textContent).toBe('Delete addon data: SucceededAddon row: 1Services: 2');
    });
    await waitFor(() => {
      expect(lists(calls)).toBe(before + 1);
    });
    expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/addons/org.example.books/delete-data', body: { password: 'secret' } }]);
  });

  it('shows the data-in-use refusal in the delete dialog', async () => {
    render(addonList([addonView({ status: 'missing' })]), (call) => (call.method === 'POST' ? problem(409, 'addon.data_in_use') : undefined));
    fireEvent.click(within(await cardOf('Books')).getByRole('button', { name: 'Delete data' }));
    const dialog = await dialogOf('Delete the data of Books');
    fireEvent.change(within(dialog).getByLabelText('Your password'), { target: { value: 'secret' } });
    fireEvent.change(within(dialog).getByLabelText('Type org.example.books to confirm'), { target: { value: 'org.example.books' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Delete data for good' }));
    expect(await within(dialog).findByText('Libraries or import sources of this addon still exist. Delete them first.')).toBeDefined();
  });

  it('marks a first-party addon as built-in and offers only the switch', async () => {
    const builtIn = addonView({
      id: 'snugshelf.fixture',
      names: { en: 'Fixture' },
      firstParty: true,
      status: 'awaitingConfirmation',
      pendingVersion: '1.1.0',
      pendingTrust: 'signed',
      pendingAwaitingConfirmation: true,
    });
    const marked = addonView({ id: 'snugshelf.marked', names: { en: 'Marked' }, firstParty: true, removePending: true });
    const { calls } = render(addonList([builtIn, marked, addonView()]), (call) => (call.method === 'PUT' ? json(builtIn) : undefined));
    const fixture = await cardOf('Fixture');
    const tag = within(fixture).getByText('Built-in');
    expect(tag.className).toBe('tag');
    expect(tag.getAttribute('title')).toBe('Comes with Snugshelf. You can disable it, but not remove it.');
    expect(within(fixture).queryByRole('button', { name: 'Remove Fixture' })).toBeNull();
    expect(within(fixture).queryByRole('button', { name: 'Keep Fixture' })).toBeNull();
    expect(within(fixture).queryByRole('button', { name: 'Confirm as unsigned' })).toBeNull();
    expect(within(fixture).queryByRole('button', { name: 'Delete data' })).toBeNull();
    expect(within(await cardOf('Marked')).queryByRole('button', { name: 'Keep Marked' })).toBeNull();
    expect(within(await cardOf('Books')).queryByText('Built-in')).toBeNull();
    fireEvent.click(within(fixture).getByRole('switch', { name: 'Enabled' }));
    await waitFor(() => {
      expect(writes(calls)).toEqual([{ method: 'PUT', path: '/api/v1/addons/snugshelf.fixture/enabled', body: { enabled: false } }]);
    });
  });

  it('offers only data deletion for a first-party addon the image no longer ships', async () => {
    render(addonList([addonView({ id: 'snugshelf.fixture', names: { en: 'Fixture' }, firstParty: true, status: 'missing', reason: 'The image no longer ships this addon.' })]));
    const fixture = await cardOf('Fixture');
    expect(within(fixture).getByText('Built-in')).toBeDefined();
    expect(within(fixture).getByText('Reason: The image no longer ships this addon.')).toBeDefined();
    expect(within(fixture).queryByRole('switch')).toBeNull();
    expect(within(fixture).queryByRole('button', { name: 'Remove Fixture' })).toBeNull();
    expect(within(fixture).getByRole('button', { name: 'Delete data' })).toBeDefined();
  });

  it('shows the first-party refusal in the card', async () => {
    render(addonList([addonView()]), (call) => (call.method === 'DELETE' ? problem(409, 'addon.first_party') : undefined));
    const books = await cardOf('Books');
    fireEvent.click(within(books).getByRole('button', { name: 'Remove Books' }));
    fireEvent.click(within(books).getByRole('button', { name: 'Yes, remove' }));
    expect(await within(books).findByText('This addon is built into Snugshelf. You can only disable it.')).toBeDefined();
  });

  it('queues the update check and reloads the list when it finished', async () => {
    const { calls, emit } = render(addonList([addonView()]), (call) => {
      if (call.method === 'POST' && call.path === '/api/v1/addons/update-check') return json({ jobId: 'u1' }, 202);
      if (call.method === 'GET' && call.path === '/api/v1/jobs/u1') return json(job({ id: 'u1', kind: 'addon-update-check', state: 'running' }));
      return undefined;
    });
    await cardOf('Books');
    fireEvent.click(screen.getByRole('button', { name: 'Check for updates' }));
    expect(await screen.findByText('Check addon updates:', { exact: false })).toBeDefined();
    const before = lists(calls);
    emit('job', job({ id: 'u1', kind: 'addon-update-check', state: 'succeeded' }));
    await waitFor(() => {
      expect(lists(calls)).toBe(before + 1);
    });
    expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/addons/update-check', body: null }]);
  });
});
