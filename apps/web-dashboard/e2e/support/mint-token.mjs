// S13-8 — mints ONE RS256 human access token with the per-run DISPOSABLE key, for the harness's own API readiness and
// identity probes (the browser driver mints its own in support/backend.ts). No dependency; never used outside the harness.
// Usage: node mint-token.mjs <private-key-file> <issuer> <sub> <org> <role>
import { readFileSync } from 'node:fs';
import { randomUUID, sign } from 'node:crypto';

const [keyFile, iss, sub, org, role] = process.argv.slice(2);
if (!keyFile || !iss || !sub || !org || !role) {
  process.stderr.write('usage: mint-token.mjs <private-key-file> <issuer> <sub> <org> <role>\n');
  process.exit(2);
}
const b64url = b => b.toString('base64').replace(/=+$/, '').replace(/\+/g, '-').replace(/\//g, '_');
const now = Math.floor(Date.now() / 1000);
const header = b64url(Buffer.from(JSON.stringify({ alg: 'RS256', typ: 'JWT' })));
const payload = b64url(Buffer.from(JSON.stringify({
  sub, org, role, jti: randomUUID(), aud: ['orqentra-api', 'orqentra-iam'], token_use: 'user', iss, iat: now, nbf: now - 60, exp: now + 600,
})));
const signature = sign('RSA-SHA256', Buffer.from(`${header}.${payload}`), readFileSync(keyFile, 'utf8'));
process.stdout.write(`${header}.${payload}.${b64url(signature)}`);
