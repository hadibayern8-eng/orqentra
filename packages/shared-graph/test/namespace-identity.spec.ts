import {
  ageGraphNamespace,
  AGE_NAMESPACE_PATTERN,
  GraphClientError,
  trustedOrganizationId,
  type TrustedOrganizationId,
} from '../src';
import { ORG_A, ORG_B } from './support/test-vocabulary';

const failure = (fn: () => unknown): string | undefined => {
  try {
    fn();
  } catch (e) {
    return e instanceof GraphClientError ? e.failure : 'not-a-graph-error';
  }
  return undefined;
};

describe('S12-G1 namespace contract (frozen format)', () => {
  it('NS-FORMAT: orq_g_ + the 32 lower-case hex digits of the organization UUID', () => {
    expect(ageGraphNamespace(trustedOrganizationId('00000000-0000-0000-0000-000000000001'))).toBe(
      'orq_g_00000000000000000000000000000001',
    );
    expect(ageGraphNamespace(trustedOrganizationId(ORG_A))).toBe('orq_g_5a5a5a5a111141118111' + '00000000000a');
    const ns = ageGraphNamespace(trustedOrganizationId(ORG_B));
    expect(ns).toMatch(AGE_NAMESPACE_PATTERN);
    expect(ns).toHaveLength(38);
  });

  it('NS-ORG-IDENTITY: distinct organizations get distinct namespaces that embed their own identity', () => {
    const a = ageGraphNamespace(trustedOrganizationId(ORG_A));
    const b = ageGraphNamespace(trustedOrganizationId(ORG_B));
    expect(a).not.toBe(b);
    expect(a).toContain(ORG_A.split('-').join(''));
    expect(b).toContain(ORG_B.split('-').join(''));
    // one organization, exactly one namespace: case of the input does not matter
    expect(ageGraphNamespace(trustedOrganizationId(ORG_A.toUpperCase()))).toBe(a);
    // injective over a sample: every distinct UUID maps to a distinct namespace
    const seen = new Set<string>();
    for (let i = 0; i < 256; i++) {
      const hex = i.toString(16).padStart(12, '0');
      seen.add(ageGraphNamespace(trustedOrganizationId(`5a5a5a5a-1111-4111-8111-${hex}`)));
    }
    expect(seen.size).toBe(256);
  });

  it('NS-INVALID-ORG: rejects anything that is not a canonical non-nil UUID, before any engine contact', () => {
    const bad: unknown[] = [
      '',
      'org-integration-test-001',
      'Acme Corp',
      '00000000-0000-0000-0000-000000000000',
      `${ORG_A}; DROP SCHEMA orq_g_x CASCADE`,
      `${ORG_A} `,
      ORG_A.split('-').join(''),
      '{5a5a5a5a-1111-4111-8111-00000000000a}',
      '5a5a5a5a-1111-4111-8111-00000000000g',
      "5a5a5a5a-1111-4111-8111-0000000000'a",
      null,
      undefined,
      42,
      { id: ORG_A },
    ];
    for (const value of bad) expect(failure(() => trustedOrganizationId(value))).toBe('invalid_organization');
  });

  it('NS-CAST-BYPASS: a string cast to TrustedOrganizationId without validation cannot select a namespace', () => {
    expect(failure(() => ageGraphNamespace('Acme Corp' as TrustedOrganizationId))).toBe('invalid_organization');
    expect(failure(() => ageGraphNamespace(ORG_A.toUpperCase() as TrustedOrganizationId))).toBe('invalid_organization');
    expect(failure(() => ageGraphNamespace('orq_g_00000000000000000000000000000001' as TrustedOrganizationId))).toBe(
      'invalid_organization',
    );
  });
});
