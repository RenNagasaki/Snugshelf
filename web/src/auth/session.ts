import { ApiError, readProblem } from '../api/problem';
import type { components } from '../api/schema.gen';
import { withLock } from '../platform/secure';
import type { KeyValueStore } from './storage';

export type AuthTokens = components['schemas']['AuthTokens'];

export type AuthState =
  | { readonly status: 'loading' }
  | { readonly status: 'signedOut'; readonly revoked: boolean }
  | { readonly status: 'signedIn'; readonly userId: string; readonly role: string; readonly deviceId: string };

/** Nachrichten zwischen den Tabs eines Browsers (BroadcastChannel gibt es auch ohne Secure Context). */
type AuthMessage = { readonly type: 'signed-in' } | { readonly type: 'signed-out' };

export interface MessageChannelLike {
  postMessage(message: unknown): void;
  addEventListener(type: 'message', listener: (event: MessageEvent) => void): void;
}

export interface AuthSessionOptions {
  /** Pfad-Präfix aus Http:BaseUrl ("" oder "/a/b"), in Tests eine Origin. */
  readonly baseUrl: string;
  readonly store: KeyValueStore;
  readonly fetch?: (request: Request) => Promise<Response>;
  readonly channel?: MessageChannelLike | null;
  /** Serialisiert den Refresh über alle Tabs (Web Lock, ohne Secure Context unserialisiert, §7). */
  readonly lock?: <T>(name: string, fn: () => Promise<T>) => Promise<T>;
  readonly now?: () => number;
}

/** Codes, nach denen ein Refresh das Access-Token erneuern kann (§7 „Client nach auth.token_revoked“). */
const refreshable = new Set(['auth.token_expired', 'auth.token_revoked']);

/** Access-Token so viel früher erneuern, damit es unterwegs nicht abläuft. */
const expirySkewMs = 30_000;

export const refreshLockName = 'snugshelf-refresh';

/**
 * Anmeldung der WebUI (ARCHITECTURE §7, M0 T14): Access-Token nur im Speicher, Refresh-Token und deviceId in
 * IndexedDB. Der Refresh liest das Refresh-Token immer frisch aus dem Speicher (unter dem Web Lock), so übernimmt
 * ein Tab, was ein anderer Tab rotiert oder nach dem eigenen Passwortwechsel gespeichert hat. Erst
 * auth.refresh_revoked (oder ein fehlendes Token) führt zur Anmeldung.
 */
export class AuthSession {
  private state: AuthState = { status: 'loading' };
  private access: { readonly token: string; readonly expiresAt: number } | undefined;
  private refreshing: Promise<boolean> | undefined;
  private readonly listeners = new Set<() => void>();
  private readonly doFetch: (request: Request) => Promise<Response>;
  private readonly lock: <T>(name: string, fn: () => Promise<T>) => Promise<T>;
  private readonly now: () => number;

  constructor(private readonly options: AuthSessionOptions) {
    this.doFetch = options.fetch ?? ((request) => fetch(request));
    this.lock = options.lock ?? withLock;
    this.now = options.now ?? Date.now;
    options.channel?.addEventListener('message', (event) => {
      this.onMessage(event.data as AuthMessage);
    });
  }

  getState = (): AuthState => this.state;

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  /** Beim Start: mit einem gespeicherten Refresh-Token anmelden, sonst abgemeldet. */
  async init(): Promise<void> {
    try {
      await this.refresh();
    } catch {
      // Server nicht erreichbar oder 429: das Token bleibt, die Anmeldeseite zeigt den Fehler beim nächsten Versuch.
      if (this.state.status === 'loading') this.setState({ status: 'signedOut', revoked: false });
    }
  }

  async login(username: string, password: string): Promise<void> {
    const deviceId = await this.options.store.get('deviceId');
    const response = await this.post('/auth/login', {
      username,
      password,
      deviceId: deviceId ?? null,
      deviceName: 'Snugshelf Web',
      platform: 'web',
    });
    if (!response.ok) throw new ApiError(await readProblem(response));
    await this.adopt((await response.json()) as AuthTokens);
    this.broadcast({ type: 'signed-in' });
  }

