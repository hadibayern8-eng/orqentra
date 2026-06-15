import {
  assertOrganizationId,
  assertOrganizationIdMatch,
  extractOrganizationId,
  OrganizationIdMissingError,
  OrganizationIdMismatchError,
} from '../src/org-isolation.js';
import { ErrorCode } from '@orqentra/shared-types';

describe('assertOrganizationId', () => {
  it('does not throw for a valid non-empty string', () => {
    expect(() => assertOrganizationId('org_abc123')).not.toThrow();
  });

  it('throws OrganizationIdMissingError for undefined', () => {
    expect(() => assertOrganizationId(undefined)).toThrow(OrganizationIdMissingError);
  });

  it('throws OrganizationIdMissingError for null', () => {
    expect(() => assertOrganizationId(null)).toThrow(OrganizationIdMissingError);
  });

  it('throws OrganizationIdMissingError for empty string', () => {
    expect(() => assertOrganizationId('')).toThrow(OrganizationIdMissingError);
  });

  it('throws OrganizationIdMissingError for whitespace-only string', () => {
    expect(() => assertOrganizationId('   ')).toThrow(OrganizationIdMissingError);
  });

  it('throws OrganizationIdMissingError for a number', () => {
    expect(() => assertOrganizationId(42)).toThrow(OrganizationIdMissingError);
  });

  it('error has the correct code', () => {
    try {
      assertOrganizationId(undefined);
      fail('should have thrown');
    } catch (e) {
      expect(e).toBeInstanceOf(OrganizationIdMissingError);
      expect((e as OrganizationIdMissingError).code).toBe(ErrorCode.VALIDATION_REQUIRED_FIELD);
      expect((e as OrganizationIdMissingError).field).toBe('organization_id');
    }
  });
});

describe('assertOrganizationIdMatch', () => {
  it('does not throw when IDs match', () => {
    expect(() => assertOrganizationIdMatch('org_abc', 'org_abc')).not.toThrow();
  });

  it('throws OrganizationIdMismatchError when IDs differ', () => {
    expect(() => assertOrganizationIdMatch('org_abc', 'org_xyz')).toThrow(
      OrganizationIdMismatchError,
    );
  });

  it('error has AUTH_ORG_MISMATCH code', () => {
    try {
      assertOrganizationIdMatch('org_abc', 'org_xyz');
      fail('should have thrown');
    } catch (e) {
      expect(e).toBeInstanceOf(OrganizationIdMismatchError);
      expect((e as OrganizationIdMismatchError).code).toBe(ErrorCode.AUTH_ORG_MISMATCH);
    }
  });

  it('error message contains both org IDs', () => {
    try {
      assertOrganizationIdMatch('org_request', 'org_token');
      fail('should have thrown');
    } catch (e) {
      const msg = (e as Error).message;
      expect(msg).toContain('org_request');
      expect(msg).toContain('org_token');
    }
  });
});

describe('extractOrganizationId', () => {
  it('extracts a valid organization_id from an object', () => {
    const source = { organization_id: 'org_123', other: 'value' };
    expect(extractOrganizationId(source)).toBe('org_123');
  });

  it('throws when organization_id is absent', () => {
    expect(() => extractOrganizationId({})).toThrow(OrganizationIdMissingError);
  });

  it('throws when organization_id is empty', () => {
    expect(() => extractOrganizationId({ organization_id: '' })).toThrow(
      OrganizationIdMissingError,
    );
  });

  it('supports a custom key name', () => {
    const source = { org_id: 'org_456' };
    expect(extractOrganizationId(source, 'org_id')).toBe('org_456');
  });
});
