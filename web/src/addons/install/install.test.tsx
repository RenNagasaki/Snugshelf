import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../../i18n';
import { AdminAddonsPage } from '../../pages/addons';
import { json, problem, renderWith, writes, type Call, type Handler } from '../../requests/testHarness';
import { addonList, addonView } from '../testAddons';
import { committed, inspection, refusalBody, repository, repositoryEntry, signedFingerprint, unknownFingerprint, validSha256 } from './testInstall';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const list = '/api/v1/addons';
const repositories = '/api/v1/addons/repositories';
const keys = '/api/v1/addons/keys';
const inspectPath = '/api/v1/addons/install/inspect';
const commitPath = '/api/v1/addons/install';
const packageUrl = 'https://example.org/books-1.4.0.snugaddon';

const refusal = (status: number, code: string, detail: string) => json(refusalBody(status, code, detail), status);
const dialogOf = async (name: string) => screen.findByRole('dialog', { name });
const lists = (calls: readonly Call[]) => calls.filter((c) => c.method === 'GET' && c.path === list).length;

function render(handler: Handler, routes: Record<string, unknown> = {}) {
  return renderWith(() => <AdminAddonsPage />, {
    role: 'admin',
    routes: { [list]: addonList([]), [repositories]: [], [keys]: [], ...routes },
    handler,
  });
}

async function openInstall() {
  fireEvent.click(await screen.findByRole('button', { name: 'Install addon' }));
  return dialogOf('Install addon');
}

function inspectUrl(dialog: HTMLElement) {
  fireEvent.change(within(dialog).getByLabelText('Package URL (https)'), { target: { value: packageUrl } });
  fireEvent.change(within(dialog).getByLabelText('SHA-256 of the package'), { target: { value: validSha256.toUpperCase() } });
  fireEvent.click(within(dialog).getByRole('button', { name: 'Check package' }));
}

const facts = (dialog: HTMLElement) =>
  Object.fromEntries(
    within(within(dialog).getByLabelText('Package'))
      .getAllByRole('term')
      .map((term) => [term.textContent, term.nextElementSibling?.textContent]),
  );

