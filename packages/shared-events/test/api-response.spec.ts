import {
  successResponse,
  paginatedResponse,
  errorResponse,
  singleErrorResponse,
  buildMeta,
} from '../src/api-response.js';

const REQUEST_ID = 'req_test_123';
const ORG_ID = 'org_test_456';

describe('buildMeta', () => {
  it('includes all required meta fields', () => {
    const meta = buildMeta(REQUEST_ID, ORG_ID);
    expect(meta.request_id).toBe(REQUEST_ID);
    expect(meta.organization_id).toBe(ORG_ID);
    expect(meta.api_version).toBe('1');
    expect(typeof meta.timestamp).toBe('string');
  });

  it('timestamp is a valid ISO 8601 date', () => {
    const meta = buildMeta(REQUEST_ID, ORG_ID);
    expect(new Date(meta.timestamp).toISOString()).toBe(meta.timestamp);
  });

  it('accepts a custom api_version', () => {
    const meta = buildMeta(REQUEST_ID, ORG_ID, '2');
    expect(meta.api_version).toBe('2');
  });
});

describe('successResponse', () => {
  it('wraps data in the standard envelope', () => {
    const data = { id: 'abc', name: 'Test' };
    const response = successResponse(data, REQUEST_ID, ORG_ID);
    expect(response.data).toEqual(data);
    expect(response.errors).toHaveLength(0);
    expect(response.pagination).toBeNull();
    expect(response.meta.organization_id).toBe(ORG_ID);
  });

  it('works with null data', () => {
    const response = successResponse(null, REQUEST_ID, ORG_ID);
    expect(response.data).toBeNull();
  });

  it('works with array data', () => {
    const response = successResponse([1, 2, 3], REQUEST_ID, ORG_ID);
    expect(response.data).toEqual([1, 2, 3]);
  });
});

describe('paginatedResponse', () => {
  it('includes pagination block', () => {
    const items = [{ id: '1' }, { id: '2' }];
    const pagination = { total: 50, limit: 2, cursor: 'abc123', has_more: true };
    const response = paginatedResponse(items, pagination, REQUEST_ID, ORG_ID);
    expect(response.data).toHaveLength(2);
    expect(response.pagination).toEqual(pagination);
    expect(response.errors).toHaveLength(0);
  });

  it('handles empty results', () => {
    const pagination = { total: 0, limit: 20, cursor: null, has_more: false };
    const response = paginatedResponse([], pagination, REQUEST_ID, ORG_ID);
    expect(response.data).toHaveLength(0);
    expect(response.pagination?.total).toBe(0);
    expect(response.pagination?.has_more).toBe(false);
  });
});

describe('errorResponse', () => {
  it('returns null data on error', () => {
    const errors = [{ code: 'AUTH_TOKEN_MISSING', message: 'No token provided' }];
    const response = errorResponse(errors, REQUEST_ID, ORG_ID);
    expect(response.data).toBeNull();
    expect(response.errors).toHaveLength(1);
    expect(response.errors[0]?.code).toBe('AUTH_TOKEN_MISSING');
    expect(response.pagination).toBeNull();
  });

  it('handles multiple errors', () => {
    const errors = [
      { code: 'VALIDATION_REQUIRED_FIELD', message: 'name is required', field: 'name' },
      { code: 'VALIDATION_INVALID_FORMAT', message: 'email is invalid', field: 'email' },
    ];
    const response = errorResponse(errors, REQUEST_ID, ORG_ID);
    expect(response.errors).toHaveLength(2);
    expect(response.errors[1]?.field).toBe('email');
  });
});

describe('singleErrorResponse', () => {
  it('wraps a single error', () => {
    const response = singleErrorResponse('CONNECTOR_NOT_FOUND', 'Connector not found', REQUEST_ID, ORG_ID);
    expect(response.errors).toHaveLength(1);
    expect(response.errors[0]?.code).toBe('CONNECTOR_NOT_FOUND');
    expect(response.errors[0]?.field).toBeUndefined();
  });

  it('includes field when provided', () => {
    const response = singleErrorResponse(
      'VALIDATION_REQUIRED_FIELD',
      'organization_id is required',
      REQUEST_ID,
      ORG_ID,
      'organization_id',
    );
    expect(response.errors[0]?.field).toBe('organization_id');
  });
});
