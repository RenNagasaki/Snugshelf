import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import type { UserView } from '../api/client';
import { ErrorText } from '../ui/forms';
import { usePatchUser } from './api';
import { limitsPatch, limitValue, megabit } from './patches';
import { IconButton } from '../ui/IconButton';

/** Wiedergabe-Limits eines Users (M3, `MaxStreams`, `MaxTranscodes`, `MaxRemoteBitrate`, D30), leer = unbegrenzt. */
export function LimitsSection({ user }: { readonly user: UserView }) {
  const { t } = useTranslation();
  const id = useId();
  const { patch, error, pending } = usePatchUser(user);
  const [streams, setStreams] = useState(limitValue(user.maxStreams));
  const [transcodes, setTranscodes] = useState(limitValue(user.maxTranscodes));
  const [remote, setRemote] = useState(limitValue(user.maxRemoteBitrate, megabit));
  const [invalid, setInvalid] = useState(false);
  const save = (event: SyntheticEvent) => {
    event.preventDefault();
    const body = limitsPatch(streams, transcodes, remote);
    setInvalid(body === null);
    if (body !== null) patch(body);
  };
  const field = (key: string, label: string, value: string, set: (v: string) => void, step = '1') => (
    <div className="field">
      <label htmlFor={`${id}-${key}`}>{label}</label>
      <input
        id={`${id}-${key}`}
        type="number"
        min="0"
        step={step}
        inputMode="decimal"
        placeholder={t('admin.users.limits.unlimited')}
        value={value}
        onChange={(e) => {
          set(e.target.value);
        }}
      />
    </div>
  );
  return (
    <form noValidate onSubmit={save}>
      <fieldset className="user-section">
        <legend>{t('admin.users.limits.title')}</legend>
        <div className="user-fields">
          {field('streams', t('admin.users.limits.streams'), streams, setStreams)}
          {field('transcodes', t('admin.users.limits.transcodes'), transcodes, setTranscodes)}
          {field('remote', t('admin.users.limits.remote'), remote, setRemote, 'any')}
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
