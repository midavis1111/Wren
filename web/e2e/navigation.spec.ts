import { expect, test } from '@playwright/test';
import { areas } from '../src/registry';

test('the navigation links to every built tool and to nothing else', async ({ page }) => {
  await page.goto('/');
  const nav = page.getByRole('navigation', { name: 'Wren' });

  // Every area is named in the navigation, built tools or not.
  for (const area of areas) await expect(nav.getByText(area.name, { exact: true })).toBeVisible();

  const expected = areas.flatMap((area) =>
    area.tools.filter((tool) => tool.built).map((tool) => `/${area.id}/${tool.id}`),
  );
  const hrefs = await nav.getByRole('link').evaluateAll((links) => links.map((link) => link.getAttribute('href')));
  expect(hrefs.sort()).toEqual(expected.sort());

  for (const area of areas) {
    for (const tool of area.tools.filter((candidate) => !candidate.built)) {
      await expect(nav.getByRole('link', { name: tool.name, exact: true })).toHaveCount(0);
    }
  }
});

test('an area with no built tools is shown as coming, not as a link', async ({ page }) => {
  await page.goto('/');
  const nav = page.getByRole('navigation', { name: 'Wren' });

  for (const area of areas.filter((candidate) => !candidate.tools.some((tool) => tool.built))) {
    const group = nav.getByRole('group', { name: area.name });
    await expect(group.getByText('Coming')).toBeVisible();
    await expect(group.getByRole('link')).toHaveCount(0);
  }
});

test('each area shows its own color when active, alongside its name', async ({ page }) => {
  const colors = new Map<string, string>();

  for (const area of areas) {
    await page.goto(`/${area.id}`);
    const marker = page.getByTestId('active-area');

    // Not color alone: the active area is named too.
    await expect(marker).toHaveText(area.name);
    await expect(page.locator('.shell')).toHaveAttribute('data-area', area.id);

    const { token, shown } = await marker.evaluate((element, id) => {
      // Resolve the area's token to a color the same way the browser resolves the marker's.
      const probe = document.createElement('span');
      probe.style.color = `var(--area-${id})`;
      document.body.append(probe);
      const resolved = getComputedStyle(probe).color;
      probe.remove();
      return { token: resolved, shown: getComputedStyle(element).borderLeftColor };
    }, area.id);

    expect(shown).toBe(token);
    colors.set(area.id, shown);
  }

  expect(new Set(colors.values()).size).toBe(areas.length);
});

test('an unbuilt tool address shows not found, never an empty tool screen', async ({ page }) => {
  const area = areas.find((candidate) => candidate.tools.some((tool) => !tool.built))!;
  const tool = area.tools.find((candidate) => !candidate.built)!;

  await page.goto(`/${area.id}/${tool.id}`);

  await expect(page.getByRole('heading', { name: 'Not found' })).toBeVisible();
  await expect(page.getByRole('heading', { name: tool.name })).toHaveCount(0);
});
