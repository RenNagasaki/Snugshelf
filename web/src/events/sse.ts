/** Ein Server-Sent Event (WHATWG HTML §9.2) aus GET /api/v1/events. */
export interface ServerEvent {
  readonly id: string | undefined;
  readonly type: string;
  readonly data: string;
}

/**
 * Zerlegt einen SSE-Strom in Events (Felder id, event, data; Kommentare ab ':' wie der Heartbeat). Zeilenenden
 * CRLF, CR und LF. push() nimmt beliebige Stücke, auch mitten in einer Zeile.
 */
export class SseParser {
  private buffer = '';
  private data: string[] = [];
  private type = '';
  private id: string | undefined;

  constructor(private readonly onEvent: (event: ServerEvent) => void) {}

  push(chunk: string): void {
    this.buffer += chunk;
    for (;;) {
      const match = /\r\n|\r|\n/.exec(this.buffer);
      if (match === null) return;
      // Ein CR am Ende kann der Anfang von CRLF sein: auf das nächste Stück warten.
      if (match[0] === '\r' && match.index === this.buffer.length - 1) return;
      const line = this.buffer.slice(0, match.index);
      this.buffer = this.buffer.slice(match.index + match[0].length);
      this.line(line);
    }
  }

  private line(line: string): void {
    if (line === '') {
      this.dispatch();
      return;
    }
    if (line.startsWith(':')) return;
    const colon = line.indexOf(':');
    const field = colon < 0 ? line : line.slice(0, colon);
    let value = colon < 0 ? '' : line.slice(colon + 1);
    if (value.startsWith(' ')) value = value.slice(1);
    if (field === 'data') this.data.push(value);
    else if (field === 'event') this.type = value;
    else if (field === 'id' && !value.includes('\0')) this.id = value;
  }

  private dispatch(): void {
    if (this.data.length > 0) {
      this.onEvent({ id: this.id, type: this.type === '' ? 'message' : this.type, data: this.data.join('\n') });
    }
    this.data = [];
    this.type = '';
  }
}

export interface StreamOptions {
  readonly url: string;
  /** fetch mit Anmeldung (AuthSession.fetch): setzt den Authorization-Header, refresht nach 401. */
  readonly fetch: (request: Request) => Promise<Response>;
  readonly signal: AbortSignal;
  readonly lastEventId: () => string | undefined;
  readonly onEvent: (event: ServerEvent) => void;
  /** true = weiter verbinden. false (z. B. abgemeldet) beendet die Schleife. */
  readonly shouldContinue: () => boolean;
  readonly delay?: (ms: number, signal: AbortSignal) => Promise<void>;
}

function wait(ms: number, signal: AbortSignal): Promise<void> {
  return new Promise((resolve) => {
    const timer = setTimeout(resolve, ms);
    signal.addEventListener('abort', () => {
      clearTimeout(timer);
      resolve();
    });
  });
}

/**
 * Hält den Event-Stream per fetch-Streaming offen (ARCHITECTURE §7: Header-Auth, kein EventSource) und verbindet
 * nach einem Abbruch mit Last-Event-ID neu (Backoff 1 s bis 30 s). Endet mit dem Signal oder shouldContinue.
 */
export async function runEventStream(options: StreamOptions): Promise<void> {
  const delay = options.delay ?? wait;
  const stopped = () => options.signal.aborted || !options.shouldContinue();
  let backoff = 1000;
  while (!stopped()) {
    try {
      const headers = new Headers({ Accept: 'text/event-stream' });
      const last = options.lastEventId();
      if (last !== undefined) headers.set('Last-Event-ID', last);
      const response = await options.fetch(new Request(options.url, { headers, signal: options.signal }));
      if (response.ok && response.body !== null) {
        backoff = 1000;
        const parser = new SseParser(options.onEvent);
        const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
        for (;;) {
          const { done, value } = await reader.read();
          if (done) break;
          parser.push(value);
        }
      } else if (response.status === 401) {
        // Die Session hat schon refresht und ist gescheitert: shouldContinue entscheidet.
        await response.body?.cancel();
      }
    } catch {
      // Netzabbruch oder Abbruch über das Signal
    }
    if (stopped()) return;
    await delay(backoff, options.signal);
    backoff = Math.min(backoff * 2, 30_000);
  }
}
