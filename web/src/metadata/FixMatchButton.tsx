import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useAuth } from '../app/context';
import type { ItemSlotProps } from '../item/slots';
import { JobStatus } from '../ui/jobStatus';
import { Notice } from '../ui/forms';
import type { ItemDetail } from '../ui/items';
import { FixMatchDialog, titleOf, type Matched } from './FixMatchDialog';
import './metadata.css';

/**
 * "Fix match" on the detail page of a library movie or show (slot `actions`, D155), admins only. Opens the same dialog as
 * the content overview; focus returns to the button on close.
 */
export function FixMatchButton({ item }: ItemSlotProps) {
  return item === undefined || (item.kind !== 'movie' && item.kind !== 'show') ? null : <FixMatchButtonFor item={item} />;
}

function FixMatchButtonFor({ item }: { readonly item: ItemDetail }) {
  const { t } = useTranslation();
  const auth = useAuth();
  const [open, setOpen] = useState(false);
  const [matched, setMatched] = useState<Matched | null>(null);
  const opener = useRef<HTMLButtonElement>(null);
  if (auth.status !== 'signedIn' || auth.role !== 'admin') return null;
  const close = () => {
    setOpen(false);
    opener.current?.focus();
  };
  return (
    <>
      <button
        ref={opener}
        type="button"
        aria-haspopup="dialog"
        aria-label={t('admin.unmatched.fixFor', { title: titleOf(item) })}
        onClick={() => {
          setMatched(null);
          setOpen(true);
        }}
      >
        {t('admin.content.fix')}
      </button>
      {matched !== null && (
        <>
          <Notice>{t('admin.unmatched.matched', { title: matched.title })}</Notice>
          <JobStatus key={matched.jobId} id={matched.jobId} label={t('admin.unmatched.refreshJob')} />
        </>
      )}
      {open && (
        <FixMatchDialog
          item={item}
          onClose={close}
          onMatched={(m) => {
            setMatched(m);
            close();
          }}
        />
      )}
    </>
  );
}
