import { useEffect, useRef } from 'react';

/**
 * Focus back to the opening button once a panel or dialog it opened has closed: `arm()` before closing. The focus
 * waits for the render after the close, while a modal dialog still keeps the rest of the page inert.
 */
export function useFocusReturn(open: boolean) {
  const ref = useRef<HTMLButtonElement>(null);
  const armed = useRef(false);
  useEffect(() => {
    if (open || !armed.current) return;
    armed.current = false;
    ref.current?.focus();
  }, [open]);
  return {
    ref,
    arm: () => {
      armed.current = true;
    },
  };
}
