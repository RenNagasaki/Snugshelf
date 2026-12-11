import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import type { UserView } from '../api/client';
import { ErrorText } from '../ui/forms';
import { usePatchUser } from './api';
import { AgeOptions } from './parts';
import { maxAgePatch, maxAgeValue } from './patches';

/** Altersfreigabe eines Users (Plan `m2-state`, `PATCH /users/{id}`): `maxAge` und `unratedPolicy`, jede Auswahl speichert sofort. */
export function AgeRatingSection({ user }: { readonly user: UserView }) {
  const { t } = useTranslation();
  const id = useId();
  const { patch, error } = usePatchUser(user);
  return (
    <fieldset className="user-section">
      <legend>{t('admin.users.maxAge')}</legend>
      <div className="user-fields">
        <div className="field">
          <label htmlFor={`${id}-max`}>{t('admin.users.maxAgeLimit')}</label>
          <select
            id={`${id}-max`}
            value={maxAgeValue(user.maxAge)}
            onChange={(e) => {
              patch(maxAgePatch(e.target.value));
            }}
          >
            <AgeOptions />
          </select>
        </div>
        <div className="field">
          <label htmlFor={`${id}-unrated`}>{t('admin.users.unrated')}</label>
          <select
            id={`${id}-unrated`}
            value={user.unratedPolicy}
            onChange={(e) => {
              patch({ unratedPolicy: e.target.value });
            }}
          >
            <option value="show">{t('admin.users.unratedShow')}</option>
            <option value="hide">{t('admin.users.unratedHide')}</option>
          </select>
        </div>
      </div>
      <ErrorText error={error} />
    </fieldset>
  );
}
