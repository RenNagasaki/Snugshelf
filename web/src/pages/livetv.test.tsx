import { cleanup, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../i18n';
import { LiveTvPage } from './livetv';

beforeAll(async () => {
  await initI18n(['de']);
});

afterEach(() => {
  cleanup();
});

describe('Live-TV placeholder', () => {
  it('shows the German heading and the placeholder sentence', () => {
    render(<LiveTvPage />);
    expect(screen.getByRole('heading', { level: 2 }).textContent).toBe('Live-TV');
    expect(screen.getByText('Hier laufen bald deine Sender, mit der Programmübersicht daneben.')).toBeDefined();
  });
});
