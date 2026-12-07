import { expect, test, type Page } from '@playwright/test';
import type { EventDetailDto, TreeNodeDto } from '../../src/types/archive';

const club = 'Digitalfoto/2024/G-Gemeinde';
const invalidName = 'G_2024-09_05-Bundeswehr Gelöbnis';
const correctedName = 'G_2024-09-05_Bundeswehr_Geloebnis';
const typo = 'G_2024-09-06_Bundeswerh';
const fixedTypo = 'G_2024-09-06_Bundeswehr';

async function openArchive(page: Page, extraName = 'ÄÖÜ äöü Bundeswerh') {
  const events = new Map([[invalidName, false], [typo, true], [extraName, false]]);
  const renames: { path: string; newName: string }[] = [];
  const details: { path: string }[] = [];
  await page.route('**/api/**', (route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.searchParams.get('path') ?? '';
    const name = path.slice(path.lastIndexOf('/') + 1);
    if (url.pathname === '/api/auth/status') return route.fulfill({ json: { authenticated: true } });
    if (url.pathname === '/api/archive/tree') {
      return route.fulfill({ json: [{
        name: 'G-Gemeinde', path: club, isValid: true, nodeType: 'club',
        children: [...events].map(([name, isValid]) => ({
          name, path: `${club}/${name}`, isValid, nodeType: 'event', children: null,
        })),
      }] satisfies TreeNodeDto[] });
    }
    if (url.pathname === '/api/events') {
      details.push({ path });
      return route.fulfill({ json: {
        name, path, isValid: events.get(name) ?? false, filePrefix: '',
        isInPictures: true, renameStartRange: null, files: [],
      } satisfies EventDetailDto });
    }
    if (url.pathname === '/api/events/rename-folder') {
      expect(request.method()).toBe('POST');
      const { newName } = request.postDataJSON();
      renames.push({ path, newName });
      if (events.has(newName)) return route.fulfill({ status: 409, json: { message: 'Der Zielname ist bereits belegt.' } });
      events.delete(name);
      events.set(newName, true);
      return route.fulfill({ json: { path: `${club}/${newName}` } });
    }
    return route.abort();
  });
  await page.goto('/');
  await page.getByText('G-Gemeinde', { exact: true }).click();
  return { renames, details };
}

test('suggests a correction, waits for confirmation and keeps the selected event open after rename', async ({ page }) => {
  const { renames, details } = await openArchive(page);
  const tree = page.getByRole('tree');
  await tree.getByText(invalidName, { exact: true }).click();
  const selected = tree.getByRole('treeitem', { selected: true });
  await expect(selected.getByTitle('Ungültig')).toBeVisible();
  await expect(page.getByRole('heading', { name: invalidName })).toBeVisible();

  const action = tree.getByRole('button', { name: `Ordner umbenennen: ${invalidName}` });
  await action.click();
  const dialog = page.getByRole('dialog', { name: 'Ordner umbenennen' });
  await expect(dialog.getByText(invalidName, { exact: true })).toBeVisible();
  await expect(dialog.getByText(/Dateien bleiben unverändert/)).toBeVisible();
  const input = dialog.getByLabel('Neuer Ordnername');
  await expect(input).toHaveValue(correctedName);
  await dialog.getByRole('button', { name: 'Abbrechen' }).click();
  await expect(dialog).toBeHidden();
  expect(renames).toEqual([]);

  await action.click();
  await input.fill(typo);
  await dialog.getByRole('button', { name: 'Umbenennen', exact: true }).click();
  await expect(dialog.getByRole('alert')).toHaveText('Der Zielname ist bereits belegt.');
  await expect(input).toHaveValue(typo);
  await input.fill(correctedName);
  await dialog.getByRole('button', { name: 'Umbenennen', exact: true }).click();

  await expect(dialog).toBeHidden();
  await expect(tree.getByText(invalidName, { exact: true })).toHaveCount(0);
  await expect(selected.getByText(correctedName, { exact: true })).toBeVisible();
  await expect(selected.getByTitle('Ungültig')).toHaveCount(0);
  await expect(page.getByRole('heading', { name: correctedName })).toBeVisible();
  expect(renames).toEqual([
    { path: `${club}/${invalidName}`, newName: typo },
    { path: `${club}/${invalidName}`, newName: correctedName },
  ]);
  expect(details).toEqual([{ path: `${club}/${invalidName}` }, { path: `${club}/${correctedName}` }]);
});

test('preserves another selection and allows manual correction of a formally valid name', async ({ page }) => {
  const { renames, details } = await openArchive(page);
  const tree = page.getByRole('tree');
  await tree.getByText(invalidName, { exact: true }).click();
  await expect(page.getByRole('heading', { name: invalidName })).toBeVisible();

  const dialog = page.getByRole('dialog', { name: 'Ordner umbenennen' });
  const input = dialog.getByLabel('Neuer Ordnername');
  await tree.getByRole('button', { name: 'Ordner umbenennen: ÄÖÜ äöü Bundeswerh' }).click();
  await expect(input).toHaveValue('AeOeUe_aeoeue_Bundeswerh');
  await input.press('Escape');
  await expect(dialog).toBeHidden();

  await tree.getByRole('button', { name: `Ordner umbenennen: ${typo}` }).click();
  await expect(input).toHaveValue(typo);
  const confirm = dialog.getByRole('button', { name: 'Umbenennen', exact: true });
  await expect(confirm).toBeDisabled();
  await input.fill(fixedTypo);
  await confirm.click();

  await expect(tree.getByText(fixedTypo, { exact: true })).toBeVisible();
  await expect(tree.getByRole('treeitem', { selected: true }).getByText(invalidName, { exact: true })).toBeVisible();
  await expect(page.getByRole('heading', { name: invalidName })).toBeVisible();
  expect(renames).toEqual([{ path: `${club}/${typo}`, newName: fixedTypo }]);
  expect(details).toEqual([{ path: `${club}/${invalidName}` }]);
});

for (const [name, suggestion] of [
  ['G_2024_09_05', 'G_2024-09-05'],
  ['G_2024_09_Bundeswehr', 'G_2024-09_Bundeswehr'],
  ['G.2024_Bundeswehr', 'G_2024_Bundeswehr'],
]) {
  test(`normalizes recognizable date parts in ${name} without guessing`, async ({ page }) => {
    const { renames } = await openArchive(page, name);
    await page.getByRole('button', { name: `Ordner umbenennen: ${name}` }).click();
    await expect(page.getByRole('dialog').getByLabel('Neuer Ordnername')).toHaveValue(suggestion);
    expect(renames).toEqual([]);
  });
}
