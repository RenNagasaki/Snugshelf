import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { AvatarSection } from '../account/AvatarSection';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import { LogoSection } from '../appearance/LogoSection';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import { initI18n } from '../i18n';
import { iconPaths } from '../ui/icons';
import { ServerLogo } from './ServerLogo';

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
const problem = (status: number, code: string) =>
  new Response(JSON.stringify({ status, code, title: code }), { status, headers: { 'Content-Type': 'application/problem+json' } });

interface Sent {
  readonly method: string;
  readonly path: string;
  readonly form: ReadonlyMap<string, string> | null;
}

/** Fields of a multipart body by name; a file part maps to its content as text. */
async function readForm(request: Request): Promise<ReadonlyMap<string, string>> {
  const boundary = /boundary=(.+)$/.exec(request.headers.get('content-type') ?? '')?.[1] ?? '';
  const parts = (await request.text()).split(`--${boundary}`).slice(1, -1);
  return new Map(
    parts.map((part) => {
      const [head = '', ...body] = part.split('\r\n\r\n');
      return [/name="([^"]+)"/.exec(head)?.[1] ?? '', body.join('\r\n\r\n').replace(/\r\n$/, '')] as const;
    }),
  );
}

interface Fake {
  readonly sent: Sent[];
  me: Record<string, unknown>;
  appearance: Record<string, unknown>;
  answer?: (sent: Sent) => Response | undefined;
}

const appearance = (logoUrl: string | null) => ({
  accent: 'lilac', mode: 'dark', corners: 'round', headings: 'expressive', serverName: null, homeHero: true, updatedAt: null, logoUrl, logoAspect: logoUrl === null ? null : 3,
});

function renderWith(fake: Fake, children: ReactNode) {
  const fetch = async (request: Request) => {
    const path = new URL(request.url).pathname;
    if (request.method === 'GET' && path === '/api/v1/users/me') return json(fake.me);
    if (request.method === 'GET' && path === '/api/v1/appearance') return json(fake.appearance);
    const form = request.method === 'PUT' ? await readForm(request) : null;
    const sent: Sent = { method: request.method, path, form };
    fake.sent.push(sent);
    const custom = fake.answer?.(sent);
    if (custom !== undefined) return custom;
    if (path === '/api/v1/users/me/avatar') return request.method === 'PUT' ? json({ avatarUrl: 'api/v1/users/u1/avatar?v=0a1b2c3d&st=s' }) : new Response(null, { status: 204 });
    if (path === '/api/v1/appearance/logo') {
      fake.appearance = appearance(request.method === 'PUT' ? 'api/v1/appearance/logo?v=0a1b2c3d' : null);
      return json(fake.appearance);
    }
    return problem(501, 'request.not_implemented');
  };
  const state: AuthState = { status: 'signedIn', userId: 'u1', role: 'admin', deviceId: 'd1' };
  const session = { subscribe: () => () => undefined, getState: () => state } as unknown as AuthSession;
  const services: AppServices = { baseUrl: '/base', session, api: createApiClient({ baseUrl: 'http://test', fetch }), events: {} as unknown as EventHub };
  render(
    <ServicesProvider services={services}>
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{children}</QueryClientProvider>
    </ServicesProvider>,
  );
}

/** jsdom decodes no images: every image "loads" with this size. */
let decoded: { width: number; height: number } | null = { width: 300, height: 200 };

class FakeImage {
  onload: (() => void) | null = null;
  onerror: (() => void) | null = null;
  naturalWidth = 0;
  naturalHeight = 0;
  set src(_: string) {
    queueMicrotask(() => {
      if (decoded === null) {
        this.onerror?.();
        return;
      }
      this.naturalWidth = decoded.width;
      this.naturalHeight = decoded.height;
      this.onload?.();
    });
  }
}

beforeAll(async () => {
  await initI18n(['en']);
});

