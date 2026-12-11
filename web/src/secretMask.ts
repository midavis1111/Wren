/**
 * The glance's mask in the page (#74, for the Ask banner): the same known secret shapes Wren's server masks in the feed
 * (SecretMask.cs), each kept to its first few characters and dots. The banner's command comes from the board stream,
 * which the open card shows whole, so it is masked here, only where the glance shows it.
 */

/** What stands in for the rest of a secret. */
export const DOTS = '••••••••';

const GITHUB_TOKEN = /\b((?:gh[pousr]_|github_pat_)[A-Za-z0-9]{2})[A-Za-z0-9_]{10,}/g;
const AWS_ACCESS_KEY = /\b((?:AKIA|ASIA)[A-Z0-9]{2})[A-Z0-9]{14}\b/g;
const BEARER_TOKEN = /\b([Bb]earer\s+[A-Za-z0-9\-._~+/]{2})[A-Za-z0-9\-._~+/]{6,}=*/g;

// The names a secret's value follows, with any prefix; a bare "token" only with one. A JSON key's quote may come first.
const SECRET_NAME =
  String.raw`(?<![A-Za-z0-9])(?:[A-Za-z0-9_-]*?(?:password|passwd|pwd|secret|api[_-]?key|access[_-]?key|access[_-]?token|auth[_-]?token)|[A-Za-z0-9]+[_-]token)["']?\s*[=:]\s*`;
const QUOTED_PAIR = new RegExp(`(${SECRET_NAME})(["'])([^"'\\r\\n]{0,2})[^"'\\r\\n]*(?=\\2)`, 'gi');
const PAIR = new RegExp(`(${SECRET_NAME})([^\\s"'&;,•]{2})[^\\s"'&;,]*`, 'gi');

/** The text with every known secret shape masked. */
export function maskSecrets(text: string): string {
  return text
    .replace(GITHUB_TOKEN, `$1${DOTS}`)
    .replace(AWS_ACCESS_KEY, `$1${DOTS}`)
    .replace(BEARER_TOKEN, `$1${DOTS}`)
    .replace(QUOTED_PAIR, (_, name: string, quote: string, start: string) => `${name}${quote}${start}${DOTS}`)
    .replace(PAIR, (_, name: string, start: string) => `${name}${start}${DOTS}`);
}
