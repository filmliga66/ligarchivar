import { expect, test, type Page } from '@playwright/test';
import type { TreeNodeDto } from '../../src/types/archive';
import type { VideoOverviewStatus } from '../../src/types/yearOverview';

const api = '**/api/archive/year-overview';
const tree: TreeNodeDto[] = ['Digitalfoto', 'Video', 'Ton'].map(name => ({
  name, path: name, nodeType: 'asset', isValid: true, children: [{
    name: '2022', path: `${name}/2022`, nodeType: 'year', isValid: true, children: [{
      name: 'A-Albverein', path: `${name}/2022/A-Albverein`, nodeType: 'club', isValid: true, children: [{
        name: 'A_2022-01-01_Fest', path: `${name}/2022/A-Albverein/A_2022-01-01_Fest`,
        nodeType: 'event', isValid: true, children: null,
      }],
    }],
  }],
}));

async function openYearOverview(page: Page, medium: 'Digitalfoto' | 'Video') {
  await page.getByText(medium, { exact: true }).click();
  await page.getByRole('button', { name: `Jahresübersicht ${medium} 2022` }).click();
}

test.beforeEach(async ({ page }) => {
  await page.route('**/api/auth/status', route => route.fulfill({ json: { authenticated: true } }));
  await page.route(url => url.pathname === '/api/archive/tree', route => route.fulfill({ json: tree }));
  await page.goto('/');
});

test('only the separate overview action starts a fresh report and keeps the tree state', async ({ page }) => {
  let requests = 0;
  await page.route(`${api}/photos?year=2022`, route => route.fulfill({
    json: { invalidEvents: 2, rows: [{ club: 'A-Albverein', date: '2022-01-01', event: 'Fest', imageCount: ++requests }] },
  }));
  await page.getByText('Ton', { exact: true }).click();
  await expect(page.getByRole('button', { name: /Jahresübersicht Ton/ })).toHaveCount(0);
  await page.getByText('Ton', { exact: true }).click();

  await page.getByText('Digitalfoto', { exact: true }).click();
  await page.getByText('2022', { exact: true }).click();
  const club = page.getByText('A-Albverein', { exact: true }).first();
  await expect(club).toBeVisible();
  expect(requests).toBe(0);

  const openOverview = page.getByRole('button', { name: 'Jahresübersicht Digitalfoto 2022' });
  await openOverview.click();
  await expect(page.getByRole('heading', { name: 'Jahresübersicht Digitalfoto 2022' })).toBeVisible();
  const headers = page.getByRole('columnheader');
  await expect(headers.nth(0)).toHaveAccessibleName('Verein');
  await expect(headers.nth(1)).toHaveAccessibleName('Datum');
  await expect(headers.nth(2)).toHaveAccessibleName('Event');
  await expect(headers.nth(3)).toHaveAccessibleName('Anzahl Bilder');
  await expect(page.getByRole('cell')).toHaveText(['A-Albverein', '01.01.2022', 'Fest', '1']);
  await expect(page.getByText('Ungültige Eventordner ausgelassen: 2')).toBeVisible();
  await expect(club).toBeVisible();

  await page.getByText('2022', { exact: true }).click();
  await expect(page.getByRole('table')).toBeVisible();
  expect(requests).toBe(1);
  await openOverview.click();
  await expect(page.getByRole('cell').last()).toHaveText('2');
});

test('photo overview switches between date and club sorting and resets for a fresh report', async ({ page }) => {
  await page.route(`${api}/photos?year=2022`, route => route.fulfill({
    json: {
      invalidEvents: 0,
      rows: [
        { club: 'Ä-Film', date: '2022-10-01', event: 'Spätes Fest', imageCount: 1 },
        { club: 'Z-Film', date: '2022-01-30', event: 'Winterfest', imageCount: 2 },
        { club: 'Ä-Film', date: '2022-01-30', event: 'Vormittag', imageCount: 3 },
        { club: 'Ä-Film', date: '2022-01-30', event: 'Abend', imageCount: 4 },
      ],
    },
  }));
  await openYearOverview(page, 'Digitalfoto');
  const date = page.getByRole('columnheader', { name: 'Datum' });
  const club = page.getByRole('columnheader', { name: 'Verein' });
  const events = page.locator('tbody td:nth-child(3)');
  await expect(date).toHaveAttribute('aria-sort', 'ascending');
  await expect(events).toHaveText(['Winterfest', 'Vormittag', 'Abend', 'Spätes Fest']);

  await date.getByRole('button').press('Enter');
  await expect(date).toHaveAttribute('aria-sort', 'descending');
  await expect(events).toHaveText(['Spätes Fest', 'Winterfest', 'Vormittag', 'Abend']);

  await club.getByRole('button').click();
  await expect(club).toHaveAttribute('aria-sort', 'ascending');
  await expect(page.locator('th[aria-sort]')).toHaveCount(1);
  await expect(events).toHaveText(['Vormittag', 'Abend', 'Spätes Fest', 'Winterfest']);

  await club.getByRole('button').click();
  await expect(club).toHaveAttribute('aria-sort', 'descending');
  await expect(events).toHaveText(['Winterfest', 'Vormittag', 'Abend', 'Spätes Fest']);

  await date.getByRole('button').click();
  await expect(date).toHaveAttribute('aria-sort', 'ascending');
  await date.getByRole('button').click();
  await expect(date).toHaveAttribute('aria-sort', 'descending');
  await page.getByRole('button', { name: 'Jahresübersicht Digitalfoto 2022' }).click();
  await expect(date).toHaveAttribute('aria-sort', 'ascending');
  await expect(events).toHaveText(['Winterfest', 'Vormittag', 'Abend', 'Spätes Fest']);
});

