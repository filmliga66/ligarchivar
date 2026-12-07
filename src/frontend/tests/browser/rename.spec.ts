import { expect, test, type Page, type Route } from '@playwright/test';
import type { EventDetailDto, TreeNodeDto } from '../../src/types/archive';

const event: EventDetailDto = {
  name: 'Testveranstaltung',
  path: 'Digitalfoto/2026/F/Testveranstaltung',
  filePrefix: 'f2026',
  isValid: true,
  isInPictures: true,
  renameStartRange: { min: 1, max: 998 },
  files: [
    { name: 'f2026-0001', extensions: ['jpg'], properties: [], isValid: true, isOrphaned: false,
      lastWriteTimeUtc: '2026-06-02T10:00:00Z', sidecars: [], xmpUnassignedReason: null },
    { name: 'f2026-0002', extensions: ['jpg'], properties: [], isValid: true, isOrphaned: false,
      lastWriteTimeUtc: '2026-06-01T10:00:00Z', sidecars: [], xmpUnassignedReason: null },
  ],
};

async function openEvent(page: Page, onRename: (route: Route) => Promise<void>, detail = event) {
  const tree: TreeNodeDto[] = [
    { name: detail.name, path: detail.path, nodeType: 'event', isValid: detail.isValid, children: null },
  ];

  await page.route('**/api/**', async (route) => {
    const request = route.request();
    const url = new URL(request.url());
    if (url.pathname === '/api/auth/status' && request.method() === 'GET') {
      return route.fulfill({ json: { authenticated: true } });
    }
    if (url.pathname === '/api/archive/tree' && request.method() === 'GET') {
      return route.fulfill({ json: tree });
    }
    if (url.pathname === '/api/events' && request.method() === 'GET' && url.searchParams.get('path') === detail.path) {
      return route.fulfill({ json: detail });
    }
    if (['/api/events/rename', '/api/events/rename-by-datetime'].includes(url.pathname) && request.method() === 'POST') {
      return onRename(route);
    }
    return route.abort();
  });

  await page.goto('/');
  await page.getByRole('treeitem').getByText(detail.name, { exact: true }).click();
}

test('only whole start numbers within the server range can be submitted', async ({ page }) => {
  const requests: number[] = [];
  await openEvent(page, (route) => {
    requests.push(route.request().postDataJSON().startNumber);
    return route.fulfill({ json: event });
  });
  const input = page.getByRole('spinbutton', { name: 'Startnummer' });
  const rename = page.getByRole('button', { name: 'Umbenennen', exact: true });

  await expect(page.getByText('Zulässige Startnummern für diese Dateiliste: 1 bis 998.')).toBeVisible();
  await expect(input).toHaveAttribute('min', '1');
  await expect(input).toHaveAttribute('max', '998');
  for (const invalid of ['0', '999', '1000', '1.5', '']) {
    await input.fill(invalid);
    await expect(input).toHaveAttribute('aria-invalid', 'true');
    await expect(page.getByRole('alert')).toContainText('Bitte eine ganze Startnummer');
    await expect(rename).toBeDisabled();
    await input.press('Enter');
  }
  await expect(page.getByRole('button', { name: 'Nach Datum umbenennen' })).toBeEnabled();
  expect(requests).toEqual([]);

  await input.fill('998');
  const submitted = page.waitForResponse(response => new URL(response.url()).pathname === '/api/events/rename');
  await rename.click();
  await submitted;
  expect(requests).toEqual([998]);
});

test('an invalid event remains selectable with files visible and both renames disabled', async ({ page }) => {
  const name = 'Ordner ohne Datum';
  const invalidEvent: EventDetailDto = {
    ...event,
    name,
    path: `Digitalfoto/2026/F/${name}`,
    filePrefix: '',
    isValid: false,
    renameStartRange: null,
  };
  await openEvent(page, () => {
    throw new Error('An invalid event must not submit a rename request');
  }, invalidEvent);

  await expect(page.getByRole('treeitem').getByTitle('Ungültig')).toBeVisible();
  await expect(page.getByRole('heading', { name })).toBeVisible();
  await expect(page.getByRole('cell', { name: event.files[0].name })).toBeVisible();
  await expect(page.getByRole('spinbutton', { name: 'Startnummer' })).toBeDisabled();
  await expect(page.getByRole('button', { name: 'Umbenennen', exact: true })).toBeDisabled();
  await expect(page.getByRole('button', { name: 'Nach Datum umbenennen' })).toBeDisabled();
  await expect(page.getByText('Der Veranstaltungsordner hat einen ungültigen Namen.', { exact: false })).toBeVisible();
});