// jsdom's FormData and File do not survive Node's Request (the body becomes "[object FormData]"): use Node's own;
// Node's own parser in turn refuses its parts under jsdom, hence readForm.
const NodeFormData = (await new Response(new URLSearchParams('a=1')).formData()).constructor as typeof FormData;
const nodeBuffer = 'node:buffer';
const { File: NodeFile } = (await import(/* @vite-ignore */ nodeBuffer)) as { File: typeof File };

beforeEach(() => {
  decoded = { width: 300, height: 200 };
  vi.stubGlobal('Image', FakeImage);
  vi.stubGlobal('FormData', NodeFormData);
  URL.createObjectURL = vi.fn(() => 'blob:test');
  URL.revokeObjectURL = vi.fn();
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null);
});

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

const me = (avatarUrl: string | null) => ({ id: 'u1', name: 'Ada Lovelace', role: 'admin', avatarUrl });
const file = (size = 1000, type = 'image/gif') => new NodeFile([new Uint8Array(size)], 'picture.gif', { type });
const choose = (label: string, chosen: File) => {
  fireEvent.change(screen.getByLabelText(label), { target: { files: [chosen] } });
};
const fields = (form: ReadonlyMap<string, string> | null) => ['x', 'y', 'width', 'height'].map((key) => form?.get(key));

