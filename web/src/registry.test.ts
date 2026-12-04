import { expect, test } from 'vitest';
import { areas } from './registry';

// The known list, from docs/design/REQUIREMENTS.md §4.
const known: Record<string, string[]> = {
  Utilities: [
    'JSON',
    'JWT decoder',
    'Base64 and URL encode/decode',
    'Query-string parser',
    'JSON diff',
    'JSON to C# classes',
    'Timestamp converter',
    'Generators (GUIDs, hashes)',
    'Formatters (text diff, XML, SQL, CSV to JSON)',
    'Regex tester',
    'Cron explainer',
  ],
  Ops: ['AWS pipelines', 'GitHub Actions', 'Cache health'],
  Payments: ['Transaction lookup', 'Reference library'],
  Work: ['Specs', 'Ready to start', 'Pull requests'],
  Settings: ['Accounts', 'Watched repos', 'Test'],
};

test('the registry lists the four areas plus Settings, with every known tool', () => {
  const listed = Object.fromEntries(areas.map((area) => [area.name, area.tools.map((tool) => tool.name)]));

  expect(listed).toEqual(known);
});

test('of the four areas, only JSON is built so far', () => {
  const built = areas
    .filter((area) => area.id !== 'settings')
    .flatMap((area) => area.tools.filter((tool) => tool.built).map((tool) => `${area.id}/${tool.id}`));

  expect(built).toEqual(['utilities/json']);
});

test('Utilities and Payments list their tools on the side; Ops and Work show sections as pills; Settings draws its own page', () => {
  const sections = Object.fromEntries(areas.map((area) => [area.id, area.sections]));

  expect(sections).toEqual({ utilities: 'list', payments: 'list', ops: 'pills', work: 'pills', settings: 'page' });
});

test('Settings’ sections are built, so Jump to a tool finds them', () => {
  const settings = areas.find((area) => area.id === 'settings')!;

  expect(settings.tools.map((tool) => `${tool.id}:${tool.built}`)).toEqual(['accounts:true', 'watched-repos:true', 'test:true']);
});

test('every tool carries a built flag, and ids are unique within their area', () => {
  for (const area of areas) {
    for (const tool of area.tools) expect(typeof tool.built).toBe('boolean');
    expect(new Set(area.tools.map((tool) => tool.id)).size).toBe(area.tools.length);
  }
  expect(new Set(areas.map((area) => area.id)).size).toBe(areas.length);
});
