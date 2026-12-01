import { expect, test } from '@playwright/test';
import { areas } from '../src/registry';

const fourAreas = areas.filter((area) => area.id !== 'settings');
const isBuilt = (area: (typeof areas)[number]) => area.tools.some((tool) => tool.built);

for (const [layout, size] of [
  ['normal', { width: 1600, height: 1000 }],
  ['strip', { width: 2560, height: 720 }],
] as const) {
  test(`${layout} layout: every area is in the navigation; built ones link, the rest are dimmed and not clickable`, async ({ page }) => {
    await page.setViewportSize(size);
    await page.goto('/utilities/json');
    const nav = page.getByRole('navigation', { name: 'Areas' });

    for (const area of fourAreas) {
      if (isBuilt(area)) {
        await expect(nav.getByRole('link', { name: area.name })).toBeVisible();
      } else {
        const item = nav.getByRole('button', { name: area.name });
        await expect(item).toBeDisabled();
        await expect(item).toHaveAttribute('title', 'Nothing built yet');
      }
    }
  });
}

test('the tool list links to every built tool in the area and to nothing else', async ({ page }) => {
  await page.setViewportSize({ width: 1600, height: 1000 });
  await page.goto('/utilities/json');
  const utilities = areas.find((area) => area.id === 'utilities')!;
  const list = page.getByRole('navigation', { name: 'Utilities tools' });

  const hrefs = await list.getByRole('link').evaluateAll((links) => links.map((link) => link.getAttribute('href')));
  expect(hrefs).toEqual(utilities.tools.filter((tool) => tool.built).map((tool) => `/utilities/${tool.id}`));
  for (const tool of utilities.tools.filter((candidate) => !candidate.built)) {
    await expect(page.getByRole('link', { name: tool.name, exact: true })).toHaveCount(0);
  }
});

test('each area has its own color, set by its one token, beside its name', async ({ page }) => {
  await page.setViewportSize({ width: 1600, height: 1000 });
  await page.goto('/utilities/json');
  const nav = page.getByRole('navigation', { name: 'Areas' });
  const colors = new Map<string, string>();

  for (const area of fourAreas.filter(isBuilt)) {
    const item = nav.getByRole('link', { name: area.name });
    const { token, shown } = await item.evaluate((element, id) => {
      const probe = document.createElement('span');
      probe.style.color = `var(--area-${id})`;
      document.body.append(probe);
      const resolved = getComputedStyle(probe).color;
      probe.remove();
      return { token: resolved, shown: getComputedStyle(element.querySelector('svg')!).color };
    }, area.id);
    expect(shown).toBe(token);
  }

  // Every area token resolves to a different color.
  for (const area of fourAreas) {
    colors.set(
      area.id,
      await page.evaluate((id) => getComputedStyle(document.documentElement).getPropertyValue(`--area-${id}`).trim(), area.id),
    );
  }
  expect(new Set(colors.values()).size).toBe(fourAreas.length);
});

test('the layout switches by window height at about 760px', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.goto('/utilities/json');
  await expect(page.locator('.shell')).toHaveAttribute('data-layout', 'normal');
  await expect(page.getByRole('button', { name: /Jump to a tool/ })).toBeVisible();

  await page.setViewportSize({ width: 2560, height: 720 });
  await expect(page.locator('.shell')).toHaveAttribute('data-layout', 'strip');
  await expect(page.getByRole('button', { name: /Jump to a tool/ })).toHaveCount(0);
  const rail = page.getByRole('navigation', { name: 'Areas' });
  expect((await rail.boundingBox())!.width).toBe(88);
});

test('Ctrl K opens Jump to a tool, which opens a tool by name', async ({ page }) => {
  await page.setViewportSize({ width: 1600, height: 1000 });
  await page.goto('/utilities/json');
  // Wait for React to render (and attach the Ctrl K listener) before pressing it.
  await expect(page.getByRole('button', { name: /Jump to a tool/ })).toBeVisible();

  await page.keyboard.press('Control+K');
  const dialog = page.getByRole('dialog', { name: 'Jump to a tool' });
  await expect(dialog).toBeVisible();
  await dialog.getByRole('combobox').fill('glance');
  await page.keyboard.press('Enter');

  await expect(page).toHaveURL(/\/settings\/glance-links$/);
});

test('an unbuilt tool address shows not found, never an empty tool screen', async ({ page }) => {
  await page.goto('/utilities/jwt');

  await expect(page.getByRole('heading', { name: 'Not found' })).toBeVisible();
  await expect(page.getByRole('heading', { name: 'JWT decoder' })).toHaveCount(0);
});
