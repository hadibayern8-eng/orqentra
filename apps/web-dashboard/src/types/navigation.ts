import type { FluentIcon } from '@fluentui/react-icons';

export type NavItemId =
  | 'overview'
  | 'live-dashboard'
  | 'events'
  | 'incidents'
  | 'correlations'
  | 'forecasts'
  | 'executive-console'
  | 'reports'
  | 'knowledge-base'
  | 'entities'
  | 'connectors'
  | 'alerts'
  | 'users-roles'
  | 'organization-settings'
  | 'security-compliance'
  | 'audit-logs'
  | 'usage-billing'
  | 'developer-portal'
  | 'platform-health';

export interface NavItem {
  id: NavItemId;
  label: string;
  path: string;
  icon: FluentIcon;
  /** If true, item is only shown in admin/settings sections */
  adminOnly?: boolean;
  /**
   * If true, the item is hidden unless the authenticated user holds the PLATFORM role
   * (`platform_role`), which is distinct from any organization role. An organization-level
   * `super_admin` must never reveal platform surfaces.
   *
   * This is UX only. `PlatformAdminPolicy` on orqentra-api is the actual authority and returns
   * 403 regardless of what the navigation chooses to render.
   */
  platformOnly?: boolean;
  /**
   * If true, the item is hidden unless the user's ORGANIZATION role satisfies EntityRead (admin, analyst — see
   * `auth/entityPermissions.ts`). UX only: the API's EntityRead policy answers 403 regardless.
   */
  entityRead?: boolean;
}

export interface NavGroup {
  id: string;
  label: string;
  items: NavItem[];
}