test('renumbering uses the displayed file order and shows the new names', async ({ page }) => {
  await openEvent(page, (route) => route.fulfill({
    json: {
      ...event,
      files: [
        { ...event.files[1], name: 'f2026-0042' },
        { ...event.files[0], name: 'f2026-0043' },
      ],
      rename: { operationId: 'test-operation', renamed: 2, deleted: 0, missingAuditEntries: 0 },
    } satisfies EventDetailDto,
  }));
  const fileNames = page.getByRole('cell', { name: /^f2026-\d{4}$/ });
  await expect(fileNames).toHaveText(['f2026-0001', 'f2026-0002']);
  await page.getByRole('button', { name: 'Datum', exact: true }).click();
  await expect(fileNames).toHaveText(['f2026-0002', 'f2026-0001']);
  await page.getByRole('spinbutton', { name: 'Startnummer' }).fill('42');

  const renameRequest = page.waitForRequest((request) => new URL(request.url()).pathname === '/api/events/rename');
  await page.getByRole('button', { name: 'Umbenennen', exact: true }).click();
  const request = await renameRequest;
  expect(request.method()).toBe('POST');
  expect(new URL(request.url()).searchParams.get('path')).toBe(event.path);
  expect(request.postDataJSON()).toEqual({ startNumber: 42, fileOrder: ['f2026-0002', 'f2026-0001'] });

  await expect(fileNames).toHaveText(['f2026-0042', 'f2026-0043']);
  await expect(page.getByRole('status')).toContainText('2 Dateien umbenannt, 0 DNG-Dateien gelöscht.');
});

test('XMP details stay in the media row and unassigned XMPs have no media date', async ({ page }) => {
  const [photo, video] = event.files;
  const photoWithXmp = {
    ...photo,
    isValid: false,
    extensions: ['.JPG', '.DNG'],
    sidecars: [
      { name: `${photo.name}.JPG.xmp`, isValid: true, referenceKind: 'FileName' },
      { name: `${photo.name.toUpperCase()}.XMP`, isValid: false, referenceKind: 'GroupName' },
    ],
  } satisfies EventDetailDto['files'][number];
  const orphan = {
    ...photo,
    name: 'fehlendes.MP4.xmp',
    extensions: ['.xmp'],
    lastWriteTimeUtc: null,
    xmpUnassignedReason: 'NoMatchingMedia',
  } satisfies EventDetailDto['files'][number];
  await openEvent(page, () => { throw new Error('Viewing XMP files must not submit a rename'); }, {
    ...event,
    files: [orphan, photoWithXmp, video, { ...orphan, name: 'mehrdeutig.xmp', xmpUnassignedReason: 'Ambiguous' }],
  });

  const photoRow = page.getByRole('row').filter({ hasText: photo.name });
  const sidecar = photoRow.getByRole('listitem').filter({ hasText: '.JPG.xmp' });
  await expect(sidecar).toBeHidden();
  await photoRow.getByText('2 × XMP', { exact: true }).click();
  await expect(photoRow.getByRole('listitem')).toHaveText([
    `${photo.name}.JPG.xmp`,
    `${photo.name.toUpperCase()}.XMP (ungültiger Dateiname)`,
  ]);
  await expect(photoRow.getByRole('cell', { name: 'ungültig', exact: true })).toBeVisible();
  await expect(photoRow.getByRole('cell').nth(1)).toHaveText('.JPG.DNG');
  await expect(photoRow.getByRole('cell').nth(3)).toContainText('02.06.2026');
  const unassignedRow = page.getByRole('row').filter({ hasText: orphan.name });
  await expect(unassignedRow.getByRole('cell').nth(3)).toHaveText('—');
  await expect(unassignedRow).toContainText('Nicht zugeordnet: Kein passendes Medium');
  await expect(page.getByRole('row').filter({ hasText: 'mehrdeutig.xmp' }))
    .toContainText('Nicht zugeordnet: Mehrdeutiger Treffer');

  await page.getByRole('button', { name: 'Datum', exact: true }).click();
  await expect(page.getByRole('row').nth(1)).toContainText(video.name);
  await expect(page.getByRole('row').nth(2)).toContainText(photo.name);
  await expect(page.getByRole('row')).toHaveCount(5);
});

