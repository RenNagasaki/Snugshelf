import { useSearch } from '@tanstack/react-router';
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import { AdminRequestsPage, MyRequestsPage, parseAdminRequestsSearch } from '../pages/requests';
import { AdminRequestsLink } from '../routes/requests';
import { json, renderWith, requestView, writes, type Call } from './testHarness';
import type { RequestView } from './model';

const iconOf = (button: HTMLElement) => [button.textContent, button.getAttribute('data-tip'), button.querySelector('path')?.getAttribute('d')];

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const page = (items: RequestView[], total = items.length) => ({ items, page: 1, total });
const lists = (calls: readonly Call[]) => calls.filter((c) => c.method === 'GET' && c.path === '/api/v1/requests').map((c) => c.search);
const rowOf = async (title: string) => screen.findByRole('article', { name: title });

function Admin() {
  const search = useSearch({ strict: false });
  return <AdminRequestsPage search={parseAdminRequestsSearch(search)} />;
}

const adminList = (byStatus: Record<string, unknown>, extra?: (call: Call) => Response | undefined) => (call: Call) => {
  const answer = extra?.(call);
  if (answer !== undefined) return answer;
  if (call.method !== 'GET' || call.path !== '/api/v1/requests') return undefined;
  const status = new URLSearchParams(call.search).get('status') ?? 'all';
  return json(byStatus[status] ?? page([]));
};

describe('My requests', () => {
  it('shows status, progress, the decline reason, failures and a title on a hidden shelf', async () => {
    const items = [
      requestView({ id: 'r1', title: 'Pending Movie', status: 'pending' }),
      requestView({ id: 'r2', title: 'Busy Show', kind: 'show', seasons: [3, 1], is4K: true, status: 'sent', progress: 0.42 }),
      requestView({ id: 'r3', title: 'Hidden Movie', status: 'available', visibleToYou: false }),
      requestView({ id: 'r4', title: 'Declined Movie', status: 'declined', declineReason: 'Not on this server' }),
      requestView({ id: 'r5', title: 'Failed Movie', status: 'failed', failureCode: 'media_request.arr_unreachable' }),
    ];
    const { calls } = renderWith(MyRequestsPage, { routes: { '/api/v1/requests': page(items) } });

    const busy = await rowOf('Busy Show');
    expect(within(busy).getByText('1999 · Show · 4K · Seasons 1, 3')).toBeDefined();
    expect(within(busy).getByText('Being added')).toBeDefined();
    expect(within(busy).getByText('42 %')).toBeDefined();
    expect(within(busy).getByRole('progressbar', { name: 'Progress of Busy Show' }).getAttribute('value')).toBe('42');
    expect(within(await rowOf('Pending Movie')).getByText('Waiting for approval')).toBeDefined();
    expect(within(await rowOf('Hidden Movie')).getByText('It is on a shelf you cannot see.')).toBeDefined();
    expect(within(await rowOf('Declined Movie')).getByText('Reason: Not on this server')).toBeDefined();
    expect(within(await rowOf('Failed Movie')).getByText('Sonarr or Radarr cannot be reached.')).toBeDefined();
    expect(screen.queryByText(/Requested by/)).toBeNull();
    expect(lists(calls)).toEqual(['?scope=mine&page=1']);
  });

  it('withdraws only pending and failed requests after a confirmation', async () => {
    const items = [
      requestView({ id: 'r1', title: 'Pending Movie', status: 'pending' }),
      requestView({ id: 'r2', title: 'Sent Movie', status: 'sent' }),
      requestView({ id: 'r3', title: 'Failed Movie', status: 'failed' }),
    ];
    const { calls } = renderWith(MyRequestsPage, {
      routes: { '/api/v1/requests': page(items) },
      handler: (call) => (call.method === 'DELETE' ? json(null, 204) : undefined),
    });
    const pending = await rowOf('Pending Movie');
    expect(within(await rowOf('Sent Movie')).queryByRole('button')).toBeNull();
    expect(within(await rowOf('Failed Movie')).getByRole('button', { name: 'Withdraw the request for Failed Movie' })).toBeDefined();

    const withdraw = within(pending).getByRole('button', { name: 'Withdraw the request for Pending Movie' });
    expect(withdraw.textContent).toBe('');
    expect(withdraw.dataset.tip).toBe('Withdraw the request for Pending Movie');
    expect(withdraw.querySelector('path')?.getAttribute('d')).toBe(iconPaths.trash);
    fireEvent.click(within(pending).getByRole('button', { name: 'Withdraw the request for Pending Movie' }));
    fireEvent.click(within(pending).getByRole('button', { name: 'Withdraw request' }));
    await waitFor(() => {
      expect(writes(calls)).toEqual([{ method: 'DELETE', path: '/api/v1/requests/r1', body: null }]);
    });
    await waitFor(() => {
      expect(lists(calls)).toHaveLength(2);
    });
  });

  it('shows the empty state and reloads on request-changed', async () => {
    const { calls, emit } = renderWith(MyRequestsPage, { routes: { '/api/v1/requests': page([]) } });
    expect(await screen.findByText('You have not requested anything yet.')).toBeDefined();
    emit('request-changed', { requestId: 'r9', userId: 'u1', status: 'sent' });
    await waitFor(() => {
      expect(lists(calls)).toEqual(['?scope=mine&page=1', '?scope=mine&page=1']);
    });
  });

  it('pages through more than 50 requests', async () => {
    const { calls } = renderWith(MyRequestsPage, { routes: { '/api/v1/requests': page([requestView({})], 120) } });
    expect(await screen.findByText('Page 1 of 3')).toBeDefined();
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Previous' }).disabled).toBe(true);
    expect(iconOf(screen.getByRole('button', { name: 'Previous' }))).toEqual(['', 'Previous', iconPaths.previous]);
    expect(iconOf(screen.getByRole('button', { name: 'Next' }))).toEqual(['', 'Next', iconPaths.next]);
    fireEvent.click(screen.getByRole('button', { name: 'Next' }));
    await waitFor(() => {
      expect(lists(calls)).toEqual(['?scope=mine&page=1', '?scope=mine&page=2']);
    });
  });
});

