import { readFileSync } from 'fs';
import { resolve } from 'path';
import { CANONICAL_ID_PATTERN, newCanonicalId } from './canonical-id';

/** S13-3 / D-S13-3 — `ent_<lowercase uuidv4>`, exactly what V044's id CHECK accepts. */

const V044 = resolve(__dirname, '../../../../migrations/postgresql/V044__entity_registry_authority.sql');

describe('newCanonicalId', () => {
  it('generates ent_<lowercase uuidv4>, never ent_proposed_', () => {
    for (let i = 0; i < 1000; i++) {
      const id = newCanonicalId();
      expect(id).toMatch(CANONICAL_ID_PATTERN);
      expect(id.startsWith('ent_proposed_')).toBe(false);
    }
  });

  it('satisfies the frozen V044 entity_canonical_id_format_check', () => {
    const check = /id ~ '(\^ent_[^']+\$)'/.exec(readFileSync(V044, 'utf8'))?.[1];
    expect(check).toBe('^ent_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$');
    const v044 = new RegExp(check as string);
    for (let i = 0; i < 1000; i++) expect(newCanonicalId()).toMatch(v044);
  });

  it('never repeats', () => {
    const ids = new Set(Array.from({ length: 10000 }, () => newCanonicalId()));
    expect(ids.size).toBe(10000);
  });
});
