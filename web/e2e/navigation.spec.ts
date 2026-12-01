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

for (const path of ['/utilities/jwt', '/payments', '/work/specs', '/nowhere']) {
  test(`${path} has no page, so it lands on a built tool: never an empty frame or "Not found"`, async ({ page }) => {
    await page.setViewportSize({ width: 1600, height: 1000 });
    await page.goto(path);

    await expect(page).toHaveURL(/\/utilities\/json$/);
    await expect(page.getByRole('heading', { level: 1, name: 'JSON' })).toBeVisible();
    await expect(page.getByText('Not found')).toHaveCount(0);
  });
}

test('on the normal layout, the Settings button shows as current on a Settings page', async ({ page }) => {
  await page.setViewportSize({ width: 1600, height: 1000 });
  await page.goto('/settings/glance-links');
  const settings = page.getByRole('link', { name: 'Settings' });

  await expect(settings).toHaveAttribute('aria-current', 'page');
  const look = await settings.evaluate((element) => {
    const style = getComputedStyle(element);
    return { background: style.backgroundColor, line: style.boxShadow, icon: getComputedStyle(element.querySelector('svg')!).color };
  });
  // #A3ABBB at 12%, mixed from the Settings token (the browser writes it in its own color syntax).
  expect(look.background).toMatch(/^color\(srgb 0\.639\d* 0\.670\d* 0\.733\d* \/ 0\.12\)$/);
  expect(look.line).toBe('rgb(163, 171, 187) 0px -3px 0px 0px inset');
  expect(look.icon).toBe('rgb(233, 235, 241)');
});

test('keyboard focus shows a 2px light ring; a mouse click shows none', async ({ page }) => {
  await page.setViewportSize({ width: 1600, height: 1000 });
  await page.goto('/settings/glance-links');
  const newLink = page.getByRole('button', { name: 'New Glance link' });
  const ring = () => newLink.evaluate((element) => {
    const style = getComputedStyle(element);
    return `${style.outlineStyle} ${style.outlineWidth} ${style.outlineColor} ${style.outlineOffset}`;
  });

  await newLink.click();
  await page.getByRole('button', { name: 'Cancel' }).click();
  await expect(newLink).toBeFocused();
  expect(await ring()).toMatch(/^none /);

  await newLink.focus();
  await page.keyboard.press('Shift+Tab');
  await page.keyboard.press('Tab');
  await expect(newLink).toBeFocused();
  expect(await ring()).toBe('solid 2px rgb(233, 235, 241) 2px');
});

test('keyboard focus on a top-bar tab draws the ring inside its edge', async ({ page }) => {
  await page.setViewportSize({ width: 1600, height: 1000 });
  await page.goto('/settings/glance-links');
  await expect(page.getByRole('button', { name: 'New Glance link' })).toBeVisible();

  await page.keyboard.press('Tab');
  const utilities = page.getByRole('navigation', { name: 'Areas' }).getByRole('link', { name: 'Utilities' });
  await expect(utilities).toBeFocused();
  expect(await utilities.evaluate((element) => getComputedStyle(element).outlineOffset)).toBe('-2px');
});

test('on the strip, every Glance links control is at least 48px each way', async ({ page }) => {
  await page.setViewportSize({ width: 2560, height: 720 });
  await page.goto('/settings/glance-links');
  const sizes: Record<string, { width: number; height: number }> = {};
  const measure = async (name: string, locator: ReturnType<typeof page.locator>) => {
    sizes[name] = (await locator.boundingBox())!;
  };

  await measure('New Glance link', page.getByRole('button', { name: 'New Glance link' }));
  await page.getByRole('button', { name: 'New Glance link' }).click();
  const make = page.getByRole('dialog', { name: 'New Glance link' });
  await measure('Cancel', make.getByRole('button', { name: 'Cancel' }));
  await measure('Make link', make.getByRole('button', { name: 'Make link' }));
  await measure('Device name field', make.getByLabel('Device name'));
  await make.getByLabel('Device name').fill('Strip size check');
  await make.getByRole('button', { name: 'Make link' }).click();

  const shown = page.getByRole('dialog', { name: 'Copy this link now' });
  await measure('Copy link', shown.getByRole('button', { name: 'Copy link' }));
  await measure('Done', shown.getByRole('button', { name: 'Done' }));
  await measure('I’ve saved the link', shown.locator('label.check'));
  await shown.getByLabel('I’ve saved the link').check();
  await shown.getByRole('button', { name: 'Done' }).click();

  const turnOff = page.getByRole('button', { name: 'Turn off Strip size check' });
  await measure('Turn off', turnOff);
  await turnOff.click();
  const confirm = page.getByRole('alertdialog');
  await measure('Keep it on', confirm.getByRole('button', { name: 'Keep it on' }));
  await measure('Turn off (red)', confirm.getByRole('button', { name: 'Turn off' }));
  await confirm.getByRole('button', { name: 'Turn off' }).click();

  for (const [name, box] of Object.entries(sizes)) {
    expect(box.height, `${name} height`).toBeGreaterThanOrEqual(48);
    if (name !== 'I’ve saved the link') expect(box.width, `${name} width`).toBeGreaterThanOrEqual(48);
  }
});

test('on the strip, every rail tile is at least 48px each way', async ({ page }) => {
  await page.setViewportSize({ width: 2560, height: 720 });
  await page.goto('/utilities/json');
  const tiles = page.getByRole('navigation', { name: 'Areas' }).locator('.area-item');
  await expect(tiles).toHaveCount(5);

  for (const tile of await tiles.all()) {
    const box = (await tile.boundingBox())!;
    const name = await tile.innerText();
    expect(box.height, `${name} height`).toBeGreaterThanOrEqual(48);
    expect(box.width, `${name} width`).toBeGreaterThanOrEqual(48);
  }
});

test('on the normal layout, the Device name field keeps its 44px height', async ({ page }) => {
  await page.setViewportSize({ width: 1600, height: 1000 });
  await page.goto('/settings/glance-links');
  await page.getByRole('button', { name: 'New Glance link' }).click();
  const field = page.getByRole('dialog', { name: 'New Glance link' }).getByLabel('Device name');
  expect((await field.boundingBox())!.height).toBe(44);
});
