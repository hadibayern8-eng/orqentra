import type { Page } from '@playwright/test';
import { test, expect, type RealBackendGate } from './support/network';
import { s138 } from './support/env';
import {
  A1, A2, ADMIN_A, ALL_ORGS, ANALYST_A, B1, Backend, MANAGER_A, ADMIN_B, ORG_A, ORG_B, adminA, adminB, analystA, apiCall,
  docker, fixture, generateIdempotencyKey, managerA, sleep, waitFor, type Principal, type Resolved,
} from './support/backend';

/**
 * BUILD ORDER STEP 13, S13-8 — THE ENTITY REGISTRY END TO END, on disposable infrastructure only.
 *
 *   S13-1 Odoo mapper output (parity-pinned fixture) → orqentra.pipeline.validated (real Kafka)
 *   → the REAL orqentra-resolve container, persistent registry activated by the S13-5 tools, as orqentra_resolve
 *   → PostgreSQL at the frozen V044 → orqentra.pipeline.resolved (observed, never fabricated)
 *   → the REAL orqentra-api process as orqentra_api (real JWT validation and EntityRead / EntityManage policies)
 *   → the REAL dashboard in Chromium (entity routes forwarded to that API, never mocked)
 *   → approve / reject transactions → the resolver's behaviour after the merge.
 *
 * Groups (G1 … G8) run in order on one stack; each builds its own fixtures with name families that cannot match each
 * other (the Jaro-Winkler matrix is recorded in docs/09). The harness resets the registry before every invocation, so a
 * single group can be re-run on its own (the mutation matrix does). G8 asserts the exact final state and runs only for a
 * full invocation (S138_FULL=1).
 */

test.describe.configure({ mode: 'serial' });

const backend = new Backend();
const st: Record<string, string> = {};
const ID = /^ent_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;

test.beforeAll(async () => {
  await backend.connect();
  await backend.q(`INSERT INTO organizations (id, name, slug, region, plan_id)
                   SELECT v.id, v.name, v.slug, 'eu-west', (SELECT id FROM tenant_plans ORDER BY id LIMIT 1)
                     FROM (VALUES ($1::uuid, 'S13-8 Org A', 's138-org-a'), ($2::uuid, 'S13-8 Org B', 's138-org-b')) v(id, name, slug)
                   ON CONFLICT (id) DO NOTHING`, [ORG_A, ORG_B]);
  for (const [id, org, role] of [[ADMIN_A, ORG_A, 'admin'], [ANALYST_A, ORG_A, 'analyst'], [MANAGER_A, ORG_A, 'manager'], [ADMIN_B, ORG_B, 'admin']]) {
    await backend.q(`INSERT INTO users (id, organization_id, email, role) VALUES ($1, $2, $3, $4) ON CONFLICT (id) DO NOTHING`,
      [id, org, `${id.slice(-4)}@s138.invalid`, role]);
  }
  const declaration = JSON.stringify([{ event_type: 'customer_snapshot', default_category: 'master_data', default_subcategory: 'partner', default_severity: 'info' }]);
  for (const [id, org, ref] of [[A1, ORG_A, 'a1'], [A2, ORG_A, 'a2'], [B1, ORG_B, 'b1']]) {
    await backend.q(`INSERT INTO connectors (id, organization_id, connector_type, source_system, credential_ref, transport_mode, event_type_definitions)
                     VALUES ($1, $2, 'erp', 'odoo', $3, 'polling', $4::jsonb) ON CONFLICT (id) DO NOTHING`, [id, org, `vault://s138-disposable/${ref}`, declaration]);
  }
});

test.afterAll(async () => {
  await backend.close();
});

// ── browser + privacy helpers ──────────────────────────────────────────────────────────────────────────────────

async function signIn(page: Page, gate: RealBackendGate, p: Principal) {
  gate.principal = p;
  await page.goto('/entities');
  await expect(page.getByRole('heading', { name: 'Entities', level: 1 })).toBeVisible();
}

async function openReview(page: Page) {
  await page.getByRole('tab', { name: 'Merge review' }).click();
  await expect(page.getByTestId('proposal-list-loading')).toHaveCount(0);
}

const row = (page: Page, id: string) => page.locator(`[data-testid="entity-row"][data-entity-id="${id}"]`);
const card = (page: Page, id: string) => page.locator(`[data-testid="proposal-card"][data-proposal-id="${id}"]`);

/** Every internal value that exists in the disposable database or the harness, which the browser must never hold. */
async function forbiddenValues(): Promise<string[]> {
  const digests = await backend.q<{ v: string }>(`SELECT subject_evidence_digest AS v FROM entity_aliases WHERE organization_id = ANY($1)
                                                  UNION SELECT evidence_fingerprint FROM entity_merge_proposals WHERE organization_id = ANY($1)
                                                  UNION SELECT subject_alias_id::text FROM entity_merge_proposals WHERE organization_id = ANY($1)`, [ALL_ORGS]);
  return [
    ...digests.map(d => d.v).filter(Boolean),
    'subject_evidence_digest', 'evidence_fingerprint', 'subject_alias_id', 'founding_canonical_id',
    s138().pgOwnerPassword, s138().redisPassword, 'vault://s138-disposable',
  ];
}

async function expectNoInternals(page: Page, gate: RealBackendGate) {
  const html = await page.content();
  const storage = await page.evaluate(() => JSON.stringify({ ...localStorage }) + JSON.stringify({ ...sessionStorage }));
  const consoleText = gate.console.join('\n');
  const responses = gate.forwarded.map(c => c.responseText).join('\n');
  for (const v of await forbiddenValues()) {
    expect(html.includes(v), `DOM never contains an internal value (${v.slice(0, 12)}…)`).toBe(false);
    expect(storage.includes(v), 'browser storage never contains an internal value').toBe(false);
    expect(consoleText.includes(v), 'console never contains an internal value').toBe(false);
    expect(responses.includes(v), 'no real API response the browser received contains an internal value').toBe(false);
  }
}

const entitiesOf = (json: unknown) => ((json as { data: { items: Array<{ id: string; name: string }> } }).data.items);

// ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════
test.describe('G0 the S13-8 network gate is fail-closed', () => {
  test('G0.1 an unregistered API path, a real-development port and an outside host are refused and recorded', async ({ page, gate }) => {
    await signIn(page, gate, adminA);
    const outcomes = await page.evaluate(async (api) => {
      const attempt = async (url: string) => { try { await fetch(url); return 'answered'; } catch { return 'refused'; } };
      return [await attempt(`${api}/v1/entities/graph/edges`), await attempt('http://127.0.0.1:5000/v1/entities'), await attempt('https://example.com/')];
    }, s138().apiOrigin);
    expect(outcomes).toEqual(['refused', 'refused', 'refused']);
    expect(gate.unexpected).toEqual([`GET ${s138().apiOrigin}/v1/entities/graph/edges`, 'GET http://127.0.0.1:5000/v1/entities', 'GET https://example.com/']);
    gate.unexpected.length = 0; // proven; the fixture's zero-unexpected teardown check covers everything else
  });
});

// ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════
test.describe('G1 primary subject, replay, product, ineligible, S13-1 rehearsal', () => {
  test('G1.1 res.partner → one persistent party canonical + one exact alias, emitted on the real resolved topic', async () => {
    const before = await backend.counts(ORG_A);
    const out = await backend.resolve('partner_northwind', ORG_A, A1);
    const e = out.entities[0];
    expect(e.canonical_id).toMatch(ID);
    expect(e).toMatchObject({ type: 'party', name: 'Northwind Traders', resolution_method: 'proposed' });
    expect(out.entity_resolution_status).toBe('new');
    const alias = await backend.alias(ORG_A, A1, 'res.partner', '1001');
    expect(alias).toMatchObject({ canonical_id: e.canonical_id, founding_canonical_id: e.canonical_id, link_method: 'created', confidence_score: 1 });
    expect(await backend.canonical(e.canonical_id)).toMatchObject({ name: 'Northwind Traders', type: 'party', status: 'active', merged_into_id: null });
    const after = await backend.counts(ORG_A);
    expect(after.canonicals - before.canonicals).toBe(1);
    expect(after.aliases - before.aliases).toBe(1);
    expect(after.pending).toBe(before.pending);
    st.northwind = e.canonical_id;
    st.northwindEvent = out.event_id;
  });

  test('G1.2 the real API lists it and the real browser renders list, detail and alias provenance without internals', async ({ page, gate }) => {
    const api = await apiCall(adminA, 'GET', '/v1/entities?q=northwind');
    expect(api.status).toBe(200);
    expect(entitiesOf(api.json).map(i => i.id)).toEqual([st.northwind]);

    await signIn(page, gate, adminA);
    await expect(row(page, st.northwind)).toBeVisible();
    await expect(row(page, st.northwind)).toContainText('Northwind Traders');
    expect(gate.callsTo('GET', '/v1/entities').some(c => c.status === 200 && c.responseText.includes(st.northwind)),
      'the list the browser rendered came from the real API').toBe(true);
    await row(page, st.northwind).getByTestId('entity-open').click();
    const drawer = page.getByRole('dialog');
    await expect(drawer.getByTestId('entity-detail-name')).toHaveText('Northwind Traders');
    await expect(drawer.getByTestId('entity-detail-id')).toHaveText(st.northwind);
    const alias = drawer.getByTestId('entity-alias-row');
    await expect(alias).toHaveCount(1);
    await expect(alias).toContainText('Odoo');
    await expect(alias).toContainText('res.partner');
    await expect(alias).toContainText('1001');
    await expect(alias).toContainText('Created');
    await expect(alias).toContainText(`Connector ${A1.slice(0, 8)}`);
    expect(gate.callsTo('GET', `/v1/entities/${st.northwind}`)[0]?.status).toBe(200);
    await expectNoInternals(page, gate);
  });

  test('G1.3 replaying the SAME validated event → the same canonical; nothing new (at-least-once idempotency)', async () => {
    const before = await backend.counts(ORG_A);
    await backend.publish('partner_northwind', ORG_A, A1, st.northwindEvent);
    const both = await waitFor('the replay output', async () => (backend.outputs(st.northwindEvent).length >= 2 ? backend.outputs(st.northwindEvent) : undefined));
    expect(both.map(m => m.entities[0].canonical_id)).toEqual([st.northwind, st.northwind]);
    expect(both[1].entities[0].resolution_method).toBe('exact');
    expect(both[1].entity_resolution_status).toBe('resolved');
    expect(await backend.counts(ORG_A)).toEqual(before);
  });

  test('G1.4 product.template → a persistent PRODUCT canonical, listed by the real API and browser', async ({ page, gate }) => {
    const out = await backend.resolve('template_bracket', ORG_A, A1);
    const e = out.entities[0];
    expect(e.canonical_id).toMatch(ID);
    expect(e).toMatchObject({ type: 'product', name: 'Steel Bracket 40mm' });
    expect(await backend.alias(ORG_A, A1, 'product.template', '2001')).toMatchObject({ canonical_id: e.canonical_id });
    st.bracket = e.canonical_id;
    const api = await apiCall(adminA, 'GET', '/v1/entities?type=product');
    expect(entitiesOf(api.json).map(i => i.id)).toEqual([st.bracket]);
    await signIn(page, gate, adminA);
    await page.getByTestId('entity-type-filter').selectOption('product');
    await expect(page.getByTestId('entity-row')).toHaveCount(1);
    await expect(row(page, st.bracket)).toContainText('Product');
    expect(gate.forwarded.some(c => c.path === '/v1/entities' && c.search.includes('type=product') && c.status === 200)).toBe(true);
  });

  test('G1.5 ineligible product.product (no carriers) → legacy resolver, no registry write, nothing in the API', async () => {
    expect(fixture('variant_bracket_red').envelope.payload).not.toHaveProperty('_source_entity_type');
    const before = await backend.counts(ORG_A);
    const out = await backend.resolve('variant_bracket_red', ORG_A, A1);
    expect(out.entities[0].canonical_id).toMatch(/^ent_proposed_/);
    expect(out.entities[0].type).toBe('unknown');
    expect(await backend.counts(ORG_A)).toEqual(before);
    expect(await backend.q(`SELECT 1 FROM entity_aliases WHERE source_model = 'product.product'`)).toEqual([]);
    const api = await apiCall(adminA, 'GET', '/v1/entities?q=red');
    expect(entitiesOf(api.json)).toEqual([]);
  });

  test('G1.6 S13-1 cutover rehearsal: the carriers change the ingest idempotency key of the same record', async () => {
    for (const label of ['partner_northwind', 'template_bracket']) {
      const r = fixture(label);
      const pre = r.pre_s13_1_envelope.payload;
      const post = r.envelope.payload;
      const { _source_entity_type: t, _source_entity_name: n, ...stripped } = post;
      expect([t, n].every(v => typeof v === 'string')).toBe(true);
      expect(stripped).toEqual(pre); // the ONLY difference is the two carriers
      const before = generateIdempotencyKey('odoo', A1, r.envelope.event_time, pre);
      const after = generateIdempotencyKey('odoo', A1, r.envelope.event_time, post);
      expect(before).toMatch(/^[0-9a-f]{64}$/);
      expect(after).not.toBe(before);
      test.info().annotations.push({ type: `S13-1 rehearsal ${label}`, description: `pre ${before.slice(0, 16)}… post ${after.slice(0, 16)}…` });
    }
    // An ineligible record is byte-identical before and after S13-1: its key does not move.
    const v = fixture('variant_bracket_red');
    expect(generateIdempotencyKey('odoo', A1, v.envelope.event_time, v.envelope.payload))
      .toBe(generateIdempotencyKey('odoo', A1, v.envelope.event_time, v.pre_s13_1_envelope.payload));
  });
});

// ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════
test.describe('G2 exact identity per connector, safe auto-link', () => {
  test('G2.1 same source system, model and id on two connectors → two distinct exact identities', async () => {
    const a = await backend.resolve('partner_contoso', ORG_A, A1);
    const b = await backend.resolve('partner_fabrikam', ORG_A, A2);
    expect(a.entities[0].canonical_id).toMatch(ID);
    expect(b.entities[0].canonical_id).toMatch(ID);
    expect(b.entities[0].canonical_id).not.toBe(a.entities[0].canonical_id);
    const rows = await backend.q<{ connector_id: string; canonical_id: string }>(
      `SELECT connector_id::text, canonical_id FROM entity_aliases WHERE organization_id = $1 AND source_model = 'res.partner' AND source_id = '1100' ORDER BY connector_id`, [ORG_A]);
    expect(rows).toEqual([{ connector_id: A1, canonical_id: a.entities[0].canonical_id }, { connector_id: A2, canonical_id: b.entities[0].canonical_id }]);
    st.contoso = a.entities[0].canonical_id;
    st.fabrikam = b.entities[0].canonical_id;
  });

  test('G2.2 a second connector\'s "Acme Trading GmbH" auto-links to "Acme Trading": one canonical, two aliases, no proposal — decided by Jaro-Winkler, not pg_trgm', async () => {
    const x = await backend.resolve('partner_acme', ORG_A, A1);
    const before = await backend.counts(ORG_A);
    const y = await backend.resolve('partner_acme_gmbh', ORG_A, A2);
    expect(y.entities[0]).toMatchObject({ canonical_id: x.entities[0].canonical_id, resolution_method: 'fuzzy' });
    expect(y.entities[0].similarity).toBeCloseTo(0.9411764705882353, 12); // the pinned S13-3 vector
    expect(y.entity_resolution_status).toBe('resolved');
    const after = await backend.counts(ORG_A);
    expect(after.canonicals).toBe(before.canonicals);
    expect(after.aliases).toBe(before.aliases + 1);
    expect(after.pending + after.approved + after.rejected + after.superseded).toBe(before.pending + before.approved + before.rejected + before.superseded);
    const second = await backend.alias(ORG_A, A2, 'res.partner', '1201');
    expect(second).toMatchObject({ canonical_id: x.entities[0].canonical_id, link_method: 'auto_linked' });
    expect(second.confidence_score).toBeCloseTo(0.9411764705882353, 6);
    // pg_trgm only retrieves candidates: its own score for this pair is far below the 0.92 auto-link line.
    const [{ trgm }] = await backend.q<{ trgm: number }>(`SELECT similarity('acme trading', 'acme trading gmbh')::float AS trgm`);
    expect(trgm).toBeLessThan(0.92);
    test.info().annotations.push({ type: 'auto-link scorer', description: `Jaro-Winkler ${y.entities[0].similarity} vs pg_trgm ${trgm}` });
    st.acme = x.entities[0].canonical_id;
  });
});

// ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════
test.describe('G3 proposal band, analyst, admin approval, resolver after the merge', () => {
  test('G3.1 proposal-band birth: the event carries the SUBJECT canonical; one pending S → T; siblings for the one-hop proof', async () => {
    const t = await backend.resolve('partner_blue_harbor', ORG_A, A1);
    const s = await backend.resolve('partner_green_harbor', ORG_A, A2);
    st.T = t.entities[0].canonical_id;
    st.S = s.entities[0].canonical_id;
    st.greenEvent = s.event_id;
    expect(st.S).toMatch(ID);
    expect(st.S).not.toBe(st.T);
    expect(s.entity_resolution_status).toBe('unresolved');
    expect(s.entities[0]).toMatchObject({ canonical_id: st.S, resolution_method: 'proposed', name: 'Green Harbor Foods' });
    expect((await backend.alias(ORG_A, A2, 'res.partner', '1301')).canonical_id).toBe(st.S);
    expect((await backend.canonical(st.T)).status).toBe('active');
    const [p] = await backend.proposals(ORG_A, 'source_entity_id = $2', [st.S]);
    expect(p).toMatchObject({ source_entity_id: st.S, target_entity_id: st.T, status: 'pending', origin: 'canonical_birth' });
    expect(p.confidence_score).toBeCloseTo(0.7718643012760661, 6); // pinned vector "blue harbor foods" / "green harbor foods"
    st.P = p.id;
    // The positive cache now holds S for this identity. The cache is best-effort (bounded Redis wait), so wait briefly.
    await waitFor('the cache holds S', async () => ((await backend.cacheOf(ORG_A, A2, 'res.partner', '1301'))?.canonicalId === st.S ? true : undefined), 20_000);

    // U (same connector, 0.989 to S) and V (0.989 to S, 0.979 to U) → two more pending proposals INTO S.
    const u = await backend.resolve('partner_green_harbour', ORG_A, A2);
    const v = await backend.resolve('partner_green_harbor_food', ORG_A, A2);
    st.U = u.entities[0].canonical_id;
    st.V = v.entities[0].canonical_id;
    st.vEvent = v.event_id;
    await waitFor('the cache holds V (the G3.7 precondition)', async () => ((await backend.cacheOf(ORG_A, A2, 'res.partner', '1303'))?.canonicalId === st.V ? true : undefined), 20_000);
    const intoS = await backend.proposals(ORG_A, 'target_entity_id = $2', [st.S]);
    expect(intoS.map(x => [x.source_entity_id, x.status])).toEqual([[st.U, 'pending'], [st.V, 'pending']]);
    st.PU = intoS[0].id;
    st.PV = intoS[1].id;
  });

  test('G3.2 analyst through the real API and browser: reads everything, gets no action, and the API refuses a direct approve', async ({ page, gate }) => {
    await signIn(page, gate, analystA);
    await expect(row(page, st.S)).toBeVisible();
    await row(page, st.S).getByTestId('entity-open').click();
    await expect(page.getByRole('dialog').getByTestId('entity-detail-name')).toHaveText('Green Harbor Foods');
    await page.keyboard.press('Escape');
    await openReview(page);
    await expect(card(page, st.P)).toBeVisible();
    await expect(page.getByTestId('proposal-approve')).toHaveCount(0);
    await expect(page.getByTestId('proposal-reject')).toHaveCount(0);
    await page.getByTestId('proposal-tab-approved').click();
    await expect(page.getByTestId('proposal-list-loading')).toHaveCount(0);
    expect(gate.forwarded.some(c => c.search.includes('status=approved') && c.status === 200)).toBe(true);

    const direct = await apiCall(analystA, 'POST', `/v1/entities/proposals/${st.P}/approve`);
    expect(direct.status).toBe(403);
    expect((await backend.proposals(ORG_A, 'id = $2', [st.P]))[0].status).toBe('pending');
    await expectNoInternals(page, gate);
  });

  test('G3.3 a non-EntityRead role (manager): no entity surface in the browser, 403 from the API', async ({ page, gate }) => {
    await signIn(page, gate, managerA);
    await expect(page.getByTestId('entities-no-access')).toBeVisible();
    await expect(page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Entities' })).toHaveCount(0);
    await sleep(500);
    expect(gate.forwarded.filter(c => c.path.startsWith('/v1/entities'))).toEqual([]);
    expect((await apiCall(managerA, 'GET', '/v1/entities')).status).toBe(403);
    expect((await apiCall(null, 'GET', '/v1/entities')).status).toBe(401);
  });

  test('G3.4 admin approves S → T in the real browser: direction, no optimistic success, the full merge transaction', async ({ page, gate }) => {
    // Another real actor first merges V into S through the API, so S has a merged predecessor (the one-hop proof).
    const pv = await apiCall(adminA, 'POST', `/v1/entities/proposals/${st.PV}/approve`);
    expect(pv.status).toBe(200);
    expect((await backend.canonical(st.V)).merged_into_id).toBe(st.S);

    let release!: () => void;
    gate.holds.push({ method: 'POST', path: /\/approve$/, until: new Promise<void>(r => { release = r; }) });
    await signIn(page, gate, adminA);
    await openReview(page);
    const c = card(page, st.P);
    await expect(c.getByTestId('proposal-source')).toContainText('Green Harbor Foods');
    await expect(c.getByTestId('proposal-source')).toContainText('Source · will be merged');
    await expect(c.getByTestId('proposal-target')).toContainText('Blue Harbor Foods');
    await expect(c.getByTestId('proposal-target')).toContainText('Target · survives');
    await expect(c.getByTestId('proposal-confidence')).toHaveText('Name similarity 0.77 (review band 0.75–0.92)');
    await expect(c.getByTestId('proposal-origin')).toHaveText('Proposed when the entity was first seen');
    await c.getByTestId('proposal-approve').click();
    const dialog = page.getByRole('dialog');
    await expect(dialog.getByRole('heading')).toHaveText('Merge “Green Harbor Foods” into “Blue Harbor Foods”?');
    await expect(dialog.getByTestId('entity-decision-copy')).toContainText('“Blue Harbor Foods” will remain the canonical entity');
    await dialog.getByTestId('entity-decision-confirm').click();
    await dialog.getByTestId('entity-decision-confirm').click({ force: true });
    // Held at the gate: nothing has reached the API, and the UI shows no success.
    await sleep(700);
    await expect(c).toHaveAttribute('data-status', 'pending');
    await expect(page.getByTestId('proposal-notice')).toHaveCount(0);
    expect((await backend.proposals(ORG_A, 'id = $2', [st.P]))[0].status).toBe('pending');
    release();
    await expect(page.getByTestId('proposal-notice')).toContainText('“Green Harbor Foods” was merged into “Blue Harbor Foods”');
    await expect(card(page, st.P)).toHaveCount(0);
    const posts = gate.callsTo('POST', `/v1/entities/proposals/${st.P}/approve`);
    expect(posts.map(p => p.status)).toEqual([200]);
    expect(posts[0].requestBody ?? '').toBe('');

    // PostgreSQL: target survives, source merged, aliases moved with founding identity kept, one hop, sibling closed, audit.
    expect((await backend.proposals(ORG_A, 'id = $2', [st.P]))[0].status).toBe('approved');
    expect(await backend.canonical(st.T)).toMatchObject({ status: 'active', merged_into_id: null });
    expect(await backend.canonical(st.S)).toMatchObject({ status: 'merged', merged_into_id: st.T });
    expect(await backend.canonical(st.V)).toMatchObject({ status: 'merged', merged_into_id: st.T }); // re-pointed one hop
    const aliases = await backend.q<{ source_id: string; canonical_id: string; founding_canonical_id: string }>(
      `SELECT source_id, canonical_id, founding_canonical_id FROM entity_aliases WHERE organization_id = $1 AND source_id IN ('1300','1301','1303') ORDER BY source_id`, [ORG_A]);
    expect(aliases).toEqual([
      { source_id: '1300', canonical_id: st.T, founding_canonical_id: st.T },
      { source_id: '1301', canonical_id: st.T, founding_canonical_id: st.S },
      { source_id: '1303', canonical_id: st.T, founding_canonical_id: st.V },
    ]);
    expect((await backend.proposals(ORG_A, 'id = $2', [st.PU]))[0]).toMatchObject({ status: 'superseded', superseded_reason: 'entity_merged' });
    const audit = await backend.q<{ action: string; actor: string; changes: string }>(
      `SELECT action, actor_user_id::text AS actor, changes::text AS changes FROM audit_log WHERE organization_id = $1 AND resource_id = $2`, [ORG_A, st.P]);
    expect(audit).toHaveLength(1);
    expect(audit[0]).toMatchObject({ action: 'entity.merge_proposal.approved', actor: ADMIN_A });
    expect(JSON.parse(audit[0].changes)).toMatchObject({ survivor_entity_id: st.T, retired_entity_id: st.S });
    for (const name of ['Green Harbor', 'Blue Harbor', '1301', 'v1:']) expect(audit[0].changes.includes(name), `audit carries no ${name}`).toBe(false);
  });

  test('G3.5 after the real response the browser shows terminal history and merged-entity history', async ({ page, gate }) => {
    await signIn(page, gate, adminA);
    await openReview(page);
    await expect(card(page, st.P)).toHaveCount(0);
    await page.getByTestId('proposal-tab-approved').click();
    await expect(card(page, st.P)).toBeVisible();
    await expect(card(page, st.P).getByTestId('proposal-approve')).toHaveCount(0);
    await page.getByTestId('proposal-tab-superseded').click();
    await expect(card(page, st.PU).getByTestId('proposal-history')).toContainText('Closed — one entity was merged elsewhere');
    await page.getByRole('tab', { name: 'Entities' }).click();
    await expect(row(page, st.T)).toBeVisible();
    await expect(row(page, st.S)).toHaveCount(0);
    await page.getByTestId('entity-status-filter').selectOption('merged');
    await expect(row(page, st.S)).toBeVisible();
    await row(page, st.S).getByTestId('entity-open').click();
    const drawer = page.getByRole('dialog');
    await expect(drawer.getByTestId('entity-merged-notice')).toBeVisible();
    await expect(drawer.getByTestId('entity-merged-into')).toHaveText(st.T);
    await expectNoInternals(page, gate);
  });

  test("G3.6 MANDATORY: with NO cache entry, replaying S's original event follows PostgreSQL to the survivor T — never the retired S", async () => {
    const before = await backend.counts(ORG_A);
    await backend.cacheDel(ORG_A, A2, 'res.partner', '1301');
    expect(await backend.cacheOf(ORG_A, A2, 'res.partner', '1301')).toBeNull();
    const n = backend.outputs(st.greenEvent).length;
    await backend.publish('partner_green_harbor', ORG_A, A2, st.greenEvent);
    const out = await waitFor('replay after merge', async () => backend.outputs(st.greenEvent)[n]);
    expect(out.entities[0]).toMatchObject({ canonical_id: st.T, name: 'Blue Harbor Foods', resolution_method: 'exact' });
    expect(JSON.stringify(out)).not.toContain(st.S);
    expect(await backend.counts(ORG_A)).toEqual(before);
    expect(await backend.proposals(ORG_A, `status = 'pending' AND (source_entity_id = $2 OR target_entity_id = $2)`, [st.S])).toEqual([]);
  });

  test("G3.7 MANDATORY: with the retired V still CACHED, replaying V's original event emits the survivor T; the cache converges", async () => {
    expect((await backend.cacheOf(ORG_A, A2, 'res.partner', '1303'))?.canonicalId).toBe(st.V); // stale, untouched by the API
    const before = await backend.counts(ORG_A);
    const n = backend.outputs(st.vEvent).length;
    await backend.publish('partner_green_harbor_food', ORG_A, A2, st.vEvent);
    const out = await waitFor('replay of V after the merges', async () => backend.outputs(st.vEvent)[n]);
    expect(out.entities[0]).toMatchObject({ canonical_id: st.T, name: 'Blue Harbor Foods' });
    expect(JSON.stringify(out)).not.toContain(st.V);
    expect((await backend.cacheOf(ORG_A, A2, 'res.partner', '1303'))?.canonicalId).toBe(st.T);
    expect(await backend.counts(ORG_A)).toEqual(before);
  });
});

// ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════
test.describe('G4 rejection, suppression, re-proposal after changed evidence', () => {
  test('G4.1 births: M (Kestral Paper Mill) proposes into K (Kestrel Paper)', async () => {
    st.K = (await backend.resolve('partner_kestrel', ORG_A, A1)).entities[0].canonical_id;
    st.kestralEvent = '';
    const m = await backend.resolve('partner_kestral', ORG_A, A2);
    st.M = m.entities[0].canonical_id;
    st.kestralEvent = m.event_id;
    const [p] = await backend.proposals(ORG_A, 'source_entity_id = $2', [st.M]);
    expect(p).toMatchObject({ target_entity_id: st.K, status: 'pending', origin: 'canonical_birth' });
    expect(p.confidence_score).toBeCloseTo(0.892949, 5);
    st.PK1 = p.id;
  });

  test('G4.2 admin rejects in the real browser: rejected, both active, aliases and resolver identity unchanged, audited', async ({ page, gate }) => {
    const aliasesBefore = await backend.q(`SELECT id, canonical_id FROM entity_aliases WHERE organization_id = $1 AND source_id IN ('1400','1401') ORDER BY id`, [ORG_A]);
    await signIn(page, gate, adminA);
    await openReview(page);
    await card(page, st.PK1).getByTestId('proposal-reject').click();
    await expect(page.getByRole('dialog').getByRole('heading')).toHaveText('Reject this merge proposal?');
    await page.getByTestId('entity-decision-confirm').click();
    await expect(page.getByTestId('proposal-notice')).toContainText('was rejected. Both entities are unchanged.');
    await expect(card(page, st.PK1)).toHaveCount(0);
    await page.getByTestId('proposal-tab-rejected').click();
    await expect(card(page, st.PK1)).toBeVisible();
    await expect(card(page, st.PK1).getByTestId('proposal-reject')).toHaveCount(0);
    expect(gate.callsTo('POST', `/v1/entities/proposals/${st.PK1}/reject`).map(c => c.status)).toEqual([200]);

    expect((await backend.proposals(ORG_A, 'id = $2', [st.PK1]))[0].status).toBe('rejected');
    expect((await backend.canonical(st.K)).status).toBe('active');
    expect((await backend.canonical(st.M)).status).toBe('active');
    expect(await backend.q(`SELECT id, canonical_id FROM entity_aliases WHERE organization_id = $1 AND source_id IN ('1400','1401') ORDER BY id`, [ORG_A])).toEqual(aliasesBefore);
    const audit = await backend.q<{ action: string; changes: string }>(`SELECT action, changes::text AS changes FROM audit_log WHERE resource_id = $1`, [st.PK1]);
    expect(audit.map(a => a.action)).toEqual(['entity.merge_proposal.rejected']);
    expect(JSON.parse(audit[0].changes)).toMatchObject({ source_entity_id: st.M, target_entity_id: st.K });
    expect(audit[0].changes.includes('Kestr')).toBe(false);

    // Same evidence replayed: the resolver keeps M and proposes nothing new.
    const again = await backend.resolve('partner_kestral', ORG_A, A2);
    expect(again.entities[0]).toMatchObject({ canonical_id: st.M, resolution_method: 'exact' });
    expect(await backend.proposals(ORG_A, 'source_entity_id = $2', [st.M])).toHaveLength(1);
  });

  test('G4.3 materially changed evidence (renamed source record) → exactly one new pending P2, rejected P1 untouched', async ({ page, gate }) => {
    const p1Before = await backend.q(`SELECT to_jsonb(p)::text AS i FROM entity_merge_proposals p WHERE id = $1`, [st.PK1]);
    const out = await backend.resolve('partner_kestral_renamed', ORG_A, A2);
    expect(out.entities[0].canonical_id).toBe(st.M);
    const all = await backend.proposals(ORG_A, 'source_entity_id = $2', [st.M]);
    expect(all.map(p => [p.status, p.origin])).toEqual([['rejected', 'canonical_birth'], ['pending', 'evidence_change']]);
    expect(all[1].target_entity_id).toBe(st.K);
    st.PK2 = all[1].id;
    expect(await backend.q(`SELECT to_jsonb(p)::text AS i FROM entity_merge_proposals p WHERE id = $1`, [st.PK1])).toEqual(p1Before);

    await signIn(page, gate, adminA);
    await openReview(page);
    await expect(card(page, st.PK2).getByTestId('proposal-origin')).toHaveText('Re-proposed after a source-name change');
    await expect(card(page, st.PK2).getByTestId('proposal-approve')).toBeVisible();
    await page.getByTestId('proposal-tab-rejected').click();
    await expect(card(page, st.PK1)).toBeVisible();
  });
});

// ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════
test.describe('G5 a REAL 409: the resolver supersedes the proposal while the browser holds it open', () => {
  test('G5.1 births: L (Orion Fright Lines) proposes into O (Orion Freight)', async () => {
    st.O = (await backend.resolve('partner_orion', ORG_A, A1)).entities[0].canonical_id;
    st.L = (await backend.resolve('partner_orion_lines', ORG_A, A2)).entities[0].canonical_id;
    const [p] = await backend.proposals(ORG_A, 'source_entity_id = $2', [st.L]);
    expect(p).toMatchObject({ target_entity_id: st.O, status: 'pending' });
    st.PX = p.id;
  });

  test('G5.2 stale browser approve → real 409 ENTITY_MERGE_CONFLICT: no success, refreshed, stale action gone, nothing merged', async ({ page, gate }) => {
    await signIn(page, gate, adminA);
    await openReview(page);
    await card(page, st.PX).getByTestId('proposal-approve').click();
    await expect(page.getByRole('dialog').getByRole('heading')).toHaveText('Merge “Orion Fright Lines” into “Orion Freight”?');

    // Another real actor — the resolver, on a renamed source record — supersedes PX while the dialog is open.
    await backend.resolve('partner_orion_lines_renamed', ORG_A, A2);
    const after = await backend.proposals(ORG_A, 'source_entity_id = $2', [st.L]);
    expect(after.map(p => [p.id === st.PX ? 'PX' : 'new', p.status, p.superseded_reason])).toEqual([['PX', 'superseded', 'evidence_changed'], ['new', 'pending', null]]);
    st.PY = after[1].id;

    await page.getByTestId('entity-decision-confirm').click();
    await expect(page.getByTestId('proposal-notice')).toHaveText('This proposal is no longer pending. The list has been refreshed.');
    const posts = gate.callsTo('POST', `/v1/entities/proposals/${st.PX}/approve`);
    expect(posts.map(p => p.status)).toEqual([409]);
    expect(JSON.parse(posts[0].responseText).errors[0].code).toBe('ENTITY_MERGE_CONFLICT');
    await expect(page.getByRole('dialog')).toHaveCount(0);
    await expect(card(page, st.PX)).toHaveCount(0);
    await expect(card(page, st.PY)).toBeVisible(); // the replacement, genuinely pending
    await expect(page.getByTestId('proposal-notice')).not.toContainText('merged into');
    const focused = await page.evaluate(() => document.activeElement?.tagName ?? 'none');
    expect(focused).not.toBe('BODY');
    await sleep(800);
    expect(gate.callsTo('POST', /\/approve$/)).toHaveLength(1); // never retried
    expect((await backend.canonical(st.L)).status).toBe('active');
    expect((await backend.canonical(st.O)).status).toBe('active');
    await page.getByTestId('proposal-tab-superseded').click();
    await expect(card(page, st.PX).getByTestId('proposal-history')).toContainText('Replaced — source details changed');
    await expect(card(page, st.PX).getByTestId('proposal-approve')).toHaveCount(0);
  });
});

// ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════
test.describe('G6 tenant isolation across resolver, API and browser', () => {
  test('G6.1 organization B: its own canonicals for the same source identity, and its own proposal', async () => {
    // A's own Northwind (born in G1, or here when G6 runs alone — an exact hit in a full run, so nothing new).
    st.northwind = (await backend.resolve('partner_northwind', ORG_A, A1)).entities[0].canonical_id;
    const nb = await backend.resolve('partner_northwind', ORG_B, B1);
    expect(nb.entities[0].canonical_id).toMatch(ID);
    expect(nb.entities[0].canonical_id).not.toBe(st.northwind);
    st.NB = nb.entities[0].canonical_id;
    st.J = (await backend.resolve('partner_juniper', ORG_B, B1)).entities[0].canonical_id;
    st.JP = (await backend.resolve('partner_jupiter', ORG_B, B1)).entities[0].canonical_id;
    const [p] = await backend.proposals(ORG_B, 'source_entity_id = $2', [st.JP]);
    expect(p).toMatchObject({ target_entity_id: st.J, status: 'pending' });
    st.PB = p.id;
    const rows = await backend.q<{ organization_id: string }>(`SELECT DISTINCT organization_id::text FROM entity_canonical WHERE id = ANY($1)`, [[st.NB, st.J, st.JP]]);
    expect(rows).toEqual([{ organization_id: ORG_B }]);
  });

  test('G6.2 the real API: each tenant sees only itself; foreign ids are the unknown-id 404; cursor and body carry no tenant', async () => {
    const a = entitiesOf((await apiCall(adminA, 'GET', '/v1/entities?limit=100')).json).map(i => i.id);
    const b = entitiesOf((await apiCall(adminB, 'GET', '/v1/entities?limit=100')).json).map(i => i.id);
    expect(b.sort()).toEqual([st.NB, st.J, st.JP].sort());
    expect(a.some(id => b.includes(id))).toBe(false);
    const bProposals = (await apiCall(adminB, 'GET', '/v1/entities/proposals')).json as { data: { items: Array<{ id: string }> } };
    expect(bProposals.data.items.map(i => i.id)).toEqual([st.PB]);
    const aProposals = (await apiCall(adminA, 'GET', '/v1/entities/proposals')).json as { data: { items: Array<{ id: string }> } };
    expect(aProposals.data.items.map(i => i.id)).not.toContain(st.PB);

    const unknownEntity = await apiCall(adminA, 'GET', '/v1/entities/ent_00000000-0000-4000-8000-00000000dead');
    const foreignEntity = await apiCall(adminA, 'GET', `/v1/entities/${st.NB}`);
    expect([unknownEntity.status, foreignEntity.status]).toEqual([404, 404]);
    expect(foreignEntity.json?.errors).toEqual(unknownEntity.json?.errors);
    const unknownProposal = await apiCall(adminA, 'POST', '/v1/entities/proposals/00000000-0000-4000-8000-00000000dead/approve');
    const foreignProposal = await apiCall(adminA, 'POST', `/v1/entities/proposals/${st.PB}/approve`);
    expect([unknownProposal.status, foreignProposal.status]).toEqual([404, 404]);
    expect(foreignProposal.json?.errors).toEqual(unknownProposal.json?.errors);
    expect((await backend.proposals(ORG_B, 'id = $2', [st.PB]))[0].status).toBe('pending');

    // A cursor minted in B's list, replayed by A, selects only A's rows.
    const page1 = (await apiCall(adminB, 'GET', '/v1/entities?limit=1')).json as { data: { next_cursor: string } };
    const viaCursor = entitiesOf((await apiCall(adminA, 'GET', `/v1/entities?limit=100&cursor=${encodeURIComponent(page1.data.next_cursor)}`)).json).map(i => i.id);
    expect(viaCursor.some(id => b.includes(id))).toBe(false);
    // A body naming another tenant is refused outright (decisions are bodiless).
    const withBody = await apiCall(adminA, 'POST', `/v1/entities/proposals/${st.PB}/reject`, JSON.stringify({ organization_id: ORG_B }));
    expect(withBody.status).toBe(400);
  });

  test('G6.3 the real browser: B\'s admin sees only B; A\'s admin sees no B row, name or proposal', async ({ page, gate }) => {
    await signIn(page, gate, adminB);
    await expect(page.getByTestId('entity-row')).toHaveCount(3);
    for (const id of [st.NB, st.J, st.JP]) await expect(row(page, id)).toBeVisible();
    await openReview(page);
    await expect(page.getByTestId('proposal-card')).toHaveCount(1);
    await expect(card(page, st.PB)).toBeVisible();

    gate.forwarded.length = 0;
    await signIn(page, gate, adminA);
    await expect(row(page, st.northwind)).toBeVisible();
    await expect(page.locator('body')).not.toContainText('Juniper');
    await expect(page.locator('body')).not.toContainText('Jupiter');
    for (const id of [st.NB, st.J, st.JP]) await expect(row(page, id)).toHaveCount(0);
    await openReview(page);
    await expect(card(page, st.PB)).toHaveCount(0);
    expect(gate.forwarded.map(c => c.responseText).join('\n')).not.toContain(st.NB);
    await expectNoInternals(page, gate);
  });
});

// ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════
test.describe('G7 failure and redelivery on the real stack', () => {
  test('G7.1 PostgreSQL down after admission: no legacy fallback, no ent_proposed, no publish, offset held; recovery → one persistent canonical', async () => {
    const id = `s138-${s138().runId}-pgdown`;
    const before = await backend.highWater();
    docker('stop', s138().pgContainer);
    try {
      await backend.publish('partner_quartz', ORG_A, A1, id);
      await waitFor('registry reported unhealthy', async () => ((await backend.resolverReady()).entity_registry_database_healthy === false ? true : undefined), 120_000);
      await sleep(5_000);
      expect(backend.outputs(id)).toEqual([]);
      expect(await backend.committedOffset()).toBeLessThanOrEqual(before);
    } finally {
      docker('start', s138().pgContainer);
    }
    await waitFor('postgres back', async () => ((await backend.q<{ one: number }>('SELECT 1 AS one'))[0].one === 1 ? true : undefined), 120_000);
    const out = await backend.awaitResolved(id, 300_000);
    await sleep(3_000);
    expect(backend.outputs(id)).toHaveLength(1);
    expect(out.entities[0].canonical_id).toMatch(ID);
    expect((await backend.q(`SELECT 1 FROM entity_canonical WHERE organization_id = $1 AND name = 'Quartz Ridge Labs'`, [ORG_A]))).toHaveLength(1);
    expect((await backend.alias(ORG_A, A1, 'res.partner', '1700')).canonical_id).toBe(out.entities[0].canonical_id);
    await waitFor('registry healthy again', async () => ((await backend.resolverReady()).entity_registry_database_healthy === true ? true : undefined));
    // The API shares the outage: each pooled connection that died with the restart fails ONCE (57P01 -> a safe 500,
    // never an empty or 404 answer) and is evicted. It must recover on its own, with no restart.
    const statuses: number[] = [];
    await waitFor('the API recovered after the PostgreSQL restart', async () => {
      const r = await apiCall(adminA, 'GET', '/v1/organizations/me');
      statuses.push(r.status);
      if (r.status !== 200 && r.status !== 500) throw new Error(`unexpected ${r.status}`);
      const streak = statuses.slice(-12);
      return streak.length === 12 && streak.every(x => x === 200) ? true : undefined;
    }, 120_000);
    expect(statuses.every(x => x === 200 || x === 500), 'only safe 500s while stale connections are evicted').toBe(true);
    for (const path of ['/v1/entities', '/v1/entities/proposals']) expect((await apiCall(adminA, 'GET', path)).status).toBe(200);
    test.info().annotations.push({ type: 'API after PostgreSQL restart', description: `500 x${statuses.filter(x => x === 500).length} then 200` });
  });

  test('G7.2 Redis down: the entity decision still commits through PostgreSQL; routing holds publication; after recovery the same canonical', async () => {
    const id = `s138-${s138().runId}-redisdown`;
    docker('stop', s138().redisContainer);
    try {
      await backend.publish('partner_maple', ORG_A, A1, id);
      const alias = await waitFor('alias committed with Redis down', async () => backend.alias(ORG_A, A1, 'res.partner', '1701'));
      await sleep(5_000);
      expect(backend.outputs(id)).toEqual([]);
      docker('start', s138().redisContainer);
      const out = await backend.awaitResolved(id, 300_000);
      expect(out.entities[0].canonical_id).toBe(alias.canonical_id);
    } finally {
      docker('start', s138().redisContainer);
    }
    expect(await backend.q(`SELECT 1 FROM entity_canonical WHERE organization_id = $1 AND name = 'Maple Grove Dairy'`, [ORG_A])).toHaveLength(1);
    await waitFor('redis back', async () => ((await backend.redis.ping().catch(() => '')) === 'PONG' ? true : undefined));
  });

  test('G7.3 resolved publish GENUINELY fails after the DB commit: offset held, redelivery → the same canonical, one alias, one publish', async () => {
    const id = `s138-${s138().runId}-publishfail`;
    await backend.admin.deleteTopics({ topics: ['orqentra.pipeline.resolved'] });
    await waitFor('resolved topic deleted', async () => (!(await backend.admin.listTopics()).includes('orqentra.pipeline.resolved') ? true : undefined));
    const sourceOffset = await backend.highWater();
    await backend.publish('partner_pinecone', ORG_A, A1, id);
    const alias = await waitFor('alias committed before the failed publish', async () => backend.alias(ORG_A, A1, 'res.partner', '1702'));
    // Longer than KafkaJS's own retry budget (~30 s): the publish fails for real and the handler throws.
    await sleep(60_000);
    expect(await backend.committedOffset()).toBeLessThanOrEqual(sourceOffset);
    await backend.admin.createTopics({ waitForLeaders: true, topics: [{ topic: 'orqentra.pipeline.resolved', numPartitions: 1 }] });
    await backend.observe();
    const out = await backend.awaitResolved(id, 300_000);
    await sleep(3_000);
    expect(backend.outputs(id)).toHaveLength(1);
    expect(out.entities[0].canonical_id).toBe(alias.canonical_id);
    expect(await backend.q(`SELECT 1 FROM entity_aliases WHERE organization_id = $1 AND source_id = '1702'`, [ORG_A])).toHaveLength(1);
    expect(await backend.q(`SELECT 1 FROM entity_canonical WHERE organization_id = $1 AND name = 'Pinecone Analytics'`, [ORG_A])).toHaveLength(1);
  });
});

// ═══════════════════════════════════════════════════════════════════════════════════════════════════════════════
test.describe('G8 exact final state (full run only)', () => {
  test('G8.1 the disposable registry holds exactly the designed fixtures', async () => {
    test.skip(!s138().full, 'only a full invocation reaches the designed final state');
    expect(await backend.counts(ORG_A)).toEqual({
      canonicals: 16, active: 14, merged: 2, aliases: 17, pending: 2, approved: 2, rejected: 1, superseded: 2, audits: 3,
    });
    expect(await backend.counts(ORG_B)).toEqual({
      canonicals: 3, active: 3, merged: 0, aliases: 3, pending: 1, approved: 0, rejected: 0, superseded: 0, audits: 0,
    });
    test.info().annotations.push({ type: 'final state', description: JSON.stringify({ A: await backend.counts(ORG_A), B: await backend.counts(ORG_B) }) });
  });
});

export type { Resolved };
