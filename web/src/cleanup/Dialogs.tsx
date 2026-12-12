import { useEffect, useId, useRef, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { IconButton } from '../ui/IconButton';

/**
 * Bestätigung im UI statt `window.confirm`: Text und zwei Knöpfe an Ort und Stelle, der Fokus springt auf „Bestätigen“.
 * `busy` sperrt beide, solange die Anfrage läuft.
 */
export function Confirm({
  children,
  confirmLabel,
  onConfirm,
  onCancel,
  busy = false,
}: {
  readonly children: ReactNode;
  readonly confirmLabel: string;
  readonly onConfirm: () => void;
  readonly onCancel: () => void;
  readonly busy?: boolean;
}) {
  const { t } = useTranslation();
  const id = useId();
  const confirm = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    confirm.current?.focus();
  }, []);
  return (
    <div className="confirm" role="group" aria-labelledby={id}>
      <div id={id}>{children}</div>
      <div className="actions">
        <button ref={confirm} type="button" className="danger" disabled={busy} onClick={onConfirm}>
          {confirmLabel}
        </button>
        <IconButton icon="cross" label={t('admin.cleanup.cancel')} disabled={busy} onClick={onCancel} />
      </div>
    </div>
  );
}

/** Modaler `<dialog>` (`showModal`: Hintergrund inert, Escape schließt). jsdom kennt `showModal` nicht, dort nur `open`. */
export function Modal({ title, onClose, children }: { readonly title: string; readonly onClose: () => void; readonly children: ReactNode }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const titleId = useId();
  useEffect(() => {
    const element = dialog.current;
    if (element === null) return;
    if (typeof element.showModal === 'function') element.showModal();
    else element.setAttribute('open', '');
    return () => {
      if (element.open && typeof element.close === 'function') element.close();
    };
  }, []);
  return (
    <dialog
      ref={dialog}
      className="cleanup-dialog"
      aria-labelledby={titleId}
      onCancel={(event) => {
        event.preventDefault();
        onClose();
      }}
    >
      <h3 id={titleId}>{title}</h3>
      {children}
    </dialog>
  );
}
