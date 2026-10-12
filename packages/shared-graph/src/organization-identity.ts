import { GraphClientError } from './graph-errors';

/**
 * A validated organization id: a canonical UUID, lower-cased, never the nil UUID.
 *
 * The graph port accepts ONLY this type. It is minted from the organization identity the caller already trusts (the
 * validated Kafka `organization_id` header or the authenticated session) — never from a display name, slug, connector
 * name or any other text. Every namespace, tenant context and element stamp is derived from it, so one value decides
 * all three and they cannot disagree.
 */
export type TrustedOrganizationId = string & { readonly __trustedOrganizationId: unique symbol };

const ORGANIZATION_UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/;
const NIL_UUID = '00000000-0000-0000-0000-000000000000';

export function trustedOrganizationId(value: unknown): TrustedOrganizationId {
  if (typeof value !== 'string' || value.length !== 36) throw new GraphClientError('invalid_organization');
  const lowered = value.toLowerCase();
  if (!ORGANIZATION_UUID.test(lowered) || lowered === NIL_UUID) throw new GraphClientError('invalid_organization');
  return lowered as TrustedOrganizationId;
}

/** Re-validates at every adapter entry point: a cast string that never went through trustedOrganizationId() fails. */
export function assertTrustedOrganizationId(value: unknown): TrustedOrganizationId {
  const trusted = trustedOrganizationId(value);
  if (trusted !== value) throw new GraphClientError('invalid_organization');
  return trusted;
}
