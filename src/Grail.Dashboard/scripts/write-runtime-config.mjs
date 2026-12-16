import { mkdirSync, writeFileSync } from 'node:fs';
import { dirname, resolve } from 'node:path';

/**
 * Writes the non-secret runtime-config.json into the production build output
 * (dist/grail-dashboard/browser/runtime-config.json) using GRAIL_DASHBOARD_BACKEND_URL.
 *
 * Security invariants:
 * - Never reads or writes API keys, tokens, or passphrases.
 * - Rejects any URL containing userinfo, query strings, fragments, or wildcards.
 * - Does not modify tracked files in public/.
 */
const outputPath = resolve(process.cwd(), 'dist', 'grail-dashboard', 'browser', 'runtime-config.json');
const rawUrl = (process.env.GRAIL_DASHBOARD_BACKEND_URL ?? '').trim();

let normalizedUrl = '';
if (rawUrl.length > 0) {
  if (rawUrl.includes('*')) {
    console.error('GRAIL_DASHBOARD_BACKEND_URL must not contain wildcards.');
    process.exit(1);
  }

  let parsed;
  try {
    parsed = new URL(rawUrl);
  } catch {
    console.error('GRAIL_DASHBOARD_BACKEND_URL is not a valid absolute URL.');
    process.exit(1);
  }

  if (parsed.protocol !== 'https:' && parsed.protocol !== 'http:') {
    console.error('GRAIL_DASHBOARD_BACKEND_URL must use https:// (or http:// for local dev).');
    process.exit(1);
  }

  if (parsed.username || parsed.password || parsed.search || parsed.hash) {
    console.error('GRAIL_DASHBOARD_BACKEND_URL must not contain credentials, query strings, or fragments.');
    process.exit(1);
  }

  if (parsed.pathname && parsed.pathname !== '/') {
    console.error('GRAIL_DASHBOARD_BACKEND_URL must be an origin only (no path).');
    process.exit(1);
  }

  normalizedUrl = parsed.origin;
}

mkdirSync(dirname(outputPath), { recursive: true });
writeFileSync(outputPath, JSON.stringify({ defaultBackendUrl: normalizedUrl }, null, 2) + '\n', 'utf8');
console.log(
  normalizedUrl
    ? `Wrote runtime-config.json with defaultBackendUrl=${normalizedUrl}`
    : 'Wrote runtime-config.json with empty defaultBackendUrl (GRAIL_DASHBOARD_BACKEND_URL not set).',
);
