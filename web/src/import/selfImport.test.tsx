import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { initI18n } from '../i18n';
import { AccountMapping } from './Accounts';
import type { ImportAccountView } from './model';
import { PlexSelfImportPage } from './PlexSelfImportPage';
import { ImportRuns } from './Runs';
import { source } from './testData';
import { json, problem, route, setup } from './testHarness';

const account = (patch: Partial<ImportAccountView>): ImportAccountView => ({
  sourceAccountKey: 'acc',
  name: 'Acc',
  access: 'full',
  mapped: false,
  userId: null,
  suggestedUserId: null,
  invitation: 'none',
  invitationExpiresAt: null,
  ...patch,
});

describe('Plex users, watchlists and self-import (D155 (h), (o), (p))', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });
  afterEach(() => {
    cleanup();
    vi.restoreAllMocks();
  });

  it('accounts: invite only unmapped accounts, show pending and expired, the link once after inviting', async () => {
    let accounts: ImportAccountView[] = [
      account({ sourceAccountKey: '1', name: 'Owner', mapped: true, userId: 'u1' }),
      account({ sourceAccountKey: '1002', name: 'Friend' }),
      account({ sourceAccountKey: '1003', name: 'Waiting', invitation: 'pending', invitationExpiresAt: '2099-01-02T03:04:05Z' }),
      account({ sourceAccountKey: '1004', name: 'Late', invitation: 'expired', invitationExpiresAt: '2020-01-01T00:00:00Z' }),
    ];
    const { calls } = setup((request) => {
      if (route(request, 'GET', '/api/v1/import/sources/src-1/accounts')) return json(accounts);
      if (route(request, 'POST', '/api/v1/import/sources/src-1/accounts/1002/invite')) {
        accounts = accounts.map((a) => (a.sourceAccountKey === '1002' ? { ...a, invitation: 'pending', invitationExpiresAt: '2099-01-09T00:00:00Z' } : a));
        return json({ id: 'inv-1', code: 'CODE-1002', expiresAt: '2099-01-09T00:00:00Z', role: 'user', isGuest: false }, 201);
      }
      return undefined;
    }, <AccountMapping source={source} />);

    const table = await screen.findByRole('table', { name: 'Accounts' });
    const row = (name: string) => within(table).getByRole('row', { name: new RegExp(`^${name}`) });
    expect(within(row('Owner')).queryByRole('button', { name: /Invite/ })).toBeNull();
    expect(within(row('Waiting')).getByText(/^Waiting for redemption/)).toBeDefined();
    expect(within(row('Waiting')).queryByRole('button', { name: /Invite/ })).toBeNull();
    expect(within(row('Late')).getByText('Expired')).toBeDefined();
    expect(within(row('Late')).getByRole('button', { name: 'Invite Late again' }).textContent).toBe('Invite again');

    fireEvent.click(within(row('Friend')).getByRole('button', { name: 'Invite Friend as new user' }));

    const result = await screen.findByRole('region', { name: /invitation/i });
    expect(within(result).getByDisplayValue('CODE-1002')).toBeDefined();
    expect(within(result).getByDisplayValue(/#\/invite\?code=CODE-1002$/)).toBeDefined();
    expect(screen.getByText(/The import never creates users by itself/)).toBeDefined();
    await waitFor(() => { expect(within(row('Friend')).getByText(/^Waiting for redemption/)).toBeDefined(); });
    expect(calls.filter((c) => c.method === 'POST')).toHaveLength(1);
  });

  it('accounts: a refused invitation shows the error code text', async () => {
    setup((request) => {
      if (route(request, 'GET', '/api/v1/import/sources/src-1/accounts')) return json([account({ sourceAccountKey: '1002', name: 'Friend' })]);
      if (route(request, 'POST', '/api/v1/import/sources/src-1/accounts/1002/invite')) return problem('import.account_mapped', 409);
      return undefined;
    }, <AccountMapping source={source} />);

    fireEvent.click(await screen.findByRole('button', { name: 'Invite Friend as new user' }));

    expect(await screen.findByText('The account is already mapped to a user.')).toBeDefined();
    expect(screen.queryByRole('region', { name: /invitation/i })).toBeNull();
  });

  it('runs: the watchlist option is on by default and can be switched off', async () => {
    const { calls } = setup((request) => {
      if (route(request, 'GET', '/api/v1/import/runs')) return json([]);
      if (route(request, 'GET', '/api/v1/import/sources/src-1/accounts')) return json([]);
      if (route(request, 'POST', '/api/v1/import/runs')) return json({ jobId: 'job-1' }, 202);
      return undefined;
    }, <ImportRuns source={source} />);
    const option = await screen.findByLabelText<HTMLInputElement>('Also import the to-watch shelves');
    expect(option.checked).toBe(true);

    fireEvent.click(option);
    fireEvent.click(screen.getByRole('button', { name: 'Start dry run' }));

    await waitFor(() => { expect(calls.find((c) => c.method === 'POST')?.body).toEqual({ importSourceId: 'src-1', dryRun: true, watchlist: false }); });
  });

  it('self-import: PIN sign-in, server parts only on a configured server, counters after the job', async () => {
    const open = vi.spyOn(window, 'open').mockImplementation(() => null);
    let jobPolls = 0;
    const { calls } = setup((request) => {
      if (route(request, 'POST', '/api/v1/self-import/plex/pins')) {
        return json({ pinId: '42', code: 'ABCD', authUrl: 'https://app.plex.tv/auth#?code=ABCD', expiresAt: '2099-01-01T00:00:00Z' });
      }
      if (route(request, 'GET', '/api/v1/self-import/plex/pins/42')) return json({ state: 'signedIn', session: 's-1', accountName: 'Besitzer' });
      if (route(request, 'GET', '/api/v1/self-import/plex/sessions/s-1/servers')) {
        return json([
          { machineIdentifier: 'm-1', name: 'Living room', owned: true, configured: true, importSourceId: 'src-1' },
          { machineIdentifier: 'm-2', name: 'Elsewhere', owned: false, configured: false, importSourceId: null },
        ]);
      }
      if (route(request, 'POST', '/api/v1/self-import/plex/jobs')) return json({ jobId: 'job-9' }, 202);
      if (route(request, 'GET', '/api/v1/self-import/jobs/job-9')) {
        jobPolls++;
        return json({ jobId: 'job-9', state: 'succeeded', errorCode: null, result: { 'self.watchlist-wishes': 2, 'self.playlists': 1 }, createdAt: '', finishedAt: '' });
      }
      return undefined;
    }, <PlexSelfImportPage />);

    fireEvent.click(await screen.findByRole('button', { name: 'Sign in to Plex' }));

    expect(await screen.findByText('Signed in to Plex as Besitzer.')).toBeDefined();
    expect(open).toHaveBeenCalledWith('https://app.plex.tv/auth#?code=ABCD', '_blank', 'noopener');
    const playlists = await screen.findByLabelText<HTMLInputElement>('Playlists');
    expect(playlists.disabled).toBe(true);
    fireEvent.click(screen.getByLabelText(/Elsewhere/));
    expect(playlists.disabled).toBe(true);
    expect(screen.getByText(/This server is not set up as an import source here/)).toBeDefined();
    fireEvent.click(screen.getByLabelText(/Living room/));
    expect(playlists.disabled).toBe(false);
    fireEvent.click(playlists);
    fireEvent.click(screen.getByRole('button', { name: 'Start import' }));

    expect(await screen.findByText('The import is done.')).toBeDefined();
    expect(calls.find((c) => c.method === 'POST' && c.path === '/api/v1/self-import/plex/jobs')?.body).toEqual({
      session: 's-1',
      parts: ['watchlist', 'playlists'],
      machineIdentifier: 'm-1',
    });
    expect(screen.getByText('2 titles not on the shelf yet, kept as wishes')).toBeDefined();
    expect(screen.getByText('1 playlist imported')).toBeDefined();
    expect(jobPolls).toBe(1);
  });

  it('self-import: switching back to no server drops the server parts from the request', async () => {
    vi.spyOn(window, 'open').mockImplementation(() => null);
    const { calls } = setup((request) => {
      if (route(request, 'POST', '/api/v1/self-import/plex/pins')) return json({ pinId: '42', code: 'C', authUrl: 'https://app.plex.tv/auth', expiresAt: '2099-01-01T00:00:00Z' });
      if (route(request, 'GET', '/api/v1/self-import/plex/pins/42')) return json({ state: 'signedIn', session: 's-1', accountName: null });
      if (route(request, 'GET', '/api/v1/self-import/plex/sessions/s-1/servers')) {
        return json([{ machineIdentifier: 'm-1', name: 'Living room', owned: true, configured: true, importSourceId: 'src-1' }]);
      }
      if (route(request, 'POST', '/api/v1/self-import/plex/jobs')) return json({ jobId: 'job-1' }, 202);
      if (route(request, 'GET', '/api/v1/self-import/jobs/job-1')) {
        return json({ jobId: 'job-1', state: 'failed', errorCode: 'import.sign_in_expired', result: {}, createdAt: '', finishedAt: '' });
      }
      return undefined;
    }, <PlexSelfImportPage />);
    fireEvent.click(await screen.findByRole('button', { name: 'Sign in to Plex' }));
    fireEvent.click(await screen.findByLabelText(/Living room/));
    fireEvent.click(screen.getByLabelText('Watched state'));
    fireEvent.click(screen.getByLabelText('No server (to-watch shelf only)'));

    fireEvent.click(screen.getByRole('button', { name: 'Start import' }));

    expect(await screen.findByText('The sign-in has expired. Sign in again.')).toBeDefined();
    expect(calls.find((c) => c.path === '/api/v1/self-import/plex/jobs')?.body).toEqual({ session: 's-1', parts: ['watchlist'], machineIdentifier: null });
    fireEvent.click(screen.getByRole('button', { name: 'Sign in again' }));
    expect(await screen.findByRole('button', { name: 'Sign in to Plex' })).toBeDefined();
  });

  it.each([
    ['import.source_rate_limited', 'The source refuses further requests for now. Try again in a few minutes.'],
    ['import.server_not_configured', 'Playlists, watched state and ratings need a server that is set up here as an import source.'],
    ['import.account_mapped_elsewhere', 'This account of the source is already mapped to another user here. Ask an admin.'],
    ['import.account_skipped', 'An admin excluded this account of the source from the import.'],
    ['import.account_not_on_server', 'The server does not list your account.'],
    ['plex.rate_limited', 'Plex refuses further requests for now. Try again in a few minutes.'],
    ['plex.token_expired', 'The Plex sign-in has expired. Sign in again.'],
    ['plex.server_not_configured', 'Playlists, watched state and ratings need a server that is set up here as an import source.'],
    ['plex.account_mapped_elsewhere', 'This Plex account is already mapped to another user here. Ask an admin.'],
    ['plex.account_skipped', 'An admin excluded this Plex account from the import.'],
    ['plex.account_not_on_server', 'The server does not list your Plex account.'],
  ])('self-import: a job failed with %s shows its text, also with a code stored before the rename', async (errorCode, text) => {
    vi.spyOn(window, 'open').mockImplementation(() => null);
    setup((request) => {
      if (route(request, 'POST', '/api/v1/self-import/plex/pins')) return json({ pinId: '42', code: 'C', authUrl: 'https://app.plex.tv/auth', expiresAt: '2099-01-01T00:00:00Z' });
      if (route(request, 'GET', '/api/v1/self-import/plex/pins/42')) return json({ state: 'signedIn', session: 's-1', accountName: null });
      if (route(request, 'GET', '/api/v1/self-import/plex/sessions/s-1/servers')) return json([]);
      if (route(request, 'POST', '/api/v1/self-import/plex/jobs')) return json({ jobId: 'job-1' }, 202);
      if (route(request, 'GET', '/api/v1/self-import/jobs/job-1')) return json({ jobId: 'job-1', state: 'failed', errorCode, result: {}, createdAt: '', finishedAt: '' });
      return undefined;
    }, <PlexSelfImportPage />);
    fireEvent.click(await screen.findByRole('button', { name: 'Sign in to Plex' }));

    fireEvent.click(await screen.findByRole('button', { name: 'Start import' }));

    expect(await screen.findByText(text)).toBeDefined();
  });

  it('self-import: an expired PIN asks to sign in again', async () => {
    vi.spyOn(window, 'open').mockImplementation(() => null);
    setup((request) => {
      if (route(request, 'POST', '/api/v1/self-import/plex/pins')) return json({ pinId: '42', code: 'C', authUrl: 'https://app.plex.tv/auth', expiresAt: '2099-01-01T00:00:00Z' });
      if (route(request, 'GET', '/api/v1/self-import/plex/pins/42')) return json({ state: 'expired', session: null, accountName: null });
      return undefined;
    }, <PlexSelfImportPage />);

    fireEvent.click(await screen.findByRole('button', { name: 'Sign in to Plex' }));

    expect(await screen.findByText('The sign-in expired or was declined. Sign in again.')).toBeDefined();
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Sign in to Plex' }).disabled).toBe(false);
  });
});
