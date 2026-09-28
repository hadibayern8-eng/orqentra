'use strict';
/**
 * ITEM 12, S5b - derives the IAM-side verifier of the service-principal client secret.
 *
 * WHY THIS EXISTS AS A NODE SCRIPT. The verifier must be produced by IAM's OWN hashSecret, with
 * IAM's own Argon2id parameter set (src/common/crypto/argon2-parameters.ts). Re-implementing those
 * parameters in PowerShell would create a second parameter set that can drift silently; loading the
 * compiled IAM module makes drift impossible. IAM must therefore be built (npm run build) first.
 *
 * CONTRACT
 *   stdin  : the raw client secret, and nothing else (a trailing newline is tolerated).
 *   stdout : exactly one line, the Argon2id ENCODED verifier. Nothing else is ever written there.
 *   stderr : a fixed, requirement-only message on failure. Never the secret, never the verifier,
 *            never an exception object.
 *   exit   : 0 only when the verifier has the encoded Argon2id shape AND verifies the secret.
 *
 * The secret never appears in argv: a command line is readable by every local process.
 */
const path = require('node:path');

const dist = path.resolve(__dirname, '..', '..', 'services', 'orqentra-iam', 'dist', 'services', 'orqentra-iam', 'src');

function fail(message) {
  process.stderr.write(`${message}\n`);
  process.exit(1);
}

let crypto;
try {
  crypto = require(path.join(dist, 'common', 'crypto', 'argon2-parameters.js'));
} catch {
  fail('IAM is not built: services/orqentra-iam/dist is missing its crypto module. Run "npm run build" in services/orqentra-iam first.');
}

const chunks = [];
process.stdin.on('data', (c) => chunks.push(c));
process.stdin.on('end', async () => {
  // A single leading BOM is stripped: Windows PowerShell's redirected stdin writer emits one the moment
  // the process starts. It can never be part of a secret, whose alphabet is ASCII by construction.
  const secret = Buffer.concat(chunks).toString('utf8').replace(/^﻿/, '').replace(/\r?\n$/, '');
  if (secret.length < 48 || secret.length > 512 || /\s/.test(secret)) {
    fail('Refusing to hash: the client secret must be 48-512 characters with no whitespace.');
  }
  try {
    const verifier = await crypto.hashSecret(secret);
    if (!crypto.isArgon2idEncodedHash(verifier) || !(await crypto.verifySecret(verifier, secret))) {
      fail('IAM hashSecret produced a verifier that does not round-trip. Nothing was stored.');
    }
    process.stdout.write(`${verifier}\n`);
  } catch {
    fail('IAM hashSecret failed. Nothing was stored.');
  }
});
