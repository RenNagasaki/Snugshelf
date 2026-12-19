import { act, cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useRef, useState, type ReactNode } from 'react';
import { afterEach, describe, expect, it } from 'vitest';
import { useViewMode } from '../player/viewMode';
import { resetModalLockForTests, useModalDialog } from './useModalDialog';

afterEach(() => {
  cleanup();
  resetModalLockForTests();
  document.documentElement.classList.remove('player-window-open');
});

const locked = () => document.documentElement.classList.contains('modal-open');
const windowOpen = () => document.documentElement.classList.contains('player-window-open');

function Dialog({ name, children }: { readonly name: string; readonly children?: ReactNode }) {
  const { ref, close } = useModalDialog();
  return (
    <dialog ref={ref} aria-label={name}>
      <button type="button" onClick={close}>
        {`close ${name}`}
      </button>
      {children}
    </dialog>
  );
}

function Toggle({ name, children }: { readonly name: string; readonly children?: ReactNode }) {
  const [open, setOpen] = useState(false);
  return (
    <>
      <button type="button" onClick={() => { setOpen((o) => !o); }}>
        {`toggle ${name}`}
      </button>
      {open && <Dialog name={name}>{children}</Dialog>}
    </>
  );
}

function PlayerWindow() {
  const stage = useRef<HTMLDivElement>(null);
  const video = useRef<HTMLVideoElement>(null);
  const { mode, setMode } = useViewMode(stage, video);
  return (
    <div ref={stage}>
      <video ref={video} />
      <button type="button" onClick={() => { setMode(mode === 'window' ? 'page' : 'window'); }}>
        window
      </button>
    </div>
  );
}

const click = (name: string) => {
  fireEvent.click(screen.getByRole('button', { name }));
};

describe('useModalDialog', () => {
  it('opens the dialog on mount and locks the page scroll until it unmounts', () => {
    render(<Toggle name="a" />);
    expect(locked()).toBe(false);

    click('toggle a');
    expect(screen.getByRole('dialog', { name: 'a' }).hasAttribute('open')).toBe(true);
    expect(locked()).toBe(true);

    click('toggle a');
    expect(screen.queryByRole('dialog', { name: 'a' })).toBeNull();
    expect(locked()).toBe(false);
  });

  it('keeps the lock while the outer of two nested dialogs is still open', () => {
    render(
      <Toggle name="outer">
        <Toggle name="inner" />
      </Toggle>,
    );
    click('toggle outer');
    click('toggle inner');
    expect(locked()).toBe(true);

    click('toggle inner');
    expect(locked()).toBe(true);

    click('toggle outer');
    expect(locked()).toBe(false);
  });

  it('releases on close() and on a native close, once each, even when the dialog unmounts afterwards', () => {
    render(
      <>
        <Toggle name="a" />
        <Toggle name="b" />
        <Toggle name="c" />
      </>,
    );
    click('toggle a');
    click('toggle b');
    click('toggle c');

    click('close a');
    expect(locked()).toBe(true);
    act(() => {
      screen.getByRole('dialog', { name: 'b', hidden: true }).dispatchEvent(new Event('close'));
    });
    expect(locked()).toBe(true);

    click('toggle a');
    click('toggle b');
    expect(locked()).toBe(true);

    click('toggle c');
    expect(locked()).toBe(false);
  });

  it('leaves the player window mode lock alone and keeps its own lock when the window mode ends', () => {
    render(
      <>
        <PlayerWindow />
        <Toggle name="a" />
      </>,
    );
    click('window');
    click('toggle a');
    expect(windowOpen()).toBe(true);
    expect(locked()).toBe(true);

    click('toggle a');
    expect(windowOpen()).toBe(true);
    expect(locked()).toBe(false);

    click('toggle a');
    click('window');
    expect(windowOpen()).toBe(false);
    expect(locked()).toBe(true);

    click('toggle a');
    expect(locked()).toBe(false);
  });
});
