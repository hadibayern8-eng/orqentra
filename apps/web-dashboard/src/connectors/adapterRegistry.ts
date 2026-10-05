import type { ComponentType } from 'react';

import type { Connector } from '@/types/connector';

/**
 * THE ADAPTER-COMPONENT REGISTRY.
 *
 * The generic connector shell shipped in D5: configuration is schema-driven and every execution
 * route is addressed by connector id. What it could not express was the handful of screens that
 * are genuinely source-specific — Odoo's model discovery, its backfill modes, its sync-run shape.
 * Those stayed hardwired into the connector page as `source_system === 'odoo' && <OdooActionRow/>`,
 * which is the one line that made the "generic" shell not generic.
 *
 * This registry replaces that line. It is a lookup from an adapter's `source_system` to components
 * this repository already contains.
 *
 * IT IS DELIBERATELY NOT A PLUGIN SYSTEM, AND THAT IS A SECURITY PROPERTY
 *
 *   The map below is a compile-time constant in trusted frontend source. A `source_system` value
 *   arriving from the API is used ONLY as a lookup key against it — never as a module path, never
 *   as a component name to construct, never as anything the bundler resolves. A server that
 *   returned `source_system: "../../evil"` selects nothing and gets the generic experience.
 *
 *   That is the whole reason this is a frozen object literal rather than a `register()` call or a
 *   dynamic `import(path)`: there is no code path through which a value the backend controls can
 *   introduce a component. Anything registered here was written, reviewed and shipped as part of
 *   this bundle.
 *
 * PRESENTATION ONLY. Rendering a custom component grants no permission. Every action inside one
 * still calls the same authorized route, and the API refuses on its own authority regardless of
 * what the browser chose to draw. See useConnectorPermissions for what the UI hides, which is
 * cosmetic by design.
 */

/**
 * What every adapter slot receives.
 *
 * The whole connector is passed, not just its id, because an adapter panel legitimately needs the
 * instance's health and source. The EXACT INSTANCE is the point: two Odoo connectors in one tenant
 * are different connectors, and a component that resolved its own target from `source_system`
 * would silently act on whichever one it found first.
 */
export interface AdapterActionRowProps {
  /** The exact connector instance this row belongs to. Never re-resolved by the component. */
  c: Connector;
  /** Ask the page to reload connector state after a mutation. */
  onRefresh: () => void;
  /** Report a newer last-sync timestamp than the connector record carries. */
  onLatestSync: (at: string) => void;
}

/**
 * The slots an adapter may fill.
 *
 * Exactly one today, derived from the composition that actually exists rather than from a guess at
 * what a future connector might want. `actionRow` is the whole adapter-specific region beneath a
 * connector's name: its operational buttons and the drawers and panels they open.
 *
 * Splitting it further now — separate discovery, backfill and history slots — would be abstraction
 * for connectors that do not exist yet, and would force the shell to own the state those pieces
 * currently share. New slots should be added when a second adapter needs one, not before.
 */
export interface ConnectorAdapterComponents {
  actionRow?: ComponentType<AdapterActionRowProps>;
}

/**
 * The registry itself.
 *
 * Entries are added by importing a component here. There is no runtime registration function on
 * purpose: a `register()` call means order of imports decides behaviour, and a missing import
 * becomes a silent loss of UI rather than a compile error.
 *
 * Registration lives in adapterRegistry.tsx, which imports the components. This module stays free
 * of component imports so the CONTRACT can be imported without pulling the Odoo bundle in.
 */
export type ConnectorAdapterRegistry = Readonly<Record<string, ConnectorAdapterComponents>>;

/**
 * Looks up the components for an adapter.
 *
 * Returns an EMPTY object for anything unregistered — never a default, and never Odoo. A silent
 * fallback to the first registered adapter would render one source system's UI over another's
 * data, which is worse than rendering nothing.
 */
export function resolveAdapterComponents(
  registry: ConnectorAdapterRegistry,
  sourceSystem: string | null | undefined,
): ConnectorAdapterComponents {
  if (typeof sourceSystem !== 'string') return EMPTY;

  // Own-property lookup only. A plain object literal inherits from Object.prototype, so a
  // source_system of "constructor" or "toString" would otherwise resolve to a function and be
  // treated as a registered adapter.
  if (!Object.prototype.hasOwnProperty.call(registry, sourceSystem)) return EMPTY;

  return registry[sourceSystem] ?? EMPTY;
}

/**
 * The action row for a connector (AF-4): the adapter's own registered row when one exists, otherwise
 * the supplied GENERIC capability-driven row.
 *
 * The fallback is passed in by the caller rather than registered under some key, so it can never be
 * selected FOR a source system — it is only ever what an unregistered adapter gets. The generic row
 * decides what it offers from the connector's own capabilities response, never from `source_system`.
 *
 * resolveAdapterComponents above is unchanged: it still answers "nothing registered" with EMPTY and
 * never substitutes another adapter's UI.
 */
export function resolveActionRow(
  registry: ConnectorAdapterRegistry,
  sourceSystem: string | null | undefined,
  fallback: ComponentType<AdapterActionRowProps>,
): ComponentType<AdapterActionRowProps> {
  return resolveAdapterComponents(registry, sourceSystem).actionRow ?? fallback;
}

const EMPTY: ConnectorAdapterComponents = Object.freeze({});
