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
  redirectUri: 'https://media.example/api/v1/youtube/oauth/callback',
  ...over,
});

const json = (body: unknown) => new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });

function renderCard(initial: YouTubeSettingsView) {
  let current = initial;
  const puts: unknown[] = [];
  const fetch = async (request: Request) => {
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
});
