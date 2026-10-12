import { readdirSync, readFileSync, statSync } from 'fs';
import { join, relative, resolve } from 'path';

const PKG = resolve(__dirname, '..');
const ROOT = resolve(PKG, '..', '..');
const SRC = join(PKG, 'src');

function files(dir: string, ext: RegExp, skip: RegExp = /node_modules|dist|coverage/): string[] {
  const out: string[] = [];
  for (const name of readdirSync(dir)) {
    const p = join(dir, name);
    if (skip.test(name)) continue;
    const s = statSync(p);
    if (s.isDirectory()) out.push(...files(p, ext, skip));
    else if (ext.test(name)) out.push(p);
  }
  return out;
}
const read = (p: string) => readFileSync(p, 'utf8');
const srcFiles = files(SRC, /[.]ts$/);

describe('S12-G1 static boundary — the public graph port', () => {
  it('PORT-SURFACE: exactly the typed operations; no raw query, graph name, schema, label string or endpoint', () => {
    const port = read(join(SRC, 'graph-client.port.ts'));
    const methods = [...port.matchAll(/^ {2}([a-zA-Z]+)\(([^)]*)\): Promise/gm)].map((m) => `${m[1]}(${m[2]})`).sort();
    expect(methods).toEqual(
      [
        'ensureNamespace(organizationId: TrustedOrganizationId)',
        'inspectNamespace(organizationId: TrustedOrganizationId)',
        'namespaceStatus(organizationId: TrustedOrganizationId)',
        'traverse(organizationId: TrustedOrganizationId, query: GraphTraversalQuery)',
        'upsertEdge(organizationId: TrustedOrganizationId, command: GraphUpsertEdgeCommand)',
        'upsertVertex(organizationId: TrustedOrganizationId, command: GraphUpsertVertexCommand)',
      ].sort(),
    );
    const fields = [...port.matchAll(/^ {2}readonly ([a-zA-Z]+)\??:/gm)].map((m) => m[1]);
    for (const forbidden of ['graph', 'graphName', 'namespace', 'schema', 'cypher', 'sql', 'text', 'endpoint', 'uri', 'url', 'connection']) {
      expect(fields).not.toContain(forbidden);
    }
    // caller INPUT types carry no free string except the bounded element key
    for (const input of ['GraphVertexRef', 'GraphUpsertVertexCommand', 'GraphUpsertEdgeCommand', 'GraphTraversalQuery']) {
      const block = port.slice(port.indexOf(`export interface ${input} {`), port.indexOf('}', port.indexOf(`export interface ${input} {`)));
      const stringFields = [...block.matchAll(/readonly ([a-zA-Z]+)\??: string;/g)].map((m) => m[1]);
      expect(stringFields).toEqual(input === 'GraphVertexRef' ? ['key'] : []);
    }
  });

  it('SINGLE-ASSEMBLY-SITE: cypher() text is assembled only in age-statements.ts', () => {
    const sites = srcFiles.filter((f) => read(f).includes('ag_catalog.cypher('));
    expect(sites.map((f) => relative(SRC, f).split('\\').join('/'))).toEqual(['age/age-statements.ts']);
  });

  it('NO-LOGGING-NO-ENV: source logs nothing and reads no environment or secret', () => {
    for (const f of srcFiles) {
      const t = read(f);
      expect(t).not.toMatch(/console[.]|process[.]env|pino|logger/i);
    }
  });

  it('NO-NEO4J-ADAPTER: no Neo4j driver or adapter exists in S12-G1', () => {
    for (const f of srcFiles) expect(read(f)).not.toMatch(/from ['"]neo4j|require[(]['"]neo4j/);
    expect(srcFiles.some((f) => /neo4j/i.test(relative(SRC, f)))).toBe(false);
    expect(JSON.stringify(JSON.parse(read(join(PKG, 'package.json'))))).not.toMatch(/neo4j/i);
  });

  it('NOT-MOUNTED: no service, app or connector depends on or imports @orqentra/shared-graph', () => {
    for (const area of ['services', 'apps', 'connectors']) {
      for (const dir of readdirSync(join(ROOT, area))) {
        const base = join(ROOT, area, dir);
        if (!statSync(base).isDirectory()) continue;
        const manifest = join(base, 'package.json');
        try {
          expect(read(manifest)).not.toContain('@orqentra/shared-graph');
        } catch (e) {
          if ((e as NodeJS.ErrnoException).code !== 'ENOENT') throw e;
        }
        const src = join(base, 'src');
        let tsFiles: string[] = [];
        try {
          tsFiles = files(src, /[.]tsx?$/);
        } catch (e) {
          if ((e as NodeJS.ErrnoException).code !== 'ENOENT') throw e;
        }
        for (const f of tsFiles) expect(read(f)).not.toContain('shared-graph');
      }
    }
  });
});

describe('S12-G1 static boundary — image source, compose and migrations', () => {
  const dockerfile = read(join(ROOT, 'infra', 'docker', 'postgres', 'age', 'Dockerfile'));
  const BASE = 'postgres:16-alpine@sha256:16bc17c64a573ef34162af9298258d1aec548232985b33ed7b1eac33ba35c229';

  it('IMAGE-PINS: both stages FROM the exact base digest; AGE pinned by version + SHA-512; no floating refs', () => {
    const froms = [...dockerfile.matchAll(/^FROM (\S+)/gm)].map((m) => m[1]);
    expect(froms).toEqual([BASE, BASE]);
    expect(dockerfile).toMatch(/^ARG AGE_VERSION=1[.]6[.]0$/m);
    expect(dockerfile).toMatch(/^ARG AGE_SHA512=[0-9a-f]{128}$/m);
    expect(dockerfile).toContain('sha512sum -c -');
    expect(dockerfile).toContain('https://archive.apache.org/dist/age/PG16/${AGE_VERSION}/apache-age-${AGE_VERSION}-src.tar.gz');
    expect(dockerfile).not.toMatch(/:latest|git clone|curl[^\n]*[|] *sh|[|] *bash/);
  });

  it('IMAGE-HYGIENE: final stage installs no toolchain and copies only AGE artifacts; no secret-bearing ARG / ENV', () => {
    const finalStage = dockerfile.slice(dockerfile.lastIndexOf('\nFROM '));
    expect(finalStage).not.toMatch(/apk add|build-base|make |gcc|clang/);
    const copies = [...finalStage.matchAll(/^COPY (.*)$/gm)].map((m) => m[1]);
    expect(copies).toEqual([
      '--from=age-build /out/usr/local/lib/postgresql/age.so /usr/local/lib/postgresql/age.so',
      '--from=age-build /out/usr/local/share/postgresql/extension/ /usr/local/share/postgresql/extension/',
    ]);
    for (const line of dockerfile.split('\n').filter((l) => /^(ARG|ENV) /.test(l))) {
      expect(line).not.toMatch(/PASSWORD|SECRET|TOKEN|CREDENTIAL|_KEY|VAULT/i);
    }
    expect(dockerfile).toContain('ln -s ../age.so /usr/local/lib/postgresql/plugins/age.so');
  });

  it('NO-LIVE-CUTOVER: the compose PostgreSQL service still runs the official postgres:16-alpine image', () => {
    const compose = read(join(ROOT, 'infra', 'docker', 'docker-compose.yml'));
    const svc = compose.slice(compose.indexOf('\n  postgres:'), compose.indexOf('container_name: orqentra-postgres'));
    expect(svc).toContain('image: postgres:16-alpine');
    expect(compose).not.toMatch(/orqentra-postgres-age|postgres\/age/);
  });

  it('NO-MIGRATION: no V045 (or later) and no migration creates the AGE extension', () => {
    const migrations = readdirSync(join(ROOT, 'migrations', 'postgresql'));
    expect(migrations.filter((m) => /^V(04[5-9]|0[5-9][0-9]|[1-9][0-9]{2,})__/.test(m))).toEqual([]);
    for (const m of migrations) expect(read(join(ROOT, 'migrations', 'postgresql', m))).not.toMatch(/CREATE EXTENSION[^;]*\bage\b/i);
  });
});