describe('AvatarSection', () => {
  it('uploads the chosen file with the square crop moved by the arrow keys and shows the new picture', async () => {
    const fake: Fake = { sent: [], me: me(null), appearance: appearance(null) };
    renderWith(fake, <AvatarSection />);
    expect((await screen.findByText('AL')).getAttribute('data-avatar')).toBe('initials');

    const input = screen.getByLabelText<HTMLInputElement>('Choose picture');
    const picker = input.labels?.[0];
    expect([input.type, picker?.textContent, picker?.getAttribute('data-tip'), picker?.querySelector('path')?.getAttribute('d')]).toEqual(['file', '', 'Choose picture', iconPaths.upload]);
    choose('Choose picture', file());
    const frame = await screen.findByRole('slider', { name: 'Crop frame' });
    expect(frame.getAttribute('data-crop')).toBe('50,0,200,200');
    expect(screen.queryByRole('button', { name: 'Cancel' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Close' }).querySelector('path')?.getAttribute('d')).toBe(iconPaths.cross);
    fireEvent.keyDown(frame, { key: 'ArrowLeft' });
    fireEvent.keyDown(frame, { key: 'ArrowUp', shiftKey: true });
    expect(frame.getAttribute('data-crop')).toBe('47,0,197,197');
    fireEvent.click(screen.getByRole('button', { name: 'Save picture' }));

    await waitFor(() => {
      expect(screen.queryByRole('dialog')).toBeNull();
    });
    const put = fake.sent.find((s) => s.method === 'PUT');
    expect(put?.path).toBe('/api/v1/users/me/avatar');
    expect(fields(put?.form ?? null)).toEqual(['47', '0', '197', '197']);
    expect(put?.form?.get('file')?.length).toBe(1000);
    const image = document.querySelector('.user-avatar-large img');
    expect(image?.getAttribute('src')).toBe('/base/api/v1/users/u1/avatar?v=0a1b2c3d&st=s');
  });

  it('refuses a file over 10 MiB without sending it', async () => {
    const fake: Fake = { sent: [], me: me(null), appearance: appearance(null) };
    renderWith(fake, <AvatarSection />);
    await screen.findByText('AL');

    choose('Choose picture', file(10 * 1024 * 1024 + 1));

    expect(screen.getByRole('alert').textContent).toBe('This file is larger than 10 MB. Choose a smaller one.');
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(fake.sent).toEqual([]);
  });

  it('shows the server code in the dialog and keeps it open', async () => {
    const fake: Fake = { sent: [], me: me(null), appearance: appearance(null), answer: () => problem(422, 'avatar.unreadable') };
    renderWith(fake, <AvatarSection />);
    await screen.findByText('AL');

    choose('Choose picture', file());
    await screen.findByRole('slider', { name: 'Crop frame' });
    fireEvent.click(screen.getByRole('button', { name: 'Save picture' }));

    expect((await screen.findByRole('alert')).textContent).toBe('This file cannot be read. It may be damaged; try another one.');
    expect(screen.getByRole('slider', { name: 'Crop frame' })).toBeTruthy();
  });

  it('says so when the browser cannot decode the file', async () => {
    decoded = null;
    const fake: Fake = { sent: [], me: me(null), appearance: appearance(null) };
    renderWith(fake, <AvatarSection />);
    await screen.findByText('AL');

    choose('Choose picture', file());

    expect((await screen.findByRole('alert')).textContent).toBe('This file cannot be read. It may be damaged; try another one.');
    expect(screen.getByRole<HTMLButtonElement>('button', { name: 'Save picture' }).disabled).toBe(true);
  });

  it('deletes the picture in two steps and shows the initials again', async () => {
    const fake: Fake = { sent: [], me: me('api/v1/users/u1/avatar?v=0a1b2c3d&st=s'), appearance: appearance(null) };
    renderWith(fake, <AvatarSection />);

    fireEvent.click(await screen.findByRole('button', { name: 'Delete picture' }));
    fireEvent.click(screen.getByRole('button', { name: 'Delete' }));

    expect((await screen.findByText('AL')).getAttribute('data-avatar')).toBe('initials');
    expect(fake.sent.map((s) => `${s.method} ${s.path}`)).toEqual(['DELETE /api/v1/users/me/avatar']);
    expect(screen.queryByRole('button', { name: 'Delete picture' })).toBeNull();
  });
});

describe('ServerLogo', () => {
  it('shows the uploaded logo below the base URL', async () => {
    renderWith({ sent: [], me: me(null), appearance: appearance('api/v1/appearance/logo?v=0a1b2c3d') }, <ServerLogo />);

    await waitFor(() => {
      expect(document.querySelector('img.server-logo')?.getAttribute('src')).toBe('/base/api/v1/appearance/logo?v=0a1b2c3d');
    });
  });

  it('shows the mark without a logo and when the logo fails to load', async () => {
    renderWith({ sent: [], me: me(null), appearance: appearance('api/v1/appearance/logo?v=0a1b2c3d') }, <ServerLogo />);
    await waitFor(() => {
      expect(document.querySelector('img.server-logo')).not.toBeNull();
    });

    fireEvent.error(document.querySelector('img.server-logo') as HTMLImageElement);

    expect(document.querySelector('img.server-logo')).toBeNull();
    expect(document.querySelector('svg')).not.toBeNull();
  });
});

describe('LogoSection', () => {
  it('uploads a wide logo with its crop and replaces the mark at once', async () => {
    decoded = { width: 300, height: 100 };
    const fake: Fake = { sent: [], me: me(null), appearance: appearance(null) };
    renderWith(fake, <LogoSection />);
    await waitFor(() => {
      expect(document.querySelector('.logo-preview svg')).not.toBeNull();
    });

    choose('Choose logo', file(500, 'image/png'));
    const frame = await screen.findByRole('slider', { name: 'Crop frame' });
    expect(frame.getAttribute('data-crop')).toBe('0,0,300,100');
    fireEvent.click(screen.getByRole('button', { name: 'Save picture' }));

    await waitFor(() => {
      expect(document.querySelector('.logo-preview img')?.getAttribute('src')).toBe('/base/api/v1/appearance/logo?v=0a1b2c3d');
    });
    const put = fake.sent.find((s) => s.method === 'PUT');
    expect(put?.path).toBe('/api/v1/appearance/logo');
    expect(fields(put?.form ?? null)).toEqual(['0', '0', '300', '100']);
    expect(screen.getByRole('button', { name: 'Delete logo' })).toBeTruthy();
  });
});
