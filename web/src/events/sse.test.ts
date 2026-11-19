import { describe, expect, it } from 'vitest';
import { runEventStream, SseParser, type ServerEvent } from './sse';

describe('SseParser', () => {
  it('liest id, event und data, überspringt Kommentare und setzt Stücke zusammen', () => {
    const events: ServerEvent[] = [];
    const parser = new SseParser((e) => events.push(e));

    parser.push(': connected\n\nid: v-1-1\nevent: notice\nda');
    parser.push('ta: {"a":1}\r\n\r');
    parser.push('\n: heartbeat\n\ndata: x\ndata: y\n\n');

    expect(events).toEqual([
      { id: 'v-1-1', type: 'notice', data: '{"a":1}' },
      { id: 'v-1-1', type: 'message', data: 'x\ny' },
    ]);
  });
});

describe('runEventStream', () => {
  it('verbindet nach einem Abbruch mit Last-Event-ID neu', async () => {
    const seen: (string | null)[] = [];
    const events: ServerEvent[] = [];
    const controller = new AbortController();
    let lastId: string | undefined;
    await runEventStream({
      url: 'http://server.test/api/v1/events',
      signal: controller.signal,
      lastEventId: () => lastId,
      onEvent: (e) => {
        events.push(e);
        lastId = e.id;
      },
      shouldContinue: () => seen.length < 2,
      delay: () => Promise.resolve(),
      fetch: (request) => {
        seen.push(request.headers.get('Last-Event-ID'));
        return Promise.resolve(new Response(`id: v-b-${String(seen.length)}\nevent: resync\ndata: {}\n\n`, { headers: { 'Content-Type': 'text/event-stream' } }));
      },
    });

    expect(seen).toEqual([null, 'v-b-1']);
    expect(events.map((e) => e.type)).toEqual(['resync', 'resync']);
  });
});
