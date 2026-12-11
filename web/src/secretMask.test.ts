import { expect, test } from 'vitest';
import { maskSecrets } from './secretMask';

// The same shapes Wren's server masks (SecretMask.cs): kept to their first few characters and dots.
test.each([
  ['token ghp_x4Kq8T2mVn7Lr9Pz3Wc5Yb1Hd6Jf0Gs4Ae8U here', 'token ghp_x4•••••••• here'],
  ['github_pat_11ABCDEFG0123456789_abcdefghij', 'github_pat_11••••••••'],
  ['key AKIAIOSFODNN7EXAMPLE end', 'key AKIAIO•••••••• end'],
  ['Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.eyJz', 'Authorization: Bearer ey••••••••'],
  ['password=Hunter2Hunter2 next', 'password=Hu•••••••• next'],
  ['DB_PASSWORD=hunter2hunter', 'DB_PASSWORD=hu••••••••'],
  ['OPENAI_API_KEY=sk-abcdef', 'OPENAI_API_KEY=sk••••••••'],
  ['GITHUB_TOKEN=abcdef012345', 'GITHUB_TOKEN=ab••••••••'],
  ['{"password": "correct horse"}', '{"password": "co••••••••"}'],
  ["password='correct horse battery'", "password='co••••••••'"],
  ['Fix the password reset page and the token refresh.', 'Fix the password reset page and the token refresh.'],
])('%s', (text, masked) => {
  expect(maskSecrets(text)).toBe(masked);
});
