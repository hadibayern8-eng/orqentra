import type { ConnectorType, ConnectorTypeEventDefinition } from '@/types/connectorType';
import type { RegisterConnectorRequest } from '@/types/connectorRegistration';

/**
 * AF-2 — turns ONE `GET /v1/connector-types` entry plus the user's choices into a `POST /v1/connectors` body.
 *
 * THE CATALOG ENTRY IS THE ONLY SOURCE. Connector type, auth and transport vocabulary, polling default, generic
 * defaults, capability flags and every event definition are copied from it; this module holds no adapter name, event
 * name, version, policy or limit of its own. Anything the entry does not offer cannot enter the request: the user picks
 * among offered values only, and an inconsistent entry is refused rather than repaired.
 *
 * The backend validates the request independently — this is the dashboard's honest translation, not the authority.
 */

/** Why an event type is part of the registration: kept by the server's rule, or an explicit user addition. */
export type EventTypeInclusion = 'required' | 'initial' | 'optional';

export interface EventTypeOption {
  definition: ConnectorTypeEventDefinition;
  inclusion: EventTypeInclusion;
}

export interface RegistrationPlan {
  /** In catalog order: first the initial declaration (always included), then the other declarable types. */
  eventTypes: EventTypeOption[];
  /** Set when the entry cannot be registered safely from this screen. */
  problem: string | null;
}

export interface RegistrationChoices {
  authMethod: string;
  transportMode: string;
  /** Optional declarable event types the user explicitly added. Anything else is ignored. */
  optionalEventTypes: ReadonlySet<string>;
}

export type RegistrationDraft =
  | { ok: true; request: RegisterConnectorRequest }
  | { ok: false; problem: string };

export function planRegistration(type: ConnectorType): RegistrationPlan {
  const required = new Set(type.required_event_types);
  const seen = new Set<string>();
  const eventTypes: EventTypeOption[] = [];

  // The server-supplied initial declaration is the safe minimum: always included, never removable.
  for (const definition of type.initial_event_type_definitions) {
    if (seen.has(definition.event_type)) continue;
    seen.add(definition.event_type);
    eventTypes.push({ definition, inclusion: required.has(definition.event_type) ? 'required' : 'initial' });
  }
  for (const definition of type.declarable_event_types) {
    if (seen.has(definition.event_type)) continue;
    seen.add(definition.event_type);
    eventTypes.push({ definition, inclusion: required.has(definition.event_type) ? 'required' : 'optional' });
  }

  let problem: string | null = null;
  if (type.auth_methods.length === 0) {
    problem = 'This connector type offers no authentication method, so it cannot be registered here.';
  } else if (type.transport_modes.length === 0) {
    problem = 'This connector type offers no transport mode, so it cannot be registered here.';
  } else if (type.required_event_types.some(r => !seen.has(r))) {
    problem = 'This connector type requires an event type it does not describe, so it cannot be registered here.';
  }
  return { eventTypes, problem };
}

export function buildRegistrationRequest(
  type: ConnectorType, plan: RegistrationPlan, choices: RegistrationChoices,
): RegistrationDraft {
  if (plan.problem) return { ok: false, problem: plan.problem };
  if (!type.auth_methods.includes(choices.authMethod)) {
    return { ok: false, problem: 'Choose an authentication method.' };
  }
  if (!type.transport_modes.includes(choices.transportMode)) {
    return { ok: false, problem: 'Choose a transport mode.' };
  }

  // The server requires an interval with the polling transport. Only its own default is used — no client value.
  const interval = type.default_polling_interval_sec;
  const polling = choices.transportMode === 'polling';
  if (polling && (interval == null || interval <= 0)) {
    return { ok: false, problem: 'This connector type provides no polling interval, so it cannot be registered here.' };
  }

  const event_type_definitions = plan.eventTypes
    .filter(o => o.inclusion !== 'optional' || choices.optionalEventTypes.has(o.definition.event_type))
    .map(o => o.definition);
  if (event_type_definitions.length === 0) {
    return { ok: false, problem: 'Select at least one event type.' };
  }

  const defaults = type.registration_defaults;
  // Built field by field — never a spread of the catalog entry, which would carry display and capability data along.
  const request: RegisterConnectorRequest = {
    connector_type: type.connector_type,
    source_system: type.source_system,
    auth_method: choices.authMethod,
    transport_mode: choices.transportMode,
    ...(polling ? { polling_interval_sec: interval as number } : {}),
    event_type_definitions,
    ues_mapping: defaults.ues_mapping,
    retry_policy: defaults.retry_policy,
    rate_limit_policy: defaults.rate_limit_policy,
    version: defaults.version,
    backfill_supported: defaults.backfill_supported,
    incremental_sync_supported: defaults.incremental_sync_supported,
  };
  return { ok: true, request };
}
