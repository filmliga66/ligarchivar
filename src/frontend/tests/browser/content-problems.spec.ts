import { expect, test } from '@playwright/test';
import type { EventDetailDto, TreeNodeDto } from '../../src/types/archive';

const clubPath = 'Digitalfoto/2018/A-Albverein';
const problemEventPath = `${clubPath}/A_2018-05-01_Probleme`;
const cleanEventPath = `${clubPath}/A_2018-05-02_Sauber`;
const invalidFolderPath = `${clubPath}/Ordner ohne Datum`;
const uncheckedEventPath = `${clubPath}/A_2018-05-03_Unlesbar`;

const tree: TreeNodeDto[] = [
  {
    name: 'Digitalfoto',
    path: 'Digitalfoto',
    nodeType: 'asset',
    isValid: false,
    contentCheckStatus: 'unchecked',
    contentProblemCount: 2,
    uncheckedEventCount: 1,
    children: [
      {
        name: '2018',
        path: 'Digitalfoto/2018',
        nodeType: 'year',
        isValid: false,
        contentCheckStatus: 'unchecked',
        contentProblemCount: 2,
        uncheckedEventCount: 1,
        children: [
          {
            name: 'A-Albverein',
            path: clubPath,
            nodeType: 'club',
            isValid: false,
            contentCheckStatus: 'unchecked',
            contentProblemCount: 1,
            uncheckedEventCount: 1,
            children: [
              {
                name: 'A_2018-05-01_Probleme',
                path: problemEventPath,
                nodeType: 'event',
                isValid: true,
                contentCheckStatus: 'checked',
                contentProblemCount: 3,
                uncheckedEventCount: 0,
                children: null,
              },
              {
                name: 'A_2018-05-02_Sauber',
                path: cleanEventPath,
                nodeType: 'event',
                isValid: true,
                contentCheckStatus: 'checked',
                contentProblemCount: 0,
                uncheckedEventCount: 0,
                children: null,
              },
              {
                name: 'Ordner ohne Datum',
                path: invalidFolderPath,
                nodeType: 'event',
                isValid: false,
                contentCheckStatus: 'checked',
                contentProblemCount: 0,
                uncheckedEventCount: 0,
                children: null,
              },
              {
                name: 'A_2018-05-03_Unlesbar',
                path: uncheckedEventPath,
                nodeType: 'event',
                isValid: true,
                contentCheckStatus: 'unchecked',
                contentProblemCount: 0,
                uncheckedEventCount: 1,
                children: null,
              },
            ],
          },
          {
            name: 'M-Musikverein',
            path: 'Digitalfoto/2018/M-Musikverein',
            nodeType: 'club',
            isValid: true,
            contentCheckStatus: 'checked',
            contentProblemCount: 1,
            uncheckedEventCount: 0,
            children: [
              {
                name: 'M_2018-06-01_Konzert',
                path: 'Digitalfoto/2018/M-Musikverein/M_2018-06-01_Konzert',
                nodeType: 'event',
                isValid: true,
                contentCheckStatus: 'checked',
                contentProblemCount: 2,
                uncheckedEventCount: 0,
                children: null,
              },
            ],
          },
        ],
      },
    ],
  },
];

const clubEvents = tree[0].children![0].children![0].children!;
const structure = (nodes: TreeNodeDto[]): TreeNodeDto[] => nodes.map(node => ({
  ...node,
  contentCheckStatus: 'pending',
  contentProblemCount: 0,
  uncheckedEventCount: 0,
  children: node.children ? structure(node.children) : null,
}));

