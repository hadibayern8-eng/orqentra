import { createServer, Server } from 'http';
import type { AddressInfo } from 'net';

/**
 * A stand-in for Vault Transit, used ONLY by the MFA proof suite.
 *
 * <h3>Why a stub rather than the real Vault</h3>
 * <p>
 * The proofs need Vault to fail in specific, chosen ways — sealed, permission denied, timing out,
 * returning a malformed body — on demand and repeatably. Producing those against the real local
 * Vault would mean sealing it, revoking policy from a live token, or blocking its port: operations
 * on a persistent, operator-owned service that this work is explicitly not permitted to touch.
 * A stub makes each failure a one-line switch and leaves the real Vault alone.
 * </p>
 *
 * <h3>What it is not</h3>
 * <p>
 * The "encryption" here is base64 wrapping. It is NOT cryptography and must never be used outside
 * this test suite. What the proofs actually depend on is the CONTRACT — that a `vault:v1:` string
 * goes to the database, that the seed round-trips, and that every failure mode raises rather than
 * silently yielding a wrong seed. That contract is faithfully reproduced.
 * </p>
 */
export type VaultStubMode =
  | 'ok'
  /** 503 — the shape a sealed Vault returns. */
  | 'sealed'
  /** 403 — expired token, or a policy that does not permit this key. */
  | 'denied'
  /** 200 with no data block. */
  | 'malformed'
  /** 200 with a ciphertext that is not a Vault ciphertext at all. */
  | 'bad_ciphertext'
  /** Accepts the connection and never answers, so the client's own timeout fires. */
  | 'hang';

export class VaultStub {
  private server: Server | null = null;
  private port = 0;

  /** Flipped by a test to choose how the next call fails. */
  mode: VaultStubMode = 'ok';

  /** Counts calls, so a proof can assert Vault was or was not consulted. */
  calls = { encrypt: 0, decrypt: 0 };

  async start(): Promise<void> {
    this.server = createServer((req, res) => {
      const isEncrypt = req.url?.includes('/encrypt/') ?? false;
      if (isEncrypt) this.calls.encrypt += 1;
      else this.calls.decrypt += 1;

      if (this.mode === 'hang') return; // never respond

      if (this.mode === 'sealed') {
        res.writeHead(503, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ errors: ['Vault is sealed'] }));
        return;
      }
      if (this.mode === 'denied') {
        res.writeHead(403, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ errors: ['permission denied'] }));
        return;
      }
      if (this.mode === 'malformed') {
        res.writeHead(200, { 'Content-Type': 'application/json' });
        res.end(JSON.stringify({ nonsense: true }));
        return;
      }

      const chunks: Buffer[] = [];
      req.on('data', (c: Buffer) => chunks.push(c));
      req.on('end', () => {
        const body = JSON.parse(Buffer.concat(chunks).toString('utf8')) as Record<string, string>;
        res.writeHead(200, { 'Content-Type': 'application/json' });

        if (isEncrypt) {
          const ciphertext =
            this.mode === 'bad_ciphertext'
              ? 'not-a-vault-ciphertext'
              : `vault:v1:${Buffer.from(body.plaintext, 'utf8').toString('base64')}`;
          res.end(JSON.stringify({ data: { ciphertext } }));
        } else {
          const encoded = (body.ciphertext ?? '').replace(/^vault:v1:/, '');
          res.end(
            JSON.stringify({
              data: { plaintext: Buffer.from(encoded, 'base64').toString('utf8') },
            }),
          );
        }
      });
    });

    await new Promise<void>((resolve) => {
      this.server!.listen(0, '127.0.0.1', () => {
        this.port = (this.server!.address() as AddressInfo).port;
        resolve();
      });
    });
  }

  get address(): string {
    return `http://127.0.0.1:${this.port}`;
  }

  reset(): void {
    this.mode = 'ok';
    this.calls = { encrypt: 0, decrypt: 0 };
  }

  async stop(): Promise<void> {
    if (!this.server) return;
    // closeAllConnections, or a request parked by 'hang' keeps the handle open and Jest never
    // exits.
    this.server.closeAllConnections?.();
    await new Promise<void>((resolve) => this.server!.close(() => resolve()));
    this.server = null;
  }
}
