import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { initI18n } from '../i18n';
import { ConfirmButton } from './ConfirmButton';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

describe('ConfirmButton', () => {
  it('confirms only after the second click, then shows the action again', () => {
    const onConfirm = vi.fn();
    render(<ConfirmButton text="Delete" label="Delete key Script" question="Delete it for good?" confirmLabel="Yes, delete" busy={false} onConfirm={onConfirm} />);

    expect(screen.queryByText('Delete it for good?')).toBeNull();
    fireEvent.click(screen.getByRole('button', { name: 'Delete key Script' }));
    expect(onConfirm).not.toHaveBeenCalled();
    expect(screen.getByText('Delete it for good?')).toBeTruthy();
    fireEvent.click(screen.getByRole('button', { name: 'Yes, delete' }));

    expect(onConfirm).toHaveBeenCalledTimes(1);
    expect(screen.queryByRole('button', { name: 'Yes, delete' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Delete key Script' })).toBeTruthy();
  });

  it('cancel returns to the action without confirming', () => {
    const onConfirm = vi.fn();
    render(<ConfirmButton text="Reset" confirmLabel="Yes, reset" busy={false} onConfirm={onConfirm} />);

    fireEvent.click(screen.getByRole('button', { name: 'Reset' }));
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));

    expect(onConfirm).not.toHaveBeenCalled();
    expect(screen.queryByRole('button', { name: 'Yes, reset' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Reset' })).toBeTruthy();
  });

  it('locks the confirm button while busy', () => {
    const onConfirm = vi.fn();
    render(<ConfirmButton text="Revoke" confirmLabel="Revoke now" busy onConfirm={onConfirm} />);

    fireEvent.click(screen.getByRole('button', { name: 'Revoke' }));
    const confirm = screen.getByRole('button', { name: 'Revoke now' });
    fireEvent.click(confirm);

    expect((confirm as HTMLButtonElement).disabled).toBe(true);
    expect(onConfirm).not.toHaveBeenCalled();
  });
});
