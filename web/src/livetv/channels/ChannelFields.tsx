import { useId } from 'react';
import { useTranslation } from 'react-i18next';
import { LanguageSelect } from '../../player/languages';
import { ErrorText } from '../../ui/forms';
import {
  channelPlaybacks,
  channelVisibilities,
  logoModes,
  logoPositions,
  roundStartChoices,
  subtitleRules,
  toInt,
  type LiveTvOptionsView,
  type LiveTvProfileView,
  type LiveTvUserView,
} from '../model';
import { maxChannelDescription, maxChannelName, type ChannelForm } from './channelForm';
import { FieldRow } from './editorParts';

/** Time zones of the browser plus the server default and the stored value when the list lacks them (`Etc/UTC`). */
export function timeZoneChoices(defaultTimeZone: string | undefined, stored: string | undefined): string[] {
  const zones = new Set(typeof Intl.supportedValuesOf === 'function' ? Intl.supportedValuesOf('timeZone') : []);
  for (const zone of [defaultTimeZone, stored]) if (zone !== undefined && zone !== '') zones.add(zone);
  return [...zones].sort((a, b) => a.localeCompare(b));
}

export function profileLabel(profile: LiveTvProfileView): string {
  return `${profile.key} (${String(toInt(profile.width))}x${String(toInt(profile.height))}, ${String(toInt(profile.fps))} fps)`;
}

/** Editor user directory as the form needs it: the list, or the 403 that keeps the stored members. */
export interface Directory {
  readonly users: readonly LiveTvUserView[] | undefined;
  readonly error: unknown;
}

export interface StoredChannel {
  readonly timeZone: string;
  readonly profileKey: string;
  readonly lowProfileKey: string;
  readonly ownerUserId: string;
  readonly memberIds: readonly string[];
}

export interface ChannelFieldsProps {
  readonly mode: 'create' | 'edit';
  readonly form: ChannelForm;
  readonly change: (patch: Partial<ChannelForm>) => void;
  readonly options: LiveTvOptionsView;
  /** Stored values of the channel (edit): kept as extra choices when the lists lack them. */
  readonly stored?: StoredChannel | undefined;
  /** The owner left out of the member list (the caller on create). */
  readonly ownerId: string;
  readonly isAdmin: boolean;
  readonly directory: Directory;
  readonly messageAt: (path: string) => string | null;
}

function ProfileOptions({ profiles, stored }: { readonly profiles: readonly LiveTvProfileView[]; readonly stored: string | undefined }) {
  const { t } = useTranslation();
  const missing = stored !== undefined && stored !== '' && !profiles.some((p) => p.key === stored);
  return (
    <>
      {profiles.map((p) => (
        <option key={p.key} value={p.key}>
          {profileLabel(p)}
        </option>
      ))}
      {missing && <option value={stored}>{t('livetv.channel.profileMissing', { key: stored })}</option>}
    </>
  );
}

function Members({ form, change, ownerId, directory, stored }: Pick<ChannelFieldsProps, 'form' | 'change' | 'ownerId' | 'directory' | 'stored'>) {
  const { t } = useTranslation();
  if (directory.error !== null && directory.error !== undefined) {
    return (
      <fieldset className="field">
        <legend>{t('livetv.channel.members')}</legend>
        <ErrorText error={directory.error} />
      </fieldset>
    );
  }
  const users = (directory.users ?? []).filter((u) => u.id !== ownerId);
  const known = new Set((directory.users ?? []).map((u) => u.id));
  const inactive = directory.users === undefined ? 0 : (stored?.memberIds ?? []).filter((m) => !known.has(m)).length;
  const toggle = (id: string, checked: boolean) => {
    change({ memberIds: checked ? [...form.memberIds, id] : form.memberIds.filter((m) => m !== id) });
  };
  return (
    <fieldset className="field">
      <legend>{t('livetv.channel.members')}</legend>
      {directory.users !== undefined && users.length === 0 && <p className="hint">{t('livetv.channel.noMembers')}</p>}
      {users.map((u) => (
        <label key={u.id} className="choice">
          <input type="checkbox" checked={form.memberIds.includes(u.id)} onChange={(e) => { toggle(u.id, e.target.checked); }} />
          {u.name}
        </label>
      ))}
      {inactive > 0 && <p className="hint">{t('livetv.channel.inactiveMembers', { count: inactive })}</p>}
    </fieldset>
  );
}