test('unknown months and days are labeled in the year overview and Excel copy', async ({ page, context }) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write']);
  await page.route(`${api}/photos?year=2022`, route => route.fulfill({
    json: {
      invalidEvents: 0,
      rows: [
        { club: 'A-Albverein', date: '2022-01-00', event: 'Mit Monat', imageCount: 3 },
        { club: 'A-Albverein', date: '2022-00-15', event: 'Mit Tag', imageCount: 2 },
        { club: 'A-Albverein', date: '2022-00-00', event: 'Nur das Jahr', imageCount: 1 },
      ],
    },
  }));
  await openYearOverview(page, 'Digitalfoto');
  const labels = ['2022 (Monat unbekannt)', '2022 (Monat unbekannt, Tag: 15)', '01.2022 (Tag unbekannt)'];
  await expect(page.locator('tbody td:nth-child(2)')).toHaveText(labels);
  await page.getByRole('button', { name: 'Für Excel kopieren' }).click();
  await expect(page.getByText('Für Excel kopiert.')).toBeVisible();
  const copied = await page.evaluate(() => navigator.clipboard.readText());
  expect(copied.split(/\r?\n/).slice(1).map(row => row.split('\t')[1])).toEqual(labels);
});

test('video scans without a percentage, shows checked files, and cancels on action or navigation', async ({ page }) => {
  await page.evaluate(() => {
    // On non-localhost HTTP, browsers expose getRandomValues but not randomUUID.
    Object.defineProperty(crypto, 'randomUUID', { value: undefined });
  });
  let status: VideoOverviewStatus = { state: 'scanning' };
  const started: string[] = [];
  const cancelled: string[] = [];
  await page.route(`${api}/video`, route => {
    const { jobId } = route.request().postDataJSON() as { jobId: string };
    started.push(jobId);
    return route.fulfill({ status: 202, json: { id: jobId } });
  });
  await page.route(`${api}/video/*`, route => {
    if (route.request().method() === 'DELETE') {
      cancelled.push(route.request().url().split('/').at(-1)!);
      return route.fulfill({ status: 204 });
    }
    return route.fulfill({ json: status });
  });
  await page.route(`${api}/photos?year=2022`, route => route.fulfill({ json: { rows: [], invalidEvents: 0 } }));

  await page.getByText('Video', { exact: true }).click();
  const openVideo = page.getByRole('button', { name: 'Jahresübersicht Video 2022' });
  await openVideo.click();
  await expect(page.getByText('Archiv wird durchsucht …')).toBeVisible();
  await expect.poll(() => started[0] ?? '').toMatch(/^[a-f0-9]{8}-[a-f0-9]{4}-4[a-f0-9]{3}-[89ab][a-f0-9]{3}-[a-f0-9]{12}$/);
  await expect(page.getByRole('progressbar')).toHaveCount(0);

  status = { state: 'probing', checkedFiles: 37, totalFiles: 120 };
  await expect(page.getByRole('progressbar', { name: '37 von 120 Videos geprüft' })).toHaveAttribute('value', '37');
  await page.getByRole('button', { name: 'Abbrechen' }).click();
  await expect(page.getByText('Auswertung abgebrochen.')).toBeVisible();
  await expect.poll(() => cancelled).toEqual(started);
  expect(started).toHaveLength(1);

  await openVideo.click();
  await expect(page.getByRole('progressbar')).toBeVisible();
  await openYearOverview(page, 'Digitalfoto');
  await expect(page.getByRole('heading', { name: 'Jahresübersicht Digitalfoto 2022' })).toBeVisible();
  await expect.poll(() => cancelled).toEqual(started);
  expect(started).toHaveLength(2);
});

test('the overview displays ASP.NET validation errors from the video start request', async ({ page }) => {
  const reason = 'The JSON value could not be converted to System.Guid.';
  await page.route(`${api}/video`, route => route.fulfill({
    status: 400,
    contentType: 'application/problem+json',
    body: JSON.stringify({
      title: 'One or more validation errors occurred.',
      errors: { '$.jobId': [reason] },
    }),
  }));
  await page.route(`${api}/video/*`, route => route.fulfill({ status: 204 }));

  await openYearOverview(page, 'Video');
  await expect(page.getByRole('alert')).toContainText(`$.jobId: ${reason}`);
});

