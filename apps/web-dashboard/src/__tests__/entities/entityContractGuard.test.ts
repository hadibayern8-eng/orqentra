import { describe, it, expect } from 'vitest';
import { createHash } from 'node:crypto';
import { existsSync, readdirSync, readFileSync, statSync } from 'node:fs';
import { join, resolve } from 'node:path';

/**
 * S13-7 — STATIC CONTRACT GUARD for the Entities frontend.
 *
 * Proves, from the source itself, what a rendering test cannot: the browser consumes exactly the five frozen S13-6
 * routes and nothing else, has no model for any internal evidence field, never decodes the cursor, stores nothing in
 * browser storage, logs no response, ships no graph UI — and that S13-7 did not touch the backend contract it consumes
 * or the frozen migrations.
 *
 * A DELIBERATE future change to the S13-6 controller or DTOs must update the pins below in the same change, reviewed
 * together with the frontend that consumes them. That is the point: the contract cannot drift silently.
 */

const APP = resolve(__dirname, '../../..');
const REPO = resolve(APP, '../..');
const SRC = join(APP, 'src');

const ENTITY_SOURCES = [
  'types/entity.ts',
  'services/entitiesApi.ts',
  'hooks/useEntities.ts',
  'hooks/useEntityPermissions.ts',
  'auth/entityPermissions.ts',
  'pages/EntitiesPage.tsx',
  ...readdirSync(join(SRC, 'components/entities')).map(f => `components/entities/${f}`),
];

const read = (rel: string) => readFileSync(join(SRC, rel), 'utf8');
const sha256 = (buf: Buffer | string) => createHash('sha256').update(buf).digest('hex');

function walk(dir: string): string[] {
  return readdirSync(dir).flatMap(f => {
    const p = join(dir, f);
    return statSync(p).isDirectory() ? walk(p) : [p];
  });
}