const problemEvent: EventDetailDto = {
  name: 'A_2018-05-01_Probleme',
  path: problemEventPath,
  filePrefix: 'A_2018-05-01_',
  isValid: true,
  isInPictures: true,
  renameStartRange: { min: 1, max: 997 },
  problemSummary: {
    totalGroups: 3,
    problemEntryCount: 3,
    invalidNameCount: 2,
    orphanedDngCount: 1,
    unassignedXmpCount: 1,
  },
  files: [
    {
      name: 'A_2018-05-01_001',
      extensions: ['.jpg'],
      properties: [],
      isValid: true,
      isOrphaned: false,
      lastWriteTimeUtc: '2018-05-01T12:00:00Z',
      sidecars: [],
      xmpUnassignedReason: null,
      problemReasons: [],
    },
    {
      name: 'photo',
      extensions: ['.jpg'],
      properties: [],
      isValid: false,
      isOrphaned: false,
      lastWriteTimeUtc: '2018-05-01T10:00:00Z',
      sidecars: [],
      xmpUnassignedReason: null,
      problemReasons: ['Ungültiges Namensschema'],
    },
    {
      name: 'orphan',
      extensions: ['.dng'],
      properties: [],
      isValid: false,
      isOrphaned: true,
      lastWriteTimeUtc: '2018-05-01T11:00:00Z',
      sidecars: [],
      xmpUnassignedReason: null,
      problemReasons: ['Ungültiges Namensschema', 'Verwaiste DNG-Datei'],
    },
    {
      name: 'A_2018-05-01_999.jpg.xmp',
      extensions: ['.xmp'],
      properties: [],
      isValid: true,
      isOrphaned: false,
      lastWriteTimeUtc: null,
      sidecars: [],
      xmpUnassignedReason: 'NoMatchingMedia',
      problemReasons: ['Nicht zugeordnet: Kein passendes Medium'],
    },
  ],
};

const cleanEvent: EventDetailDto = {
  name: 'A_2018-05-02_Sauber',
  path: cleanEventPath,
  filePrefix: 'A_2018-05-02_',
  isValid: true,
  isInPictures: true,
  renameStartRange: { min: 1, max: 998 },
  problemSummary: {
    totalGroups: 2,
    problemEntryCount: 0,
    invalidNameCount: 0,
    orphanedDngCount: 0,
    unassignedXmpCount: 0,
  },
  files: [
    {
      name: 'A_2018-05-02_001',
      extensions: ['.jpg'],
      properties: [],
      isValid: true,
      isOrphaned: false,
      lastWriteTimeUtc: '2018-05-02T10:00:00Z',
      sidecars: [],
      xmpUnassignedReason: null,
      problemReasons: [],
    },
    {
      name: 'A_2018-05-02_002',
      extensions: ['.jpg'],
      properties: [],
      isValid: true,
      isOrphaned: false,
      lastWriteTimeUtc: '2018-05-02T11:00:00Z',
      sidecars: [],
      xmpUnassignedReason: null,
      problemReasons: [],
    },
  ],
};

