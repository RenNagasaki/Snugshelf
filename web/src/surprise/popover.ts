import { useCallback, useEffect, useId, useRef, useState, type FocusEvent, type KeyboardEvent } from 'react';

const focusable = 'select, input, button:not([disabled]), a[href], [tabindex]:not([tabindex="-1"])';

// A click on plain text focuses the nearest `tabindex="-1"` container (`main`): that is no place the person chose.
function isControlOutside(box: HTMLElement | null, target: EventTarget | null): boolean {
  return target instanceof HTMLElement && target !== document.body && target.tabIndex >= 0 && box?.contains(target) !== true;
}

/**
 * Non-modal popover next to its toggle: opening moves the focus to its first control, Escape and a click outside
 * close it and give the focus back to the toggle; tabbing out of it closes it and leaves the focus where it went.
 */
export function usePopover() {
  const [open, setOpen] = useState(false);
  const boxRef = useRef<HTMLDivElement>(null);
  const panelRef = useRef<HTMLDivElement>(null);
  const toggleRef = useRef<HTMLButtonElement>(null);
  const panelId = useId();

  const close = useCallback((returnFocus: boolean) => {
    setOpen(false);
    if (returnFocus) toggleRef.current?.focus();
  }, []);

  useEffect(() => {
    if (!open) return;
    const panel = panelRef.current;
    (panel?.querySelector<HTMLElement>(focusable) ?? panel)?.focus();
    // `click`, not `pointerdown`: by then the browser has moved the focus, so a click on another control keeps it there.
    const outside = (event: MouseEvent) => {
      if (!(event.target instanceof Node) || boxRef.current?.contains(event.target) === true) return;
      close(!isControlOutside(boxRef.current, document.activeElement));
    };
    document.addEventListener('click', outside);
    return () => {
      document.removeEventListener('click', outside);
    };
  }, [open, close]);

  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'Escape' && open) {
      event.stopPropagation();
      close(true);
    }
  };
  const onBlur = (event: FocusEvent) => {
    if (open && isControlOutside(boxRef.current, event.relatedTarget)) close(false);
  };
  const onToggle = () => {
    setOpen((v) => !v);
  };
  return { open, panelId, boxRef, panelRef, toggleRef, onKeyDown, onBlur, onToggle };
}
