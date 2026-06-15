import { createHash } from 'crypto';

/**
 * Deterministic SHA-256 idempotency key for a raw event.
 *
 * Formula from UES spec: sha256(source_system:connector_id:event_time:payload_json)
 *
 * orqentra-validate uses this key for Redis SETNX deduplication (TTL 3600s).
 * The key must be stable across retries — identical inputs must produce identical output.
 */
export function generateIdempotencyKey(
  sourceSystem: string,
  connectorId: string,
  eventTime: string,
  payload: unknown,
): string {
  const input = `${sourceSystem}:${connectorId}:${eventTime}:${JSON.stringify(payload)}`;
  return createHash('sha256').update(input, 'utf8').digest('hex');
}