describe('S13-7 entity frontend contract guard', () => {
  it('has the entity sources it guards (non-vacuous)', () => {
    expect(ENTITY_SOURCES.length).toBeGreaterThanOrEqual(12);
    for (const f of ENTITY_SOURCES) expect(read(f).length, f).toBeGreaterThan(100);
  });

  it('never names an internal evidence or attribution field', () => {
    for (const f of ENTITY_SOURCES) {
      const text = read(f);
      for (const field of ['evidence_fingerprint', 'subject_evidence_digest', 'subject_alias_id', 'founding_canonical', 'subjectAliasId', 'evidenceFingerprint']) {
        expect(text.includes(field), `${f} must not reference ${field}`).toBe(false);
      }
    }
  });

  it('the public types carry exactly the S13-6 fields', () => {
    const types = read('types/entity.ts');
    const fieldsOf = (name: string) => {
      const m = new RegExp(`export interface ${name} \\{([^}]*)\\}`).exec(types);
      expect(m, name).not.toBeNull();
      return [...m![1].matchAll(/^\s+(\w+)\??:/gm)].map(x => x[1]).sort();
    };
    expect(fieldsOf('EntityListItem')).toEqual(['alias_count', 'created_at', 'id', 'name', 'source_systems', 'status', 'type']);
    expect(fieldsOf('EntityAlias')).toEqual(['confidence_score', 'connector_id', 'created_at', 'link_method', 'source_id', 'source_model', 'source_system']);
    expect(fieldsOf('EntityDetail')).toEqual(['alias_count', 'aliases', 'aliases_truncated', 'created_at', 'id', 'merged_at', 'merged_into_id', 'name', 'pending_proposal_count', 'status', 'type']);
    expect(fieldsOf('EntitySummary')).toEqual(['alias_count', 'id', 'name', 'source_systems', 'status', 'type']);
    expect(fieldsOf('MergeProposal')).toEqual(['confidence_score', 'created_at', 'evidence_type', 'id', 'origin', 'reviewed_at', 'reviewed_by', 'source', 'stale', 'status', 'superseded_at', 'superseded_reason', 'target']);
  });

  it('the client consumes exactly the five S13-6 routes, GET and bodiless POST only', () => {
    const client = read('services/entitiesApi.ts');
    const code = client.replace(/\/\*[\s\S]*?\*\//g, '').replace(/\/\/.*$/gm, '');
    const routes = [...code.matchAll(/`(\/v1\/entities[^`?]*)/g)].map(m => m[1]).sort();
    expect(routes).toEqual([
      '/v1/entities',
      '/v1/entities/${encodeURIComponent(entityId)}',
      '/v1/entities/proposals',
      '/v1/entities/proposals/${encodeURIComponent(proposalId)}/approve',
      '/v1/entities/proposals/${encodeURIComponent(proposalId)}/reject',
    ]);
    expect(code).not.toMatch(/'(PATCH|PUT|DELETE)'/);
    expect(code).not.toMatch(/\bbody\s*:/);
    expect(code).not.toMatch(/apiSend\(/);
    const exported = [...code.matchAll(/export async function (\w+)/g)].map(m => m[1]).sort();
    expect(exported).toEqual(['approveEntityProposal', 'getEntity', 'listEntities', 'listEntityProposals', 'rejectEntityProposal']);
  });

  it('every entity request in the app goes through the entity client', () => {
    const offenders = walk(SRC)
      .filter(p => /\.(ts|tsx)$/.test(p) && !p.includes('__tests__') && !p.endsWith('entitiesApi.ts'))
      .filter(p => /['`]\/v1\/entities/.test(readFileSync(p, 'utf8')));
    expect(offenders).toEqual([]);
  });

  it('the cursor is opaque: no decoding anywhere in the entity code', () => {
    for (const f of ENTITY_SOURCES) {
      const text = read(f);
      for (const p of [/\batob\(/, /\bbtoa\(/, /\bBuffer\b/, /base64/i, /JSON\.parse\(/, /decodeURIComponent\(/]) {
        expect(p.test(text), `${f} must not match ${p}`).toBe(false);
      }
    }
  });

  it('no browser storage, no console logging, no analytics in the entity code', () => {
    for (const f of ENTITY_SOURCES) {
      const text = read(f);
      for (const p of [/localStorage/, /sessionStorage/, /indexedDB/, /\bconsole\./, /document\.cookie/, /sendBeacon/]) {
        expect(p.test(text), `${f} must not match ${p}`).toBe(false);
      }
    }
  });

  it('no client-side merge engine, matching or entity editing', () => {
    for (const f of ENTITY_SOURCES) {
      const text = read(f);
      for (const p of [/jaro|winkler|levenshtein|trigram|pg_trgm/i, /\b(updateEntity|deleteEntity|createEntity|manualMerge|mergeEntities)\b/]) {
        expect(p.test(text), `${f} must not match ${p}`).toBe(false);
      }
    }
  });

  it('no graph UI: no DependencyGraph, no graph library, no graph component', () => {
    const files = walk(SRC).filter(p => /\.(ts|tsx)$/.test(p) && !p.includes('__tests__'));
    expect(files.filter(p => /graph/i.test(p.slice(SRC.length)))).toEqual([]);
    for (const p of files) {
      const text = readFileSync(p, 'utf8');
      expect(/<DependencyGraph|DependencyGraph\(/.test(text), p).toBe(false);
      expect(/from ['"](cytoscape|d3|d3-force|vis-network|reactflow|@xyflow\/react|sigma|graphology)/.test(text), p).toBe(false);
    }
    const pkg = JSON.parse(readFileSync(join(APP, 'package.json'), 'utf8')) as { dependencies: Record<string, string> };
    expect(Object.keys(pkg.dependencies).sort()).toEqual([
      '@fluentui/react-components', '@fluentui/react-icons', 'qrcode.react', 'react', 'react-dom', 'react-router-dom',
    ]);
  });

  it('the S13-6 backend contract the UI consumes is unchanged', () => {
    const lf = (rel: string) => sha256(readFileSync(join(REPO, rel), 'utf8').replace(/\r\n/g, '\n'));
    expect(lf('services/orqentra-api/src/OrqentraApi/Controllers/EntitiesController.cs'))
      .toBe('fc77b6e83534e33e8d18d4834f34f4b228d5ccbdbd39aa765b170d2414fb016b');
    expect(lf('services/orqentra-api/src/OrqentraApi/Entities/Dto/EntityResponses.cs'))
      .toBe('33b72671d3d3c57c37dbe07ab1a989e619909c850f5fc43793c6b7791f0224d9');
  });

  it('V043, V044 and V045 are frozen and nothing follows V045', () => {
    const dir = join(REPO, 'migrations/postgresql');
    expect(sha256(readFileSync(join(dir, 'V043__scheduler_enumeration_policy.sql'))))
      .toBe('bbd644872fc3b685ddcda3344a7384ce98464ab0bd48f6ab083eede5b2fa266d');
    expect(sha256(readFileSync(join(dir, 'V044__entity_registry_authority.sql'))))
      .toBe('e85b76e630b0e25f7d98ddca61faaf5c8c3f75085a2ba92e33cc9c0865ec167c');
    const versions = readdirSync(dir).map(f => /^V(\d+)__/.exec(f)?.[1]).filter(Boolean).map(Number);
    // S12-G3: V045 is the per-organization graph routing authority (no entity change); nothing follows it.
    expect(sha256(readFileSync(join(dir, 'V045__organization_graph_routing_authority.sql'))))
      .toBe('f7ea0c7ff9731f914f5895697e9ec2002426d1105903b57663f0ec40e58c64f3');
    expect(Math.max(...versions)).toBe(45);
    expect(existsSync(join(dir, 'V046'))).toBe(false);
  });
});
