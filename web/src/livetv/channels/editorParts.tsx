import { useId, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../../api/problem';
import { ErrorText, useErrorText } from '../../ui/forms';
import { fieldOf } from '../fieldErrors';
import type { FormError } from './channelForm';

/** Status of a query error, `null` for other failures (network). */
export const statusOf = (error: unknown): number | null => (error instanceof ApiError ? error.problem.status : null);

/** Code of an API error, `null` otherwise. */
export const codeOf = (error: unknown): string | null => (error instanceof ApiError ? error.problem.code : null);

/**
 * Baseline of an editor (W-9): the view as it was when the form opened or last saved, the form built from it and the
 * version of the editor's own last save. A refetch never replaces the baseline; only a greater, foreign version marks
 * a change in the meantime (not while a save is pending).
 */
export function useBaseline<V extends { readonly version: number | string }, F>(live: V | undefined, toForm: (view: V) => F, pending: boolean) {
  const [state, setState] = useState<{ readonly baseline: V; readonly form: F } | null>(null);
  const [own, setOwn] = useState<string | null>(null);
  if (state === null && live !== undefined) setState({ baseline: live, form: toForm(live) });
  const reset = (view: V) => {
    setState({ baseline: view, form: toForm(view) });
  };
  const changed =
    state !== null &&
    live !== undefined &&
    !pending &&
    Number(live.version) > Number(state.baseline.version) &&
    String(live.version) !== own;
  return {
    baseline: state?.baseline ?? null,
    form: state?.form ?? null,
    setForm: (update: (form: F) => F) => {
      setState((current) => (current === null ? current : { ...current, form: update(current.form) }));
    },
    saved: (view: V) => {
      setOwn(String(view.version));
      reset(view);
    },
    reset,
    changed,
  };
}

/**
 * Message of the input at `path`: a failed client rule, the server's problem naming that field, or `extra` codes the
 * input owns without a field (409 `channel.number_taken` at the number).
 */
export function useFieldMessages(clientError: FormError | null, serverError: unknown, extra: Readonly<Record<string, string>> = {}) {
  const { t } = useTranslation();
  const errorText = useErrorText();
  const serverField = fieldOf(serverError) ?? (codeOf(serverError) === null ? null : (extra[codeOf(serverError) ?? ''] ?? null));
  return {
    at: (path: string): string | null => {
      if (clientError !== null) return clientError.field === path ? t(clientError.key) : null;
      return serverField === path ? errorText(serverError) : null;
    },
    /** The server error when no input shows it. */
    unplaced: clientError === null && serverField === null ? serverError : null,
  };
}

interface ControlProps {
  readonly id: string;
  readonly 'aria-invalid'?: true;
  readonly 'aria-describedby'?: string;
}

/** Label, input and its error or hint; the input is rendered by `children` with the ids it needs. */
export function FieldRow({
  label,
  error,
  hint,
  children,
}: {
  readonly label: ReactNode;
  readonly error?: string | null;
  readonly hint?: ReactNode;
  readonly children: (props: ControlProps) => ReactNode;
}) {
  const id = useId();
  const described = [error ? `${id}-error` : null, hint === undefined ? null : `${id}-hint`].filter((x) => x !== null).join(' ');
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      {children({ id, ...(error ? { 'aria-invalid': true as const } : {}), ...(described === '' ? {} : { 'aria-describedby': described }) })}
      {hint !== undefined && (
        <p id={`${id}-hint`} className="hint">
          {hint}
        </p>
      )}
      {error ? (
        <p id={`${id}-error`} className="error" role="alert">
          {error}
        </p>
      ) : null}
    </div>
  );
}

/** "Changed in the meantime" with the reload action (also after a 409 version conflict). */
export function ChangedNotice({ text, onReload, error }: { readonly text: string; readonly onReload: () => void; readonly error?: unknown }) {
  const { t } = useTranslation();
  return (
    <div className="livetv-changed">
      {error === undefined ? <p role="alert">{text}</p> : <ErrorText error={error} />}
      <button type="button" onClick={onReload}>
        {t('livetv.channel.reload')}
      </button>
    </div>
  );
}

/** A destructive action behind an inline confirmation (no `window.confirm`). */
export function ConfirmAction({
  label,
  question,
  confirmLabel,
  pending,
  onConfirm,
}: {
  readonly label: string;
  readonly question: string;
  readonly confirmLabel: string;
  readonly pending: boolean;
  readonly onConfirm: () => void;
}) {
  const { t } = useTranslation();
  const [asking, setAsking] = useState(false);
  if (!asking) {
    return (
      <button type="button" className="danger" onClick={() => { setAsking(true); }}>
        {label}
      </button>
    );
  }
  return (
    <span className="confirm">
      <span>{question}</span>
      <button type="button" className="danger" disabled={pending} onClick={onConfirm}>
        {confirmLabel}
      </button>
      <button type="button" onClick={() => { setAsking(false); }}>
        {t('actions.cancel')}
      </button>
    </span>
  );
}

/**
 * Screen instead of an editor: 404 -> `channel.not_found`, `canEdit: false` or 403 -> `channel.edit_forbidden`, other
 * errors without data through `ErrorText`; `null` when the editor may render (a failed background refetch keeps it).
 */
export function gateScreen(error: unknown, canEdit: boolean | undefined, hasData: boolean): ReactNode {
  const status = statusOf(error);
  if (status === 404) return <ForbiddenOrMissing code="channel.not_found" />;
  if (status === 403 || canEdit === false) return <ForbiddenOrMissing code="channel.edit_forbidden" />;
  if (error !== null && error !== undefined && !hasData) return <ErrorText error={error} />;
  return null;
}

function ForbiddenOrMissing({ code }: { readonly code: string }) {
  const { t } = useTranslation();
  return (
    <p className="livetv-gate" data-gate={code}>
      {t(`errors.${code}`)}
    </p>
  );
}
