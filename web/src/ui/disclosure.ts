import { useEffect, useId, useRef, useState, type KeyboardEvent, type MouseEvent } from 'react';

/**
 * Aufklappmenü als Disclosure (kein ARIA-Menü, es enthält Links und Knöpfe): Escape schließt und fokussiert den
 * Knopf, ein Klick daneben schließt, ein Link darin ebenfalls (der Klick bubbelt vom Link herauf).
 */
export function useDisclosure() {
  const [open, setOpen] = useState(false);
  const boxRef = useRef<HTMLDivElement>(null);
  const toggleRef = useRef<HTMLButtonElement>(null);
  const menuId = useId();
  useEffect(() => {
    if (!open) return;
    const outside = (event: PointerEvent) => {
      if (event.target instanceof Node && boxRef.current?.contains(event.target) !== true) setOpen(false);
    };
    document.addEventListener('pointerdown', outside);
    return () => {
      document.removeEventListener('pointerdown', outside);
    };
  }, [open]);
  const onKeyDown = (event: KeyboardEvent) => {
    if (event.key === 'Escape' && open) {
      setOpen(false);
      toggleRef.current?.focus();
    }
  };
  const onToggle = () => {
    setOpen((v) => !v);
  };
  const onMenuClick = (event: MouseEvent) => {
    if (event.target instanceof Element && event.target.closest('a') !== null) setOpen(false);
  };
  return { open, menuId, boxRef, toggleRef, onKeyDown, onToggle, onMenuClick };
}
