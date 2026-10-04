import type { ConnectorTypeEventDefinition } from '@/types/connectorType';

/**
 * AF-3 — the ADDITIVE declaration repair after Discovery reports missing event types.
 *
 * Every missing identifier is resolved, by exact identity, to the definition object the server's catalog
 * (`declarable_event_types` of the selected `GET /v1/connector-types` entry) already describes; nothing is constructed
 * from frontend literals. An identifier the catalog does not describe FAILS CLOSED: no repair is offered, nothing is
 * fabricated and nothing is silently dropped.
 *
 * The result is the connector's CURRENT declaration — every entry preserved exactly, in order — followed by the
 * resolved missing definitions that are not already declared. It never removes, replaces or re-orders a declaration and
 * never adds a type Discovery did not report.
 */

export type MissingResolution =
  | { ok: true; definitions: ConnectorTypeEventDefinition[] }
  | { ok: false; unknown: string[] };

export function resolveMissingEventTypes(
  missing: readonly string[], declarable: readonly ConnectorTypeEventDefinition[],
): MissingResolution {
  const unknown: string[] = [];
  const definitions: ConnectorTypeEventDefinition[] = [];
  for (const eventType of missing) {
    const definition = declarable.find(d => d.event_type === eventType);
    if (definition) {
      if (!definitions.includes(definition)) definitions.push(definition);
    } else {
      unknown.push(eventType);
    }
  }
  return unknown.length > 0 ? { ok: false, unknown } : { ok: true, definitions };
}

export interface AdditiveDeclaration {
  definitions: ConnectorTypeEventDefinition[];
  /** The identifiers this repair adds (missing ones not already declared). */
  added: string[];
}

export function mergeAdditiveDeclaration(
  current: readonly ConnectorTypeEventDefinition[], missing: readonly ConnectorTypeEventDefinition[],
): AdditiveDeclaration {
  const declared = new Set(current.map(d => d.event_type));
  const additions = missing.filter(d => !declared.has(d.event_type));
  return { definitions: [...current, ...additions], added: additions.map(d => d.event_type) };
}
