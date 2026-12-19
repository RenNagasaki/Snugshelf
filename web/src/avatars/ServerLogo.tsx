import { useState } from 'react';
import { useServices } from '../app/context';
import { useAppearance } from '../ui/appearance';
import { imageUrl } from '../ui/items';
import './avatars.css';

function Mark() {
  return (
    <svg aria-hidden="true" width="28" height="28" viewBox="0 0 28 28" fill="none" strokeWidth="2.2" strokeLinecap="round">
      <path d="M4 22h20" />
      <rect x="6" y="8" width="4" height="14" rx="1.5" />
      <rect x="12" y="5" width="4" height="17" rx="1.5" />
      <path d="M19 10l3.5 12" />
    </svg>
  );
}

/** The brand mark top left, also on the sign-in page; an uploaded server logo replaces it (D155) until it fails to load. */
export function ServerLogo() {
  const { baseUrl } = useServices();
  const appearance = useAppearance();
  const [failed, setFailed] = useState<string | null>(null);
  const logoUrl = appearance.data?.logoUrl;
  const src = logoUrl === undefined || logoUrl === null || logoUrl === '' ? null : imageUrl(baseUrl, logoUrl);
  if (src === null || failed === src) return <Mark />;
  return (
    <img
      src={src}
      alt=""
      className="server-logo"
      onError={() => {
        setFailed(src);
      }}
    />
  );
}
