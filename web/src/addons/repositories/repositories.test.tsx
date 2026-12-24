import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeAll, describe, expect, it } from 'vitest';
import { initI18n } from '../../i18n';
import { AdminAddonsPage } from '../../pages/addons';
import { json, renderWith, writes, type Call, type Handler } from '../../requests/testHarness';
import { iconPaths } from '../../ui/icons';
import { indexKey, publisherKey, refusalBody, repository, signedFingerprint, unknownFingerprint } from '../install/testInstall';
import { addonList } from '../testAddons';

beforeAll(async () => {
  await initI18n(['en']);
});

afterEach(() => {
  cleanup();
});

const repositoriesPath = '/api/v1/addons/repositories';
const keysPath = '/api/v1/addons/keys';
const indexUrl = 'https://addons.example.org/index.json';

const refusal = (status: number, code: string, detail: string) => json(refusalBody(status, code, detail), status);
const sectionOf = async (name: string) => (await screen.findByRole('heading', { name, level: 3 })).closest('.card') as HTMLElement;
const dialogOf = async (name: string) => screen.findByRole('dialog', { name });
const gets = (calls: readonly Call[], path: string) => calls.filter((c) => c.method === 'GET' && c.path === path).length;

function render(handler: Handler, routes: Record<string, unknown> = {}) {
  return renderWith(() => <AdminAddonsPage />, {
    role: 'admin',
    routes: { '/api/v1/addons': addonList([]), [repositoriesPath]: [], [keysPath]: [], ...routes },
    handler,
  });
}

describe('repositories', () => {
  it('lists each repository with its last check and error and removes one after the confirm step', async () => {
    const failing = repository({ id: 'r2', name: 'Broken addons', url: 'https://broken.example.org/index.json', lastCheckedAt: '2026-12-23T08:00:00Z', lastError: 'The index could not be fetched.' });
    const { calls } = render((call) => (call.method === 'DELETE' ? json(null, 204) : undefined), { [repositoriesPath]: [repository(), failing] });
    const section = await sectionOf('Repositories');
    const rows = await within(section).findAllByRole('listitem');
    expect(rows.map((row) => row.querySelector('div')?.textContent)).toEqual([
      `Example addons${indexUrl}Not checked yet`,
      `Broken addonshttps://broken.example.org/index.jsonLast check: ${new Date('2026-12-23T08:00:00Z').toLocaleString('en')}Last error: The index could not be fetched.`,
    ]);
    const remove = within(section).getByRole('button', { name: 'Remove repository Broken addons' });
    expect(remove.querySelector('path')?.getAttribute('d')).toBe(iconPaths.trash);
    fireEvent.click(remove);
    expect(within(section).getByText('The repository is removed. Installed addons stay.')).toBeDefined();
    fireEvent.click(within(section).getByRole('button', { name: 'Yes, remove' }));
    await waitFor(() => {
      expect(gets(calls, repositoriesPath)).toBe(2);
    });
    expect(writes(calls)).toEqual([{ method: 'DELETE', path: `${repositoriesPath}/r2`, body: null }]);
  });

  it('adds a repository and offers each of its keys for trust on its own', async () => {
    let trusted = [publisherKey()];
    const added = {
      repository: repository(),
      keys: [indexKey({ id: 'example-2025', fingerprint: signedFingerprint, publicKey: 'MCowBQYDK2VwAyEAtrusted', trusted: true }), indexKey()],
    };
    const { calls } = render((call) => {
      if (call.method === 'POST' && call.path === repositoriesPath) return json(added, 201);
      if (call.method === 'GET' && call.path === keysPath) return json(trusted);
      if (call.method === 'POST' && call.path === keysPath) {
        trusted = [...trusted, publisherKey({ fingerprint: unknownFingerprint, name: 'example-2026' })];
        return json(trusted.at(-1), 201);
      }
      return undefined;
    });
    const section = await sectionOf('Repositories');
    const add = within(section).getByRole<HTMLButtonElement>('button', { name: 'Add repository' });
    fireEvent.change(within(section).getByLabelText('Index URL (https)'), { target: { value: 'http://addons.example.org/index.json' } });
    expect(add.disabled).toBe(true);
    fireEvent.change(within(section).getByLabelText('Index URL (https)'), { target: { value: indexUrl } });
    fireEvent.click(add);

    const offered = await within(section).findByRole('region', { name: 'Keys of Example addons' });
    const keyRows = within(offered).getAllByRole('listitem');
    expect(keyRows.map((row) => row.querySelector('div')?.textContent)).toEqual([`example-2025${signedFingerprint}`, `example-2026${unknownFingerprint}`]);
    expect(within(keyRows[0] as HTMLElement).getByText('Trusted').className).toBe('tag ok');
    fireEvent.click(within(offered).getByRole('button', { name: 'Trust key example-2026' }));

    const dialog = await dialogOf('Trust publisher key');
    expect(within(dialog).getByText(unknownFingerprint)).toBeDefined();
    expect(within(dialog).queryByLabelText('Public key (Ed25519, base64)')).toBeNull();
    expect(within(dialog).getByLabelText<HTMLInputElement>('Name (optional)').value).toBe('example-2026');
    fireEvent.change(within(dialog).getByLabelText('Your password'), { target: { value: 'secret' } });
    fireEvent.click(within(dialog).getByRole('button', { name: 'Trust key' }));
    await waitFor(() => {
      expect(screen.queryByRole('dialog')).toBeNull();
    });
    expect(await within(keyRows[1] as HTMLElement).findByText('Trusted')).toBeDefined();
    expect(writes(calls)).toEqual([
      { method: 'POST', path: repositoriesPath, body: { url: indexUrl } },
      { method: 'POST', path: keysPath, body: { publicKey: 'MCowBQYDK2VwAyEAexample', name: 'example-2026', password: 'secret' } },
    ]);
  });

  it('says when an added repository offers no keys and shows a refused index with its detail', async () => {
    let answer = refusal(400, 'addon.repository_invalid', 'The index names no publisher keys list.');
    render((call) => (call.method === 'POST' ? answer : undefined));
    const section = await sectionOf('Repositories');
    fireEvent.change(within(section).getByLabelText('Index URL (https)'), { target: { value: indexUrl } });
    fireEvent.click(within(section).getByRole('button', { name: 'Add repository' }));
    expect(await within(section).findByText('The repository or its index is not valid.')).toBeDefined();
    expect(within(section).getByText('The index names no publisher keys list.')).toBeDefined();

    answer = json({ repository: repository(), keys: [] }, 201);
    fireEvent.click(within(section).getByRole('button', { name: 'Add repository' }));
    const offered = await within(section).findByRole('region', { name: 'Keys of Example addons' });
    expect(within(offered).getByText('This repository offers no keys. Its packages install as unsigned.')).toBeDefined();
    expect(within(section).queryByText('The repository or its index is not valid.')).toBeNull();
  });
});

