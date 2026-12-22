import { expect, test } from '@playwright/test';
import type { TreeNodeDto } from '../../src/types/archive';

const clubPath = 'Digitalfoto/2022/G-Gemeinde';
const eventNames = [
  'G_2022-06-29_Sommerfest',
  'G_2022-07-30_Kinderferienprogramm',
  'G_2022-11-11_SanktMartin',
  'G_2022-07-26_Patenschaftstreffen',
];

const tree: TreeNodeDto[] = [{
  name: 'Digitalfoto', path: 'Digitalfoto', nodeType: 'asset', isValid: true, children: [
    { name: '2023', path: 'Digitalfoto/2023', nodeType: 'year', isValid: true, children: [] },
    {
      name: '2022', path: 'Digitalfoto/2022', nodeType: 'year', isValid: true, children: [{
        name: 'G-Gemeinde', path: clubPath, nodeType: 'club', isValid: true,
        children: eventNames.map((name) => ({
          name, path: `${clubPath}/${name}`, nodeType: 'event', isValid: true, children: null,
        })),
      }],
    },
  ],
}];

test.use({ viewport: { width: 1280, height: 720 } });

test.beforeEach(async ({ page }) => {
  await page.route('**/api/auth/status', (route) => route.fulfill({ json: { authenticated: true } }));
  await page.route(url => url.pathname === '/api/archive/tree', (route) => route.fulfill({ json: tree }));
  await page.goto('/');
});

test('the tree shows years and events in name order instead of archive order', async ({ page }) => {
  await page.getByText('Digitalfoto', { exact: true }).click();
  const years = page.getByText(/^202[23]$/);
  await expect(years).toHaveText(['2022', '2023']);

  await page.getByText('2022', { exact: true }).click();
  await page.getByText('G-Gemeinde', { exact: true }).click();
  const events = page.getByText(/^G_2022-/);
  await expect(events).toHaveText([eventNames[0], eventNames[3], eventNames[1], eventNames[2]]);
});

test('the tree width changes while dragging and survives a reload', async ({ page }) => {
  const sidebar = page.getByRole('complementary', { name: 'Ordnerbaum' });
  const splitter = page.getByRole('separator', { name: 'Breite des Ordnerbaums' });
  await expect(sidebar).toHaveCSS('width', '270px');

  const bounds = (await splitter.boundingBox())!;
  const x = bounds.x + bounds.width / 2;
  const y = bounds.y + bounds.height / 2;
  await page.mouse.move(x, y);
  await page.mouse.down();
  await page.mouse.move(x + 150, y - 15);
  await expect(sidebar).toHaveCSS('width', '420px');
  // Release over the page header, outside the splitter's hit area.
  await page.mouse.move(x + 150, 15);
  await page.mouse.up();

  await page.reload();
  await expect(sidebar).toHaveCSS('width', '420px');
  await expect(splitter).toHaveAttribute('aria-valuenow', '420');
});

test('the splitter supports keyboard limits, resets, and keeps the preference on narrow screens', async ({ page }) => {
  const sidebar = page.getByRole('complementary', { name: 'Ordnerbaum' });
  const splitter = page.getByRole('separator', { name: 'Breite des Ordnerbaums' });
  await splitter.press('ArrowRight');
  await expect(sidebar).toHaveCSS('width', '286px');
  await splitter.press('Home');
  await splitter.press('ArrowLeft');
  await expect(sidebar).toHaveCSS('width', '180px');
  await splitter.press('End');
  await expect(sidebar).toHaveCSS('width', '720px');

  await page.setViewportSize({ width: 800, height: 720 });
  await expect(page.getByRole('main')).toHaveCSS('width', '320px');
  await expect(splitter).toHaveAttribute('aria-valuenow', '464');

  await page.setViewportSize({ width: 390, height: 720 });
  await expect(splitter).toBeHidden();
  await expect(sidebar).toHaveCSS('width', '390px');
  await expect(page.getByRole('main')).toHaveCSS('width', '390px');

  await page.setViewportSize({ width: 1280, height: 720 });
  await expect(sidebar).toHaveCSS('width', '720px');
  await splitter.dblclick();
  await expect(sidebar).toHaveCSS('width', '270px');
});
