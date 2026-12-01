import { expect, test } from 'vitest';
import { formatAge, formatClock } from './time';

test('a clock time is Central hours and minutes with AM or PM, marked CT, whatever the machine zone', () => {
  // Instants, not local times: Nov 30 20:45 UTC is 2:45 PM Central (standard time, UTC−6).
  expect(formatClock(new Date(Date.UTC(2026, 10, 30, 20, 45, 12)))).toBe('2:45 PM CT');
  expect(formatClock(new Date(Date.UTC(2026, 11, 1, 6, 5)))).toBe('12:05 AM CT');
  // Summer is daylight time (UTC−5), still written CT.
  expect(formatClock(new Date(Date.UTC(2026, 6, 4, 11, 50)))).toBe('6:50 AM CT');
});

test('an age reads in seconds, then minutes, then hours and minutes', () => {
  expect(formatAge(12_000)).toBe('12 sec');
  expect(formatAge(5 * 60_000 + 30_000)).toBe('5 min');
  expect(formatAge(2 * 3_600_000 + 7 * 60_000)).toBe('2 h 7 min');
  expect(formatAge(3 * 3_600_000)).toBe('3 h');
  expect(formatAge(-500)).toBe('0 sec');
});
