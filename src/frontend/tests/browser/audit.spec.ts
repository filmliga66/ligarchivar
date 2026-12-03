import { expect, test } from '@playwright/test';
import type { AuditOperationDto } from '../../src/types/audit';

const latest: AuditOperationDto = {
  operationId: '611287b1-e6d7-4aeb-8440-f31c56b91bd1',
  startedUtc: '2026-07-07T10:00:00Z',
  account: 'archiv-admin',
  renameMode: 'date',
  entryCount: 2,
};
const older: AuditOperationDto = {
  ...latest,
  operationId: '1c2aaf6d-ab39-4e31-bd8a-6c8c8f73b2d8',
  startedUtc: '2026-07-06T09:00:00Z',
  renameMode: 'sequential',
};

test('opens the audit log from the archive, loads older operations, and supports direct links', async ({ page }) => {
  const sourcePath = 'Digitalfoto/2026/F/Test/Original.dng';
  const targetPath = 'Digitalfoto/2026/F/Test/2026-07-07_09-00-00.jpg';
  await page.route('**/api/**', (route) => {
    const url = new URL(route.request().url());
    if (url.pathname === '/api/auth/status') return route.fulfill({ json: { authenticated: true } });
    if (url.pathname === '/api/archive/tree') return route.fulfill({ json: [] });
    if (url.pathname === '/api/audit') {
      return route.fulfill({ json: url.searchParams.get('before') === '8'
        ? { operations: [older], nextBefore: null }
        : { operations: [latest], nextBefore: 8 } });
    }
    if (url.pathname === `/api/audit/${latest.operationId}`) {
      const { operationId, account, renameMode, startedUtc: timestampUtc } = latest;
      return route.fulfill({ json: [
        { operationId, account, renameMode, timestampUtc, action: 'rename', sourcePath: 'Digitalfoto/2026/F/Test/Original.jpg', destinationPath: targetPath },
        { operationId, account, renameMode, timestampUtc, action: 'delete', sourcePath, destinationPath: null },
      ] });
    }
    return route.abort();
  });

  await page.goto('/');
  await page.getByRole('link', { name: 'Protokoll' }).click();
  await expect(page.getByRole('heading', { name: 'Protokoll' })).toBeVisible();
  await expect(page.getByRole('listitem')).toContainText([latest.operationId]);
  await page.getByRole('button', { name: 'Ältere Vorgänge laden' }).click();
  await expect(page.getByRole('listitem')).toContainText([latest.operationId, older.operationId]);
  await expect(page.getByRole('button', { name: 'Ältere Vorgänge laden' })).toHaveCount(0);

  await page.getByRole('listitem').filter({ hasText: latest.operationId }).getByRole('link').click();
  await expect(page).toHaveURL(`/protokoll/${latest.operationId}`);
  await page.reload();
  await expect(page.getByRole('heading', { name: `Vorgang ${latest.operationId}` })).toBeVisible();
  await expect(page.getByText('archiv-admin · Nach Dateidatum')).toBeVisible();
  await expect(page.getByRole('row').filter({ hasText: 'Umbenannt' })).toContainText(targetPath);
  const deletion = page.getByRole('row').filter({ hasText: 'DNG gelöscht' });
  await expect(deletion).toContainText(sourcePath);
  await expect(deletion.getByRole('cell', { name: '—', exact: true })).toBeVisible();
});

test('a direct audit link waits for login without requesting audit data', async ({ page }) => {
  const auditRequests: string[] = [];
  await page.route('**/api/**', (route) => {
    const path = new URL(route.request().url()).pathname;
    if (path === '/api/auth/status') return route.fulfill({ json: { authenticated: false } });
    auditRequests.push(path);
    return route.abort();
  });
  await page.goto(`/protokoll/${latest.operationId}`);
  await expect(page.getByRole('button', { name: 'Anmelden' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Protokoll' })).toHaveCount(0);
  expect(auditRequests).toEqual([]);
});
