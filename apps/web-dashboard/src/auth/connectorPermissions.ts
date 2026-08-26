/**
 * Connector permissions for the dashboard UI.
 *
 * THIS IS UX, NEVER AUTHORIZATION. The API is the boundary: `orqentra-api` gates every connector
 * route with ConnectorRead / ConnectorOperate / ConnectorManage, and a caller with a token and curl
 * bypasses every control this file influences. What this does is stop the dashboard offering an
 * action the server will refuse — so a user is never invited to fail.
 *
 * MIRRORS THE BACKEND SETS EXACTLY. If these drift, the UI starts lying in one direction or the
 * other: offering an action that 403s, or hiding one the user is entitled to. The sets below are the
 * same three the API registers, drawn from the same V028 vocabulary.
 *
 * EXACT STRING MEMBERSHIP, NO RANK ARITHMETIC. The documentation describes an ordering
 * (admin -> executive -> manager -> analyst -> employee), but computing it would silently grant a
 * future role everything beneath it, and the backend deliberately does not do that either. Each
 * capability names its set.
 *
 * `platform_role` NEVER PARTICIPATES. It carries no organization, so treating it as tenant authority
 * would show a platform operator who is merely an `employee` of a tenant controls that the API will
 * then refuse — the exact mismatch this file exists to prevent.
 *
 * Built for reuse: D4's generic configuration UI consumes `canRead` / `canOperate` / `canManage`
 * rather than inventing its own model, and nothing here is Odoo-specific.
 */

/** The organization roles `organization_memberships.role` permits (V028). Nothing else is valid. */
export const ORGANIZATION_ROLES = [
  'admin',
  'executive',
  'manager',
  'analyst',
  'employee',
] as const;

export type OrganizationRole = (typeof ORGANIZATION_ROLES)[number];

/** Inspecting connector state. Unchanged from the pre-D3D surface: every valid role may read. */
const READ_ROLES: readonly string[] = ORGANIZATION_ROLES;

/**
 * Causing external activity with the organization's stored credential — test-connection, discovery,
 * sync. Not a read: it exercises a configured external identity, even though it never reveals the
 * secret.
 */
const OPERATE_ROLES: readonly string[] = ['admin', 'executive', 'manager'];

/** Connector identity, credential material, lifecycle and mass republish. */
const MANAGE_ROLES: readonly string[] = ['admin'];

export interface ConnectorPermissions {
  canRead: boolean;
  canOperate: boolean;
  canManage: boolean;
}

const NONE: ConnectorPermissions = { canRead: false, canOperate: false, canManage: false };

/**
 * The whole permission model, as a pure function of the organization role.
 *
 * Deliberately takes ONLY the role. Passing the whole user would make it possible to reach for
 * `platformRole` here later; not having it means that cannot happen by accident.
 *
 * FAILS CLOSED on anything that is not an exact member of the vocabulary: `null`, `undefined`, `''`,
 * `'ADMIN'`, `'Admin'`, `' admin'`, `'admin '`, `'super_admin'`, or any unknown string. There is no
 * fallback to `employee` — granting the lowest capability on the strength of an ABSENCE is precisely
 * the failure the backend's handler also refuses to make.
 */
export function connectorPermissionsForRole(role: string | null | undefined): ConnectorPermissions {
  if (typeof role !== 'string' || role.length === 0) return NONE;

  return {
    canRead: READ_ROLES.includes(role),
    canOperate: OPERATE_ROLES.includes(role),
    canManage: MANAGE_ROLES.includes(role),
  };
}
