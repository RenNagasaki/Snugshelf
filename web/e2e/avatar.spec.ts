import { expect, test, type BrowserContext, type Page } from '@playwright/test';
import { admin, signInForToken } from './helpers';

/**
 * Profile picture and server logo (D155, Feedback I T7): upload with the crop dialog, the animation survives, an
 * unreadable file is refused with its code, the picture shows in the users list, the logo replaces the mark top left
 * and on the sign-in page, deleting brings back initials and mark. Runs in `<run>-items` after the first-time setup.
 */
test.describe.configure({ mode: 'serial' });

let context: BrowserContext | undefined;
let page: Page;
let authorization = '';

const animatedGif = Buffer.from(
  'R0lGODlhMAAgAPf/MQAAPwAA/wA/AQA/PgD/AQD//x4APiQ0CyUADD4APj4/AD8AAEwZAFAAD1o1AGAAAGoaAHABAHctAIAA/5+eZbCJm8mRNc' +
  '19jdKDZOSCN+iEJv4AAP7+AP8A/v9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/' +
  'AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP' +
  '9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/' +
  'AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP' +
  '9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/' +
  'AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP' +
  '9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/' +
  'AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP' +
  '9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AP9/AAD/ACH/C05FVFNDQVBFMi4wAwEAAAAh+QQEIQAfACwAAAAAMAAgAAAI/wAnCBwo' +
  'kIDBgwY5KFyoMIDDhw47SJwosYDFixYJEkSIkCFDiBApUsSIUaCBkygFqFypUoHLly4ByJwpM4HNmzYH6Nyp0yTKkyxZwoRJkyZOnDx5+vwZdO' +
  'XQl0VnHr2ZdOfSlE0FPI0ZFcDUnFUH+FyAIIMGDRYOqD2A9qwDB0RnIihrNkODuw00mE17QOmEkwguZHgAQQMFtRQsQJCAdihNBBXsRvBw4a7g' +
  'CIUP89ywYcECDx48qwQNuqUC0C4lWMCwQCbomglIewALWicDCpw9gxYtQLZp1ApUY0Dg2gNs2bQ96HSAu/NnDw8yWGAgm4EFCxKAcy2+AAOGB7' +
  'IfYP+YXntn7ufRKTiQfeB6dg9xuXsHT1q8+vI6z+9eMJr0b/gKvDVXcceRlpxOaukXGn+9+afVaQAyVwFxALzmVWwGJqBTeQc051kDGGiAmWGI' +
  'KcaYBXAFaMGEMkEmmQaVNXCBiJn1NUCH592lgQfXrcWWBR5oEKBLcA0IwFwZJOkBXg1k4IF0au10wHme8dbUVgp0deFUYQ1AZZVZPfiUll9pGN' +
  'aXVgaFJZlfdYkmg1duxSaXZzpXJZxqytlVmW7aCWZWa+7ZZp13pimUnlHxSWihYQaa6KBVvdkookUpGqmfhjpFqVGQJiUpoJtK1elmmOJ56JiC' +
  '0nlpoaZqiuqjqnoZWuqkr1Y6qnmzglorp7GSyiqtjqV6VJcBAQAh+QQFIgD/ACwAAAAACgAKAAAILwA3CBwo8N8/ggQNFjTI0ICBhQz/OYTY8O' +
  'GGiAYnXsSYIQNFgw8qZnRoYORIhwEBACH5BAUhAP8ALAIAAgAOAAwAAAhOABcIHChAwL+DCAcSNIjwoEKBBRs6fBhRosAGDTRk+KdhAQKPExtg' +
  '0HAwQwWPFyZKXPlPIMuX/0RiaAAzJgYMCxo6oNDQgE8DNX8ClRgQADs=',
  'base64',
);

const widePng = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAADAAAAAQCAIAAADfzGvmAAAACXBIWXMAAAABAAAAAQBPJcTWAAACpklEQVR4nGNsYPjPgA00/GfCKv7vP3b1TE' +
  'zYxf/jMJ/xPyNWcRasogMIoA6ax2CPLuOAXQMOYZwy9jhCCJdBgzWEBg8Y3A4SZ7gAJDc3KgHJL9zSQNJ92RO47M4oGSDJ/fsPkMzf+AJIvmDH' +
  'bqg0wzkgebJZHaz+F5BMbHoIl51fJw8kX/OAzPFa/QpI3uHSwu4gIGhvaWf4O7uy/gKnFENRkUxRUVhf3yqgOJDB8OJYX98TWV6GhASJ+Hi3hQ' +
  't34fHoxO4JDD+m59eekWNkqKvVq62ta25uAooDGQwMC5uaL/2TY8jO1srOzp46dSpKCNUxgMqD/WDOgXoGht/ZDo0g9kFVxmmbn/53WJXlC5a7' +
  'vYrxACODKqMdw//tO14cdHjh5c5gfwAkY/gB6ES9H55a+RXTT4Fz65P6zwxfkhkbgWx7u////ZsYDtYXr6+H2Fhs32jHwGB3SIFh4laG/w6NBV' +
  '4MjGBzPF8fys4OGdxpCAKAMdzS6HRd/Ftf3wlkcffn/4uKLMS+f1uw4BKy+HkBhvMbLh06KMiAWpiZMRyc2JEp9u1bc9NCZHElhkO1dfHXxb9O' +
  'nboGWXy7qN32Va+GQggB80Ns/b6D9owMkowMSOXsTknGnctPAtMQgwCKeomfIBKSs54yGMHFgenJsuIaSD0DMNEcgovfY7BLbLp/CBiaoijiKt' +
  '+uYXcQGQCY6cKCw/NLCyg0B5jpUBzk38jQ0pS6sWF3TcMD7dvAFCMzTcIKnu3v8CKy/TYBPVC2x1EOyTTyArP9k2ZEtj/3rxee7TfWgbK94QNQ' +
  'tp8gVg/K9lwIveghVFM3e1GDQkuDwhtwwQVxDYThHgUslmQgBSNaIQTkHj1xHFkEGFrAgnFiswmkYIS4BsIAFoxAJ0IKRrRCCMgFAFSlA3ZmMX' +
  'xoAAAAAElFTkSuQmCC',
  'base64',
);
const inItemsProject = () => test.info().project.name.endsWith('-items');

