import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useId, useRef, useState, type KeyboardEvent, type ReactNode, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { ApiError } from '../api/problem';
import { unwrap } from '../api/client';
import { useAuth, useServices } from '../app/context';
import type { ItemSlotProps } from '../item/slots';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { itemKeys, type ItemDetail } from '../ui/items';
import { fileOrdering, libraryProviders, orderingOptions, useMetadataProviders } from '../metadata/providers';
import { useLibraries, useLibraryTypes } from '../ui/libraries';
import {
  addTerm,
  draftFromItem,
  isEmptyPatch,
  lockedSet,
  maxYear,
  minYear,
  patchFromDraft,
  rebaseDraft,
  type Draft,
  type DraftError,
  type ItemPatch,
  type LockableField,
} from './form';
import '../ui/admin.css';
import './item-edit.css';
import { useModalDialog } from '../ui/useModalDialog';

const conflictCode = 'item.conflict';

/**
 * Knopf „Metadaten bearbeiten“ der Detailseite (Slot `actions` order 20, Plan `m2-metadata-editor`), nur für Admins.
 * Öffnet den Editor als modalen `<dialog>` (`showModal`: Hintergrund inert, Escape schließt), danach Fokus zurück.
 */
export function ItemEditAction({ item }: ItemSlotProps) {
  return item === undefined ? null : <ItemEditActionFor item={item} />;
}

function ItemEditActionFor({ item }: { readonly item: ItemDetail }) {
  const { t } = useTranslation();
  const auth = useAuth();
  const [open, setOpen] = useState(false);
  const opener = useRef<HTMLButtonElement>(null);
  if (auth.status !== 'signedIn' || auth.role !== 'admin') return null;
  return (
    <>
      <IconButton
        ref={opener}
        icon="edit"
        aria-haspopup="dialog"
        label={t('itemEdit.open')}
        onClick={() => {
          setOpen(true);
        }}
      />
      {open && (
        <ItemEditor
          item={item}
          onClose={() => {
            setOpen(false);
            opener.current?.focus();
          }}
        />
      )}
    </>
  );
}

