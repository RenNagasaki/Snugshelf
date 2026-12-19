import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../i18n';
import { CopyField } from './forms';
import { iconPaths } from './icons';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('CopyField', () => {
  it('copies through an icon button named by copyLabel', async () => {
    render(<CopyField label="Invitation link" value="https://example.org/#invite=abc" copyLabel="Copy invitation link" />);

    const copy = screen.getByRole('button', { name: 'Copy invitation link' });
    expect(copy.textContent).toBe('');
    expect(copy.getAttribute('data-tip')).toBe('Copy invitation link');
    expect(copy.getAttribute('data-tip-align')).toBe('end');
    expect(copy.querySelector('path')?.getAttribute('d')).toBe(iconPaths.copy);

    fireEvent.click(copy);
    // jsdom has no secure context: copying falls back to the selected field (D36).
    expect(await screen.findByText('Selected – press Ctrl+C (Mac: ⌘+C) to copy.')).toBeDefined();
    expect(document.activeElement).toBe(screen.getByLabelText('Invitation link'));
  });
});
