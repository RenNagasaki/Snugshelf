import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { act, render, screen } from '@testing-library/react';
import { beforeAll, describe, expect, it } from 'vitest';
import { createApiClient } from '../api/client';
import { ServicesProvider, type AppServices } from '../app/context';
import type { AuthSession } from '../auth/session';
import type { EventHub } from '../events/eventHub';
import type { ServerEvent } from '../events/sse';
import { initI18n } from '../i18n';
import { JobStatus } from './jobStatus';
import type { JobView } from './jobs';

const queued: JobView = {
  id: 'job-1',
  kind: 'scan',
  state: 'queued',
  targetType: 'Library',
  targetId: 'lib-1',
  progress: null,
  createdAt: '2026-11-20T10:00:00Z',
  startedAt: null,
  finishedAt: null,
  error: null,
  result: null,
};

function services(listeners: Set<(event: ServerEvent) => void>): AppServices {
  const api = createApiClient({
    baseUrl: 'http://test',
    fetch: () => Promise.resolve(new Response(JSON.stringify(queued), { status: 200, headers: { 'Content-Type': 'application/json' } })),
  });
  const events = {
    subscribe: (listener: (event: ServerEvent) => void) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
  } as unknown as EventHub;
  return { baseUrl: '', session: {} as unknown as AuthSession, api, events };
}

describe('JobStatus', () => {
  beforeAll(async () => {
    await initI18n(['en']);
  });

  it('zeigt den abgerufenen Stand und danach jeden Stand aus dem SSE-Event job', async () => {
    const listeners = new Set<(event: ServerEvent) => void>();
    const send = (job: JobView) => {
      act(() => {
        for (const l of listeners) l({ id: undefined, type: 'job', data: JSON.stringify(job) });
      });
    };
    render(
      <ServicesProvider services={services(listeners)}>
        <QueryClientProvider client={new QueryClient()}>
          <JobStatus id="job-1" label="Scan" />
        </QueryClientProvider>
      </ServicesProvider>,
    );
    expect(await screen.findByText('Queued')).toBeDefined();

    send({ ...queued, state: 'running', progress: 0.4 });
    expect(screen.getByText('Running')).toBeDefined();
    expect(screen.getByRole('progressbar', { name: 'Progress of Scan' }).getAttribute('value')).toBe('40');

    // Fremde Jobs ändern nichts.
    send({ ...queued, id: 'other', state: 'failed' });
    expect(screen.getByText('Running')).toBeDefined();

    send({ ...queued, state: 'failed', error: 'scan.mass_loss', result: { 'files-missing': 3 } });
    expect(screen.getByText('Failed')).toBeDefined();
    expect(screen.getByText(/too many files are missing/)).toBeDefined();
    expect(screen.getByText('files-missing: 3')).toBeDefined();
  });
});
