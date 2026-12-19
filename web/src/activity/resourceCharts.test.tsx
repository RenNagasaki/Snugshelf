import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import type { components } from '../api/schema.gen';
import { initI18n } from '../i18n';
import { chartX, linePath } from '../ui/charts';
import { ResourceChartsView } from './ResourceCharts';

type ResourceSample = components['schemas']['ResourceSample'];

function sample(at: string, cpu: number, over: Partial<ResourceSample> = {}): ResourceSample {
  return {
    at, cpuPercent: cpu, memoryBytes: 600_000_000, sentLocalBytesPerSecond: 2_500_000, sentRemoteBytesPerSecond: 125_000,
    gpuPercent: null, gpuEncoderPercent: null, gpuDecoderPercent: null, gpuMemoryBytes: null, ...over,
  };
}

const samples = [sample('2026-11-27T12:00:00Z', 10), sample('2026-11-27T12:00:02Z', 40)];
const usage = { intervalSeconds: 2, cpuCores: 4, memoryLimitBytes: 8_000_000_000, gpu: null, gpuUnavailable: 'notConfigured', samples };

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const figure = (name: string) => screen.getByRole('figure', { name });

describe('Diagramme des Dashboards', () => {
  it('Legende zeigt die neueste Messung je Linie', () => {
    render(<ResourceChartsView usage={usage} />);

    expect(within(figure('CPU')).getByText('40%')).toBeDefined();
    expect(within(figure('CPU')).getByText('Snugshelf with FFmpeg, share of 4 cores')).toBeDefined();
    expect(within(figure('Memory')).getByText('600 MB')).toBeDefined();
    expect(within(figure('Memory')).getByText('Snugshelf with FFmpeg, limit 8 GB')).toBeDefined();
    const bandwidth = figure('Bandwidth');
    expect(within(bandwidth).getByText('20 Mbit/s')).toBeDefined();
    expect(within(bandwidth).getByText('1 Mbit/s')).toBeDefined();
  });

  it('Pfeiltasten wandern zur älteren Messung, Escape zurück zur neuesten', () => {
    render(<ResourceChartsView usage={usage} />);
    const plot = within(figure('CPU')).getByRole('img');

    fireEvent.keyDown(plot, { key: 'ArrowLeft' });
    expect(within(figure('CPU')).getByText('10%')).toBeDefined();
    expect(within(figure('CPU')).getByText(new Date('2026-11-27T12:00:00Z').toLocaleTimeString('en'))).toBeDefined();

    fireEvent.keyDown(plot, { key: 'ArrowLeft' });
    expect(within(figure('CPU')).getByText('10%')).toBeDefined();

    fireEvent.keyDown(plot, { key: 'Escape' });
    expect(within(figure('CPU')).getByText('40%')).toBeDefined();
  });

  it('ohne GPU steht der Grund statt eines Diagramms', () => {
    render(<ResourceChartsView usage={{ ...usage, gpuUnavailable: 'unsupported' }} />);

    expect(screen.getByText('Usage is only available for NVIDIA GPUs (NVENC).')).toBeDefined();
    expect(screen.queryByRole('figure', { name: 'GPU' })).toBeNull();
  });

  it('mit GPU drei Linien, fehlende Werte als Strich', () => {
    const gpuSamples = [sample('2026-11-27T12:00:00Z', 5, { gpuPercent: 30, gpuEncoderPercent: 55, gpuDecoderPercent: null })];
    render(<ResourceChartsView usage={{ ...usage, gpu: { name: 'RTX 3060', memoryTotalBytes: 12_000_000_000 }, gpuUnavailable: null, samples: gpuSamples }} />);
    const gpu = figure('GPU');

    expect(within(gpu).getByText('RTX 3060, whole device, 12 GB video memory')).toBeDefined();
    expect(within(gpu).getByText('30%')).toBeDefined();
    expect(within(gpu).getByText('55%')).toBeDefined();
    expect(within(gpu).getByText('–')).toBeDefined();
  });

  it('Tabelle erst nach dem Aufklappen, neueste Messung zuerst', () => {
    const { container } = render(<ResourceChartsView usage={usage} />);
    expect(screen.queryByRole('table')).toBeNull();

    const details = container.querySelector('details');
    if (details === null) throw new Error('details fehlt');
    details.open = true;
    fireEvent(details, new Event('toggle'));

    const rows = within(screen.getByRole('table')).getAllByRole('row').slice(1);
    expect(rows.map((r) => within(r).getAllByRole('cell')[0]?.textContent)).toEqual(['40%', '10%']);
  });

  it('ohne Messungen ein Hinweis und keine Tabelle', () => {
    render(<ResourceChartsView usage={{ ...usage, samples: [] }} />);

    expect(within(figure('CPU')).getByText('No measurements yet, the first appear after a few seconds.')).toBeDefined();
    expect(screen.queryByText('Show as table')).toBeNull();
  });
});

describe('Linienpfad', () => {
  it('neueste Messung rechts, kurzer Verlauf rechtsbündig', () => {
    expect(chartX(1, 2, 300)).toBe(600);
    expect(chartX(0, 2, 300)).toBeCloseTo((298 / 299) * 600);
    expect(chartX(0, 300, 300)).toBe(0);
  });

  it('Lücken bei null, Werte über max am oberen Rand, unter 0 am unteren', () => {
    expect(linePath([50, null, 200, -5], 4, 100)).toBe('M0.0,80.0 M400.0,0.0 L600.0,160.0');
  });
});
