import { readdirSync, readFileSync, statSync } from 'fs';
import { join, relative, resolve } from 'path';

const PKG = resolve(__dirname, '..');
const ROOT = resolve(PKG, '..', '..');
const SRC = join(PKG, 'src');
const RUNTIME_SQL = join(ROOT, 'infra', 'docker', 'postgres', 'graph', 'orqentra_graph_runtime.sql');
const GRANTS_SQL = join(ROOT, 'infra', 'docker', 'postgres', 'operator', 'orqentra_graph_grants.sql');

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

/** every bracketed segment `[ ... ]` holding a `:` and a `*` — the shape of a Cypher variable-length relationship */
function variableLengthPatterns(text: string): string[] {
  const hits: string[] = [];
  for (let i = text.indexOf('['); i >= 0; i = text.indexOf('[', i + 1)) {
    const close = text.indexOf(']', i);
    if (close < 0) break;
    const inner = text.slice(i, close + 1);
    if (inner.includes('*') && inner.includes(':')) hits.push(inner);
  }
  return hits;
}

describe('S12-G2 static boundary — the public graph port', () => {
  it('PORT-SURFACE: exactly the typed operations, split into three capabilities; nothing extends anything', () => {
    const port = read(join(SRC, 'graph-client.port.ts'));
    const methods = [...port.matchAll(/^ {2}([a-zA-Z]+)[(]([^)]*)[)]: Promise/gm)].map((m) => `${m[1]}(${m[2]})`).sort();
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
    const block = (name: string) => port.slice(port.indexOf(`export interface ${name} {`), port.indexOf('}', port.indexOf(`export interface ${name} {`)));
    expect(block('GraphTraversalClient')).not.toMatch(/upsert|ensureNamespace|inspectNamespace/);
    expect(block('GraphMutationClient')).not.toMatch(/ensureNamespace|inspectNamespace|traverse/);
    expect(port).not.toMatch(/interface [A-Za-z]+ extends/);
    const fields = [...port.matchAll(/^ {2}readonly ([a-zA-Z]+)[?]?:/gm)].map((m) => m[1]);
    for (const forbidden of ['graph', 'graphName', 'namespace', 'schema', 'cypher', 'sql', 'text', 'endpoint', 'uri', 'url', 'connection']) {
      expect(fields).not.toContain(forbidden);
    }
    for (const input of ['GraphVertexRef', 'GraphUpsertVertexCommand', 'GraphUpsertEdgeCommand', 'GraphTraversalQuery']) {
      const stringFields = [...block(input).matchAll(/readonly ([a-zA-Z]+)[?]?: string;/g)].map((m) => m[1]);
      expect(stringFields).toEqual(input === 'GraphVertexRef' ? ['key'] : []);
    }
  });

  it('CAPABILITY-CLASSES: the traversal client cannot write, the mutation client cannot provision', () => {
    const traversal = read(join(SRC, 'age', 'age-traversal-client.ts'));
    const mutation = read(join(SRC, 'age', 'age-mutation-client.ts'));
    expect(traversal).not.toMatch(/upsert|'write'|create_graph|ensureNamespace/);
    expect(mutation).not.toMatch(/create_graph|create_vlabel|ensureNamespace|GRANT|ALTER/);
  });

  it('NO-TS-CYPHER: no TypeScript source assembles Cypher or calls an AGE entry point', () => {
    for (const f of srcFiles) {
      const t = read(f);
      expect(t).not.toContain('ag_catalog.cypher(');
      expect(t).not.toMatch(/MATCH [(]|MERGE [(]|DETACH DELETE/);
    }
  });

  it('NO-VARIABLE-LENGTH: no relationship pattern with a variable length in the wrappers or the TypeScript source', () => {
    expect(variableLengthPatterns('MATCH (a)-[e:L*1..5]->(b)')).toHaveLength(1);
    expect(variableLengthPatterns(read(RUNTIME_SQL))).toEqual([]);
    for (const f of srcFiles) expect(variableLengthPatterns(read(f))).toEqual([]);
  });

  it('WRAPPER-SQL-STATIC: wrappers are SECURITY DEFINER with a pinned search_path; reader section has no mutation template', () => {
    const sql = read(RUNTIME_SQL);
    const fn = (name: string) => {
      const start = sql.indexOf(`CREATE OR REPLACE FUNCTION orq_graph.${name}(`);
      expect(start).toBeGreaterThan(0);
      return sql.slice(start, sql.indexOf('$fn$;', start));
    };
    for (const w of ['namespace_present', 'namespace_posture', 'vertex_id', 'neighbors', 'upsert_vertex', 'upsert_edge']) {
      expect(fn(w)).toContain('SECURITY DEFINER SET search_path = ag_catalog, pg_catalog, pg_temp');
      expect(fn(w)).not.toMatch(/p_graph|p_namespace|p_schema|p_cypher|p_query|p_organization/);
    }
    for (const h of ['_load_age', '_tenant_organization', '_tenant_namespace', '_require_namespace', '_label', '_key', '_properties', 'runtime_posture']) {
      expect(fn(h)).not.toContain('SECURITY DEFINER');
      expect(fn(h)).toContain('SET search_path = ag_catalog, pg_catalog, pg_temp');
    }
    const reader = sql.slice(sql.indexOf('-- READER wrappers'), sql.indexOf('-- WRITER wrappers'));
    expect(reader.length).toBeGreaterThan(100);
    // the Cypher templates of the reader wrappers ($c$ … $c$) and the pattern fragments spliced into them
    const templates = reader.split('$c$').filter((_, i) => i % 2 === 1);
    const fragments = [...reader.matchAll(/v_pattern := '([^;]*)';/g)].map((m) => m[1]);
    expect(templates.length).toBe(2);
    expect(fragments.length).toBe(2);
    for (const t of [...templates, ...fragments]) {
      expect(t).not.toMatch(/MERGE|CREATE|DELETE|REMOVE|SET /i);
    }
    expect(sql).toContain('REVOKE ALL ON ALL FUNCTIONS IN SCHEMA orq_graph FROM PUBLIC;');
  });

  it('GRANTS-STATIC: the reader is never granted a writer wrapper; no runtime role gets AGE schema or entry point', () => {
    const sql = read(GRANTS_SQL);
    const grants = sql.split(';').map((x) => x.replace(/[\s]+/g, ' ').trim()).filter((x) => x.startsWith('GRANT'));
    expect(grants.length).toBeGreaterThan(5);
    for (const g of grants) {
      if (/upsert_/.test(g)) expect(g.endsWith('TO orqentra_graph_writer')).toBe(true);
      if (/ag_catalog/.test(g)) expect(g).not.toMatch(/orqentra_graph_(reader|writer)(?![_a-z])/);
    }
  });

  it('NO-LOGGING-NO-ENV: source logs nothing and reads no environment or secret', () => {
    for (const f of srcFiles) expect(read(f)).not.toMatch(/console[.]|process[.]env|pino|logger/i);
  });

  it('NO-NEO4J-ADAPTER: no Neo4j driver or adapter exists', () => {
    for (const f of srcFiles) expect(read(f)).not.toMatch(/from ['"]neo4j|require[(]['"]neo4j/);
    expect(srcFiles.some((f) => /neo4j/i.test(relative(SRC, f)))).toBe(false);
    expect(JSON.stringify(JSON.parse(read(join(PKG, 'package.json'))))).not.toMatch(/neo4j/i);
  });

  it('NOT-MOUNTED: no service, app or connector depends on or imports @orqentra/shared-graph', () => {
    for (const area of ['services', 'apps', 'connectors']) {
      for (const dir of readdirSync(join(ROOT, area))) {
        const base = join(ROOT, area, dir);
        if (!statSync(base).isDirectory()) continue;
        try {
          expect(read(join(base, 'package.json'))).not.toContain('@orqentra/shared-graph');
        } catch (e) {
          if ((e as NodeJS.ErrnoException).code !== 'ENOENT') throw e;
        }
        let tsFiles: string[] = [];
        try {
          tsFiles = files(join(base, 'src'), /[.]tsx?$/);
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
    const froms = [...dockerfile.matchAll(/^FROM ([^ \r\n]+)/gm)].map((m) => m[1]);
    expect(froms).toEqual([BASE, BASE]);
    expect(dockerfile).toMatch(/^ARG AGE_VERSION=1[.]6[.]0$/m);
    expect(dockerfile).toMatch(/^ARG AGE_SHA512=[0-9a-f]{128}$/m);
    expect(dockerfile).toContain('sha512sum -c -');
    expect(dockerfile).toContain('https://archive.apache.org/dist/age/PG16/${AGE_VERSION}/apache-age-${AGE_VERSION}-src.tar.gz');
    expect(dockerfile).not.toMatch(/:latest|git clone|curl[^\r\n]*[|] *sh|[|] *bash/);
  });

  it('IMAGE-HYGIENE: final stage installs no toolchain and copies only AGE artifacts; no secret-bearing ARG / ENV', () => {
    const finalStage = dockerfile.slice(dockerfile.lastIndexOf('FROM '));
    expect(finalStage).not.toMatch(/apk add|build-base|make |gcc|clang/);
    const copies = [...finalStage.matchAll(/^COPY (.*)$/gm)].map((m) => m[1]);
    expect(copies).toEqual([
      '--from=age-build /out/usr/local/lib/postgresql/age.so /usr/local/lib/postgresql/age.so',
      '--from=age-build /out/usr/local/share/postgresql/extension/ /usr/local/share/postgresql/extension/',
    ]);
    for (const line of dockerfile.split(/[\r]?[\n]/).filter((l) => /^(ARG|ENV) /.test(l))) {
      expect(line).not.toMatch(/PASSWORD|SECRET|TOKEN|CREDENTIAL|_KEY|VAULT/i);
    }
    expect(dockerfile).toContain('ln -s ../age.so /usr/local/lib/postgresql/plugins/age.so');
  });

  it('NO-LIVE-CUTOVER: the compose PostgreSQL service still runs the official postgres:16-alpine image', () => {
    const compose = read(join(ROOT, 'infra', 'docker', 'docker-compose.yml'));
    const svc = compose.slice(compose.indexOf('  postgres:'), compose.indexOf('container_name: orqentra-postgres'));
    expect(svc).toContain('image: postgres:16-alpine');
    expect(compose).not.toMatch(/orqentra-postgres-age|postgres[/]age|orq_graph/);
  });

  it('NO-MIGRATION: only the S12-G3 routing authority V045 follows V044, and no migration creates the AGE extension or the graph runtime', () => {
    const migrations = readdirSync(join(ROOT, 'migrations', 'postgresql'));
    expect(migrations.filter((m) => /^V(04[5-9]|0[5-9][0-9]|[1-9][0-9]{2,})__/.test(m))).toEqual(['V045__organization_graph_routing_authority.sql']);
    for (const m of migrations) {
      const t = read(join(ROOT, 'migrations', 'postgresql', m));
      expect(t).not.toMatch(/CREATE EXTENSION[^;]*[^a-z_]age[^a-z_]/i);
      expect(t).not.toMatch(/orq_graph|orqentra_graph_/);
    }
  });
});
