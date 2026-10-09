import {
  HomeRegular,
  FlashRegular,
  ListRegular,
  ErrorCircleRegular,
  ShareRegular,
  DataTrendingRegular,
  ChatSparkleRegular,
  DocumentRegular,
  BookRegular,
  OrganizationRegular,
  PlugConnectedRegular,
  AlertRegular,
  PeopleRegular,
  BuildingRegular,
  ShieldRegular,
  ClipboardTextLtrRegular,
  PulseRegular,
  WalletCreditCardRegular,
  CodeRegular,
} from '@fluentui/react-icons';
import type { NavGroup } from '@/types/navigation';

export const navigationGroups: NavGroup[] = [
  {
    id: 'operations',
    label: 'Operations',
    items: [
      { id: 'overview', label: 'Overview', path: '/', icon: HomeRegular },
      { id: 'live-dashboard', label: 'Live Dashboard', path: '/live-dashboard', icon: FlashRegular },
      { id: 'events', label: 'Events', path: '/events', icon: ListRegular },
      { id: 'incidents', label: 'Incidents', path: '/incidents', icon: ErrorCircleRegular },
    ],
  },
  {
    id: 'intelligence',
    label: 'Intelligence',
    items: [
      { id: 'correlations', label: 'Correlations', path: '/correlations', icon: ShareRegular },
      { id: 'forecasts', label: 'Forecasts', path: '/forecasts', icon: DataTrendingRegular },
      { id: 'executive-console', label: 'Executive Console', path: '/executive-console', icon: ChatSparkleRegular },
    ],
  },
  {
    id: 'reporting',
    label: 'Reporting',
    items: [
      { id: 'reports', label: 'Reports', path: '/reports', icon: DocumentRegular },
      { id: 'knowledge-base', label: 'Knowledge Base', path: '/knowledge-base', icon: BookRegular },
    ],
  },
  {
    id: 'management',
    label: 'Management',
    items: [
      { id: 'entities', label: 'Entities', path: '/entities', icon: OrganizationRegular, entityRead: true },
      { id: 'connectors', label: 'Connectors', path: '/connectors', icon: PlugConnectedRegular },
      { id: 'alerts', label: 'Alerts', path: '/alerts', icon: AlertRegular },
    ],
  },
  {
    id: 'administration',
    label: 'Administration',
    items: [
      { id: 'users-roles', label: 'Users & Roles', path: '/users-roles', icon: PeopleRegular, adminOnly: true },
      { id: 'organization-settings', label: 'Organization Settings', path: '/organization-settings', icon: BuildingRegular, adminOnly: true },
      { id: 'security-compliance', label: 'Security & Compliance', path: '/security-compliance', icon: ShieldRegular, adminOnly: true },
      { id: 'audit-logs', label: 'Audit Logs', path: '/audit-logs', icon: ClipboardTextLtrRegular, adminOnly: true },
      { id: 'usage-billing', label: 'Usage & Billing', path: '/usage-billing', icon: WalletCreditCardRegular, adminOnly: true },
      { id: 'developer-portal', label: 'Developer Portal', path: '/developer-portal', icon: CodeRegular, adminOnly: true },
      // Platform operators only. The API enforces this via the PlatformAdmin policy;
      // hiding the nav item is convenience, never the security boundary.
      // platformOnly, not adminOnly: this surface belongs to platform operators
      // (users.platform_role), never to an organization admin however senior.
      { id: 'platform-health', label: 'Platform Health', path: '/platform-health', icon: PulseRegular, platformOnly: true },
    ],
  },
];
