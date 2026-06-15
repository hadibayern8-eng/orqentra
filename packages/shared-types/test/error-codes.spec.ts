import { ErrorCode } from '../src/error-codes.js';

describe('ErrorCode', () => {
  it('exports all expected auth error codes', () => {
    expect(ErrorCode.AUTH_TOKEN_MISSING).toBe('AUTH_TOKEN_MISSING');
    expect(ErrorCode.AUTH_TOKEN_INVALID).toBe('AUTH_TOKEN_INVALID');
    expect(ErrorCode.AUTH_TOKEN_EXPIRED).toBe('AUTH_TOKEN_EXPIRED');
    expect(ErrorCode.AUTH_REFRESH_INVALID).toBe('AUTH_REFRESH_INVALID');
    expect(ErrorCode.AUTH_MFA_REQUIRED).toBe('AUTH_MFA_REQUIRED');
    expect(ErrorCode.AUTH_INSUFFICIENT_ROLE).toBe('AUTH_INSUFFICIENT_ROLE');
    expect(ErrorCode.AUTH_ORG_MISMATCH).toBe('AUTH_ORG_MISMATCH');
  });

  it('exports all expected quota error codes', () => {
    expect(ErrorCode.QUOTA_EVENT_LIMIT_EXCEEDED).toBe('QUOTA_EVENT_LIMIT_EXCEEDED');
    expect(ErrorCode.QUOTA_API_RATE_LIMIT).toBe('QUOTA_API_RATE_LIMIT');
    expect(ErrorCode.QUOTA_CONNECTOR_LIMIT).toBe('QUOTA_CONNECTOR_LIMIT');
    expect(ErrorCode.QUOTA_USER_LIMIT).toBe('QUOTA_USER_LIMIT');
    expect(ErrorCode.ORG_NOT_FOUND).toBe('ORG_NOT_FOUND');
    expect(ErrorCode.ORG_SUSPENDED).toBe('ORG_SUSPENDED');
  });

  it('exports all expected connector error codes', () => {
    expect(ErrorCode.CONNECTOR_NOT_FOUND).toBe('CONNECTOR_NOT_FOUND');
    expect(ErrorCode.CONNECTOR_DISABLED).toBe('CONNECTOR_DISABLED');
    expect(ErrorCode.CONNECTOR_UNKNOWN_EVENT_TYPE).toBe('CONNECTOR_UNKNOWN_EVENT_TYPE');
    expect(ErrorCode.CONNECTOR_CREDENTIAL_INVALID).toBe('CONNECTOR_CREDENTIAL_INVALID');
    expect(ErrorCode.CONNECTOR_TEST_FAILED).toBe('CONNECTOR_TEST_FAILED');
    expect(ErrorCode.INGEST_SCHEMA_INVALID).toBe('INGEST_SCHEMA_INVALID');
    expect(ErrorCode.INGEST_DUPLICATE).toBe('INGEST_DUPLICATE');
  });

  it('exports all expected validation error codes', () => {
    expect(ErrorCode.VALIDATION_REQUIRED_FIELD).toBe('VALIDATION_REQUIRED_FIELD');
    expect(ErrorCode.VALIDATION_INVALID_FORMAT).toBe('VALIDATION_INVALID_FORMAT');
    expect(ErrorCode.VALIDATION_OUT_OF_RANGE).toBe('VALIDATION_OUT_OF_RANGE');
    expect(ErrorCode.VALIDATION_INVALID_ENUM).toBe('VALIDATION_INVALID_ENUM');
  });

  it('exports system error codes', () => {
    expect(ErrorCode.INTERNAL_ERROR).toBe('INTERNAL_ERROR');
    expect(ErrorCode.SERVICE_UNAVAILABLE).toBe('SERVICE_UNAVAILABLE');
    expect(ErrorCode.IDEMPOTENCY_KEY_CONFLICT).toBe('IDEMPOTENCY_KEY_CONFLICT');
  });

  it('code values are identical to their key names (no rename drift)', () => {
    for (const [key, value] of Object.entries(ErrorCode)) {
      expect(value).toBe(key);
    }
  });
});
