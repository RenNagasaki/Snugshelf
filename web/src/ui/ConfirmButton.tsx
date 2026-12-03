import { useState } from 'react';
import { useTranslation } from 'react-i18next';

/**
 * Destructive action in two steps (no `window.confirm`, CSP): the first click shows the optional `question`, the
 * confirm button and a cancel button in place. `label` names the target for screen readers when `text` alone is
 * ambiguous (one button per table row). `busy` locks the confirm button while the request runs.
 */
export function ConfirmButton({
  text,
  label,
  question,
  confirmLabel,
  busy,
  onConfirm,
}: {
  readonly text: string;
  readonly label?: string;
  readonly question?: string;
  readonly confirmLabel: string;
  readonly busy: boolean;
  readonly onConfirm: () => void;
}) {
  const { t } = useTranslation();
  const [asking, setAsking] = useState(false);
  if (!asking) {
    return (
      <button type="button" className="danger" aria-label={label} onClick={() => { setAsking(true); }}>
        {text}
      </button>
    );
  }
  return (
    <span className="confirm">
      {question !== undefined && <span>{question}</span>}
      <button
        type="button"
        className="danger"
        disabled={busy}
        onClick={() => {
          setAsking(false);
          onConfirm();
        }}
      >
        {confirmLabel}
      </button>
      <button type="button" onClick={() => { setAsking(false); }}>
        {t('actions.cancel')}
      </button>
    </span>
  );
}