test('a missing audit entry reports the operation ID and reloads the files that did change', async ({ page }) => {
  let executed = false;
  await openEvent(page, (route) => {
    executed = true;
    return route.fulfill({
      status: 500,
      json: {
        message: '2 Dateien umbenannt, 0 DNG-Dateien gelöscht. Ein Protokolleintrag fehlt. Vorgangs-ID: test-operation.',
        rename: { operationId: 'test-operation', renamed: 2, deleted: 0, missingAuditEntries: 1 },
      },
    });
  });
  await page.route('**/api/events?*', (route) => executed
    ? route.fulfill({ json: { ...event, files: [{ ...event.files[0], name: 'Neu' }] } })
    : route.fallback());

  await page.getByRole('button', { name: 'Umbenennen', exact: true }).click();
  await expect(page.getByRole('alert')).toContainText('Vorgangs-ID: test-operation');
  await expect(page.getByRole('cell', { name: 'Neu', exact: true })).toBeVisible();
});

for (const [button, endpoint] of [
  ['Umbenennen', '/api/events/rename'],
  ['Nach Datum umbenennen', '/api/events/rename-by-datetime'],
]) {
  test(`${button}: confirms only the listed deletions and cancellation never executes`, async ({ page }) => {
    const requests: { path: string; body: Record<string, unknown> }[] = [];
    await openEvent(page, (route) => {
      const request = route.request();
      const body = request.postDataJSON() ?? {};
      requests.push({ path: new URL(request.url()).pathname, body });
      if (body.confirmationToken) {
        return route.fulfill({ json: { ...event, files: [{ ...event.files[0], name: 'Neu' }] } });
      }
      return route.fulfill({
        status: 202,
        json: { filesToDelete: ['RAW.DNG', 'raw_bearbeitet.dng'], confirmationToken: 'test-confirmation' },
      });
    });

    const rename = page.getByRole('button', { name: button, exact: true });
    const dialog = page.getByRole('dialog');
    await rename.click();
    await expect(dialog.getByRole('listitem')).toHaveText(['RAW.DNG', 'raw_bearbeitet.dng']);
    await expect(dialog).toContainText('endgültig gelöscht');
    await dialog.getByRole('button', { name: 'Abbrechen' }).click();
    await expect(dialog).not.toBeVisible();
    expect(requests).toHaveLength(1);

    await rename.click();
    await dialog.getByRole('button', { name: 'DNG-Dateien endgültig löschen' }).click();
    await expect(dialog).not.toBeVisible();
    await expect(page.getByRole('cell', { name: 'Neu', exact: true })).toBeVisible();
    expect(requests).toHaveLength(3);
    expect(requests.every((request) => request.path === endpoint)).toBe(true);
    expect(requests[0].body).not.toHaveProperty('confirmationToken');
    expect(requests[2].body).toEqual({ ...requests[1].body, confirmationToken: 'test-confirmation' });
  });
}

test('a changed deletion plan requires a second confirmation and shows execution errors', async ({ page }) => {
  const tokens: (string | undefined)[] = [];
  await openEvent(page, (route) => {
    const { confirmationToken } = route.request().postDataJSON();
    tokens.push(confirmationToken);
    if (confirmationToken === 'updated') {
      return route.fulfill({
        status: 500,
        json: { message: "Datei 'new.dng' konnte nicht gelöscht werden. Es kann bereits Teiländerungen geben. Bitte die Dateiliste neu laden." },
      });
    }
    return route.fulfill({
      status: 202,
      json: confirmationToken
        ? { filesToDelete: ['new.dng'], confirmationToken: 'updated' }
        : { filesToDelete: ['original.dng'], confirmationToken: 'original' },
    });
  });

  await page.getByRole('button', { name: 'Umbenennen', exact: true }).click();
  const dialog = page.getByRole('dialog');
  const confirm = dialog.getByRole('button', { name: 'DNG-Dateien endgültig löschen' });
  await expect(dialog.getByRole('listitem')).toHaveText(['original.dng']);
  await confirm.click();
  await expect(dialog.getByRole('listitem')).toHaveText(['new.dng']);
  expect(tokens).toEqual([undefined, 'original']);

  await confirm.click();
  await expect(dialog).not.toBeVisible();
  await expect(page.getByRole('alert')).toContainText("Datei 'new.dng' konnte nicht gelöscht werden.");
  await expect(page.getByRole('alert')).toContainText('Teiländerungen');
  await expect(page.getByRole('alert')).toContainText('Dateiliste neu laden');
  expect(tokens).toEqual([undefined, 'original', 'updated']);
});
