import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type { UserView } from '../api/client';
import { ErrorText } from '../ui/forms';
import { usePatchUser } from './api';
import { keepQuotaPatch, limitValue } from './patches';
import { IconButton } from '../ui/IconButton';

/** Kontingent der Behalten-Markierungen (`MaxKeepMarks`, DELETION_RULES §Ausnahmen): 0 = unbegrenzt, Behalten verbieten geht nicht. */
export function KeepQuotaSection({ user }: { readonly user: UserView }) {
  const { t } = useTranslation();
  const id = useId();
  const { patch, error, pending } = usePatchUser(user);
  const [value, setValue] = useState(limitValue(user.maxKeepMarks));
  const [invalid, setInvalid] = useState(false);
  const save = (event: SyntheticEvent) => {
    event.preventDefault();
    const body = keepQuotaPatch(value);
    setInvalid(body === null);
    if (body !== null) patch(body);
  };
  return (
    <form noValidate onSubmit={save}>
      <fieldset className="user-section">
        <legend>{t('admin.users.keeps.title')}</legend>
        <div className="field">
          <label htmlFor={`${id}-max`}>{t('admin.users.keeps.max')}</label>
          <input
            id={`${id}-max`}
            type="number"
            min="0"
            step="1"
            inputMode="numeric"
            aria-describedby={`${id}-hint`}
            placeholder={t('admin.users.limits.unlimited')}
            value={value}
            onChange={(e) => {
              setValue(e.target.value);
            }}
          />
          <span id={`${id}-hint`} className="hint">
            {t('admin.users.keeps.hint')}
          </span>
        </div>
        <IconButton icon="save" label={t('admin.users.limits.save')} submit disabled={pending} />
        {invalid && (
          <p className="error" role="alert">
            {t('admin.users.limits.negative')}
          </p>
        )}
        <ErrorText error={error} />
      </fieldset>
    </form>
  );
}
