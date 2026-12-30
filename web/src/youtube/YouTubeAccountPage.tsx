import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { isAddonOff } from '../api/problem';
import { PageHeader } from '../ui/blocks';
import { ConfirmButton } from '../ui/ConfirmButton';
import { ErrorText } from '../ui/forms';
import { useStartYouTubeLink, useUnlinkYouTube, useYouTubeAccount, type YouTubeAccountView } from './api';
import type { YouTubeAccountSearch } from './search';
import './youtube.css';

export const googlePermissionsUrl = 'https://myaccount.google.com/permissions';

const knownReason = /^youtube\.[a-z_]+$/u;

function State({ account }: { readonly account: YouTubeAccountView }) {
  const { t } = useTranslation();
  if (account.state === 'active') {
    return <p>{account.channelTitle === null ? t('youtube.account.activeNoChannel') : t('youtube.account.active', { channel: account.channelTitle })}</p>;
  }
  if (account.state === 'needs-relink') {
    return (
      <>
        <p>{t('youtube.account.needsRelink')}</p>
        {account.reason !== null && knownReason.test(account.reason) && (
          <p className="hint">{t(`youtube.account.reasons.${account.reason.slice('youtube.'.length)}`, { defaultValue: '' })}</p>
        )}
      </>
    );
  }
  return <p>{t('youtube.account.none')}</p>;
}

/** The own YouTube account link `/account/youtube` (D164): state, link or relink through Google, unlink; a hint while YouTube is switched off. */
export const YouTubeAccountPage: (props: { readonly search: YouTubeAccountSearch }) => ReactNode = ({ search }) => {
  const { t } = useTranslation();
  const account = useYouTubeAccount();
  const start = useStartYouTubeLink();
  const unlink = useUnlinkYouTube();
  const linkError = search.linkError !== undefined && knownReason.test(search.linkError) ? search.linkError : undefined;
  if ([account.error, start.error, unlink.error].some(isAddonOff)) {
    return (
      <section className="youtube-account">
        <PageHeader title={t('youtube.account.title')} />
        <div className="card">
          <p>{t('youtube.account.off')}</p>
        </div>
      </section>
    );
  }
  return (
    <section className="youtube-account">
      <PageHeader title={t('youtube.account.title')} lead={t('youtube.account.lead')} />
      {/* Without the addon the callback ends here with oauth_failed: only the answer tells whether linking again helps. */}
      {linkError !== undefined && !account.isPending && (
        <p className="error" role="alert">
          {t(`errors.${linkError}`, { defaultValue: t('errors.youtube.oauth_failed') })}
        </p>
      )}
      <ErrorText error={account.error} />
      {account.data !== undefined && (
        <div className="card">
          <State account={account.data} />
          {!account.data.linkAvailable && <p className="hint">{t('youtube.link.notAvailableText')}</p>}
          <div className="actions">
            {account.data.linkAvailable && account.data.state !== 'active' && (
              <button type="button" className="primary" disabled={start.isPending || start.isSuccess} onClick={() => { start.mutate(); }}>
                {account.data.state === 'needs-relink' ? t('youtube.account.relink') : t('youtube.account.link')}
              </button>
            )}
            {account.data.state !== 'none' && (
              <ConfirmButton
                text={t('youtube.account.unlink')}
                question={t('youtube.account.unlinkQuestion')}
                confirmLabel={t('youtube.account.unlink')}
                busy={unlink.isPending}
                onConfirm={() => { unlink.mutate(); }}
              />
            )}
          </div>
          <ErrorText error={start.error ?? unlink.error} />
          {account.data.state !== 'none' && (
            <p>
              <a href={googlePermissionsUrl} target="_blank" rel="noopener noreferrer">
                {t('youtube.account.permissions')}
              </a>
            </p>
          )}
        </div>
      )}
    </section>
  );
};