describe('install from a URL', () => {
  it('checks a signed package, shows the inspection and installs it with the password', async () => {
    const { calls } = render((call) => {
      if (call.method === 'POST' && call.path === inspectPath) return json(inspection());
      if (call.method === 'POST' && call.path === commitPath) return json(committed());
      return undefined;
    });
    const dialog = await openInstall();
    const check = within(dialog).getByRole<HTMLButtonElement>('button', { name: 'Check package' });
    fireEvent.change(within(dialog).getByLabelText('Package URL (https)'), { target: { value: 'http://example.org/books.snugaddon' } });
    fireEvent.change(within(dialog).getByLabelText('SHA-256 of the package'), { target: { value: validSha256 } });
    expect(check.disabled).toBe(true);
    inspectUrl(dialog);

    const review = await dialogOf('Install Books 1.4.0');
    expect(within(review).getByText(/runs with the full rights of the server/).textContent).toBe(
      'An addon runs with the full rights of the server. Snugshelf checks its integrity, signature, license and contract, but does not review its code. Install it only if you trust its publisher.',
    );
    expect(within(review).getByText('New addon. It loads at the next start.')).toBeDefined();
    expect(within(review).getByText('Audiobooks and ebooks on the shelf.')).toBeDefined();
    expect(facts(review)).toEqual({
      ID: 'org.example.books',
      Version: '1.4.0',
      Publisher: 'Example Publisher',
      License: 'MIT',
      Source: 'https://example.org/books',
      'Fetched from': 'URL https://example.org/books-1.4.0.snugaddon',
      Signature: 'Signed by Example key',
    });
    const contributions = within(review).getByLabelText('Contributions');
    expect(within(contributions).getAllByRole('definition').map((d) => d.textContent)).toEqual(['books', 'bookdb']);
    expect(within(review).queryByRole('checkbox')).toBeNull();

    fireEvent.change(within(review).getByLabelText('Your password'), { target: { value: 'secret' } });
    fireEvent.click(within(review).getByRole('button', { name: 'Install' }));
    const done = await dialogOf('Books installed');
    expect(within(done).getByRole('status').textContent).toBe('Books 1.4.0 loads at the next start.');
    await waitFor(() => {
      expect(lists(calls)).toBe(2);
    });
    expect(writes(calls)).toEqual([
      { method: 'POST', path: inspectPath, body: { url: packageUrl, sha256: validSha256, repositoryId: null, addonId: null, version: null } },
      { method: 'POST', path: commitPath, body: { token: 'tok-1', confirmUnsigned: false, password: 'secret' } },
    ]);
  });

  it('holds the install of an unsigned package back until the checkbox is ticked', async () => {
    const { calls } = render((call) => {
      if (call.method === 'POST' && call.path === inspectPath) return json(inspection({ trust: 'unsigned', keyFingerprint: unknownFingerprint, keyName: null }));
      if (call.method === 'POST' && call.path === commitPath) return json(committed({ trust: 'unsigned', keyFingerprint: null }));
      return undefined;
    });
    inspectUrl(await openInstall());
    const review = await dialogOf('Install Books 1.4.0');
    expect(facts(review).Signature).toBe(`Signed by an unknown key ${unknownFingerprint}`);
    fireEvent.change(within(review).getByLabelText('Your password'), { target: { value: 'secret' } });
    const install = within(review).getByRole<HTMLButtonElement>('button', { name: 'Install' });
    expect(install.disabled).toBe(true);
    fireEvent.click(within(review).getByRole('checkbox', { name: 'No trusted key vouches for this package. I trust its publisher and install it unsigned.' }));
    expect(install.disabled).toBe(false);
    fireEvent.click(install);
    await dialogOf('Books installed');
    expect(writes(calls).at(-1)).toEqual({ method: 'POST', path: commitPath, body: { token: 'tok-1', confirmUnsigned: true, password: 'secret' } });
  });

  it('shows an unsigned package without a key as unsigned', async () => {
    render((call) => (call.method === 'POST' && call.path === inspectPath ? json(inspection({ trust: 'unsigned', keyFingerprint: null, keyName: null, source: null })) : undefined));
    inspectUrl(await openInstall());
    const review = await dialogOf('Install Books 1.4.0');
    expect(facts(review).Signature).toBe('Unsigned');
    expect(facts(review).Source).toBe('–');
  });

  it('shows the refusal of the check with the server detail and keeps the form', async () => {
    render((call) =>
      call.method === 'POST' && call.path === inspectPath
        ? refusal(400, 'addon.package_invalid', 'The package holds a link entry. Links are not allowed.')
        : undefined,
    );
    const dialog = await openInstall();
    inspectUrl(dialog);
    expect(await within(dialog).findByText('The package is not valid.')).toBeDefined();
    expect(within(dialog).getByText('The package holds a link entry. Links are not allowed.')).toBeDefined();
    expect(within(dialog).getByLabelText<HTMLInputElement>('Package URL (https)').value).toBe(packageUrl);
  });

  it('keeps the inspection open on a refused commit and shows its detail', async () => {
    render((call) => {
      if (call.method === 'POST' && call.path === inspectPath) return json(inspection({ kind: 'pending', installedVersion: '1.3.0', pendingVersion: '1.3.5' }));
      if (call.method === 'POST' && call.path === commitPath) return refusal(409, 'addon.version_not_newer', 'Version 1.4.0 is not newer than 1.4.0.');
      return undefined;
    });
    inspectUrl(await openInstall());
    const review = await dialogOf('Update Books to 1.4.0');
    expect(within(review).getByText('Updates version 1.3.0 to 1.4.0 at the next start.')).toBeDefined();
    expect(within(review).getByText('Replaces the waiting version 1.3.5.')).toBeDefined();
    fireEvent.change(within(review).getByLabelText('Your password'), { target: { value: 'secret' } });
    fireEvent.click(within(review).getByRole('button', { name: 'Install update' }));
    expect(await within(review).findByText('This version is not newer than the installed one.')).toBeDefined();
    expect(within(review).getByText('Version 1.4.0 is not newer than 1.4.0.')).toBeDefined();
  });
});

