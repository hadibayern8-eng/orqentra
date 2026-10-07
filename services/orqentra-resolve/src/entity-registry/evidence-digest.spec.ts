import {
  EVIDENCE_DIGEST_PATTERN,
  lengthPrefixed,
  PROPOSAL_EVIDENCE_DOMAIN,
  proposalEvidenceFingerprint,
  SUBJECT_EVIDENCE_DOMAIN,
  subjectEvidenceDigest,
  SubjectEvidence,
} from './evidence-digest';

/**
 * S13-3 / D-S13-16.3 / 16.4 — the frozen evidence digests. The pinned hex values below were computed from a
 * hand-built length-prefixed byte string, independently of this module; they are permanent vectors.
 */

const ORG = '5e130000-0000-4000-8000-0000000000a1';
const ORG_B = '5e130000-0000-4000-8000-0000000000b2';
const CONNECTOR = '5e13c000-0000-4000-8000-0000000000a1';
const E1 = 'ent_5e13e000-0000-4000-8000-0000000000a1';
const E2 = 'ent_5e13e000-0000-4000-8000-0000000000a2';
const E3 = 'ent_5e13e000-0000-4000-8000-0000000000a3';
const cp = (...points: number[]) => String.fromCodePoint(...points);

const subject: SubjectEvidence = {
  organizationId: ORG,
  connectorId: CONNECTOR,
  sourceModel: 'res.partner',
  sourceId: '7',
  registryEntityType: 'party',
  nameKey: 'acme trading',
};

describe('lengthPrefixed — the canonical serialization', () => {
  it('is <decimal UTF-8 byte length>:<bytes>; per field, in order', () => {
    expect(lengthPrefixed(['ab', '', cp(0xfc)]).toString('utf8')).toBe('2:ab;0:;2:' + cp(0xfc) + ';');
  });

  it('has no delimiter ambiguity: field boundaries are part of the bytes', () => {
    expect(lengthPrefixed(['a;b', 'c']).equals(lengthPrefixed(['a', 'b;c']))).toBe(false);
    expect(lengthPrefixed(['ab', 'c']).equals(lengthPrefixed(['a', 'bc']))).toBe(false);
  });
});

describe('subjectEvidenceDigest — D-S13-16.4', () => {
  it('matches the pinned vector exactly', () => {
    expect(subjectEvidenceDigest(subject)).toBe(
      'v1:6d2b179d5f52c29535b3fc41c21b4070fb49ccbda0ee83ae6994b152cce777a1',
    );
    expect(
      subjectEvidenceDigest({
        ...subject,
        sourceModel: 'product.template',
        sourceId: '42',
        registryEntityType: 'product',
        nameKey: 'm' + cp(0xfc) + 'ller ' + cp(0xdf),
      }),
    ).toBe('v1:a9b25827edddff83a72134cdb77e1d54103136c1d0931a58d8e01ff9a6cf1acc');
  });

  it('uses the subject domain tag, then the policy version', () => {
    expect(SUBJECT_EVIDENCE_DOMAIN).toBe('orqentra.entity-subject-evidence');
    expect(subjectEvidenceDigest(subject, 2)).toMatch(/^v2:/);
    expect(subjectEvidenceDigest(subject, 2)).not.toBe(subjectEvidenceDigest(subject).replace(/^v1:/, 'v2:'));
  });

  it('is V044-storable', () => {
    expect(subjectEvidenceDigest(subject)).toMatch(EVIDENCE_DIGEST_PATTERN);
  });

  it.each([
    ['organization', { organizationId: ORG_B }],
    ['connector', { connectorId: '5e13c000-0000-4000-8000-0000000000a2' }],
    ['source model', { sourceModel: 'product.template' }],
    ['source id', { sourceId: '8' }],
    ['registry entity type', { registryEntityType: 'person' as const }],
    ['normalized name', { nameKey: 'acme traders' }],
  ])('changes with the %s', (_label, change) => {
    expect(subjectEvidenceDigest({ ...subject, ...change })).not.toBe(subjectEvidenceDigest(subject));
  });

  it('ignores everything that is not evidence: event id, offsets, timestamps, source_raw, source_system, payload', () => {
    const noisy = {
      ...subject,
      eventId: 'evt-9',
      offset: '42',
      eventTime: '2026-10-07T00:00:00Z',
      sourceRaw: 'Customer: Acme',
      sourceSystem: 'odoo',
      payload: { x: 1 },
    } as SubjectEvidence;
    expect(subjectEvidenceDigest(noisy)).toBe(subjectEvidenceDigest(subject));
  });
});

describe('proposalEvidenceFingerprint — D-S13-16.3', () => {
  const a = { canonicalId: E1, nameKey: 'acme trading' };
  const b = { canonicalId: E2, nameKey: 'acme traders' };

  it('matches the pinned vector exactly', () => {
    expect(PROPOSAL_EVIDENCE_DOMAIN).toBe('orqentra.entity-merge-evidence');
    expect(proposalEvidenceFingerprint(ORG, 'party', a, b)).toBe(
      'v1:7c316a6b027faf4cf17ba14f3ac8e57123e8fab3848466c443693e854257fa31',
    );
  });

  it('is unordered: A→B and B→A under the same evidence are the same fingerprint', () => {
    expect(proposalEvidenceFingerprint(ORG, 'party', b, a)).toBe(proposalEvidenceFingerprint(ORG, 'party', a, b));
  });

  it('binds each name to its id POSITION: swapping the names is different evidence', () => {
    const swapped = proposalEvidenceFingerprint(ORG, 'party', { ...a, nameKey: b.nameKey }, { ...b, nameKey: a.nameKey });
    expect(swapped).not.toBe(proposalEvidenceFingerprint(ORG, 'party', a, b));
  });

  it('is tenant-, type-, pair-, name- and policy-bound', () => {
    const base = proposalEvidenceFingerprint(ORG, 'party', a, b);
    expect(proposalEvidenceFingerprint(ORG_B, 'party', a, b)).not.toBe(base);
    expect(proposalEvidenceFingerprint(ORG, 'product', a, b)).not.toBe(base);
    expect(proposalEvidenceFingerprint(ORG, 'party', a, { ...b, canonicalId: E3 })).not.toBe(base);
    expect(proposalEvidenceFingerprint(ORG, 'party', a, { ...b, nameKey: 'acme trader' })).not.toBe(base);
    expect(proposalEvidenceFingerprint(ORG, 'party', a, b, 2)).toMatch(/^v2:/);
  });

  it('excludes the score and any source identity: neither is a parameter', () => {
    expect(proposalEvidenceFingerprint.length).toBeLessThanOrEqual(5);
    const withNoise = { ...a, score: 0.9, sourceId: '7', connectorId: CONNECTOR } as typeof a;
    expect(proposalEvidenceFingerprint(ORG, 'party', withNoise, b)).toBe(proposalEvidenceFingerprint(ORG, 'party', a, b));
  });

  it('never differs from the subject digest domain (no cross-domain collision)', () => {
    expect(proposalEvidenceFingerprint(ORG, 'party', a, b)).not.toBe(subjectEvidenceDigest(subject));
  });

  it('refuses a self pair', () => {
    expect(() => proposalEvidenceFingerprint(ORG, 'party', a, a)).toThrow();
  });
});