/** Der Dialog. `base` ist der zuletzt geladene Stand, gegen den der Patch entsteht (nach „neu laden“ der frische). */
export function ItemEditor({ item, onClose: closed }: { readonly item: ItemDetail; readonly onClose: () => void }) {
  const { t } = useTranslation();
  const { api } = useServices();
  const client = useQueryClient();
  const { ref: dialog, close } = useModalDialog();
  // Erst schließen, dann melden: solange der modale Dialog offen ist, ist der Rest inert und nimmt keinen Fokus an.
  const onClose = () => {
    close();
    closed();
  };
  const titleId = useId();
  const [base, setBase] = useState(item);
  const [draft, setDraft] = useState<Draft>(() => draftFromItem(item));
  const [unlock, setUnlock] = useState<ReadonlySet<LockableField>>(new Set());
  const [errors, setErrors] = useState<readonly DraftError[]>([]);
  const locked = lockedSet(base);


  const save = useMutation({
    mutationFn: async (patch: ItemPatch) => unwrap(await api.PATCH('/api/v1/items/{id}', { params: { path: { id: base.id } }, body: patch })),
    onSuccess: (view) => {
      client.setQueryData(itemKeys.detail(view.id), view);
      onClose();
    },
  });
  const reload = useMutation({
    mutationFn: async () => unwrap(await api.GET('/api/v1/items/{id}', { params: { path: { id: base.id } } })),
    onSuccess: (fresh) => {
      // Eigene Eingaben bleiben, unberührte Felder kommen frisch, der Patch entsteht gegen den neuen Stand (Version).
      client.setQueryData(itemKeys.detail(fresh.id), fresh);
      setDraft((d) => rebaseDraft(base, fresh, d));
      setBase(fresh);
      save.reset();
    },
  });
  const conflict = save.error instanceof ApiError && save.error.problem.code === conflictCode;

  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    const { patch, errors: found } = patchFromDraft(base, draft, unlock);
    setErrors(found);
    if (found.length > 0) return;
    if (isEmptyPatch(patch)) {
      onClose();
      return;
    }
    save.mutate(patch);
  };
  const set = <K extends keyof Draft>(key: K, value: Draft[K]) => {
    setDraft((d) => ({ ...d, [key]: value }));
  };
  const toggleUnlock = (field: LockableField) => {
    setUnlock((current) => {
      const next = new Set(current);
      if (next.has(field)) next.delete(field);
      else next.add(field);
      return next;
    });
  };
  const errorOf = (field: LockableField) => errors.find((e) => e.field === field);
  const field = (name: LockableField, label: string, input: (id: string, describedBy: string | undefined) => ReactNode) => (
    <EditorField
      key={name}
      name={name}
      label={label}
      locked={locked.has(name)}
      unlocking={unlock.has(name)}
      onToggleUnlock={() => {
        toggleUnlock(name);
      }}
      error={errorOf(name)}
      input={input}
    />
  );

  return (
    <dialog
      ref={dialog}
      className="item-editor"
      aria-labelledby={titleId}
      onCancel={(event) => {
        event.preventDefault();
        onClose();
      }}
    >
      <form onSubmit={submit} noValidate>
        <h2 id={titleId}>{t('itemEdit.title', { title: base.title })}</h2>
        <p className="hint">{t('itemEdit.lockHint')}</p>
        <div className="item-editor-grid">
          {field('title', t('itemEdit.fields.title'), (id, d) => (
            <input id={id} aria-describedby={d} value={draft.title} onChange={(e) => { set('title', e.target.value); }} />
          ))}
          {field('sortTitle', t('itemEdit.fields.sortTitle'), (id, d) => (
            <input id={id} aria-describedby={d} value={draft.sortTitle} onChange={(e) => { set('sortTitle', e.target.value); }} />
          ))}
          {field('originalTitle', t('itemEdit.fields.originalTitle'), (id, d) => (
            <input id={id} aria-describedby={d} value={draft.originalTitle} onChange={(e) => { set('originalTitle', e.target.value); }} />
          ))}
          {field('year', t('itemEdit.fields.year'), (id, d) => (
            <input
              id={id}
              aria-describedby={d}
              inputMode="numeric"
              min={minYear}
              max={maxYear}
              value={draft.year}
              onChange={(e) => { set('year', e.target.value); }}
            />
          ))}
          {field('releaseDate', t('itemEdit.fields.releaseDate'), (id, d) => (
            <input id={id} aria-describedby={d} type="date" value={draft.releaseDate} onChange={(e) => { set('releaseDate', e.target.value); }} />
          ))}
          {field('rating', t('itemEdit.fields.rating'), (id, d) => (
            <input id={id} aria-describedby={d} inputMode="numeric" value={draft.rating} onChange={(e) => { set('rating', e.target.value); }} />
          ))}
          {field('contentRating', t('itemEdit.fields.contentRating'), (id, d) => (
            <input id={id} aria-describedby={d} value={draft.contentRating} onChange={(e) => { set('contentRating', e.target.value); }} />
          ))}
          {base.kind === 'show' && <OrderingField libraryId={base.libraryId} value={draft.episodeOrdering} onChange={(v) => { set('episodeOrdering', v); }} />}
        </div>
        {field('summary', t('itemEdit.fields.summary'), (id, d) => (
          <textarea id={id} aria-describedby={d} rows={5} value={draft.summary} onChange={(e) => { set('summary', e.target.value); }} />
        ))}
        {field('genres', t('itemEdit.fields.genres'), (id, d) => (
          <TermList id={id} describedBy={d} label={t('itemEdit.fields.genres')} terms={draft.genres} onChange={(v) => { set('genres', v); }} />
        ))}
        {field('tags', t('itemEdit.fields.tags'), (id, d) => (
          <TermList id={id} describedBy={d} label={t('itemEdit.fields.tags')} terms={draft.tags} onChange={(v) => { set('tags', v); }} />
        ))}
        {conflict ? (
          <div className="item-editor-conflict" role="alert">
            <p>{t('itemEdit.conflict')}</p>
            <IconButton icon="refresh" label={t('itemEdit.reload')} disabled={reload.isPending} onClick={() => { reload.mutate(); }} />
          </div>
        ) : (
          <ErrorText error={save.error} />
        )}
        <ErrorText error={reload.error} />
        <div className="actions">
          <IconButton icon="save" label={t('itemEdit.save')} submit disabled={save.isPending || conflict} />
          <IconButton icon="cross" label={t('actions.cancel')} onClick={onClose} />
        </div>
      </form>
    </dialog>
  );
}

