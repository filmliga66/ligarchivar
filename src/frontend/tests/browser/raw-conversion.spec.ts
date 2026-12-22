import { expect, test } from '@playwright/test';
import type { EventDetailDto } from '../../src/types/archive';
import type { RawConversionJob, RawConversionPreview } from '../../src/types/rawConversion';

const eventPath = 'Digitalfoto/2022/A-Albverein/A_2022-01-02_Raw';
const jobId = 'c3f59f9c-f214-46e7-9c52-cb26abfecebf';
const event: EventDetailDto = {
  path: eventPath,
  name: 'A_2022-01-02_Raw',
  filePrefix: 'A_2022-01-02_',
  renameStartRange: { min: 1, max: 999 },
  isValid: true,
  isInPictures: true,
  files: [],
};
const preview: RawConversionPreview = {
  eventPath,
  confirmationToken: 'agreed-preview',
  candidates: [
    { sourceName: 'IMG.Cr2', targetName: 'IMG.dng', exclusionReason: null, removeOriginal: true },
    { sourceName: 'collision.CR2', targetName: 'collision.dng', exclusionReason: 'Vorhandenes Ziel', removeOriginal: false },
  ],
};

test('confirms the concrete preview, restores a running job on reopen, and shows its durable log', async ({ page }) => {
  let eventReads = 0;
  let cancelCalls = 0;
  let startCalls = 0;
  let job: RawConversionJob | null = null;
  const timestampUtc = '2026-12-03T19:00:00Z';
  await page.route('**/api/auth/status', route => route.fulfill({ json: { authenticated: true } }));
  await page.route(url => url.pathname === '/api/archive/tree', route => route.fulfill({ json: [{
    name: 'Digitalfoto', path: 'Digitalfoto', nodeType: 'asset', isValid: true, children: [{
      name: '2022', path: 'Digitalfoto/2022', nodeType: 'year', isValid: true, children: [{
        name: 'A-Albverein', path: 'Digitalfoto/2022/A-Albverein', nodeType: 'club', isValid: true, children: [{
          name: event.name, path: event.path, nodeType: 'event', isValid: true, children: null,
        }],
      }],
    }],
  }] }));
  await page.route('**/api/events?path=*', route => {
    eventReads++;
    return route.fulfill({ json: event });
  });
  await page.route('**/api/events/raw/preview?path=*', route => route.fulfill({ json: preview }));
  await page.route('**/api/events/raw?path=*', route => {
    const request = route.request();
    if (request.method() === 'POST') {
      expect(request.postDataJSON()).toEqual({ confirmationToken: preview.confirmationToken });
      startCalls++;
      job = {
        id: jobId, eventPath, state: 'running', converterVersion: '0.8.0', message: null,
        files: preview.candidates.map(candidate => ({ ...candidate, state: 'pending', sourceStatus: 'retained', reason: null })),
      };
      return route.fulfill({ status: 202, json: job });
    }
    if (request.method() === 'DELETE') {
      expect(new URL(request.url()).searchParams.get('id')).toBe(jobId);
      cancelCalls++;
      job = {
        ...job!, state: 'cancelled',
        files: [
          { sourceName: 'IMG.Cr2', targetName: 'IMG.dng', state: 'created', sourceStatus: 'removed', reason: null },
          { sourceName: 'collision.CR2', targetName: 'collision.dng', state: 'skipped', sourceStatus: 'retained', reason: 'Vorhandenes Ziel' },
        ],
      };
      return route.fulfill({ status: 204 });
    }
    return job ? route.fulfill({ json: job }) : route.fulfill({ status: 404 });
  });
  await page.route(`**/api/audit/${jobId}`, route => route.fulfill({ json: [{
    operationId: jobId, timestampUtc, account: 'tester', renameMode: 'raw', action: 'raw-removed',
    sourcePath: `${eventPath}/IMG.Cr2`, destinationPath: `${eventPath}/IMG.dng`,
  }] }));

  await page.goto('/');
  for (const name of ['Digitalfoto', '2022', 'A-Albverein', event.name])
    await page.getByText(name, { exact: true }).click();
  const open = page.getByRole('button', { name: 'RAW zu DNG' });
  await open.click();
  await page.getByRole('button', { name: 'Vorschau erstellen' }).click();
  await expect(page.getByText('2 Kandidaten · 1 zur Konvertierung')).toBeVisible();
  await expect(page.getByRole('table', { name: 'RAW-Konvertierungsvorschau' }))
    .toContainText('Vorhandenes Ziel');
  expect(startCalls).toBe(0);
  await page.getByRole('button', { name: 'Konvertieren und RAW-Originale entfernen' }).click();
  await expect(page.getByRole('progressbar', { name: 'RAW-Fortschritt' })).toBeVisible();
  await open.click();
  await expect(page.getByRole('progressbar', { name: 'RAW-Fortschritt' })).toHaveCount(0);
  await open.click();
  await page.getByRole('button', { name: 'Lauf abbrechen' }).click();
  await expect(page.getByText('1 erstellt · 1 übersprungen · 0 fehlgeschlagen')).toBeVisible();
  await expect.poll(() => eventReads).toBeGreaterThan(1);
  expect(cancelCalls).toBe(1);
  expect(startCalls).toBe(1);

  await page.getByRole('link', { name: 'Konvertierungsprotokoll' }).click();
  await expect(page.getByRole('table', { name: 'Protokollierte Dateiänderungen' })).toContainText('RAW entfernt');
  await expect(page.getByRole('table', { name: 'Ergebnis der RAW-Konvertierung' })).toContainText('Vorhandenes Ziel');
});
