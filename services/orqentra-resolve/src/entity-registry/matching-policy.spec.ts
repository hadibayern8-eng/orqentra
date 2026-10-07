import {
  AUTO_LINK_THRESHOLD,
  CANDIDATE_LIMIT,
  classifyMatch,
  MATCHING_POLICY_VERSION,
  PROPOSAL_THRESHOLD,
  rankCandidates,
  ScoredCandidate,
  TRIGRAM_PREFILTER_THRESHOLD,
  uniqueAutoLinkCandidate,
} from './matching-policy';

/**
 * S13-3 / D-S13-4 … D-S13-6 — the frozen thresholds, the deterministic ranking and the ONE classifier.
 */

const id = (n: number) => `ent_5e13e000-0000-4000-8000-${n.toString(16).padStart(12, '0')}`;
const scored = (n: number, score: number): ScoredCandidate => ({ id: id(n), nameKey: `k${n}`, score });

describe('matching policy — frozen constants', () => {
  it('pins version 1, the thresholds, the bound and the trigram pre-filter', () => {
    expect(MATCHING_POLICY_VERSION).toBe(1);
    expect(AUTO_LINK_THRESHOLD).toBe(0.92);
    expect(PROPOSAL_THRESHOLD).toBe(0.75);
    expect(CANDIDATE_LIMIT).toBe(50);
    expect(TRIGRAM_PREFILTER_THRESHOLD).toBe('0.3');
  });
});

describe('classifyMatch — threshold edges (unrounded)', () => {
  it('exactly 0.92 → proposal (strict >)', () => {
    expect(classifyMatch([scored(1, 0.92)], false)).toEqual({ band: 'proposal', candidate: scored(1, 0.92) });
  });

  it('just above 0.92 → auto-link when otherwise safe', () => {
    const above = 0.9200000000000001;
    expect(above).toBeGreaterThan(0.92);
    expect(classifyMatch([scored(1, above)], false)).toEqual({ band: 'auto_link', candidate: scored(1, above) });
  });

  it('exactly 0.75 → proposal (inclusive)', () => {
    expect(classifyMatch([scored(1, 0.75)], false).band).toBe('proposal');
  });

  it('just below 0.75 → new canonical', () => {
    expect(classifyMatch([scored(1, 0.7499999999999999)], false)).toEqual({ band: 'new' });
  });

  it('no candidate → new canonical', () => {
    expect(classifyMatch([], false)).toEqual({ band: 'new' });
  });
});

describe('classifyMatch — auto-link safety', () => {
  it('a unique > 0.92 candidate holding an alias from the SAME connector → proposal, never auto-link', () => {
    expect(classifyMatch([scored(1, 0.99)], true)).toEqual({ band: 'proposal', candidate: scored(1, 0.99) });
  });

  it('a unique > 0.92 candidate with lower-scoring others → auto-link to it', () => {
    const ranked = [scored(2, 0.97), scored(1, 0.9), scored(3, 0.8)];
    expect(classifyMatch(ranked, false)).toEqual({ band: 'auto_link', candidate: scored(2, 0.97) });
  });

  it('two candidates above 0.92 (high-score ambiguity) → proposal against the top-ranked, never an arbitrary link', () => {
    const ranked = [scored(5, 0.99), scored(3, 0.95)];
    expect(uniqueAutoLinkCandidate(ranked)).toBeNull();
    expect(classifyMatch(ranked, false)).toEqual({ band: 'proposal', candidate: scored(5, 0.99) });
  });

  it('an exact tie above 0.92 → proposal against the lowest canonical id, whatever the input order', () => {
    const tie = [scored(9, 1), scored(4, 1), scored(7, 1)];
    for (const order of [tie, [...tie].reverse(), [tie[1], tie[2], tie[0]]]) {
      const ranked = rankCandidates('x', order.map((c) => ({ id: c.id, nameKey: 'x' })));
      expect(classifyMatch(ranked, false)).toEqual({ band: 'proposal', candidate: { id: id(4), nameKey: 'x', score: 1 } });
    }
  });
});

describe('rankCandidates — Jaro-Winkler DESC, canonical id ASC, independent of SQL row order', () => {
  const rows = [
    { id: id(3), nameKey: 'acme traders' },
    { id: id(1), nameKey: 'acme trading gmbh' },
    { id: id(2), nameKey: 'acme traders' },
    { id: id(4), nameKey: 'zeta pumps' },
  ];

  it('ranks by the final Jaro-Winkler score, ties broken by ascending id', () => {
    expect(rankCandidates('acme trading', rows).map((c) => c.id)).toEqual([id(1), id(2), id(3), id(4)]);
  });

  it('every permutation of the same rows ranks identically', () => {
    const expected = rankCandidates('acme trading', rows);
    const permutations = [[3, 2, 1, 0], [1, 3, 0, 2], [2, 0, 3, 1], [0, 2, 1, 3]];
    for (const p of permutations) {
      expect(rankCandidates('acme trading', p.map((i) => rows[i]))).toEqual(expected);
    }
  });

  it('does not trust the retrieval order (a pg_trgm order) — the JW order wins', () => {
    // Retrieval might return the "traders" rows first; the final order is by Jaro-Winkler.
    const ranked = rankCandidates('acme trading', [rows[0], rows[2], rows[1]]);
    expect(ranked[0].id).toBe(id(1));
    expect(ranked[0].score).toBeGreaterThan(ranked[1].score);
  });
});