test.beforeEach(() => {
  test.skip(!inItemsProject(), 'needs the admin of the first-time setup (project <run>-items)');
});

test.beforeAll(async ({ browser }) => {
  if (!inItemsProject()) return;
  test.setTimeout(150_000);
  context = await browser.newContext({ locale: 'en-US' });
  page = await context.newPage();
  authorization = await signInForToken(page, admin.name, admin.password);
});

test.afterAll(async () => {
  if (context === undefined) return;
  await page.request.delete('api/v1/users/me/avatar', { headers: { authorization } });
  await page.request.delete('api/v1/appearance/logo', { headers: { authorization } });
  await context.close();
});

async function chooseAndSave(label: string, name: string, mimeType: string, buffer: Buffer) {
  await page.getByLabel(label).setInputFiles({ name, mimeType, buffer });
  const dialog = page.getByRole('dialog');
  await expect(dialog.getByRole('slider', { name: 'Crop frame' })).toBeVisible();
  await dialog.getByRole('button', { name: 'Save picture' }).click();
  return dialog;
}

test('an animated profile picture is uploaded, shown and deleted', async () => {
  await page.goto('account');
  const section = page.locator('.card').filter({ has: page.getByRole('heading', { name: 'Profile picture' }) });
  await expect(section.locator('[data-avatar="initials"]')).toHaveText('AD');

  const dialog = await chooseAndSave('Choose picture', 'avatar.gif', 'image/gif', animatedGif);
  await expect(dialog).toBeHidden();
  const image = section.locator('.user-avatar-large img');
  await expect(image).toBeVisible();
  const download = await page.request.get((await image.getAttribute('src')) ?? '');
  expect(download.status()).toBe(200);
  expect(['image/webp', 'image/gif']).toContain(download.headers()['content-type']);

  await page.goto('admin/users');
  await expect(page.getByRole('rowheader').filter({ hasText: admin.name }).locator('img')).toBeVisible();

  await page.goto('account');
  await section.getByRole('button', { name: 'Delete picture' }).click();
  await section.getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(section.locator('[data-avatar="initials"]')).toHaveText('AD');
  const me = await page.request.get('api/v1/users/me', { headers: { authorization } });
  expect(((await me.json()) as { avatarUrl: string | null }).avatarUrl).toBeNull();
});

test('an unreadable file is refused with its code', async () => {
  await page.goto('account');
  await page.getByLabel('Choose picture').setInputFiles({ name: 'broken.gif', mimeType: 'image/gif', buffer: animatedGif.subarray(0, 300) });
  const dialog = page.getByRole('dialog');
  const save = dialog.getByRole('button', { name: 'Save picture' });
  // Chromium may still draw the first frame of the cut file; then the server refuses it.
  if (await save.isEnabled({ timeout: 5_000 }).catch(() => false)) await save.click();
  await expect(dialog.getByRole('alert')).toHaveText('This file cannot be read. It may be damaged; try another one.');
});

test('the server logo replaces the mark, also on the sign-in page, until it is deleted', async ({ browser }) => {
  await page.goto('admin/appearance');
  const card = page.locator('.appearance-card').filter({ has: page.getByRole('heading', { name: 'Server logo' }) });
  const dialog = await chooseAndSave('Choose logo', 'logo.png', 'image/png', widePng);
  await expect(dialog).toBeHidden();
  await expect(page.locator('.brand img.server-logo')).toBeVisible();
  await expect(page.locator('.brand img.server-logo')).toHaveJSProperty('naturalHeight', 128);

  const visitor = await browser.newContext({ locale: 'en-US' });
  const signedOut = await visitor.newPage();
  await signedOut.goto('login');
  await expect(signedOut.locator('.brand img.server-logo')).toBeVisible();
  await visitor.close();

  await card.getByRole('button', { name: 'Delete logo' }).click();
  await card.getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(page.locator('.brand img.server-logo')).toHaveCount(0);
  await expect(page.locator('.brand svg')).toBeVisible();
});