test('the overview displays diagnostics from a failed video job', async ({ page }) => {
  const message = 'Die Videoübersicht konnte nicht erstellt werden.';
  const detail = 'An error occurred trying to start process /missing/ffprobe.';
  await page.route(`${api}/video`, route => route.fulfill({
    status: 202, json: { id: route.request().postDataJSON().jobId },
  }));
  await page.route(`${api}/video/*`, route => route.fulfill({
    json: { state: 'failed', message, detail } satisfies VideoOverviewStatus,
  }));

  await openYearOverview(page, 'Video');
  await expect(page.getByRole('alert')).toContainText(message);
  await expect(page.getByRole('alert')).toContainText(detail);
});

test('the overview displays the backend message and detail from a photo scan failure', async ({ page }) => {
  const message = 'Die Fotoübersicht konnte nicht erstellt werden.';
  const detail = 'Access to the path /archive/Digitalfoto/2022 is denied.';
  await page.route(`${api}/photos?year=2022`, route => route.fulfill({
    status: 500, json: { message, detail },
  }));

  await openYearOverview(page, 'Digitalfoto');
  await expect(page.getByRole('alert')).toContainText(message);
  await expect(page.getByRole('alert')).toContainText(detail);
});

for (const { contentType, body } of [
  { contentType: 'text/plain', body: 'Bad Gateway' },
  { contentType: 'application/json', body: JSON.stringify('Bad Gateway') },
]) {
  test(`the overview preserves the HTTP status for a ${contentType} proxy error`, async ({ page }) => {
    await page.route(`${api}/photos?year=2022`, route => route.fulfill({ status: 502, contentType, body }));

    await openYearOverview(page, 'Digitalfoto');
    await expect(page.getByRole('alert')).toHaveText('Request failed with status 502');
  });
}

test('the video overview copies the selected row order to TSV and Excel with numeric elapsed times', async ({ page, context }) => {
  await context.grantPermissions(['clipboard-read', 'clipboard-write']);
  await page.route(`${api}/video`, route => route.fulfill({
    status: 202, json: { id: route.request().postDataJSON().jobId },
  }));
  await page.route(`${api}/video/*`, route => route.fulfill({
    json: {
      state: 'completed',
      checkedFiles: 5,
      totalFiles: 5,
      overview: {
        invalidEvents: 0,
        rows: [
          { club: 'A-Albverein', date: '2022-01-01', event: 'Erster', durationSeconds: 20 * 3600, videoCount: 1, missingDurations: 0 },
          { club: 'A-Albverein', date: '2022-03-01', event: 'Defekt', durationSeconds: null, videoCount: 3, missingDurations: 1 },
          { club: 'B-Bergverein', date: '2022-02-01', event: 'Zweiter', durationSeconds: 7 * 3600, videoCount: 1, missingDurations: 0 },
        ],
      },
    } satisfies VideoOverviewStatus,
  }));
  await openYearOverview(page, 'Video');
  await expect(page.getByRole('progressbar', { name: '5 von 5 Videos geprüft' })).toHaveAttribute('value', '5');
  const events = page.locator('tbody td:nth-child(3)');
  await expect(events).toHaveText(['Erster', 'Zweiter', 'Defekt']);
  const sortByClub = page.getByRole('button', { name: 'Verein' });
  await sortByClub.click();
  await sortByClub.click();
  await expect(events).toHaveText(['Zweiter', 'Erster', 'Defekt']);
  await page.getByRole('button', { name: 'Für Excel kopieren' }).click();
  await expect(page.getByText('Für Excel kopiert.')).toBeVisible();

  const copied = await page.evaluate(async () => {
    // Chromium supports unsanitized reads even though the DOM typings omit the option.
    const clipboard: { read(options: { unsanitized: string[] }): Promise<ClipboardItems> } = navigator.clipboard;
    const [item] = await clipboard.read({ unsanitized: ['text/html'] });
    const html = await (await item.getType('text/html')).text();
    const table = new DOMParser().parseFromString(html, 'text/html');
    return {
      html,
      events: Array.from(table.querySelectorAll('tr td:nth-child(3)'), cell => cell.textContent),
      plain: await (await item.getType('text/plain')).text(),
    };
  });
  expect(copied.plain.split(/\r?\n/).map(row => row.split('\t'))).toEqual([
    ['Verein', 'Datum', 'Event', 'Summe Videomaterial'],
    ['B-Bergverein', '01.02.2022', 'Zweiter', '07:00:00'],
    ['A-Albverein', '01.01.2022', 'Erster', '20:00:00'],
    ['A-Albverein', '01.03.2022', 'Defekt', 'Unvollständig (1 von 3 Laufzeiten fehlt)'],
  ]);
  expect(copied.events).toEqual(['Zweiter', 'Erster', 'Defekt']);
  expect(copied.html).toContain('mso-number-format:"\\[h\\]\\:mm\\:ss"');
  expect(copied.html).not.toContain('x:num="null"');
  const numericValues = [...copied.html.matchAll(/x:num="([^"]+)"/g)].map(match => Number(match[1]));
  expect(numericValues).toHaveLength(2);
  expect(numericValues[0] + numericValues[1]).toBeCloseTo(27 / 24, 10);
});
