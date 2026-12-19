import { useQuery } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { unwrap } from '../api/client';
import { useServices } from '../app/context';
import tmdbLogo from '../assets/tmdb-logo.svg';
import '../ui/admin.css';
import { useSystemInfo } from '../ui/system';
import { PageHeader } from '../ui/blocks';

/** „Über“ (ARCHITECTURE §8, AGPL §13): Version, Lizenz, Quellcode, Drittsoftware samt Quell-Version von jellyfin-ffmpeg. */
export function AboutPage() {
  const { t } = useTranslation();
  const { api } = useServices();
  const info = useSystemInfo();
  const licenses = useQuery({ queryKey: ['system', 'licenses'], queryFn: async () => unwrap(await api.GET('/api/v1/system/licenses')) });
  return (
    <section>
      <PageHeader title={t('about.title')} />
      {info.data && (
        <dl className="facts">
          <dt>{t('about.version')}</dt>
          <dd>{info.data.version}</dd>
          <dt>{t('about.license')}</dt>
          <dd>
            <a href="https://www.gnu.org/licenses/agpl-3.0.html" rel="noreferrer">
              {info.data.license}
            </a>
          </dd>
          <dt>{t('about.source')}</dt>
          <dd>
            <a href={info.data.sourceUrl} rel="noreferrer">
              {info.data.sourceUrl}
            </a>
          </dd>
        </dl>
      )}
      <p>{t('about.agpl')}</p>
      {/* TMDB-API-Bedingungen: Quellenangabe mit Logo, lokal ausgeliefert (CSP, kein Abruf von tmdb.org). */}
      <h3>{t('about.metadataSources')}</h3>
      <p className="tmdb">
        <img src={tmdbLogo} alt={t('about.tmdbLogo')} width={137} height={18} />
        <span>{t('about.tmdbNotice')}</span>
      </p>
      <h3>{t('about.programs')}</h3>
      {licenses.data && licenses.data.programs.length > 0 ? (
        <table>
          <thead>
            <tr>
              <th scope="col">{t('about.program')}</th>
              <th scope="col">{t('about.version')}</th>
              <th scope="col">{t('about.license')}</th>
              <th scope="col">{t('about.source')}</th>
            </tr>
          </thead>
          <tbody>
            {licenses.data.programs.map((p) => (
              <tr key={p.name}>
                <td>{p.name}</td>
                <td>{p.version}</td>
                <td>{p.license}</td>
                <td>
                  <a href={p.sourceUrl} rel="noreferrer">
                    {p.sourceUrl}
                  </a>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      ) : (
        <p>{t('about.noNotices')}</p>
      )}
      {licenses.data?.notices != null && (
        <details>
          <summary>{t('about.notices')}</summary>
          <pre className="notices">{licenses.data.notices}</pre>
        </details>
      )}
    </section>
  );
}