describe('failure texts of the addon snugshelf.arr', () => {
  it.each([
    ['snugshelf.arr.unreachable', 'Sonarr or Radarr cannot be reached.'],
    ['snugshelf.arr.refused', 'Sonarr or Radarr refused the request.'],
    ['snugshelf.arr.season_unknown', 'Sonarr does not know a requested season. TVDB may number it differently.'],
    ['snugshelf.arr.instance_gone', 'The service of this request was deleted.'],
    ['media_request.arr_unreachable', 'Sonarr or Radarr cannot be reached.'],
    ['media_request.arr_refused', 'Sonarr or Radarr refused the request.'],
    ['media_request.season_unknown', 'Sonarr does not know a requested season. TVDB may number it differently.'],
    ['media_request.arr_instance_gone', 'The service of this request was deleted.'],
  ])('%s', async (failureCode, text) => {
    renderWith(MyRequestsPage, { routes: { '/api/v1/requests': page([requestView({ title: 'Failed Movie', status: 'failed', failureCode })]) } });
    expect(within(await rowOf('Failed Movie')).getByText(text)).toBeDefined();
  });
});

describe('admin queue', () => {
  it('lists pending requests by default with the requester and filters by status', async () => {
    const pending = requestView({ id: 'r1', title: 'Pending Movie', userName: null, targetFallback: true });
    const failed = requestView({ id: 'r2', title: 'Failed Movie', status: 'failed' });
    const { calls } = renderWith(Admin, {
      role: 'admin',
      path: '/admin/requests',
      routePath: '/admin/requests',
      handler: adminList({ pending: page([pending]), failed: page([failed]) }),
    });
    const row = await rowOf('Pending Movie');
    expect(within(row).getByText(/^Requested by a deleted user · Requested on /)).toBeDefined();
    expect(within(row).getByText('Request target: Movies HD')).toBeDefined();
    expect(within(row).getByText(/The chosen request target was deleted/)).toBeDefined();
    const filter = screen.getByRole('group', { name: 'Status' });
    expect(within(filter).getByRole('button', { name: 'Waiting for approval' }).getAttribute('aria-pressed')).toBe('true');

    fireEvent.click(within(filter).getByRole('button', { name: 'Failed' }));
    expect(await rowOf('Failed Movie')).toBeDefined();
    fireEvent.click(within(filter).getByRole('button', { name: 'All' }));
    await waitFor(() => {
      expect(lists(calls)).toEqual(['?scope=all&page=1&status=pending', '?scope=all&page=1&status=failed', '?scope=all&page=1']);
    });
    expect(await screen.findByText('No requests with this status.')).toBeDefined();
  });

  it('approves with fewer seasons and another profile, sending only the version and the changes', async () => {
    const request = requestView({ id: 'r1', kind: 'show', title: 'Game of Thrones', seasons: [1, 2], targetId: 't1', version: 4 });
    const options = {
      targets: [{
        targetId: 't1', name: 'TV', isDefault: true, qualityProfileId: 4, rootFolderPath: '/tv', tags: [],
        qualityProfiles: [{ id: 4, name: 'HD' }, { id: 7, name: 'Ultra' }], rootFolders: ['/tv'], availableTags: [], error: null,
      }],
    };
    const { calls } = renderWith(Admin, {
      role: 'admin',
      path: '/admin/requests',
      routePath: '/admin/requests',
      routes: { '/api/v1/requests/options': options },
      handler: adminList({ pending: page([request]) }, (call) => (call.method === 'POST' ? json({ ...request, status: 'sent' }) : undefined)),
    });
    const approve = within(await rowOf('Game of Thrones')).getByRole('button', { name: 'Approve the request for Game of Thrones' });
    expect(iconOf(approve)).toEqual(['', 'Approve the request for Game of Thrones', iconPaths.check]);
    fireEvent.click(approve);
    const form = await screen.findByRole('dialog', { name: 'Approve Game of Thrones' });
    fireEvent.click(within(form).getByRole('checkbox', { name: 'Season 1' }));
    fireEvent.change(await within(form).findByLabelText('Quality profile'), { target: { value: '7' } });
    fireEvent.click(within(form).getByRole('button', { name: 'Approve and send' }));

    await waitFor(() => {
      expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/requests/r1/approve', body: { version: 4, qualityProfileId: 7, seasons: [2] } }]);
    });
    await waitFor(() => {
      expect(screen.queryByRole('dialog', { name: 'Approve Game of Thrones' })).toBeNull();
    });
    expect(calls.find((c) => c.path === '/api/v1/requests/options')?.search).toBe('?kind=show&is4K=false');
  });

  it('says what to choose again when the addon refuses the overrides, and keeps the dialog open', async () => {
    renderWith(Admin, {
      role: 'admin',
      path: '/admin/requests',
      routePath: '/admin/requests',
      handler: adminList({ pending: page([requestView({ id: 'r1', title: 'Pending Movie' })]) }, (call) =>
        call.method === 'POST' ? json({ status: 400, code: 'snugshelf.arr.overrides_invalid', title: 'Bad Request' }, 400) : undefined,
      ),
    });
    fireEvent.click(within(await rowOf('Pending Movie')).getByRole('button', { name: 'Approve the request for Pending Movie' }));
    const form = await screen.findByRole('dialog', { name: 'Approve Pending Movie' });
    fireEvent.click(within(form).getByRole('button', { name: 'Approve and send' }));
    expect(await within(form).findByText('The quality profile, root folder or tags do not fit. Choose them again from the list.')).toBeDefined();
  });

  it('keeps the approval open with the conflict text when another admin decided first', async () => {
    const request = requestView({ id: 'r1', title: 'Pending Movie' });
    renderWith(Admin, {
      role: 'admin',
      path: '/admin/requests',
      routePath: '/admin/requests',
      routes: { '/api/v1/requests/options': { targets: [] } },
      handler: adminList({ pending: page([request]) }, (call) => (call.method === 'POST' ? json({ status: 409, code: 'item.conflict', title: 'c' }, 409) : undefined)),
    });
    fireEvent.click(within(await rowOf('Pending Movie')).getByRole('button', { name: 'Approve the request for Pending Movie' }));
    const form = await screen.findByRole('dialog', { name: 'Approve Pending Movie' });
    expect((await within(form).findByRole('alert')).textContent).toBe('No request target is set up for this quality yet.');
    fireEvent.click(within(form).getByRole('button', { name: 'Approve and send' }));
    expect(await within(form).findByText('The item was changed in the meantime. Please reload.')).toBeDefined();
  });

  it('declines with a reason, retries a failed request and deletes after a confirmation', async () => {
    const pending = requestView({ id: 'r1', title: 'Pending Movie', version: 2 });
    const failed = requestView({ id: 'r2', title: 'Failed Movie', status: 'failed', failureCode: 'media_request.season_unknown', version: 5 });
    const { calls } = renderWith(Admin, {
      role: 'admin',
      path: '/admin/requests?status=all',
      routePath: '/admin/requests',
      handler: adminList({ all: page([pending, failed]) }, (call) =>
        call.method === 'DELETE' ? json(null, 204) : call.method === 'POST' ? json(pending) : undefined,
      ),
    });
    const row = await rowOf('Pending Movie');
    expect(within(row).queryByRole('button', { name: /^Retry/ })).toBeNull();
    expect(iconOf(within(row).getByRole('button', { name: 'Decline the request for Pending Movie' }))).toEqual(['', 'Decline the request for Pending Movie', iconPaths.ban]);
    fireEvent.click(within(row).getByRole('button', { name: 'Decline the request for Pending Movie' }));
    expect(iconOf(within(row).getByRole('button', { name: 'Cancel' }))).toEqual(['', 'Cancel', iconPaths.cross]);
    fireEvent.change(within(row).getByLabelText('Reason (optional)'), { target: { value: '  Not now ' } });
    fireEvent.click(within(row).getByRole('button', { name: 'Decline request' }));

    const failedRow = await rowOf('Failed Movie');
    expect(within(failedRow).getByText('Sonarr does not know a requested season. TVDB may number it differently.')).toBeDefined();
    expect(iconOf(within(failedRow).getByRole('button', { name: 'Retry the request for Failed Movie' }))).toEqual(['', 'Retry the request for Failed Movie', iconPaths.refresh]);
    expect(iconOf(within(failedRow).getByRole('button', { name: 'Delete the request for Failed Movie' }))).toEqual(['', 'Delete the request for Failed Movie', iconPaths.trash]);
    fireEvent.click(within(failedRow).getByRole('button', { name: 'Retry the request for Failed Movie' }));
    fireEvent.click(within(failedRow).getByRole('button', { name: 'Delete the request for Failed Movie' }));
    fireEvent.click(within(failedRow).getByRole('button', { name: 'Delete request' }));

    await waitFor(() => {
      expect(writes(calls)).toEqual([
        { method: 'POST', path: '/api/v1/requests/r1/decline', body: { version: 2, reason: 'Not now' } },
        { method: 'POST', path: '/api/v1/requests/r2/retry', body: null },
        { method: 'DELETE', path: '/api/v1/requests/r2', body: null },
      ]);
    });
  });

  it('sends a decline without a reason as null', async () => {
    const pending = requestView({ id: 'r1', title: 'Pending Movie', version: 2 });
    const { calls } = renderWith(Admin, {
      role: 'admin',
      path: '/admin/requests',
      routePath: '/admin/requests',
      handler: adminList({ pending: page([pending]) }, (call) => (call.method === 'POST' ? json(pending) : undefined)),
    });
    const row = await rowOf('Pending Movie');
    fireEvent.click(within(row).getByRole('button', { name: 'Decline the request for Pending Movie' }));
    fireEvent.click(within(row).getByRole('button', { name: 'Decline request' }));
    await waitFor(() => {
      expect(writes(calls)).toEqual([{ method: 'POST', path: '/api/v1/requests/r1/decline', body: { version: 2, reason: null } }]);
    });
  });

  it('keeps only known statuses in the search and drops the default', () => {
    expect(parseAdminRequestsSearch({ status: 'failed' })).toEqual({ status: 'failed' });
    expect(parseAdminRequestsSearch({ status: 'all' })).toEqual({ status: 'all' });
    expect(parseAdminRequestsSearch({ status: 'pending' })).toEqual({});
    expect(parseAdminRequestsSearch({ status: 'cancelled' })).toEqual({});
    expect(parseAdminRequestsSearch({})).toEqual({});
  });
});

describe('admin nav badge', () => {
  it('shows the pending count and follows request-changed', async () => {
    let total = 3;
    const { calls, emit } = renderWith(AdminRequestsLink, {
      role: 'admin',
      handler: (call) => (call.path === '/api/v1/requests' ? json({ items: [], page: 1, total }) : undefined),
    });
    expect(await screen.findByRole('link', { name: 'Requests, 3 pending' })).toBeDefined();
    expect(lists(calls)).toEqual(['?scope=all&status=pending&page=1']);
    total = 0;
    emit('request-changed', { requestId: 'r1', userId: 'u1', status: 'approved' });
    await waitFor(() => {
      expect(screen.getByRole('link', { name: 'Requests' }).textContent).toBe('Requests');
    });
  });
});
