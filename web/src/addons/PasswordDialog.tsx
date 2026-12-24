import { useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { Modal } from '../cleanup/Dialogs';
import { ErrorText, Field } from '../ui/forms';
import { IconButton } from '../ui/IconButton';

/**
 * A modal step confirmed by the admin's own password (restart, confirm as unsigned, delete data). `ready` holds the
 * submit back until the extra input in `children` is complete; the submit is a text button because it states the
 * consequence.
 */
export function PasswordDialog({
  title,
  children,
  submitLabel,
  danger = false,
  ready = true,
  busy,
  error,
  onSubmit,
  onClose,
}: {
  readonly title: string;
  readonly children?: ReactNode;
  readonly submitLabel: string;
  readonly danger?: boolean;
  readonly ready?: boolean;
  readonly busy: boolean;
  readonly error: unknown;
  readonly onSubmit: (password: string) => void;
  readonly onClose: () => void;
}) {
  const { t } = useTranslation();
  const [password, setPassword] = useState('');
  const complete = ready && password !== '';
  return (
    <Modal title={title} onClose={onClose}>
      <form
        className="addon-dialog"
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          if (complete && !busy) onSubmit(password);
        }}
      >
        {children}
        <Field
          label={t('admin.addons.password')}
          type="password"
          autoComplete="current-password"
          value={password}
          onChange={(e) => {
            setPassword(e.target.value);
          }}
        />
        <ErrorText error={error} />
        <div className="actions">
          <button type="submit" className={danger ? 'danger' : undefined} disabled={!complete || busy}>
            {submitLabel}
          </button>
          <IconButton icon="cross" label={t('actions.cancel')} onClick={onClose} />
        </div>
      </form>
    </Modal>
  );
}
