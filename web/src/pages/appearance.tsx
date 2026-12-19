import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { LogoSection } from '../appearance/LogoSection';
import { exportAppearance, importAppearance, sameAppearance } from '../appearance/share';
import {
  accents,
  appearanceKey,
  corners,
  defaultAppearance,
  headings,
  modes,
  normalizeAppearance,
  presets,
  serverNameMaxLength,
  useAppearance,
  type AppearanceInput,
} from '../ui/appearance';
import { Switch } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import './appearance.css';
import { IconButton } from '../ui/IconButton';

function Segmented<T extends string>({
  label,
  values,
  value,
  text,
  onChange,
}: {
  readonly label: string;
  readonly values: readonly T[];
  readonly value: T;
  readonly text: (v: T) => string;
  readonly onChange: (v: T) => void;
}) {
  return (
    <div role="group" aria-label={label} className="segmented">
      {values.map((v) => (
        <button
          key={v}
          type="button"
          aria-pressed={value === v}
          onClick={() => {
            onChange(v);
          }}
        >
          {text(v)}
        </button>
      ))}
    </div>
  );
}

function Setting({ title, children }: { readonly title: string; readonly children: ReactNode }) {
  return (
    <div className="appearance-setting">
      <h3>{title}</h3>
      {children}
    </div>
  );
}

/** Vorschau im Design des Entwurfs: eigener Gültigkeitsbereich `.theme-scope` mit denselben Data-Attributen wie `<html>`. */
function Preview({ draft, kind }: { readonly draft: AppearanceInput; readonly kind: 'web' | 'app' }) {
  const { t } = useTranslation();
  const name = draft.serverName?.trim() ?? '';
  return (
    <div
      className={`theme-scope appearance-preview preview-${kind}`}
      data-accent={draft.accent}
      data-mode={draft.mode}
      data-corners={draft.corners}
      data-headings={draft.headings}
      aria-hidden="true"
    >
      <div className="preview-top">
        <span className="preview-brand">{name === '' ? t('app.name') : name}</span>
        {kind === 'web' && (
          <span className="preview-pills">
            <span className="preview-pill active">{t('nav.home')}</span>
            <span className="preview-pill">{t('admin.appearance.preview.movies')}</span>
            <span className="preview-pill">{t('admin.appearance.preview.shows')}</span>
          </span>
        )}
        <span className="preview-avatar" />
      </div>
      {draft.homeHero && (
        <div className="preview-stage">
          <span className="preview-title">{t('admin.appearance.preview.stage')}</span>
          <span className="preview-button">{t('home.details')}</span>
        </div>
      )}
      <div className="preview-continue">
        <span className="preview-subtitle">{t('browse.hubs.continue-watching')}</span>
        <span className="preview-bar">
          <span />
        </span>
      </div>
      <div className="preview-posters">
        {Array.from({ length: kind === 'web' ? 6 : 3 }, (_, i) => (
          <span key={i} className={`preview-poster tone-${String(i % 6)}`} />
        ))}
      </div>
      {kind === 'app' && (
        <div className="preview-tabbar">
          <span className="preview-pill active">{t('nav.home')}</span>
          <span className="preview-pill">{t('admin.appearance.preview.search')}</span>
          <span className="preview-pill">{t('admin.appearance.preview.profile')}</span>
        </div>
      )}
    </div>
  );
}

function download(text: string, fileName: string) {
  const url = URL.createObjectURL(new Blob([text], { type: 'application/json' }));
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  link.click();
  URL.revokeObjectURL(url);
}

/**
 * Verwaltung › Erscheinungsbild (D116): ein Entwurf, der erst mit „Für alle Geräte veröffentlichen“ per
 * `PUT /appearance` gilt. Vorschau für Web und App, Export/Import als Datei.
 */
