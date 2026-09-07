import { OdooActionRow } from '@/components/OdooActionRow';

import type { ConnectorAdapterRegistry } from '@/connectors/adapterRegistry';

/**
 * THE REGISTRATIONS.
 *
 * One frozen object literal, written by hand. Adding an adapter means importing its component here
 * and adding a key — a change that goes through review like any other code, and that the type
 * checker validates against the slot contract.
 *
 * Kept apart from adapterRegistry.ts so the contract can be imported without dragging every
 * adapter's bundle along, and so a test can exercise the lookup rule against a fixture registry
 * instead of the real one.
 *
 * The KEY is the API's `source_system` value. It is compared, never executed, never resolved as a
 * path: an unexpected value from the server selects nothing at all. See resolveAdapterComponents.
 */
export const CONNECTOR_ADAPTERS: ConnectorAdapterRegistry = Object.freeze({
  odoo: Object.freeze({ actionRow: OdooActionRow }),
});
