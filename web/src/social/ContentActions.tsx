import { useTranslation } from 'react-i18next';
import { ConfirmButton } from '../ui/ConfirmButton';
import { ErrorText, Notice } from '../ui/forms';
import { useBlockUser, useReport, type ReportTarget } from './api';
import './social.css';

/**
 * Report and block on a foreign review or recommendation note (VIEWS.md 8.2, guideline 1.2), each confirmed in place:
 * the report goes to the admins, the block hides everything of the author until the unblock on `/account`.
 */
export function ContentActions({ target, authorId, authorName }: { readonly target: ReportTarget; readonly authorId: string; readonly authorName: string }) {
  const { t } = useTranslation();
  const report = useReport();
  const block = useBlockUser();
  const what = target.kind === 'review' ? 'review' : 'note';
  return (
    <div className="content-actions">
      {report.isSuccess ? (
        <Notice>{t('social.moderation.reported')}</Notice>
      ) : (
        <ConfirmButton
          text={t('social.moderation.report')}
          label={t(`social.moderation.reportLabel.${what}`, { name: authorName })}
          question={t(`social.moderation.reportQuestion.${what}`)}
          confirmLabel={t('social.moderation.reportConfirm')}
          busy={report.isPending}
          onConfirm={() => {
            report.mutate(target);
          }}
        />
      )}
      <ConfirmButton
        text={t('social.moderation.block')}
        label={t('social.moderation.blockLabel', { name: authorName })}
        question={t('social.moderation.blockQuestion', { name: authorName })}
        confirmLabel={t('social.moderation.blockConfirm')}
        busy={block.isPending}
        onConfirm={() => {
          block.mutate(authorId);
        }}
      />
      <ErrorText error={report.error ?? block.error} />
    </div>
  );
}
