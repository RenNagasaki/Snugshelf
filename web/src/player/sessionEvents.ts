import type { ServerEvent } from '../events/sse';
import type { SessionEndReason } from './playbackMachine';

/** Client-Event-Typen der Wiedergabe (`ClientEventTypes` im Server, Review N-2: `eventHub.ts` bleibt unverändert). */
export const PlaybackEventTypes = {
  session: 'session',
  progress: 'progress',
} as const;

/** Nutzlast von `session` (`SessionClientEvent`): gestartet, aktiv, ruhend oder beendet mit `endReason`. */
export interface SessionEventData {
  readonly sessionId: string;
  readonly userId: string;
  readonly itemId: string;
  readonly state: 'active' | 'dormant' | 'ended';
  readonly endReason: SessionEndReason | null;
}

/** Liest ein `session`-Event, `undefined` bei anderer Form. */
export function parseSessionEvent(event: ServerEvent): SessionEventData | undefined {
  if (event.type !== PlaybackEventTypes.session) return undefined;
  try {
    const data = JSON.parse(event.data) as Partial<SessionEventData> | null;
    if (data === null || typeof data.sessionId !== 'string' || typeof data.state !== 'string') return undefined;
    return {
      sessionId: data.sessionId,
      userId: data.userId ?? '',
      itemId: data.itemId ?? '',
      state: data.state,
      endReason: data.endReason ?? null,
    };
  } catch {
    return undefined;
  }
}
