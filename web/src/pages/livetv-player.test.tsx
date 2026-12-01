import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../i18n';
import { LiveTvPlayerPage } from './livetv-player';

beforeAll(async () => {
  await initI18n(['de']);
});

afterEach(() => {
  cleanup();
});

describe('Live-TV player placeholder', () => {
  it('shows the German heading and the placeholder sentence', () => {
    render(<LiveTvPlayerPage id="c1" />);
    expect(screen.getByRole('heading', { level: 2 }).textContent).toBe('Sender ansehen');
    expect(screen.getByText('Hier läuft bald die aktuelle Sendung dieses Senders.')).toBeDefined();
  });
});
