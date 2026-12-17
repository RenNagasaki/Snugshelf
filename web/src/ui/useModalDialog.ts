import { useCallback, useEffect, useRef, type RefObject } from 'react';

const modalOpenClass = 'modal-open';
let openModals = 0;

function acquireScrollLock(): () => void {
  openModals += 1;
  document.documentElement.classList.add(modalOpenClass);
  let held = true;
  return () => {
    if (!held) return;
    held = false;
    openModals -= 1;
    if (openModals === 0) document.documentElement.classList.remove(modalOpenClass);
  };
}

/**
 * Opens the `<dialog>` behind `ref` as a modal on mount (`showModal`: background inert, Escape fires `cancel`) and
 * locks the page scroll (`<html class="modal-open">`) while any modal dialog is open. The lock is counted, so nested
 * dialogs keep it until the last one closes, and it is independent of the player's `player-window-open`. It is
 * released when the dialog closes (`close()`, a native close) or unmounts.
 */
export function useModalDialog(): { readonly ref: RefObject<HTMLDialogElement | null>; readonly close: () => void } {
  const ref = useRef<HTMLDialogElement>(null);
  const release = useRef<(() => void) | null>(null);

  useEffect(() => {
    const element = ref.current;
    if (element === null) return;
    // jsdom has no showModal: only set it open there.
    if (typeof element.showModal === 'function') element.showModal();
    else element.setAttribute('open', '');
    const unlock = acquireScrollLock();
    release.current = unlock;
    element.addEventListener('close', unlock);
    return () => {
      element.removeEventListener('close', unlock);
      if (element.open && typeof element.close === 'function') element.close();
      unlock();
      release.current = null;
    };
  }, []);

  const close = useCallback(() => {
    const element = ref.current;
    if (element?.open === true && typeof element.close === 'function') element.close();
    release.current?.();
  }, []);

  return { ref, close };
}

export function resetModalLockForTests(): void {
  openModals = 0;
  document.documentElement.classList.remove(modalOpenClass);
}
