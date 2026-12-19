import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { IconButton } from './IconButton';
import type { IconName } from './icons';

/**
 * Destructive action in two steps (no `window.confirm`, CSP): the first click shows the optional `question`, the
 * confirm button and a cancel button in place. `label` names the target for screen readers when `text` alone is
 * ambiguous (one button per table row). `busy` locks the confirm button while the request runs. With `icon` the first
 * step is an icon button named `label ?? text`; `tip` and `tipAlign` place its tooltip.
 */
export function ConfirmButton({
  text,
  label,
  question,
  confirmLabel,
  busy,
  onConfirm,
  icon,
  tip,
  tipAlign,
}: {
  readonly text: string;
  readonly label?: string;
  readonly question?: string;
  readonly confirmLabel: string;
  readonly busy: boolean;
  readonly onConfirm: () => void;
  readonly icon?: IconName;
  readonly tip?: 'above' | 'below';
  readonly tipAlign?: 'start' | 'end';
}) {
  const { t } = useTranslation();
  const [asking, setAsking] = useState(false);
  const trigger = useRef<HTMLButtonElement>(null);
  const refocus = useRef(false);
  useEffect(() => {
    if (asking || !refocus.current) return;
    refocus.current = false;
    trigger.current?.focus();
  }, [asking]);
  const back = () => {
    refocus.current = true;
    setAsking(false);
  };
  if (!asking) {
    const ask = () => { setAsking(true); };
    return icon === undefined ? (
      <button ref={trigger} type="button" className="danger" aria-label={label} onClick={ask}>
        {text}
      </button>
    ) : (
      <IconButton ref={trigger} icon={icon} tone="danger" label={label ?? text} tip={tip} tipAlign={tipAlign} onClick={ask} />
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
          back();
          onConfirm();
        }}
      >
        {confirmLabel}
      </button>
      <IconButton icon="cross" label={t('actions.cancel')} tip={tip} tipAlign={tipAlign} onClick={back} />
    </span>
  );
}