  /**
   * Übernimmt ein Token-Paar dieses Devices, z. B. aus PUT /users/me/password. Die anderen Tabs lesen das neue
   * Refresh-Token beim nächsten auth.token_revoked aus dem Speicher und bleiben angemeldet.
   */
  async adopt(tokens: AuthTokens): Promise<void> {
    await this.options.store.set('refreshToken', tokens.refreshToken);
    await this.options.store.set('deviceId', tokens.deviceId);
    this.access = { token: tokens.accessToken, expiresAt: Date.parse(tokens.accessTokenExpiresAt) };
    this.setState({ status: 'signedIn', userId: tokens.userId, role: tokens.role, deviceId: tokens.deviceId });
  }

  /** Ein Refresh je Tab zur Zeit; true = angemeldet. Wirft bei Netzfehler oder 429, ohne abzumelden. */
  refresh(): Promise<boolean> {
    this.refreshing ??= this.lock(refreshLockName, () => this.refreshLocked()).finally(() => {
      this.refreshing = undefined;
    });
    return this.refreshing;
  }

  private async refreshLocked(): Promise<boolean> {
    const store = this.options.store;
    // Höchstens zweimal: ohne Web Lock kann ein anderer Tab das Token währenddessen rotiert haben.
    for (let attempt = 0; attempt < 2; attempt++) {
      const token = await store.get('refreshToken');
      if (token === undefined) {
        this.signOutLocally(false);
        return false;
      }
      const response = await this.post('/auth/refresh', { refreshToken: token });
      if (response.ok) {
        await this.adopt((await response.json()) as AuthTokens);
        return true;
      }
      if (response.status !== 401) throw new ApiError(await readProblem(response));
      const current = await store.get('refreshToken');
      if (current !== undefined && current !== token) continue;
      if (current === token) await store.delete('refreshToken');
      this.signOutLocally(true);
      return false;
    }
    this.signOutLocally(true);
    return false;
  }

  /** fetch mit Access-Token. Nach auth.token_expired oder auth.token_revoked einmal refreshen und wiederholen. */
  fetch = async (request: Request): Promise<Response> => {
    const retry = request.clone();
    if (this.access !== undefined && this.access.expiresAt - expirySkewMs <= this.now()) {
      await this.refresh().catch(() => false);
    }
    const sentWith = this.access?.token;
    const response = await this.send(request);
    if (response.status !== 401 || sentWith === undefined) return response;
    const problem = await readProblem(response);
    if (!refreshable.has(problem.code)) return response;
    // Hat ein paralleler Request schon refresht, genügt die Wiederholung mit dem neuen Token.
    if (this.access?.token === sentWith && !(await this.refresh().catch(() => false))) return response;
    return this.send(retry);
  };

  /** Dieses Device abmelden. Der Server widerruft das Device, die anderen Tabs folgen per Nachricht. */
  async logout(): Promise<void> {
    try {
      await this.fetch(this.request('/auth/logout', undefined));
    } catch {
      // Abmelden geht lokal auch ohne Server.
    }
    await this.clear();
  }

  /** „Abmelden auf allen Geräten“ (neue Generation). */
  async logoutAll(): Promise<void> {
    const response = await this.fetch(this.request('/auth/logout-all', undefined));
    if (!response.ok) throw new ApiError(await readProblem(response));
    await this.clear();
  }

  private async clear(): Promise<void> {
    await this.options.store.delete('refreshToken');
    this.signOutLocally(false);
    this.broadcast({ type: 'signed-out' });
  }

  private onMessage(message: AuthMessage): void {
    if (message.type === 'signed-in' && this.state.status !== 'signedIn') void this.init();
    if (message.type === 'signed-out') this.signOutLocally(false);
  }

  private signOutLocally(revoked: boolean): void {
    this.access = undefined;
    this.setState({ status: 'signedOut', revoked });
  }

  private send(request: Request): Promise<Response> {
    if (this.access === undefined) return this.doFetch(request);
    const headers = new Headers(request.headers);
    headers.set('Authorization', `Bearer ${this.access.token}`);
    return this.doFetch(new Request(request, { headers }));
  }

  private request(path: string, body: unknown): Request {
    return new Request(`${this.options.baseUrl}/api/v1${path}`, {
      method: 'POST',
      headers: body === undefined ? {} : { 'Content-Type': 'application/json' },
      ...(body === undefined ? {} : { body: JSON.stringify(body) }),
    });
  }

  private post(path: string, body: unknown): Promise<Response> {
    return this.doFetch(this.request(path, body));
  }

  private broadcast(message: AuthMessage): void {
    this.options.channel?.postMessage(message);
  }

  private setState(next: AuthState): void {
    this.state = next;
    for (const listener of this.listeners) listener();
  }
}
