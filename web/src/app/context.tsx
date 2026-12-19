import { createContext, useContext, useEffect, useSyncExternalStore, type ReactNode } from 'react';
import type { ApiClient } from '../api/client';
import type { AuthSession, AuthState } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';

export interface AppServices {
  readonly baseUrl: string;
  readonly session: AuthSession;
  readonly api: ApiClient;
  readonly events: EventHub;
}

const ServicesContext = createContext<AppServices | null>(null);

export function ServicesProvider({ services, children }: { services: AppServices; children: ReactNode }) {
  return <ServicesContext.Provider value={services}>{children}</ServicesContext.Provider>;
}

export function useServices(): AppServices {
  const services = useContext(ServicesContext);
  if (services === null) throw new Error('ServicesProvider fehlt');
  return services;
}

export function useAuth(): AuthState {
  const { session } = useServices();
  return useSyncExternalStore(session.subscribe, session.getState);
}

/** Ruft handler für jedes Event des Typs (über den führenden Tab oder den eigenen Stream). */
export function useServerEvent(type: string, handler: (event: ServerEvent) => void): void {
  const { events } = useServices();
  useEffect(
    () =>
      events.subscribe((event) => {
        if (event.type === type) handler(event);
      }),
    [events, type, handler],
  );
}
