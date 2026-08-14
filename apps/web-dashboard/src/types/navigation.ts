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
}

export interface NavGroup {
  id: string;
  label: string;
  items: NavItem[];
}
