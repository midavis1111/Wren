import { expect, test } from 'vitest';
import { buildNavigation, findPage, landingHref } from './navigation';
import type { Area } from './registry';

const sample: Area[] = [
  {
    id: 'utilities',
    name: 'Utilities',
    sections: 'list',
    tools: [
      { id: 'json', name: 'JSON', built: true },
      { id: 'jwt', name: 'JWT decoder', built: false },
    ],
  },
  { id: 'ops', name: 'Ops', sections: 'pills', tools: [{ id: 'aws-pipelines', name: 'AWS pipelines', built: false }] },
  { id: 'settings', name: 'Settings', sections: 'list', tools: [{ id: 'glance-links', name: 'Glance links', built: true }] },
];

test('the navigation lists only built tools, and an area with none is not built and links nowhere', () => {
  const nav = buildNavigation(sample);

  expect(nav).toEqual([
    {
      id: 'utilities',
      name: 'Utilities',
      sections: 'list',
      built: true,
      href: '/utilities/json',
      tools: [{ id: 'json', name: 'JSON', href: '/utilities/json' }],
    },
    { id: 'ops', name: 'Ops', sections: 'pills', built: false, href: undefined, tools: [] },
    {
      id: 'settings',
      name: 'Settings',
      sections: 'list',
      built: true,
      href: '/settings/glance-links',
      tools: [{ id: 'glance-links', name: 'Glance links', href: '/settings/glance-links' }],
    },
  ]);
});

test('marking a tool built is the only change needed to put it in the navigation', () => {
  const withJwtBuilt = sample.map((area) => ({
    ...area,
    tools: area.tools.map((tool) => (tool.id === 'jwt' ? { ...tool, built: true } : tool)),
  }));

  const utilities = buildNavigation(withJwtBuilt)[0];

  expect(utilities.tools.map((tool) => tool.href)).toEqual(['/utilities/json', '/utilities/jwt']);
});

test('a page address finds its area and, for a built tool, the tool', () => {
  expect(findPage(sample, '/utilities/json')).toEqual({ areaId: 'utilities', toolId: 'json' });
  expect(findPage(sample, '/ops')).toEqual({ areaId: 'ops' });
  expect(findPage(sample, '/ops/')).toEqual({ areaId: 'ops' });
});

test('an unbuilt tool, an unknown tool or an unknown area is not a page', () => {
  expect(findPage(sample, '/utilities/jwt')).toEqual({ areaId: 'utilities', notFound: true });
  expect(findPage(sample, '/utilities/nope')).toEqual({ areaId: 'utilities', notFound: true });
  expect(findPage(sample, '/nowhere')).toEqual({ notFound: true });
  expect(findPage(sample, '/')).toEqual({});
});

test('Wren lands on the last tool used, or JSON on first run', () => {
  expect(landingHref(sample, null)).toBe('/utilities/json');
  expect(landingHref(sample, '/settings/glance-links')).toBe('/settings/glance-links');
});

test('a remembered tool that is no longer built, or is not a tool, falls back to JSON', () => {
  expect(landingHref(sample, '/utilities/jwt')).toBe('/utilities/json');
  expect(landingHref(sample, '/ops')).toBe('/utilities/json');
  expect(landingHref(sample, 'https://example.com/')).toBe('/utilities/json');
});