function EditorField({
  name,
  label,
  locked,
  unlocking,
  onToggleUnlock,
  error,
  input,
}: {
  readonly name: LockableField;
  readonly label: string;
  readonly locked: boolean;
  readonly unlocking: boolean;
  readonly onToggleUnlock: () => void;
  readonly error: DraftError | undefined;
  readonly input: (id: string, describedBy: string | undefined) => ReactNode;
}) {
  const { t } = useTranslation();
  const id = useId();
  const stateId = useId();
  const errorId = useId();
  const describedBy = [locked ? stateId : null, error === undefined ? null : errorId].filter((x) => x !== null).join(' ') || undefined;
  return (
    <div className={`field item-editor-field field-${name}`}>
      <label htmlFor={id}>
        {locked && !unlocking && <span aria-hidden="true">🔒 </span>}
        {label}
      </label>
      {input(id, describedBy)}
      {locked && (
        <p className="hint lock-state" id={stateId}>
          {unlocking ? t('itemEdit.unlocking') : t('itemEdit.locked')}{' '}
          <IconButton
            icon={unlocking ? 'lock' : 'unlock'}
            label={t(unlocking ? 'itemEdit.keepLockFor' : 'itemEdit.unlockFor', { field: label })}
            onClick={onToggleUnlock}
          />
        </p>
      )}
      {error !== undefined && (
        <p className="error" id={errorId}>
          {t(`itemEdit.invalid.${error.reason}`, { min: name === 'year' ? minYear : 0, max: name === 'year' ? maxYear : 100 })}
        </p>
      )}
    </div>
  );
}

/** Per-series ordering (D48, decision 8): `file` and the orderings of the providers in the library's effective list. */
function OrderingField({
  libraryId,
  value,
  onChange,
}: {
  readonly libraryId: string;
  readonly value: string;
  readonly onChange: (value: string) => void;
}) {
  const { t } = useTranslation();
  const id = useId();
  const libraries = useLibraries();
  const types = useLibraryTypes();
  const providers = useMetadataProviders();
  const library = libraries.data?.find((l) => l.id === libraryId);
  const options = orderingOptions(libraryProviders(library, types.data?.get(library?.type ?? ''), providers.data), value);
  const labelOf = (o: (typeof options)[number]) => {
    const label = o.value === fileOrdering ? t('admin.libraries.orderings.file') : (o.label ?? o.value);
    if (o.unavailable) return t('admin.libraries.orderingUnavailable', { label });
    return o.inactive ? t('admin.libraries.orderingInactive', { label }) : label;
  };
  return (
    <div className="field">
      <label htmlFor={id}>{t('itemEdit.fields.episodeOrdering')}</label>
      <select
        id={id}
        value={value}
        onChange={(e) => {
          onChange(e.target.value);
        }}
      >
        <option value="">{t('itemEdit.orderingLibrary')}</option>
        {options.map((o) => (
          <option key={o.value} value={o.value} disabled={o.inactive && o.value !== value}>
            {labelOf(o)}
          </option>
        ))}
      </select>
    </div>
  );
}

/** Genres oder Tags: Liste mit Entfernen je Eintrag, Feld + „Hinzufügen“ (Enter im Feld fügt hinzu, sendet nicht). */
function TermList({
  id,
  describedBy,
  label,
  terms,
  onChange,
}: {
  readonly id: string;
  readonly describedBy: string | undefined;
  readonly label: string;
  readonly terms: readonly string[];
  readonly onChange: (terms: readonly string[]) => void;
}) {
  const { t } = useTranslation();
  const [value, setValue] = useState('');
  const add = () => {
    onChange(addTerm(terms, value));
    setValue('');
  };
  const onKey = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key !== 'Enter') return;
    event.preventDefault();
    add();
  };
  return (
    <div className="term-list">
      {terms.length > 0 && (
        <ul className="plain-list terms" aria-label={label}>
          {terms.map((term) => (
            <li key={term}>
              <span>{term}</span>
              <IconButton
                icon="cross"
                label={t('itemEdit.removeTerm', { term })}
                onClick={() => {
                  onChange(terms.filter((x) => x !== term));
                }}
              />
            </li>
          ))}
        </ul>
      )}
      <div className="toolbar">
        <input
          id={id}
          aria-describedby={describedBy}
          value={value}
          onKeyDown={onKey}
          onChange={(e) => {
            setValue(e.target.value);
          }}
        />
        <IconButton icon="plus" label={t('itemEdit.addTermTo', { field: label })} tipAlign="end" onClick={add} />
      </div>
    </div>
  );
}
