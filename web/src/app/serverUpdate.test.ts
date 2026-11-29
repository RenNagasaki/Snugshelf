import { describe, expect, it, vi } from 'vitest';
import type { ServerEvent } from '../events/sse';
import { bindServerUpdate, type UpdateRouter } from './serverUpdate';

function setup() {
  let emit: (event: ServerEvent) => void = () => undefined;
  let navigate: Parameters<UpdateRouter['subscribe']>[1] = () => undefined;
  const events = {
    subscribe: (listener: (event: ServerEvent) => void) => {
      emit = listener;
      return () => undefined;
    },
  };
  const router: UpdateRouter = {
    subscribe: (_event, listener) => {
      navigate = listener;
      return () => undefined;
    },
  };
  const load = vi.fn<(href: string) => void>();
  bindServerUpdate(events, router, load);
  return {
    load,
    event: (type: string) => {
      emit({ id: undefined, type, data: '{}' });
    },
    go: (publicHref: string, pathChanged = true) => {
      navigate({ toLocation: { publicHref }, pathChanged });
    },
  };
}

describe('server-updated (D128 Stufe 5)', () => {
  it('lädt nicht sofort neu, erst der nächste Seitenwechsel holt das neue Dokument', () => {
    const s = setup();
    s.event('server-updated');
    expect(s.load).not.toHaveBeenCalled();
    s.go('/base/item/42');
    expect(s.load).toHaveBeenCalledExactlyOnceWith('/base/item/42');
  });

  it('ohne Update bleibt jeder Seitenwechsel in der SPA', () => {
    const s = setup();
    s.event('resync');
    s.go('/base/item/42');
    expect(s.load).not.toHaveBeenCalled();
  });

  it('nur Suchparameter geändert (Filter, Reiter) zählt nicht als Seitenwechsel', () => {
    const s = setup();
    s.event('server-updated');
    s.go('/base/library/1?sort=year', false);
    expect(s.load).not.toHaveBeenCalled();
    s.go('/base/', true);
    expect(s.load).toHaveBeenCalledExactlyOnceWith('/base/');
  });
});
