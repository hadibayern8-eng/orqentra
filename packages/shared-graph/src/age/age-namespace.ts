import { GraphClientError } from '../graph-errors';
import { assertTrustedOrganizationId, type TrustedOrganizationId } from '../organization-identity';

/**
 * S12-G1 FROZEN AGE NAMESPACE FORMAT (D-G2 Option A: one graph namespace per organization).
 *
 *   orq_g_<the organization UUID's 32 lower-case hex digits, hyphens removed>
 *
 *   e.g. 00000000-0000-0000-0000-000000000001  ->  orq_g_00000000000000000000000000000001
 *
 * 38 characters (PostgreSQL / AGE name limit: 63); alphabet [a-z0-9_]; starts with a letter. Injective: hyphen removal
 * is reversible for a canonical UUID, so two organizations can never share a namespace and one organization has exactly
 * one. Derived ONLY from a TrustedOrganizationId — no display name, slug, connector name or caller text can reach it.
 * An AGE graph is its own PostgreSQL schema of the same name; this one function names both.
 */
export const AGE_NAMESPACE_PREFIX = 'orq_g_';
export const AGE_NAMESPACE_PATTERN = /^orq_g_[0-9a-f]{32}$/;

export function ageGraphNamespace(organizationId: TrustedOrganizationId): string {
  const trusted = assertTrustedOrganizationId(organizationId);
  const namespace = AGE_NAMESPACE_PREFIX + trusted.split('-').join('');
  if (!AGE_NAMESPACE_PATTERN.test(namespace)) throw new GraphClientError('invalid_organization');
  return namespace;
}
