import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { settingsInput, YouTubeSettingsCard, type YouTubeSettingsView } from './YouTubeSettings';

const admin: AuthState = { status: 'signedIn', userId: 'admin-1', role: 'admin', deviceId: 'd1' };

const stored = (over: Partial<YouTubeSettingsView> = {}): YouTubeSettingsView => ({
  clientId: null,
  hasSecret: false,
  hasApiKey: false,
  redirectUri: 'https://media.example/api/v1/youtube/oauth/callback',
  ...over,
});

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

function renderCard(initial: YouTubeSettingsView) {
  let current = initial;
  const puts: unknown[] = [];
  const fetch = async (request: Request) => {
    if (request.method === 'PUT') {
      const body = JSON.parse(await request.text()) as { clientId?: string; clientSecret?: string; apiKey?: string };
      puts.push(body);
      current = {
        ...current,
        ...(body.clientId === undefined ? {} : { clientId: body.clientId === '' ? null : body.clientId }),
        ...(body.clientSecret === undefined ? {} : { hasSecret: body.clientSecret !== '' }),
        ...(body.apiKey === undefined ? {} : { hasApiKey: body.apiKey !== '' }),
      };
    }
    return json(current);
  };
  const session = { subscribe: () => () => undefined, getState: () => admin } as unknown as AuthSession;
  const events = { subscribe: () => () => undefined } as unknown as EventHub;
  const services: AppServices = { baseUrl: '', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events };
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <YouTubeSettingsCard />
      </QueryClientProvider>
    </ServicesProvider>,
  );
  return { puts };
}

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('settings input', () => {
  it('sends a changed client id, typed secrets and nothing that stayed', () => {
    const view = stored({ clientId: 'c1', hasSecret: true, hasApiKey: true });
    expect(settingsInput(view, { clientId: ' c1 ', clientSecret: '', apiKey: '' })).toEqual({});
    expect(settingsInput(view, { clientId: 'c2', clientSecret: ' s ', apiKey: 'k' })).toEqual({ clientId: 'c2', clientSecret: 's', apiKey: 'k' });
    expect(settingsInput(view, { clientId: '', clientSecret: '', apiKey: '' })).toEqual({ clientId: '' });
  });
});

describe('YouTube settings card', () => {
  it('stores client, secret and key, clears the secret fields and never shows them again', async () => {
    const { puts } = renderCard(stored());
    const form = await screen.findByRole('form', { name: 'YouTube' });
    expect(within(form).getByLabelText('Authorized redirect URI')).toHaveProperty('value', 'https://media.example/api/v1/youtube/oauth/callback');
    expect(within(form).getByRole<HTMLButtonElement>('button', { name: 'Save YouTube settings' }).disabled).toBe(true);

    fireEvent.change(within(form).getByLabelText('OAuth client ID'), { target: { value: 'client-1.apps.example' } });
    fireEvent.change(within(form).getByLabelText('OAuth client secret'), { target: { value: 'secret-1' } });
    fireEvent.change(within(form).getByLabelText('YouTube Data API key'), { target: { value: 'key-1' } });
    fireEvent.click(within(form).getByRole('button', { name: 'Save YouTube settings' }));

    expect(await screen.findByText('Import on')).toBeDefined();
    expect(screen.getByText('Handles on')).toBeDefined();
    expect(screen.getByRole('status').textContent).toBe('YouTube settings saved.');
    expect(puts).toEqual([{ clientId: 'client-1.apps.example', clientSecret: 'secret-1', apiKey: 'key-1' }]);
    const after = screen.getByRole('form', { name: 'YouTube' });
    expect([
      within(after).getByLabelText<HTMLInputElement>('OAuth client secret').value,
      within(after).getByLabelText<HTMLInputElement>('YouTube Data API key').value,
      within(after).getByLabelText<HTMLInputElement>('OAuth client secret').type,
    ]).toEqual(['', '', 'password']);
    expect(within(after).getAllByText('Stored. Leave empty to keep it.')).toHaveLength(2);
  });

  it('removes only the key after confirming', async () => {
    const { puts } = renderCard(stored({ clientId: 'c1', hasSecret: true, hasApiKey: true }));
    fireEvent.click(await screen.findByRole('button', { name: 'Remove API key' }));
    fireEvent.click(screen.getByRole('button', { name: 'Yes, remove' }));

    expect(await screen.findByText('Handles off')).toBeDefined();
    expect(screen.getByText('Import on')).toBeDefined();
    await waitFor(() => { expect(puts).toEqual([{ apiKey: '' }]); });
  });
});
