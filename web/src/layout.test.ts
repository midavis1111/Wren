import { expect, test } from 'vitest';
import { layoutFor, STRIP_BELOW_HEIGHT } from './layout';

test('a window shorter than about 760px gets the strip layout; taller gets the normal one', () => {
  expect(STRIP_BELOW_HEIGHT).toBe(760);
  expect(layoutFor(720)).toBe('strip');
  expect(layoutFor(759)).toBe('strip');
  expect(layoutFor(760)).toBe('normal');
  expect(layoutFor(800)).toBe('normal');
  expect(layoutFor(1000)).toBe('normal');
});
