import dns from 'dns';

/**
 * TEST-ONLY (S12-G4 disposable proof). Maps the synthetic `*.graph.orqentra.test` DNS names of the disposable Neo4j to
 * 127.0.0.1 inside THIS test process only — no hosts file, no OS resolver change, nothing outside the process. The
 * production endpoint contract (`neo4j+s://<dns name>[:port]`) and the driver's TLS verification (chain + hostname
 * against that DNS name) are therefore exercised unchanged; only the TCP target is local. Never imported by src/.
 */
export const DISPOSABLE_DNS_SUFFIX = '.graph.orqentra.test';

let installed = false;

export function installDisposableDns(): void {
  if (installed) return;
  installed = true;
  const real = dns.lookup;
  const patched = (hostname: string, options: unknown, callback?: unknown): void => {
    const cb = (typeof options === 'function' ? options : callback) as (...args: unknown[]) => void;
    const opts = (typeof options === 'function' || options === undefined ? {} : options) as { all?: boolean };
    if (typeof hostname === 'string' && hostname.endsWith(DISPOSABLE_DNS_SUFFIX)) {
      if (opts.all) cb(null, [{ address: '127.0.0.1', family: 4 }]);
      else cb(null, '127.0.0.1', 4);
      return;
    }
    (real as (...args: unknown[]) => void)(hostname, options, callback);
  };
  (dns as unknown as { lookup: unknown }).lookup = patched;
}
