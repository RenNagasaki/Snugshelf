import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { initI18n } from '../i18n';
import { ConfirmButton } from './ConfirmButton';
import { iconPaths } from './icons';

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

  it('cancel returns focus to the first-step button', () => {
    render(<ConfirmButton text="Reset" confirmLabel="Yes, reset" busy={false} onConfirm={vi.fn()} />);

    fireEvent.click(screen.getByRole('button', { name: 'Reset' }));
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }));

    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Reset' }));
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

  it('with an icon shows an icon-only first step named by the label', () => {
    const onConfirm = vi.fn();
    render(<ConfirmButton icon="trash" text="Delete" label="Delete API key k1" confirmLabel="Yes, delete" busy={false} onConfirm={onConfirm} />);

    const first = screen.getByRole('button', { name: 'Delete API key k1' });
    expect(first.textContent).toBe('');
    expect(first.className).toBe('icon-button danger');
    expect(first.getAttribute('data-tip')).toBe('Delete API key k1');
    expect(first.querySelector('path')?.getAttribute('d')).toBe(iconPaths.trash);

    fireEvent.click(first);
    expect(screen.getByRole('button', { name: 'Yes, delete' }).textContent).toBe('Yes, delete');
    const cancel = screen.getByRole('button', { name: 'Cancel' });
    expect([cancel.textContent, cancel.getAttribute('data-tip'), cancel.querySelector('path')?.getAttribute('d')]).toEqual(['', 'Cancel', iconPaths.cross]);
    fireEvent.click(cancel);
    expect(onConfirm).not.toHaveBeenCalled();
    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Delete API key k1' }));

    fireEvent.click(screen.getByRole('button', { name: 'Delete API key k1' }));
    fireEvent.click(screen.getByRole('button', { name: 'Yes, delete' }));
    expect(onConfirm).toHaveBeenCalledTimes(1);
  });

  it('with an icon and no label is named by the text and places the tooltip', () => {
    render(<ConfirmButton icon="trash" text="Delete" tip="below" tipAlign="end" confirmLabel="Yes, delete" busy={false} onConfirm={vi.fn()} />);

    const first = screen.getByRole('button', { name: 'Delete' });
    expect(first.getAttribute('data-tip-pos')).toBe('below');
    expect(first.getAttribute('data-tip-align')).toBe('end');
  });

  it('confirm returns focus to the first step while it stays mounted', () => {
    render(<ConfirmButton icon="trash" text="Delete" confirmLabel="Yes, delete" busy={false} onConfirm={vi.fn()} />);

    fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
    fireEvent.click(screen.getByRole('button', { name: 'Yes, delete' }));

    expect(document.activeElement).toBe(screen.getByRole('button', { name: 'Delete' }));
  });

  it('confirm that removes the row leaves focus to the caller', () => {
    function Row() {
      const [shown, setShown] = useState(true);
      return (
        <div>
          <button type="button">Elsewhere</button>
          {shown && <ConfirmButton icon="trash" text="Delete" confirmLabel="Yes, delete" busy={false} onConfirm={() => { setShown(false); }} />}
        </div>
      );
    }
    render(<Row />);

    fireEvent.click(screen.getByRole('button', { name: 'Delete' }));
    fireEvent.click(screen.getByRole('button', { name: 'Yes, delete' }));

    expect(screen.queryByRole('button', { name: 'Delete' })).toBeNull();
    expect(document.activeElement).toBe(document.body);
  });
});
