import type { AuthSession } from '../auth/session';
import { holdLock } from '../platform/secure';
import type { MessageChannelLike } from '../auth/session';
import { runEventStream, type ServerEvent } from './sse';

/** Event-Typen aus ClientEventTypes (Server). */
export const EventTypes = {
  job: 'job',
  notice: 'notice',
  serverUpdated: 'server-updated',
  resync: 'resync',
  /** Fortschritt eines Import-Laufs oder Neuabgleichs (nur Admins, `ImportProgressEvent`), Auswertung in `import/model.ts`. */
  importProgress: 'import-progress',
} as const;

type HubMessage = { readonly type: 'event'; readonly event: ServerEvent };

export const sseLockName = 'snugshelf-sse';

export interface EventHubOptions {
  readonly url: string;
  readonly session: AuthSession;
  readonly channel: MessageChannelLike | null;
  readonly document?: Document;
}

/**
 * Ein Event-Stream je Browser (ARCHITECTURE §7 „Events“): Den Stream hält der Tab mit dem Web Lock
 * snugshelf-sse, auch versteckt, und verteilt die Events per BroadcastChannel. Schließt er, übernimmt der
 * nächste Tab aus der Schlange des Browsers mit der letzten Event-ID. Ohne Web Locks (kein Secure Context,
 * D36) hält jeder sichtbare Tab einen eigenen Stream und schließt ihn, wenn er versteckt wird; beim
 * Wiedersichtbarwerden holt Last-Event-ID bzw. resync das Verpasste nach.
 */
export class EventHub {
  private readonly listeners = new Set<(event: ServerEvent) => void>();
  private lastId: string | undefined;

  constructor(private readonly options: EventHubOptions) {
    options.channel?.addEventListener('message', (message) => {
      const data = message.data as Partial<HubMessage> | null;
      if (data?.type === 'event' && data.event !== undefined) this.deliver(data.event);
    });
  }

  subscribe(listener: (event: ServerEvent) => void): () => void {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  /** Startet Führung oder Stream je Tab. Rückgabe beendet beides. */
  start(): () => void {
    const controller = new AbortController();
    const leading = holdLock(sseLockName, controller.signal, () => this.lead(controller.signal));
    if (!leading) this.perVisibleTab(controller.signal);
    return () => {
      controller.abort();
    };
  }

  private deliver(event: ServerEvent): void {
    if (event.id !== undefined) this.lastId = event.id;
    for (const listener of this.listeners) listener(event);
  }

  /** Führender Tab: hält das Lock bis zum Abbruch, streamt, solange jemand angemeldet ist. */
  private async lead(signal: AbortSignal): Promise<void> {
    const aborted = () => signal.aborted;
    while (!aborted()) {
      await this.untilSignedIn(signal);
      if (aborted()) return;
      await this.streamWhileSignedIn(signal, (event) => {
        this.deliver(event);
        this.options.channel?.postMessage({ type: 'event', event } satisfies HubMessage);
      });
    }
  }

  /** Ohne Web Locks: eigener Stream, solange der Tab sichtbar und angemeldet ist. */
  private perVisibleTab(signal: AbortSignal): void {
    const doc = this.options.document ?? document;
    const tab: { running?: AbortController | undefined } = {};
    const update = () => {
      const wanted = !signal.aborted && doc.visibilityState === 'visible' && this.signedIn();
      if (wanted && tab.running === undefined) {
        const own = new AbortController();
        tab.running = own;
        void this.streamWhileSignedIn(own.signal, (event) => {
          this.deliver(event);
        }).finally(() => {
          if (tab.running === own) tab.running = undefined;
          update();
        });
      } else if (!wanted && tab.running !== undefined) {
        tab.running.abort();
        tab.running = undefined;
      }
    };
    doc.addEventListener('visibilitychange', update);
    const unsubscribe = this.options.session.subscribe(update);
    signal.addEventListener('abort', () => {
      doc.removeEventListener('visibilitychange', update);
      unsubscribe();
      update();
    });
    update();
  }

  private signedIn(): boolean {
    return this.options.session.getState().status === 'signedIn';
  }

  private untilSignedIn(signal: AbortSignal): Promise<void> {
    if (this.signedIn()) return Promise.resolve();
    return new Promise((resolve) => {
      const unsubscribe = this.options.session.subscribe(() => {
        if (this.signedIn()) done();
      });
      const done = () => {
        unsubscribe();
        resolve();
      };
      signal.addEventListener('abort', done);
    });
  }

  /** Streamt bis zum Abbruch oder bis zur Abmeldung (die bricht den laufenden Request ab). */
  private async streamWhileSignedIn(signal: AbortSignal, onEvent: (event: ServerEvent) => void): Promise<void> {
    const inner = new AbortController();
    const abort = () => {
      inner.abort();
    };
    signal.addEventListener('abort', abort);
    const unsubscribe = this.options.session.subscribe(() => {
      if (!this.signedIn()) abort();
    });
    try {
      await runEventStream({
        url: this.options.url,
        fetch: this.options.session.fetch,
        signal: inner.signal,
        lastEventId: () => this.lastId,
        onEvent,
        shouldContinue: () => this.signedIn(),
      });
    } finally {
      unsubscribe();
      signal.removeEventListener('abort', abort);
    }
  }
}