describe('install from a repository', () => {
  it('lists the entries, marks updates and incompatible ones and checks the chosen entry', async () => {
    const entries = {
      repository: repository(),
      keys: [],
      addons: [
        repositoryEntry(),
        repositoryEntry({ id: 'org.example.books', version: '1.6.0', installedVersion: '1.4.0', keyTrusted: false, keyFingerprint: unknownFingerprint }),
        repositoryEntry({ id: 'org.example.old', version: '0.9.0', compatible: false, incompatibleReason: 'server_version', signatureKey: null, keyFingerprint: null, keyTrusted: false }),
      ],
    };
    const { calls } = render(
      (call) => (call.method === 'POST' && call.path === inspectPath ? json(inspection({ packageSource: 'repository', sourceLabel: 'Example addons' })) : undefined),
      { [repositories]: [repository()], [`${repositories}/r1/addons`]: entries },
    );
    const dialog = await openInstall();
    fireEvent.click(within(dialog).getByRole('radio', { name: 'From a repository' }));
    expect(within(dialog).getByLabelText<HTMLSelectElement>('Repository').value).toBe('r1');
    const group = await within(dialog).findByRole('group', { name: 'Addons of the repository' });
    const rows = within(group).getAllByRole('radio');
    expect(rows.map((r) => r.closest('label')?.textContent)).toEqual([
      'org.example.feeds 2.0.0Signed by a trusted key',
      `org.example.books 1.6.0Update from 1.4.0Signed by an unknown key ${unknownFingerprint}`,
      'org.example.old 0.9.0Needs a newer serverUnsigned',
    ]);
    expect(rows.map((r) => (r as HTMLInputElement).disabled)).toEqual([false, false, true]);
    expect(within(group).getByText('Update from 1.4.0').className).toBe('tag info');
    const check = within(dialog).getByRole<HTMLButtonElement>('button', { name: 'Check package' });
    expect(check.disabled).toBe(true);
    fireEvent.click(rows[1] as HTMLElement);
    fireEvent.click(check);
    const review = await dialogOf('Install Books 1.4.0');
    expect(facts(review)['Fetched from']).toBe('Repository Example addons');
    expect(writes(calls)).toEqual([
      { method: 'POST', path: inspectPath, body: { url: null, sha256: null, repositoryId: 'r1', addonId: 'org.example.books', version: '1.6.0' } },
    ]);
  });

  it('asks for a repository when none is added and shows a refused index with its detail', async () => {
    render(() => undefined);
    let dialog = await openInstall();
    fireEvent.click(within(dialog).getByRole('radio', { name: 'From a repository' }));
    expect(within(dialog).getByText('No repository is added yet. Add one below or install from a URL.')).toBeDefined();
    cleanup();

    render((call) => (call.path === `${repositories}/r1/addons` ? refusal(400, 'addon.repository_invalid', 'The index has no addons list.') : undefined), {
      [repositories]: [repository()],
    });
    dialog = await openInstall();
    fireEvent.click(within(dialog).getByRole('radio', { name: 'From a repository' }));
    expect(await within(dialog).findByText('The repository or its index is not valid.')).toBeDefined();
    expect(within(dialog).getByText('The index has no addons list.')).toBeDefined();
  });
});

describe('apply update', () => {
  const books = addonView({ update: { version: '1.6.0', repositoryId: 'r1' } });

  it('inspects the found update once and commits it like an install', async () => {
    const { calls } = render(
      (call) => {
        if (call.method === 'POST' && call.path === '/api/v1/addons/org.example.books/update')
          return json(inspection({ version: '1.6.0', kind: 'pending', installedVersion: '1.4.0', packageSource: 'repository', sourceLabel: 'Example addons', token: 'tok-u' }));
        if (call.method === 'POST' && call.path === commitPath) return json(committed({ version: '1.6.0', kind: 'pending' }));
        return undefined;
      },
      { [list]: addonList([books]) },
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Update to 1.6.0' }));
    const review = await dialogOf('Update Books to 1.6.0');
    expect(within(review).getByText('Updates version 1.4.0 to 1.6.0 at the next start.')).toBeDefined();
    expect(facts(review).Signature).toBe('Signed by Example key');
    fireEvent.change(within(review).getByLabelText('Your password'), { target: { value: 'secret' } });
    fireEvent.click(within(review).getByRole('button', { name: 'Install update' }));
    const done = await dialogOf('Books installed');
    expect(within(done).getByRole('status').textContent).toBe('Version 1.6.0 of Books loads at the next start.');
    fireEvent.click(within(done).getByRole('button', { name: 'Close' }));
    await waitFor(() => {
      expect(screen.queryByRole('dialog')).toBeNull();
    });
    expect(writes(calls)).toEqual([
      { method: 'POST', path: '/api/v1/addons/org.example.books/update', body: null },
      { method: 'POST', path: commitPath, body: { token: 'tok-u', confirmUnsigned: false, password: 'secret' } },
    ]);
  });

  it('shows the refusal of the update inspection', async () => {
    render((call) => (call.method === 'POST' ? problem(409, 'addon.no_update') : undefined), { [list]: addonList([books]) });
    fireEvent.click(await screen.findByRole('button', { name: 'Update to 1.6.0' }));
    const dialog = await dialogOf('Update Books');
    expect(await within(dialog).findByText('No update was found for this addon.')).toBeDefined();
  });

  it('names a signed package without a key name by its fingerprint', async () => {
    render(
      (call) => (call.method === 'POST' ? json(inspection({ keyName: null, kind: 'pending', installedVersion: '1.4.0', version: '1.6.0' })) : undefined),
      { [list]: addonList([books]) },
    );
    fireEvent.click(await screen.findByRole('button', { name: 'Update to 1.6.0' }));
    expect(facts(await dialogOf('Update Books to 1.6.0')).Signature).toBe(`Signed by ${signedFingerprint}`);
  });
});