describe('trusted keys', () => {
  it('lists the keys with fingerprints and removes one after the warning', async () => {
    const { calls } = render((call) => (call.method === 'DELETE' ? json(null, 204) : undefined), {
      [keysPath]: [publisherKey(), publisherKey({ fingerprint: unknownFingerprint, name: null })],
    });
    const section = await sectionOf('Trusted keys');
    const rows = await within(section).findAllByRole('listitem');
    const trustedAt = new Date('2026-12-20T09:00:00Z').toLocaleString('en');
    expect(rows.map((row) => row.querySelector('div')?.textContent)).toEqual([
      `Example key${signedFingerprint}Trusted on ${trustedAt}`,
      `Unnamed key${unknownFingerprint}Trusted on ${trustedAt}`,
    ]);
    fireEvent.click(within(section).getByRole('button', { name: 'Remove key Example key' }));
    expect(within(section).getByText('Addons signed by this key wait for your confirmation at the next start.')).toBeDefined();
    fireEvent.click(within(section).getByRole('button', { name: 'Yes, remove' }));
    await waitFor(() => {
      expect(gets(calls, keysPath)).toBe(2);
    });
    expect(writes(calls)).toEqual([{ method: 'DELETE', path: `${keysPath}/${signedFingerprint}`, body: null }]);
  });

  it('adds a key by its public key and shows a refused key with its detail', async () => {
    let answer = refusal(400, 'addon.key_invalid', 'The name of the key is longer than 200 characters. Use a shorter name.');
    const { calls } = render((call) => (call.method === 'POST' ? answer : undefined));
    const section = await sectionOf('Trusted keys');
    expect(await within(section).findByText('No key is trusted.')).toBeDefined();
    const add = within(section).getByRole('button', { name: 'Add key' });
    expect(add.querySelector('path')?.getAttribute('d')).toBe(iconPaths.plus);
    fireEvent.click(add);
    const dialog = await dialogOf('Trust publisher key');
    const submit = within(dialog).getByRole<HTMLButtonElement>('button', { name: 'Trust key' });
    fireEvent.change(within(dialog).getByLabelText('Your password'), { target: { value: 'secret' } });
    expect(submit.disabled).toBe(true);
    fireEvent.change(within(dialog).getByLabelText('Public key (Ed25519, base64)'), { target: { value: ' MCowBQYDK2VwAyEApasted ' } });
    fireEvent.click(submit);
    expect(await within(dialog).findByText('This is not a valid Ed25519 public key.')).toBeDefined();
    expect(within(dialog).getByText('The name of the key is longer than 200 characters. Use a shorter name.')).toBeDefined();

    answer = json(publisherKey({ name: null }), 201);
    fireEvent.click(submit);
    await waitFor(() => {
      expect(screen.queryByRole('dialog')).toBeNull();
    });
    expect(writes(calls)).toEqual([
      { method: 'POST', path: keysPath, body: { publicKey: 'MCowBQYDK2VwAyEApasted', name: null, password: 'secret' } },
      { method: 'POST', path: keysPath, body: { publicKey: 'MCowBQYDK2VwAyEApasted', name: null, password: 'secret' } },
    ]);
  });
});
