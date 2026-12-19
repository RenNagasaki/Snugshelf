import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import { ErrorText } from '../ui/forms';
import { useRequestOptions } from './api';
import { advancedFrom, type AdvancedDraft, type RequestKind, type RequestTargetOptions } from './model';

export function defaultTargetOf(targets: readonly RequestTargetOptions[] | undefined): RequestTargetOptions | undefined {
  return targets?.find((t) => t.isDefault);
}

/** The draft in effect: the user's choices, or the default request target's values while untouched. */
export function effectiveAdvanced(
  draft: AdvancedDraft | null,
  targets: readonly RequestTargetOptions[] | undefined,
  untouched?: (targets: readonly RequestTargetOptions[] | undefined) => AdvancedDraft,
): AdvancedDraft {
  return draft ?? (untouched === undefined ? advancedFrom(defaultTargetOf(targets)) : untouched(targets));
}

/**
 * Request target, quality profile, root folder and tags (advanced right, `GET /requests/options`): live values of the
 * instances, never a base URL or API key. A target whose instance does not answer shows its `arr.*` error.
 */
export function AdvancedFields({
  kind,
  is4K,
  draft,
  untouched,
  onChange,
}: {
  readonly kind: RequestKind;
  readonly is4K: boolean;
  readonly draft: AdvancedDraft | null;
  /** Values shown while `draft` is null; default: the default request target. */
  readonly untouched?: (targets: readonly RequestTargetOptions[] | undefined) => AdvancedDraft;
  readonly onChange: (draft: AdvancedDraft) => void;
}) {
  const { t } = useTranslation();
  const ids = { target: useId(), profile: useId(), root: useId() };
  const options = useRequestOptions(kind, is4K, true);
  const targets = options.data?.targets;
  const current = effectiveAdvanced(draft, targets, untouched);
  const target = targets?.find((x) => x.targetId === current.targetId);
  if (options.isPending) return <p>{t('requests.optionsLoading')}</p>;
  if (options.isError) return <ErrorText error={options.error} />;
  if (targets === undefined || targets.length === 0) {
    return (
      <p className="error" role="alert">
        {t('errors.media_request.no_target')}
      </p>
    );
  }
  const set = (patch: Partial<AdvancedDraft>) => {
    onChange({ ...current, ...patch });
  };
  return (
    <div className="request-advanced">
      <div className="field">
        <label htmlFor={ids.target}>{t('requests.target')}</label>
        <select
          id={ids.target}
          value={current.targetId}
          onChange={(e) => {
            onChange(advancedFrom(targets.find((x) => x.targetId === e.target.value)));
          }}
        >
          {current.targetId === '' && <option value="">{t('requests.chooseTarget')}</option>}
          {targets.map((x) => (
            <option key={x.targetId} value={x.targetId}>
              {x.isDefault ? t('requests.defaultTarget', { name: x.name }) : x.name}
            </option>
          ))}
        </select>
      </div>
      {target?.error != null && (
        <p className="error" role="alert">
          {t(`errors.${target.error}`)}
        </p>
      )}
      {target !== undefined && target.error === null && (
        <>
          <div className="field">
            <label htmlFor={ids.profile}>{t('requests.profile')}</label>
            <select id={ids.profile} value={current.qualityProfileId} onChange={(e) => { set({ qualityProfileId: e.target.value }); }}>
              {target.qualityProfiles.map((p) => (
                <option key={String(p.id)} value={String(p.id)}>
                  {p.name}
                </option>
              ))}
            </select>
          </div>
          <div className="field">
            <label htmlFor={ids.root}>{t('requests.rootFolder')}</label>
            <select id={ids.root} value={current.rootFolderPath} onChange={(e) => { set({ rootFolderPath: e.target.value }); }}>
              {target.rootFolders.map((path) => (
                <option key={path} value={path}>
                  {path}
                </option>
              ))}
            </select>
          </div>
          {target.availableTags.length > 0 && (
            <fieldset>
              <legend>{t('requests.tags')}</legend>
              {target.availableTags.map((tag) => {
                const id = Number(tag.id);
                return (
                  <label key={id} className="choice">
                    <input
                      type="checkbox"
                      checked={current.tags.includes(id)}
                      onChange={(e) => {
                        set({ tags: e.target.checked ? [...current.tags, id] : current.tags.filter((x) => x !== id) });
                      }}
                    />
                    {tag.name}
                  </label>
                );
              })}
            </fieldset>
          )}
        </>
      )}
    </div>
  );
}