/** Every settable field of `ChannelCreate`/`ChannelPatch`; the page owns state, saving and errors. */
export function ChannelFields({ mode, form, change, options, stored, ownerId, isAdmin, directory, messageAt }: ChannelFieldsProps) {
  const { t } = useTranslation();
  const id = useId();
  const zones = timeZoneChoices(options.defaultTimeZone, stored?.timeZone);
  const ownerMissing = stored !== undefined && directory.users !== undefined && !directory.users.some((u) => u.id === stored.ownerUserId);
  const subtitleError = messageAt('subtitleLanguage');
  const audioError = messageAt('audioLanguage');
  return (
    <>
      <FieldRow label={t('livetv.channel.name')} error={messageAt('name')}>
        {(props) => <input {...props} value={form.name} maxLength={maxChannelName} required onChange={(e) => { change({ name: e.target.value }); }} />}
      </FieldRow>
      <FieldRow label={t('livetv.channel.number')} error={messageAt('number')} hint={mode === 'create' ? t('livetv.channel.numberHint') : undefined}>
        {(props) => (
          <input {...props} type="number" min={1} step={1} required={mode === 'edit'} value={form.number} onChange={(e) => { change({ number: e.target.value }); }} />
        )}
      </FieldRow>
      <FieldRow label={t('livetv.channel.description')} error={messageAt('description')}>
        {(props) => <textarea {...props} value={form.description} maxLength={maxChannelDescription} rows={3} onChange={(e) => { change({ description: e.target.value }); }} />}
      </FieldRow>
      <FieldRow label={t('livetv.channel.visibility')} error={messageAt('visibility')}>
        {(props) => (
          <select {...props} value={form.visibility} onChange={(e) => { change({ visibility: e.target.value as ChannelForm['visibility'] }); }}>
            {channelVisibilities.map((v) => (
              <option key={v} value={v}>
                {t(`livetv.channel.visibilities.${v}`)}
              </option>
            ))}
          </select>
        )}
      </FieldRow>
      {form.visibility === 'selected' && <Members form={form} change={change} ownerId={ownerId} directory={directory} stored={stored} />}
      {messageAt('memberIds') !== null && (
        <p className="error" role="alert">
          {messageAt('memberIds')}
        </p>
      )}
      {mode === 'edit' && isAdmin && stored !== undefined && (
        <FieldRow label={t('livetv.channel.owner')} error={messageAt('ownerUserId')} hint={directory.error ? <ErrorText error={directory.error} /> : undefined}>
          {(props) => (
            <select {...props} value={form.ownerUserId} onChange={(e) => { change({ ownerUserId: e.target.value }); }}>
              {(directory.users ?? []).map((u) => (
                <option key={u.id} value={u.id}>
                  {u.name}
                </option>
              ))}
              {directory.users === undefined ? (
                <option value={stored.ownerUserId}>{t('livetv.channel.currentOwner')}</option>
              ) : (
                ownerMissing && <option value={stored.ownerUserId}>{t('livetv.channel.inactiveUser')}</option>
              )}
            </select>
          )}
        </FieldRow>
      )}
      <FieldRow label={t('livetv.channel.playback')} error={messageAt('playback')}>
        {(props) => (
          <select {...props} value={form.playback} onChange={(e) => { change({ playback: e.target.value as ChannelForm['playback'] }); }}>
            {channelPlaybacks.map((p) => (
              <option key={p} value={p}>
                {t(`livetv.channel.playbacks.${p}`)}
              </option>
            ))}
          </select>
        )}
      </FieldRow>
      <FieldRow label={t('livetv.channel.timeZone')} error={messageAt('timeZone')} hint={mode === 'edit' ? t('livetv.channel.timeZoneHint') : undefined}>
        {(props) => (
          <select {...props} value={form.timeZone} onChange={(e) => { change({ timeZone: e.target.value }); }}>
            {mode === 'create' && <option value="">{t('livetv.channel.serverTimeZone', { zone: options.defaultTimeZone })}</option>}
            {zones.map((zone) => (
              <option key={zone} value={zone}>
                {zone}
              </option>
            ))}
          </select>
        )}
      </FieldRow>
      <FieldRow label={t('livetv.channel.roundStart')} error={messageAt('roundStartMinutes')} hint={t('livetv.channel.roundStartHint')}>
        {(props) => (
          <select {...props} value={form.roundStartMinutes} onChange={(e) => { change({ roundStartMinutes: e.target.value }); }}>
            <option value="">{t('livetv.channel.roundStartNone')}</option>
            {roundStartChoices.map((n) => (
              <option key={n} value={String(n)}>
                {t('livetv.channel.roundStartChoice', { count: n })}
              </option>
            ))}
          </select>
        )}
      </FieldRow>
      <FieldRow label={t('livetv.channel.profile')} error={messageAt('profileKey')}>
        {(props) => (
          <select {...props} value={form.profileKey} onChange={(e) => { change({ profileKey: e.target.value }); }}>
            <ProfileOptions profiles={options.profiles} stored={stored?.profileKey} />
          </select>
        )}
      </FieldRow>
      <FieldRow label={t('livetv.channel.lowProfile')} error={messageAt('lowProfileKey')} hint={t('livetv.channel.lowProfileHint')}>
        {(props) => (
          <select {...props} value={form.lowProfileKey} onChange={(e) => { change({ lowProfileKey: e.target.value }); }}>
            <option value="">{t('livetv.channel.lowProfileNone')}</option>
            <ProfileOptions profiles={options.profiles} stored={stored?.lowProfileKey} />
          </select>
        )}
      </FieldRow>
      <LanguageSelect
        id={`${id}-audio`}
        label={t('livetv.channel.audioLanguage')}
        emptyLabel={t('livetv.channel.audioOriginal')}
        value={form.audioLanguage}
        onChange={(audioLanguage) => { change({ audioLanguage }); }}
      />
      {audioError !== null && (
        <p className="error" role="alert">
          {audioError}
        </p>
      )}
      <FieldRow label={t('livetv.channel.subtitleRule')} error={messageAt('subtitleRule')}>
        {(props) => (
          <select {...props} value={form.subtitleRule} onChange={(e) => { change({ subtitleRule: e.target.value as ChannelForm['subtitleRule'] }); }}>
            {subtitleRules.map((r) => (
              <option key={r} value={r}>
                {t(`livetv.channel.subtitleRules.${r}`)}
              </option>
            ))}
          </select>
        )}
      </FieldRow>
      <LanguageSelect
        id={`${id}-subtitle`}
        label={t('livetv.channel.subtitleLanguage')}
        emptyLabel={t('livetv.channel.subtitleNone')}
        value={form.subtitleLanguage}
        onChange={(subtitleLanguage) => { change({ subtitleLanguage }); }}
      />
      {subtitleError !== null && (
        <p className="error" role="alert" data-field="subtitleLanguage">
          {subtitleError}
        </p>
      )}
      <FieldRow label={t('livetv.channel.logoPosition')} error={messageAt('logoPosition')}>
        {(props) => (
          <select {...props} value={form.logoPosition} onChange={(e) => { change({ logoPosition: e.target.value as ChannelForm['logoPosition'] }); }}>
            {logoPositions.map((p) => (
              <option key={p} value={p}>
                {t(`livetv.channel.logoPositions.${p}`)}
              </option>
            ))}
          </select>
        )}
      </FieldRow>
      <FieldRow label={t('livetv.channel.logoMode')} error={messageAt('logoMode')}>
        {(props) => (
          <select {...props} value={form.logoMode} onChange={(e) => { change({ logoMode: e.target.value as ChannelForm['logoMode'] }); }}>
            {logoModes.map((m) => (
              <option key={m} value={m}>
                {t(`livetv.channel.logoModes.${m}`)}
              </option>
            ))}
          </select>
        )}
      </FieldRow>
    </>
  );
}
