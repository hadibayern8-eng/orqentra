import { ErrorCode } from '@orqentra/shared-types';

/**
 * Thrown when a request reaches a service without a valid organization_id.
 * Every tenant-facing service must call assertOrganizationId() before any
 * database query or Kafka publish.
 */
export class OrganizationIdMissingError extends Error {
  readonly code = ErrorCode.VALIDATION_REQUIRED_FIELD;
  readonly field = 'organization_id';

  constructor() {
    super('organization_id is required and must not be empty');
    this.name = 'OrganizationIdMissingError';
  }
}

/**
 * Thrown when the organization_id in the request does not match the one
 * in the authenticated token — indicates a cross-tenant access attempt.
 */
export class OrganizationIdMismatchError extends Error {
  readonly code = ErrorCode.AUTH_ORG_MISMATCH;

  constructor(requestOrgId: string, tokenOrgId: string) {
    super(
      `organization_id mismatch: request has "${requestOrgId}", token has "${tokenOrgId}"`,
    );
    this.name = 'OrganizationIdMismatchError';
  }
}

/**
 * Asserts that the given value is a non-empty string.
 * Must be called before any DB query or Kafka publish in tenant-scoped code.
 */
export function assertOrganizationId(organizationId: unknown): asserts organizationId is string {
  if (typeof organizationId !== 'string' || organizationId.trim() === '') {
    throw new OrganizationIdMissingError();
  }
}

/**
 * Asserts that the request organization_id matches the token organization_id.
 * Call this in every API handler that accepts an org ID from the URL path or body.
 */
export function assertOrganizationIdMatch(requestOrgId: string, tokenOrgId: string): void {
  if (requestOrgId !== tokenOrgId) {
    throw new OrganizationIdMismatchError(requestOrgId, tokenOrgId);
  }
}

/**
 * Type-safe extraction of organization_id from an object (e.g. Kafka headers or request context).
 * Returns the value if present and non-empty, otherwise throws.
 */
export function extractOrganizationId(source: Record<string, unknown>, key = 'organization_id'): string {
  const value = source[key];
  assertOrganizationId(value);
  return value;
}
