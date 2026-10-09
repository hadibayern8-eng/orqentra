/**
 * Entity-registry permissions for the dashboard UI (Build Order Step 13, S13-7).
 *
 * THIS IS UX, NEVER AUTHORIZATION. `orqentra-api` gates every entity route with EntityRead / EntityManage
 * (S13-6, `docs/05_API_SPEC.md` → "Step 13"), and a caller with a token and curl bypasses every control this file
 * influences. What this does is stop the dashboard offering a surface or an action the server will refuse.
 *
 * MIRRORS THE BACKEND SETS EXACTLY:
 *   EntityRead   = admin, analyst   (list, detail, proposal queue and history)
 *   EntityManage = admin            (approve / reject a pending merge proposal)
 *
 * The same rules as `connectorPermissions.ts`: exact string membership, no rank arithmetic (an executive or manager is
 * NOT granted entity read by sitting "above" analyst — the backend does not do that either), `platform_role` never
 * participates, and anything that is not an exact member of the vocabulary fails closed.
 */

const READ_ROLES: readonly string[] = ['admin', 'analyst'];
const MANAGE_ROLES: readonly string[] = ['admin'];

export interface EntityPermissions {
  canRead: boolean;
  canManage: boolean;
}

const NONE: EntityPermissions = { canRead: false, canManage: false };

/** The whole entity permission model, as a pure function of the organization role only. */
export function entityPermissionsForRole(role: string | null | undefined): EntityPermissions {
  if (typeof role !== 'string' || role.length === 0) return NONE;
  return {
    canRead: READ_ROLES.includes(role),
    canManage: MANAGE_ROLES.includes(role),
  };
}
