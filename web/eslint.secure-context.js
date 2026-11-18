// Secure-Context-APIs (D36): nur in src/platform/secure.ts erlaubt, dort mit Fallback.
// Die WebUI muss auch unter http://<LAN-IP> laufen, wo diese APIs fehlen (ARCHITECTURE §8).

/** @type {ReadonlyArray<readonly [string, string]>} */
export const secureContextApis = [
  ['navigator', 'clipboard'],
  ['navigator', 'locks'],
  ['navigator', 'serviceWorker'],
  ['navigator', 'storage'],
  ['navigator', 'wakeLock'],
  ['navigator', 'share'],
  ['crypto', 'subtle'],
  ['crypto', 'randomUUID'],
];

const message = 'Secure-Context-API: nur über src/platform/secure.ts nutzen (D36).';

/** Regeln, die außerhalb von secure.ts gelten. */
export const secureContextRules = {
  // navigator.locks, crypto.subtle …
  'no-restricted-properties': [
    'error',
    ...secureContextApis.map(([object, property]) => ({ object, property, message })),
  ],
  // window.navigator.locks, globalThis.crypto.subtle, self.navigator.share …
  'no-restricted-syntax': [
    'error',
    ...secureContextApis.map(([object, property]) => ({
      selector: `MemberExpression[object.type='MemberExpression'][object.property.name='${object}'][property.name='${property}']`,
      message,
    })),
  ],
};

export const secureContextModule = 'src/platform/secure.ts';
