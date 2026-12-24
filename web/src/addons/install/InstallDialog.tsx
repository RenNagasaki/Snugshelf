import { useId, useState, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { Modal } from '../../cleanup/Dialogs';
import { Tag, type TagTone } from '../../ui/blocks';
import { ErrorText, Field } from '../../ui/forms';
import { IconButton } from '../../ui/IconButton';
import { useRepositories } from '../repositories/api';
import { useInspectPackage, useRepositoryEntries } from './api';
import { InspectionStep } from './InspectionStep';
import { entryKey, entryState, isHttpsUrl, isSha256, type AddonRepositoryEntryView, type EntryState, type InspectSource } from './model';
import { Refusal } from './Refusal';

const stateTones: Record<EntryState, TagTone | undefined> = {
  new: undefined,
  update: 'info',
  installed: 'ok',
  pending: 'info',
  older: undefined,
  incompatible: 'danger',
};

function EntryTags({ entry }: { readonly entry: AddonRepositoryEntryView }) {
  const { t } = useTranslation();
  const state = entryState(entry);
  const tone = stateTones[state];
  const stateText =
    state === 'incompatible'
      ? t(`admin.addons.install.incompatible.${entry.incompatibleReason ?? 'other'}`, { defaultValue: t('admin.addons.install.incompatible.other') })
      : state === 'new'
        ? null
        : t(`admin.addons.install.entryState.${state}`, { installed: entry.installedVersion ?? '' });
  const keyText =
    entry.signatureKey === null
      ? t('admin.addons.install.entryKey.unsigned')
      : entry.keyTrusted
        ? t('admin.addons.install.entryKey.trusted')
        : t('admin.addons.install.entryKey.unknown', { fingerprint: entry.keyFingerprint ?? entry.signatureKey });
  return (
    <>
      {stateText !== null && (tone === undefined ? <Tag>{stateText}</Tag> : <Tag tone={tone}>{stateText}</Tag>)}
      <span className="hint">{keyText}</span>
    </>
  );
}

function RepositoryEntries({
  repositoryId,
  selected,
  onSelect,
}: {
  readonly repositoryId: string;
  readonly selected: string | null;
  readonly onSelect: (entry: AddonRepositoryEntryView) => void;
}) {
  const { t } = useTranslation();
  const name = useId();
  const entries = useRepositoryEntries(repositoryId);
  if (entries.isPending) return <p role="status">{t('admin.addons.install.entriesLoading')}</p>;
  if (entries.isError) return <Refusal error={entries.error} />;
  if (entries.data.addons.length === 0) return <p className="hint">{t('admin.addons.install.entriesEmpty')}</p>;
  return (
    <fieldset className="addon-entries">
      <legend>{t('admin.addons.install.entries')}</legend>
      {entries.data.addons.map((entry) => (
        <label key={entryKey(entry)} className="choice addon-entry">
          <input
            type="radio"
            name={name}
            checked={selected === entryKey(entry)}
            disabled={!entry.compatible}
            onChange={() => {
              onSelect(entry);
            }}
          />
          <span>
            <code>{entry.id}</code> {entry.version}
          </span>
          <EntryTags entry={entry} />
        </label>
      ))}
    </fieldset>
  );
}

type Mode = 'url' | 'repository';

/**
 * "Install addon" (WP 16): a package URL with its SHA-256, or a compatible entry of a repository, is fetched and
 * checked (`POST /addons/install/inspect`); the inspection with its commit follows.
 */
export function InstallDialog({ onClose }: { readonly onClose: () => void }) {
  const { t } = useTranslation();
  const modeName = useId();
  const repositoryField = useId();
  const inspect = useInspectPackage();
  const repositories = useRepositories();
  const [mode, setMode] = useState<Mode>('url');
  const [url, setUrl] = useState('');
  const [sha256, setSha256] = useState('');
  const [chosenRepository, setRepository] = useState<string | null>(null);
  const [entry, setEntry] = useState<AddonRepositoryEntryView | null>(null);
  if (inspect.data !== undefined) return <InspectionStep inspection={inspect.data} onClose={onClose} />;

  const repositoryId = chosenRepository ?? repositories.data?.[0]?.id ?? null;
  const source: InspectSource | null =
    mode === 'url'
      ? isHttpsUrl(url) && isSha256(sha256)
        ? { url, sha256 }
        : null
      : repositoryId !== null && entry !== null
        ? { repositoryId, addonId: entry.id, version: entry.version }
        : null;
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (source !== null && !inspect.isPending) inspect.mutate(source);
  };
  return (
    <Modal title={t('admin.addons.install.dialogTitle')} onClose={onClose}>
      <form className="addon-dialog" noValidate onSubmit={submit}>
        <fieldset className="addon-install-mode">
          <legend>{t('admin.addons.install.mode')}</legend>
          {(['url', 'repository'] as const).map((value) => (
            <label key={value} className="choice">
              <input
                type="radio"
                name={modeName}
                checked={mode === value}
                onChange={() => {
                  setMode(value);
                  inspect.reset();
                }}
              />
              {t(`admin.addons.install.modes.${value}`)}
            </label>
          ))}
        </fieldset>
        {mode === 'url' ? (
          <>
            <Field
              label={t('admin.addons.install.url')}
              type="url"
              inputMode="url"
              autoComplete="off"
              spellCheck={false}
              placeholder="https://"
              value={url}
              onChange={(e) => {
                setUrl(e.target.value);
              }}
            />
            <Field
              label={t('admin.addons.install.sha256')}
              autoComplete="off"
              spellCheck={false}
              value={sha256}
              onChange={(e) => {
                setSha256(e.target.value);
              }}
            />
            <p className="hint">{t('admin.addons.install.sha256Hint')}</p>
          </>
        ) : repositories.isError ? (
          <ErrorText error={repositories.error} />
        ) : repositories.data?.length === 0 ? (
          <p className="hint">{t('admin.addons.install.noRepositories')}</p>
        ) : (
          repositoryId !== null && (
            <>
              <div className="field">
                <label htmlFor={repositoryField}>{t('admin.addons.install.repository')}</label>
                <select
                  id={repositoryField}
                  value={repositoryId}
                  onChange={(e) => {
                    setRepository(e.target.value);
                    setEntry(null);
                  }}
                >
                  {repositories.data?.map((repository) => (
                    <option key={repository.id} value={repository.id}>
                      {repository.name}
                    </option>
                  ))}
                </select>
              </div>
              <RepositoryEntries repositoryId={repositoryId} selected={entry === null ? null : entryKey(entry)} onSelect={setEntry} />
            </>
          )
        )}
        {inspect.isPending && <p role="status">{t('admin.addons.install.checking')}</p>}
        <Refusal error={inspect.error} />
        <div className="actions">
          <button type="submit" disabled={source === null || inspect.isPending}>
            {t('admin.addons.install.inspect')}
          </button>
          <IconButton icon="cross" label={t('actions.cancel')} onClick={onClose} />
        </div>
      </form>
    </Modal>
  );
}
