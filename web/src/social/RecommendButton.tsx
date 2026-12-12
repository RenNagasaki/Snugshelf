import { useId, useState, type ReactNode, type SyntheticEvent } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../app/context';
import { UserAvatar } from '../avatars/UserAvatar';
import { Modal } from '../cleanup/Dialogs';
import type { ItemSlotProps } from '../item/slots';
import { ErrorText } from '../ui/forms';
import { IconButton } from '../ui/IconButton';
import { useRecipients, useSendRecommendation, type RecommendTarget, type SendResult } from './api';
import { maxNoteLength, recommendTarget, resultKey } from './model';
import './social.css';

/**
 * Recommend a title to other users, slot `actions` (D155 (g)): library items by id, Discover titles by kind and TMDB
 * id; hidden without a TMDB id and for seasons and episodes.
 */
export const RecommendButton: (props: ItemSlotProps) => ReactNode = ({ item, title }) => {
  const { t } = useTranslation();
  const auth = useAuth();
  const [open, setOpen] = useState(false);
  const target = recommendTarget(title);
  if (target === null || auth.status !== 'signedIn') return null;
  const name = item?.title ?? title.name ?? '';
  return (
    <>
      <IconButton
        icon="send"
        label={t('social.recommend.button')}
        onClick={() => {
          setOpen(true);
        }}
      />
      {open && (
        <RecommendDialog
          target={target}
          title={name}
          onClose={() => {
            setOpen(false);
          }}
        />
      )}
    </>
  );
};

export function RecommendDialog({ target, title, onClose }: { readonly target: RecommendTarget; readonly title: string; readonly onClose: () => void }) {
  const { t } = useTranslation();
  const recipients = useRecipients(target);
  const send = useSendRecommendation(target);
  const [chosen, setChosen] = useState<readonly string[]>([]);
  const [note, setNote] = useState('');
  const [results, setResults] = useState<readonly SendResult[] | null>(null);
  const [pickHint, setPickHint] = useState(false);
  const noteId = useId();
  const counterId = useId();
  const groupId = useId();
  const people = recipients.data ?? [];
  const names = new Map(people.map((r) => [r.user.id, r.user.name]));
  const noteLength = note.trim().length;
  const submit = (event: SyntheticEvent) => {
    event.preventDefault();
    if (chosen.length === 0) {
      setPickHint(true);
      return;
    }
    send.mutate(
      { userIds: chosen, note },
      {
        onSuccess: (view) => {
          setResults(view.results);
          setChosen([]);
        },
      },
    );
  };
  return (
    <Modal title={t('social.recommend.dialogTitle', { title })} onClose={onClose}>
      <form className="recommend-dialog" onSubmit={submit}>
        {recipients.isPending && <p>{t('social.recommend.loading')}</p>}
        <ErrorText error={recipients.error} />
        {recipients.isSuccess && people.length === 0 && <p className="hint">{t('social.recommend.noRecipients')}</p>}
        {people.length > 0 && (
          <fieldset className="recommend-recipients" aria-describedby={pickHint ? groupId : undefined}>
            <legend>{t('social.recommend.recipients')}</legend>
            {people.map(({ user, alreadyRecommended }) => (
              <label key={user.id} className="choice recommend-recipient">
                <input
                  type="checkbox"
                  checked={chosen.includes(user.id)}
                  disabled={alreadyRecommended}
                  onChange={(e) => {
                    setPickHint(false);
                    setChosen(e.target.checked ? [...chosen, user.id] : chosen.filter((id) => id !== user.id));
                  }}
                />
                <UserAvatar name={user.name} avatarUrl={user.avatarUrl} className="recommend-avatar" />
                <span>{user.name}</span>
                {alreadyRecommended && <span className="hint">{t('social.recommend.already')}</span>}
              </label>
            ))}
            {pickHint && (
              <p id={groupId} className="error" role="alert">
                {t('social.recommend.pickOne')}
              </p>
            )}
          </fieldset>
        )}
        {people.length > 0 && (
          <>
            <label htmlFor={noteId}>{t('social.recommend.note')}</label>
            <textarea
              id={noteId}
              value={note}
              rows={3}
              aria-describedby={counterId}
              onChange={(e) => {
                setNote(e.target.value);
              }}
            />
            <p id={counterId} className={noteLength > maxNoteLength ? 'hint is-over' : 'hint'}>
              {t('social.recommend.counter', { count: noteLength, max: maxNoteLength })}
            </p>
          </>
        )}
        <ErrorText error={send.error} />
        {results !== null && (
          <ul className="recommend-results" role="status">
            {results.map((result) => (
              <li key={result.userId} className={result.code === null ? 'is-sent' : 'is-refused'}>
                {t(resultKey(result), { name: names.get(result.userId) ?? '' })}
              </li>
            ))}
          </ul>
        )}
        <div className="actions">
          {people.length > 0 && (
            <IconButton icon="send" onClick={submit} label={t('social.recommend.send')} disabled={send.isPending || noteLength > maxNoteLength} />
          )}
          <IconButton icon="cross" label={t('social.recommend.close')} onClick={onClose} />
        </div>
      </form>
    </Modal>
  );
}