export function AdminAppearancePage() {
  const { t } = useTranslation();
  const { api } = useServices();
  const queries = useQueryClient();
  const saved = useAppearance();
  const current = saved.data === undefined ? null : normalizeAppearance(saved.data);
  const [draft, setDraft] = useState<AppearanceInput | null>(null);
  const [importFailed, setImportFailed] = useState(false);
  const [published, setPublished] = useState(false);
  const file = useRef<HTMLInputElement>(null);
  const value = draft ?? current ?? defaultAppearance;
  const dirty = current !== null && !sameAppearance(value, current);
  const change = (patch: Partial<AppearanceInput>) => {
    setDraft({ ...value, ...patch });
    setPublished(false);
  };
  const publish = useMutation({
    mutationFn: async (input: AppearanceInput) =>
      unwrap(await api.PUT('/api/v1/appearance', { body: { ...input, serverName: input.serverName?.trim() ?? null } })),
    onSuccess: (view) => {
      queries.setQueryData(appearanceKey, view);
      setDraft(null);
      setPublished(true);
    },
  });
  return (
    <section className="appearance-page">
      <div className="appearance-head">
        <div>
          <h2 className="page-title">{t('admin.appearance.title')}</h2>
          <p className="appearance-intro">{t('admin.appearance.intro')}</p>
        </div>
        <div className="actions">
          <IconButton
            icon="restore"
            label={t('admin.appearance.discard')}
            disabled={!dirty || publish.isPending}
            onClick={() => {
              setDraft(null);
              setImportFailed(false);
            }}
          />
          <button
            type="button"
            className="primary"
            disabled={!dirty || publish.isPending}
            onClick={() => {
              publish.mutate(value);
            }}
          >
            {t('admin.appearance.publish')}
          </button>
        </div>
      </div>
      <ErrorText error={saved.error ?? publish.error} />
      <p role="status" className="notice">
        {published ? t('admin.appearance.published') : ''}
      </p>
      <div className="appearance-layout">
        <form
          className="appearance-settings"
          aria-label={t('admin.appearance.settings')}
          onSubmit={(e) => {
            e.preventDefault();
          }}
        >
          <Setting title={t('admin.appearance.presets')}>
            <div className="actions">
              {presets.map((p) => (
                <button
                  key={p.id}
                  type="button"
                  className="preset"
                  onClick={() => {
                    change(p.values);
                  }}
                >
                  <span aria-hidden="true" className={`swatch-dot accent-${p.values.accent}`} />
                  {t(`admin.appearance.preset.${p.id}`)}
                </button>
              ))}
            </div>
          </Setting>
          <Setting title={t('admin.appearance.accent')}>
            <div role="group" aria-label={t('admin.appearance.accent')} className="swatches">
              {accents.map((a) => (
                <button
                  key={a}
                  type="button"
                  className={`swatch accent-${a}`}
                  aria-pressed={value.accent === a}
                  aria-label={t(`admin.appearance.accents.${a}`)}
                  title={t(`admin.appearance.accents.${a}`)}
                  onClick={() => {
                    change({ accent: a });
                  }}
                />
              ))}
            </div>
          </Setting>
          <Setting title={t('admin.appearance.mode')}>
            <Segmented
              label={t('admin.appearance.mode')}
              values={modes}
              value={value.mode as (typeof modes)[number]}
              text={(v) => t(`admin.appearance.modes.${v}`)}
              onChange={(mode) => {
                change({ mode });
              }}
            />
          </Setting>
          <Setting title={t('admin.appearance.corners')}>
            <Segmented
              label={t('admin.appearance.corners')}
              values={corners}
              value={value.corners as (typeof corners)[number]}
              text={(v) => t(`admin.appearance.cornerValues.${v}`)}
              onChange={(c) => {
                change({ corners: c });
              }}
            />
          </Setting>
          <Setting title={t('admin.appearance.headings')}>
            <Segmented
              label={t('admin.appearance.headings')}
              values={headings}
              value={value.headings as (typeof headings)[number]}
              text={(v) => t(`admin.appearance.headingValues.${v}`)}
              onChange={(h) => {
                change({ headings: h });
              }}
            />
          </Setting>
          <Setting title={t('admin.appearance.name')}>
            <label className="field">
              {t('admin.appearance.serverName')}
              <input
                type="text"
                value={value.serverName ?? ''}
                maxLength={serverNameMaxLength}
                placeholder={t('app.name')}
                onChange={(e) => {
                  change({ serverName: e.target.value });
                }}
              />
            </label>
          </Setting>
          <Setting title={t('admin.appearance.blocks')}>
            <Switch
              label={t('admin.appearance.homeHero')}
              checked={value.homeHero}
              onChange={(homeHero) => {
                change({ homeHero });
              }}
            />
          </Setting>
        </form>
        <div className="appearance-side">
          <div className="appearance-previews">
            <figure className="preview-frame web">
              <figcaption>{t('admin.appearance.previewWeb')}</figcaption>
              <Preview draft={value} kind="web" />
            </figure>
            <figure className="preview-frame app">
              <figcaption>{t('admin.appearance.previewApp')}</figcaption>
              <Preview draft={value} kind="app" />
            </figure>
          </div>
          <div className="appearance-cards">
            <LogoSection />
            <div className="appearance-card">
              <h3>{t('admin.appearance.allDevices')}</h3>
              <p>{t('admin.appearance.allDevicesText')}</p>
            </div>
            <div className="appearance-card">
              <h3>{t('admin.appearance.share')}</h3>
              <p>{t('admin.appearance.shareText')}</p>
              <div className="actions">
                <IconButton
                  icon="download"
                  label={t('admin.appearance.export')}
                  onClick={() => {
                    download(exportAppearance(value), 'snugshelf-appearance.json');
                  }}
                />
                <IconButton
                  icon="upload"
                  label={t('admin.appearance.import')}
                  onClick={() => {
                    file.current?.click();
                  }}
                />
                <input
                  ref={file}
                  type="file"
                  accept="application/json,.json"
                  hidden
                  aria-label={t('admin.appearance.import')}
                  onChange={(e) => {
                    const chosen = e.target.files?.[0];
                    e.target.value = '';
                    if (chosen === undefined) return;
                    void chosen.text().then((text) => {
                      const result = importAppearance(text);
                      setImportFailed(!result.ok);
                      if (result.ok) change(result.value);
                    });
                  }}
                />
              </div>
              {importFailed && (
                <p className="error" role="alert">
                  {t('admin.appearance.importInvalid')}
                </p>
              )}
            </div>
          </div>
        </div>
      </div>
    </section>
  );
}
