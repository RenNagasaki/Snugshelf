import { useId, useRef, useState, type InputHTMLAttributes, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../api/problem';
import { copyText } from '../platform/secure';
import { IconButton } from './IconButton';

type FieldProps = { readonly label: string } & InputHTMLAttributes<HTMLInputElement>;

export function Field({ label, ...input }: FieldProps) {
  const id = useId();
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <input id={id} {...input} />
    </div>
  );
}

/** Übersetzt den code einer Fehlerantwort (errors.<code>), sonst eine allgemeine Meldung. */
export function useErrorText(): (error: unknown) => string {
  const { t } = useTranslation();
  return (error) => {
    if (error instanceof ApiError) {
      return t(`errors.${error.problem.code}`, { defaultValue: t('errors.generic', { status: error.problem.status }) });
    }
    return t('errors.network');
  };
}

export function ErrorText({ error }: { readonly error: unknown }) {
  const text = useErrorText();
  if (error === null || error === undefined) return null;
  return (
    <p className="error" role="alert">
      {text(error)}
    </p>
  );
}

export function Notice({ children }: { readonly children: ReactNode }) {
  return (
    <p className="notice" role="status">
      {children}
    </p>
  );
}

/**
 * Wert zum Kopieren (Einladungs- oder Reset-Link). Mit Zwischenablage (Secure Context) kopiert der Knopf direkt;
 * ohne markiert er das Feld und zeigt den Hinweis „Strg+C“ (D36).
 */
export function CopyField({ label, value, copyLabel }: { readonly label: string; readonly value: string; readonly copyLabel: string }) {
  const { t } = useTranslation();
  const id = useId();
  const input = useRef<HTMLInputElement>(null);
  const [state, setState] = useState<'idle' | 'copied' | 'manual'>('idle');
  const copy = async () => {
    if (await copyText(value)) {
      setState('copied');
      return;
    }
    input.current?.focus();
    input.current?.select();
    setState('manual');
  };
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <div className="copy">
        <input id={id} ref={input} readOnly value={value} onFocus={(e) => { e.currentTarget.select(); }} />
        <IconButton icon="copy" label={copyLabel} tipAlign="end" onClick={() => void copy()} />
      </div>
      {state === 'copied' && <p role="status">{t('copy.copied')}</p>}
      {state === 'manual' && <p role="status">{t('copy.manual')}</p>}
    </div>
  );
}

/** Zwei Passwortfelder mit Gleichheitsprüfung. */
export function usePasswordPair() {
  const [password, setPassword] = useState('');
  const [repeat, setRepeat] = useState('');
  return { password, setPassword, repeat, setRepeat, matches: password === repeat };
}
