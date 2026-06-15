/**
 * Centralized local-dev organization fallback.
 *
 * This is the ONLY place in the frontend that may fall back to a hard-coded
 * organization id. It exists solely to bootstrap the initial
 * `GET /v1/organizations/me` call during local development, when no auth/JWT is
 * wired up. In production the organization is always resolved from the
 * authenticated session — never from this constant.
 *
 * It must be a valid organization UUID that exists in Postgres (the backend
 * rejects non-UUID values such as a slug). Override it locally with the
 * `VITE_ORQENTRA_ORGANIZATION_ID` env var.
 */
export const LOCAL_DEV_ORG_ID = '00000000-0000-0000-0000-000000000001';

/** Organization id used to bootstrap the OrganizationContext. */
export const BOOTSTRAP_ORG_ID =
  import.meta.env.VITE_ORQENTRA_ORGANIZATION_ID ?? LOCAL_DEV_ORG_ID;