test('shows distinct tree badges, summary, plain-text reasons, persistent filter, rename lock, and reload states', async ({ page }) => {
  let treeMode: 'ok' | 'pending' | 'error' = 'ok';
  let releaseFirstClubCheck: (() => void) | undefined;
  const contentRequests: (string | null)[] = [];
  let eventMode: 'ok' | 'pending' | 'error' = 'ok';
  let releasePendingTree: (() => void) | null = null;
  let releasePendingEvent: (() => void) | null = null;
  const renameBodies: Record<string, unknown>[] = [];

  await page.route('**/api/**', async (route) => {
    const request = route.request();
    const url = new URL(request.url());

    if (url.pathname === '/api/auth/status') {
      return route.fulfill({ json: { authenticated: true } });
    }
    if (url.pathname === '/api/archive/tree') {
      if (url.searchParams.get('includeContent') !== 'false') {
        const path = url.searchParams.get('path');
        contentRequests.push(path);
        if (path === clubPath && contentRequests.length === 1) {
          await new Promise<void>(resolve => { releaseFirstClubCheck = resolve; });
        }
        return route.fulfill({ json: path === clubPath ? clubEvents : tree });
      }
      if (treeMode === 'pending') {
        await new Promise<void>((resolve) => {
          releasePendingTree = resolve;
        });
      }
      if (treeMode === 'error') {
        return route.fulfill({ status: 500, json: { message: 'Baum-Fehler' } });
      }
      return route.fulfill({ json: structure(tree) });
    }
    if (url.pathname === '/api/events') {
      const path = url.searchParams.get('path');
      if (eventMode === 'pending') {
        await new Promise<void>((resolve) => {
          releasePendingEvent = resolve;
        });
      }
      if (eventMode === 'error') {
        return route.fulfill({ status: 500, json: { message: 'Event-Fehler' } });
      }
      if (path === problemEventPath) return route.fulfill({ json: problemEvent });
      if (path === cleanEventPath) return route.fulfill({ json: cleanEvent });
      return route.fulfill({ status: 404 });
    }
    if (url.pathname === '/api/events/rename') {
      renameBodies.push(request.postDataJSON());
      return route.fulfill({ json: { ...cleanEvent, path: problemEventPath, name: problemEvent.name } });
    }
    return route.abort();
  });

  await page.goto('/');

  const nodeRow = (name: string) =>
    page.getByRole('treeitem').filter({ has: page.getByText(name, { exact: true }) }).last().locator(':scope > div');

  const assetRow = nodeRow('Digitalfoto');
  await expect(assetRow).toContainText('! Ordner');
  await expect(assetRow).toContainText('Prüfung ausstehend');
  await expect(assetRow).not.toContainText('⚠');

  await page.getByTitle('Alle aufklappen').click();
  const problemNode = nodeRow('A_2018-05-01_Probleme');
  await expect(problemNode).toContainText('Prüfung ausstehend');
  expect(contentRequests).toEqual([]);

  await page.getByTitle('Alle zuklappen').click();
  await page.getByText('Digitalfoto', { exact: true }).click();
  await page.getByText('2018', { exact: true }).click();
  const albvereinItem = nodeRow('A-Albverein');
  await expect(albvereinItem).toContainText('! Ordner');
  await page.getByText('A-Albverein', { exact: true }).click();
  await expect(problemNode).toContainText('Prüfung läuft…');
  await expect.poll(() => contentRequests).toEqual([clubPath]);
  releaseFirstClubCheck!();

  await expect(problemNode).toContainText('⚠ 3 Inhalt');
  await expect(problemNode).not.toContainText('! Ordner');
  await expect(problemNode).not.toContainText('? Nicht geprüft');
  await expect(albvereinItem).toContainText('⚠ 1 Ordner');
  await expect(albvereinItem).toContainText('? Nicht geprüft');
  await expect(assetRow).toContainText('⚠ 1 Ordner (Teilprüfung)');
  await expect(assetRow).toContainText('Prüfung ausstehend');

  await page.getByRole('button', { name: 'Archiv prüfen', exact: true }).click();
  await expect(assetRow).toContainText('⚠ 2 Ordner');
  await expect(assetRow).not.toContainText('Prüfung ausstehend');
  expect(contentRequests).toEqual([clubPath, null]);

  const cleanNode = nodeRow('A_2018-05-02_Sauber');
  await expect(cleanNode).not.toContainText('⚠');
  await expect(cleanNode).not.toContainText('? Nicht geprüft');

  const invalidFolderNode = nodeRow('Ordner ohne Datum');
  await expect(invalidFolderNode).toContainText('! Ordner');
  await expect(invalidFolderNode).not.toContainText('⚠');

  const uncheckedNode = nodeRow('A_2018-05-03_Unlesbar');
  await expect(uncheckedNode).toContainText('? Nicht geprüft');
  await expect(uncheckedNode).not.toContainText('⚠');

  // Open problem event and verify summary + status column reasons
  await page.getByText('A_2018-05-01_Probleme', { exact: true }).click();
  await expect(page.getByText('3 Dateigruppen · 2 mit ungültigem Namen · 1 verwaiste DNG · 1 nicht zugeordnete XMP')).toBeVisible();
  await expect(page.getByRole('row').filter({ hasText: 'orphan' })).toContainText('Ungültiges Namensschema');
  await expect(page.getByRole('row').filter({ hasText: 'orphan' })).toContainText('Verwaiste DNG-Datei');
  await expect(page.getByRole('row').filter({ hasText: 'A_2018-05-01_999.jpg.xmp' }))
    .toContainText('Nicht zugeordnet: Kein passendes Medium');

  // Sort by date first so unfiltered order starts with photo, orphan, A_2018-05-01_001
  await page.getByRole('button', { name: 'Datum', exact: true }).click();

  // Enable "Nur Probleme" filter
  const filterBtn = page.getByRole('button', { name: 'Nur Probleme', exact: true });
  await filterBtn.click();
  await expect(filterBtn).toHaveAttribute('aria-pressed', 'true');
  await expect(page.getByRole('cell', { name: 'A_2018-05-01_001', exact: true })).toHaveCount(0);
  await expect(page.getByRole('cell', { name: 'photo', exact: true })).toBeVisible();

  // Both rename actions are blocked while filter is active
  await expect(page.getByRole('button', { name: 'Umbenennen', exact: true })).toBeDisabled();
  await expect(page.getByRole('button', { name: 'Nach Datum umbenennen' })).toBeDisabled();
  await expect(page.getByText('Filter „Nur Probleme“ ist aktiv.')).toBeVisible();

  // Switch to clean event: filter stays active and shows explicit notice instead of empty table
  await page.getByText('A_2018-05-02_Sauber', { exact: true }).click();
  await expect(filterBtn).toHaveAttribute('aria-pressed', 'true');
  await expect(page.getByText('2 Dateigruppen · Keine Probleme')).toBeVisible();
  await expect(page.getByText('Keine Probleme in dieser Veranstaltung gefunden.')).toBeVisible();
  await expect(page.getByRole('table')).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Umbenennen', exact: true })).toBeDisabled();
  await expect(page.getByRole('button', { name: 'Nach Datum umbenennen' })).toBeDisabled();

  // Switch back to problem event and turn filter off -> full unfiltered fileOrder is sent to rename
  await page.getByText('A_2018-05-01_Probleme', { exact: true }).click();
  await filterBtn.click();
  await expect(filterBtn).toHaveAttribute('aria-pressed', 'false');
  await expect(page.getByRole('cell', { name: 'A_2018-05-01_001', exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Umbenennen', exact: true }).click();
  expect(renameBodies).toEqual([
    { startNumber: 1, fileOrder: ['photo', 'orphan', 'A_2018-05-01_001'] },
  ]);

  // Verify loading and error states during reload never claim "Keine Probleme" (even with active filter) and mark tree unchecked
  await page.getByText('A_2018-05-02_Sauber', { exact: true }).click();
  await expect(page.getByText('2 Dateigruppen · Keine Probleme')).toBeVisible();
  await filterBtn.click();
  await expect(page.getByText('Keine Probleme in dieser Veranstaltung gefunden.')).toBeVisible();

  // The pending event refresh must hide the old event result even after the tree refresh succeeds.
  treeMode = 'ok';
  eventMode = 'pending';
  await page.getByRole('button', { name: 'Neu laden' }).click();
  await expect(cleanNode).toContainText('Prüfung läuft…');
  await expect(page.getByText(/Keine Probleme/)).toHaveCount(0);
  await expect(page.getByText('Prüfstatus wird geladen…')).toBeVisible();

  await expect.poll(() => releasePendingEvent).toBeTruthy();
  eventMode = 'error';
  releasePendingEvent!();
  // Wait for React Query retries (2 retries) to settle into error state
  await expect(page.getByText('Prüfstatus nicht aktuell (Laden fehlgeschlagen)')).toBeVisible({ timeout: 15_000 });
  await expect(page.getByText(/Keine Probleme/)).toHaveCount(0);
  await expect(cleanNode).toContainText('? Nicht geprüft');

  await page.getByRole('button', { name: 'Archiv prüfen', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Archiv prüfen', exact: true })).toBeEnabled();
  await expect(cleanNode).not.toContainText('? Nicht geprüft');

  // Also test tree request failing independently while event succeeds
  treeMode = 'pending';
  eventMode = 'ok';
  await page.getByRole('button', { name: 'Neu laden' }).click();
  await expect.poll(() => releasePendingTree).toBeTruthy();
  treeMode = 'error';
  releasePendingTree!();
  await expect(page.getByText('Baum-Fehler')).toBeVisible({ timeout: 15_000 });
  await expect(cleanNode).toContainText('? Nicht geprüft');
});

test('reload rechecks only open, explicitly checked clubs and drops an older response', async ({ page }) => {
  const calls: string[] = [];
  let releaseOldCheck: (() => void) | undefined;

  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/auth/status') return route.fulfill({ json: { authenticated: true } });
    if (url.pathname !== '/api/archive/tree') return route.abort();
    if (url.searchParams.get('includeContent') === 'false') {
      calls.push('structure');
      return route.fulfill({ json: structure(tree) });
    }

    calls.push(url.searchParams.get('path') ?? 'archive');
    if (!releaseOldCheck) {
      await new Promise<void>(resolve => { releaseOldCheck = resolve; });
      // Depending on timing, the browser may already have canceled the request.
      await route.fulfill({ json: clubEvents }).catch(() => undefined);
      return;
    }
    return route.fulfill({ json: clubEvents.map(event => ({ ...event, contentProblemCount: 0 })) });
  });

  await page.goto('/');
  await page.getByText('Digitalfoto', { exact: true }).click();
  await page.getByText('2018', { exact: true }).click();
  await page.getByText('A-Albverein', { exact: true }).click();
  await expect.poll(() => releaseOldCheck).toBeTruthy();
  await page.getByTitle('Alle aufklappen').click();
  const oldRequestCanceled = page.waitForEvent('requestfailed', request => {
    const url = new URL(request.url());
    return url.pathname === '/api/archive/tree' && url.searchParams.get('path') === clubPath;
  });
  await page.getByRole('button', { name: 'Neu laden' }).click();
  await oldRequestCanceled;
  await expect.poll(() => calls.slice().sort()).toEqual([clubPath, clubPath, 'structure', 'structure'].sort());

  const eventRow = page.getByText('A_2018-05-01_Probleme', { exact: true }).locator('..');
  await expect(eventRow).not.toContainText('Prüfung läuft…');
  await expect(eventRow).not.toContainText('Prüfung ausstehend');
  releaseOldCheck!();
  await expect(eventRow).not.toContainText('⚠');
  await expect(page.getByText('M_2018-06-01_Konzert', { exact: true }).locator('..'))
    .toContainText('Prüfung ausstehend');
});

test('a failed club check after reload marks newly discovered events as unchecked', async ({ page }) => {
  const newName = 'A_2018-05-04_Neu';
  const updatedTree = structuredClone(tree);
  updatedTree[0].children![0].children![0].children!.push({
    name: newName, path: `${clubPath}/${newName}`, nodeType: 'event', isValid: true, children: null,
  });
  let isReload = false;

  await page.route('**/api/**', route => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/auth/status') return route.fulfill({ json: { authenticated: true } });
    if (url.pathname !== '/api/archive/tree') return route.abort();
    if (url.searchParams.get('includeContent') === 'false') {
      return route.fulfill({ json: structure(isReload ? updatedTree : tree) });
    }
    return isReload ? route.fulfill({ status: 500 }) : route.fulfill({ json: clubEvents });
  });

  await page.goto('/');
  await page.getByText('Digitalfoto', { exact: true }).click();
  await page.getByText('2018', { exact: true }).click();
  await page.getByText('A-Albverein', { exact: true }).click();
  await expect(page.getByText('⚠ 3 Inhalt', { exact: true })).toBeVisible();

  isReload = true;
  await page.getByRole('button', { name: 'Neu laden' }).click();
  const addedEvent = page.getByText(newName, { exact: true }).locator('..');
  await expect(addedEvent).toContainText('? Nicht geprüft');
  await expect(addedEvent).not.toContainText('Prüfung ausstehend');
});

test('renaming files preserves the rest of an in-progress archive check', async ({ page }) => {
  let releaseArchiveCheck: (() => void) | undefined;

  await page.route('**/api/**', async route => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/auth/status') return route.fulfill({ json: { authenticated: true } });
    if (url.pathname === '/api/archive/tree') {
      if (url.searchParams.get('includeContent') === 'false') return route.fulfill({ json: structure(tree) });
      await new Promise<void>(resolve => { releaseArchiveCheck = resolve; });
      return route.fulfill({ json: tree });
    }
    if (url.pathname === '/api/events') return route.fulfill({ json: problemEvent });
    if (url.pathname === '/api/events/rename') {
      return route.fulfill({ json: { ...problemEvent, files: cleanEvent.files, problemSummary: cleanEvent.problemSummary } });
    }
    return route.abort();
  });

  await page.goto('/');
  await page.getByTitle('Alle aufklappen').click();
  await page.getByText('A_2018-05-01_Probleme', { exact: true }).click();
  await expect(page.getByRole('button', { name: 'Umbenennen', exact: true })).toBeEnabled();

  await page.getByRole('button', { name: 'Archiv prüfen', exact: true }).click();
  await expect.poll(() => releaseArchiveCheck).toBeTruthy();
  await page.getByRole('button', { name: 'Umbenennen', exact: true }).click();
  await expect(page.getByText('2 Dateigruppen · Keine Probleme')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Archiv wird geprüft…' })).toBeDisabled();

  releaseArchiveCheck!();
  const otherEvent = page.getByText('M_2018-06-01_Konzert', { exact: true }).locator('..');
  await expect(otherEvent).toContainText('⚠ 2 Inhalt');
  const renamedEvent = page.getByRole('tree').getByText('A_2018-05-01_Probleme', { exact: true }).locator('..');
  await expect(renamedEvent).not.toContainText('⚠');
});

test('a failed check after a folder rename reports the failure on the new path', async ({ page }) => {
  const newName = 'A_2018-05-01_Korrigiert';
  const newPath = `${clubPath}/${newName}`;
  const updatedTree = structuredClone(tree);
  const event = updatedTree[0].children![0].children![0].children![0];
  Object.assign(event, { name: newName, path: newPath });
  let renamed = false;

  await page.route('**/api/**', route => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/auth/status') return route.fulfill({ json: { authenticated: true } });
    if (url.pathname === '/api/archive/tree') {
      if (url.searchParams.get('includeContent') === 'false') {
        return route.fulfill({ json: structure(renamed ? updatedTree : tree) });
      }
      return renamed ? route.fulfill({ status: 500 }) : route.fulfill({ json: clubEvents });
    }
    if (url.pathname === '/api/events/rename-folder') {
      renamed = true;
      return route.fulfill({ json: { path: newPath } });
    }
    return route.abort();
  });

  await page.goto('/');
  await page.getByText('Digitalfoto', { exact: true }).click();
  await page.getByText('2018', { exact: true }).click();
  await page.getByText('A-Albverein', { exact: true }).click();
  await expect(page.getByText('⚠ 3 Inhalt', { exact: true })).toBeVisible();

  await page.getByRole('button', { name: 'Ordner umbenennen: A_2018-05-01_Probleme' }).click();
  const dialog = page.getByRole('dialog', { name: 'Ordner umbenennen' });
  await dialog.getByLabel('Neuer Ordnername').fill(newName);
  await dialog.getByRole('button', { name: 'Umbenennen', exact: true }).click();
  const renamedEvent = page.getByRole('tree').getByText(newName, { exact: true }).locator('..');
  await expect(renamedEvent).toContainText('? Nicht geprüft');
  await expect(renamedEvent).not.toContainText('Prüfung ausstehend');
});

test('enabling the filter while a rename deletion preview is in flight cancels confirmation', async ({ page }) => {
  const renameRequests: unknown[] = [];
  let releasePreview: (() => void) | null = null;

  await page.route('**/api/**', async (route) => {
    const request = route.request();
    const url = new URL(request.url());
    if (url.pathname === '/api/auth/status') return route.fulfill({ json: { authenticated: true } });
    if (url.pathname === '/api/archive/tree') return route.fulfill({ json: tree });
    if (url.pathname === '/api/events') return route.fulfill({ json: problemEvent });
    if (url.pathname === '/api/events/rename') {
      renameRequests.push(request.postDataJSON());
      await new Promise<void>((resolve) => {
        releasePreview = resolve;
      });
      return route.fulfill({
        status: 202,
        json: { filesToDelete: ['orphan.dng'], confirmationToken: 'preview-token' },
      });
    }
    return route.abort();
  });

  await page.goto('/');
  await page.getByText('Digitalfoto', { exact: true }).click();
  await page.getByText('2018', { exact: true }).click();
  await page.getByText('A-Albverein', { exact: true }).click();
  await page.getByText('A_2018-05-01_Probleme', { exact: true }).click();

  await page.getByRole('button', { name: 'Umbenennen', exact: true }).click();
  await expect.poll(() => renameRequests.length).toBe(1);
  await page.getByRole('button', { name: 'Nur Probleme', exact: true }).click();
  releasePreview!();

  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Umbenennen', exact: true })).toBeDisabled();
  expect(renameRequests).toHaveLength(1);
});
