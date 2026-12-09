// @vitest-environment node
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { expect, test } from 'vitest';

// The palette lives in styles.css as tokens; read it from there so a palette change is checked too.
const css = readFileSync(fileURLToPath(new URL('./styles.css', import.meta.url)), 'utf8');
const rootBlock = css.slice(css.indexOf(':root'), css.indexOf('}', css.indexOf(':root')));
const tokens = Object.fromEntries(
  [...rootBlock.matchAll(/--([\w-]+):\s*(#[0-9a-fA-F]{6})\s*;/g)].map(([, name, hex]) => [name, hex]),
);

function luminance(hex: string) {
  const channel = (offset: number) => {
    const value = parseInt(hex.slice(offset, offset + 2), 16) / 255;
    return value <= 0.03928 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
  };
  return 0.2126 * channel(1) + 0.7152 * channel(3) + 0.0722 * channel(5);
}

function contrast(a: string, b: string) {
  const [light, dark] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (light + 0.05) / (dark + 0.05);
}

const backgrounds = ['bg', 'surface', 'raised'];
const foregrounds = [
  'text',
  'muted',
  'faint',
  'area-utilities',
  'area-ops',
  'area-payments',
  'area-work',
  'area-settings',
  'status-failed',
  'status-running',
  'status-ok',
  'waiting',
  'nested',
];

test('the palette defines every token the checks need', () => {
  for (const name of [...backgrounds, ...foregrounds]) expect(tokens[name], name).toMatch(/^#/);
});

for (const background of backgrounds) {
  for (const foreground of foregrounds) {
    test(`${foreground} on ${background} meets WCAG AA (4.5:1)`, () => {
      expect(contrast(tokens[foreground], tokens[background])).toBeGreaterThanOrEqual(4.5);
    });
  }
}

test('dark text on the light banner and buttons meets WCAG AA', () => {
  expect(contrast(tokens.bg, tokens.text)).toBeGreaterThanOrEqual(4.5);
  expect(contrast(tokens.bg, tokens['status-failed'])).toBeGreaterThanOrEqual(4.5);
});
