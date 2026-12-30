import { useMutation } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import { Tag } from '../ui/blocks';
import { ErrorText } from '../ui/forms';
import { useReloadWhenArrOff, type ArrTestResult } from './arrInstances';

/** `POST /integrations/arr/{id}/test`: always 200 with `success`/`code`, may take long (two calls to the instance). */
export function useConnectionTest(id: string) {
  const { api } = useServices();
  const onError = useReloadWhenArrOff();
  return useMutation({
    mutationFn: async () => unwrap(await api.POST('/api/v1/integrations/arr/{id}/test', { params: { path: { id } } })),
    onError,
  });
}

export function TestButton({
  name,
  pending,
  disabled = false,
  describedBy,
  onTest,
}: {
  readonly name: string;
  readonly pending: boolean;
  readonly disabled?: boolean;
  readonly describedBy?: string;
  readonly onTest: () => void;
}) {
  const { t } = useTranslation();
  return (
    <button
      type="button"
      disabled={pending || disabled}
      aria-busy={pending}
      aria-describedby={describedBy}
      aria-label={pending ? t('admin.integrations.testingFor', { name }) : t('admin.integrations.testFor', { name })}
      onClick={onTest}
    >
      {pending ? t('admin.integrations.testing') : t('admin.integrations.test')}
    </button>
  );
}

function Failure({ result }: { readonly result: ArrTestResult }) {
  const { t } = useTranslation();
  const code = result.code ?? '';
  return (
    <div className="arr-test-result" role="alert">
      <p className="error">{t(`errors.${code}`, { defaultValue: t('admin.integrations.testFailed') })}</p>
      {code === 'arr.kind_mismatch' && (
        <p>{t('admin.integrations.testFound', { app: result.appName ?? t('admin.integrations.unknownApp'), version: result.version ?? '' })}</p>
      )}
    </div>
  );
}

function Success({ result }: { readonly result: ArrTestResult }) {
  const { t } = useTranslation();
  return (
    <div className="arr-test-result" role="status">
      <p>{t('admin.integrations.testOk', { app: result.appName ?? t('admin.integrations.unknownApp'), version: result.version ?? '' })}</p>
      {result.rootFolders.length === 0 ? (
        <p className="hint">{t('admin.integrations.noRootFolders')}</p>
      ) : (
        <table>
          <caption>{t('admin.integrations.rootFolders')}</caption>
          <thead>
            <tr>
              <th scope="col">{t('admin.integrations.arrPath')}</th>
              <th scope="col">{t('admin.integrations.accessible')}</th>
              <th scope="col">{t('admin.integrations.localPath')}</th>
              <th scope="col">{t('admin.integrations.localExists')}</th>
            </tr>
          </thead>
          <tbody>
            {result.rootFolders.map((folder) => (
              <tr key={folder.path}>
                <th scope="row">
                  <code>{folder.path}</code>
                </th>
                <td>{folder.accessible ? t('admin.integrations.yes') : <Tag tone="warn">{t('admin.integrations.notAccessible')}</Tag>}</td>
                <td>{folder.localPath === null ? <Tag tone="warn">{t('admin.integrations.noMapping')}</Tag> : <code>{folder.localPath}</code>}</td>
                <td>
                  {folder.localPath === null ? (
                    '-'
                  ) : folder.localExists ? (
                    t('admin.integrations.yes')
                  ) : (
                    <Tag tone="warn">{t('admin.integrations.localMissing')}</Tag>
                  )}
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      <Ownership summary={result.ownership ?? null} />
    </div>
  );
}

/** Ownership summary of one bulk call: entries, those under a library folder, those without a fitting path mapping. */
function Ownership({ summary }: { readonly summary: ArrTestResult['ownership'] }) {
  const { t } = useTranslation();
  if (summary === null) return null;
  const rows = [
    ['entries', summary.entries],
    ['underLibraries', summary.underLibraries],
    ['unmapped', summary.unmapped],
  ] as const;
  return (
    <>
      <table className="arr-ownership">
        <caption>{t('admin.integrations.ownership.title')}</caption>
        <tbody>
          {rows.map(([key, count]) => (
            <tr key={key}>
              <th scope="row">{t(`admin.integrations.ownership.${key}`)}</th>
              <td>{String(count)}</td>
            </tr>
          ))}
        </tbody>
      </table>
      {Number(summary.unmapped) > 0 && <p className="hint">{t('admin.integrations.ownership.unmappedHint')}</p>}
    </>
  );
}

/** Outcome of the last connection test: the request error, the instance's failure code or the root folders. */
export function TestResult({ result, error }: { readonly result: ArrTestResult | undefined; readonly error: unknown }) {
  if (error !== null && error !== undefined) return <ErrorText error={error} />;
  if (result === undefined) return null;
  return result.success ? <Success result={result} /> : <Failure result={result} />;
}
