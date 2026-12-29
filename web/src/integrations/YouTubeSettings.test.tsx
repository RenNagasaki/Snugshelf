import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { settingsInput, youTubeSettingsKey, YouTubeSettingsCard, type YouTubeSettingsView } from './YouTubeSettings';

const admin: AuthState = { status: 'signedIn', userId: 'admin-1', role: 'admin', deviceId: 'd1' };

const stored = (over: Partial<YouTubeSettingsView> = {}): YouTubeSettingsView => ({
  clientId: null,
  hasSecret: false,
  redirectUri: 'https://media.example/api/v1/youtube/oauth/callback',
  ...over,
});

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
const problem = (status: number, code: string) =>
  new Response(JSON.stringify({ status, code, title: code }), { status, headers: { 'Content-Type': 'application/problem+json' } });

function renderCard(initial: YouTubeSettingsView, override: (request: Request) => Response | Promise<Response> | undefined = () => undefined) {
  let current = initial;
  const puts: unknown[] = [];
  const fetch = async (request: Request) => {
    const answer = await override(request);
    if (answer !== undefined) return answer;
    if (request.method === 'PUT') {
      const body = JSON.parse(await request.text()) as { clientId?: string; clientSecret?: string };
      puts.push(body);
      current = {
        ...current,
        ...(body.clientId === undefined ? {} : { clientId: body.clientId === '' ? null : body.clientId }),
        ...(body.clientSecret === undefined ? {} : { hasSecret: body.clientSecret !== '' }),
      };
    }
    return json(current);
  };
  const session = { subscribe: () => () => undefined, getState: () => admin } as unknown as AuthSession;
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={client}>
        <YouTubeSettingsCard />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return { puts, client };
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('settings input', () => {
  it('sends a changed client id, a typed secret and nothing that stayed', () => {
    const view = stored({ clientId: 'c1', hasSecret: true });
    expect(settingsInput(view, { clientId: ' c1 ', clientSecret: '' })).toEqual({});
    expect(settingsInput(view, { clientId: 'c2', clientSecret: ' s ' })).toEqual({ clientId: 'c2', clientSecret: 's' });
    expect(settingsInput(view, { clientId: '', clientSecret: '' })).toEqual({ clientId: '' });
  });
});

describe('YouTube settings card', () => {
  it('stores client and secret, clears the secret field, never shows it again and has no API key field', async () => {
    const { puts } = renderCard(stored());
    const form = await screen.findByRole('form', { name: 'YouTube' });
    expect(screen.getByText('Linking off')).toBeDefined();
    expect(within(form).getByLabelText('Authorized redirect URI')).toHaveProperty('value', 'https://media.example/api/v1/youtube/oauth/callback');
    expect(within(form).getByRole<HTMLButtonElement>('button', { name: 'Save YouTube settings' }).disabled).toBe(true);
    expect(within(form).queryByLabelText(/API key/u)).toBeNull();

    fireEvent.change(within(form).getByLabelText('OAuth client ID'), { target: { value: 'client-1.apps.example' } });
    fireEvent.change(within(form).getByLabelText('OAuth client secret'), { target: { value: 'secret-1' } });
    fireEvent.click(within(form).getByRole('button', { name: 'Save YouTube settings' }));

    expect(await screen.findByText('Linking on')).toBeDefined();
    expect(screen.getByRole('status').textContent).toBe('YouTube settings saved.');
    expect(puts).toEqual([{ clientId: 'client-1.apps.example', clientSecret: 'secret-1' }]);
    const after = screen.getByRole('form', { name: 'YouTube' });
    expect([
      within(after).getByLabelText<HTMLInputElement>('OAuth client secret').value,
      within(after).getByLabelText<HTMLInputElement>('OAuth client secret').type,
    ]).toEqual(['', 'password']);
    expect(within(after).getByText('Stored. Leave empty to keep it.')).toBeDefined();
  });

  it('removes only the secret after confirming', async () => {
    const { puts } = renderCard(stored({ clientId: 'c1', hasSecret: true }));
    fireEvent.click(await screen.findByRole('button', { name: 'Remove client secret' }));
    fireEvent.click(screen.getByRole('button', { name: 'Yes, remove' }));

    expect(await screen.findByText('Linking off')).toBeDefined();
    await waitFor(() => { expect(puts).toEqual([{ clientSecret: '' }]); });
  });

  it('shows nothing while the settings load and the card with the answer', async () => {
    let answer: (response: Response) => void = () => undefined;
    const pending = new Promise<Response>((resolve) => { answer = resolve; });
    const { client } = renderCard(stored(), () => pending);
    await waitFor(() => { expect(client.getQueryState(youTubeSettingsKey)?.fetchStatus).toBe('fetching'); });
    expect(screen.queryByRole('region')).toBeNull();

    answer(json(stored()));
    expect(await screen.findByRole('region', { name: 'YouTube' })).toBeDefined();
  });

  it('stays away while YouTube is switched off', async () => {
    const { client } = renderCard(stored(), () => problem(404, 'addon.not_found'));
    await waitFor(() => { expect(client.getQueryState(youTubeSettingsKey)?.status).toBe('error'); });
    expect([screen.queryByRole('region'), screen.queryByRole('alert')]).toEqual([null, null]);
  });

  it('goes away when a save says that YouTube is switched off', async () => {
    let off = false;
    renderCard(stored(), (request) => {
      if (request.method === 'PUT') off = true;
      return off ? problem(404, 'addon.not_found') : undefined;
    });
    fireEvent.change(await screen.findByLabelText('OAuth client ID'), { target: { value: 'c2' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save YouTube settings' }));

    await waitFor(() => { expect(screen.queryByRole('region')).toBeNull(); });
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('keeps the card with the message of any other error', async () => {
    renderCard(stored(), () => problem(404, 'youtube.settings_invalid'));
    const card = await screen.findByRole('region', { name: 'YouTube' });
    expect(within(card).getByRole('alert').textContent).toBe('A value contains spaces or is too long. Copy it again from the Google Cloud Console.');
    expect(within(card).queryByRole('form')).toBeNull();
  });
});
