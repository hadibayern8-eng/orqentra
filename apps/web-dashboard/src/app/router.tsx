import { createBrowserRouter } from 'react-router-dom';
import { AppShell } from '@/layouts/AppShell';
import { OverviewPage } from '@/pages/OverviewPage';
import { LiveDashboardPage } from '@/pages/LiveDashboardPage';
import { EventsPage } from '@/pages/EventsPage';
import { IncidentsPage } from '@/pages/IncidentsPage';
import { CorrelationsPage } from '@/pages/CorrelationsPage';
import { ForecastsPage } from '@/pages/ForecastsPage';
import { ExecutiveConsolePage } from '@/pages/ExecutiveConsolePage';
import { ReportsPage } from '@/pages/ReportsPage';
import { KnowledgeBasePage } from '@/pages/KnowledgeBasePage';
import { EntitiesPage } from '@/pages/EntitiesPage';
import { ConnectorsPage } from '@/pages/ConnectorsPage';
import { AlertsPage } from '@/pages/AlertsPage';
import { UsersRolesPage } from '@/pages/UsersRolesPage';
import { OrganizationSettingsPage } from '@/pages/OrganizationSettingsPage';
import { SecurityCompliancePage } from '@/pages/SecurityCompliancePage';
import { SecurityPage } from '@/pages/SecurityPage';
import { AuditLogsPage } from '@/pages/AuditLogsPage';
import { PlatformHealthPage } from '@/pages/PlatformHealthPage';
import { UsageBillingPage } from '@/pages/UsageBillingPage';
import { DeveloperPortalPage } from '@/pages/DeveloperPortalPage';
import { ROUTES } from './routes';

export const router = createBrowserRouter([
  {
    path: '/',
    element: <AppShell />,
    children: [
      { index: true, element: <OverviewPage /> },
      { path: ROUTES.LIVE_DASHBOARD,        element: <LiveDashboardPage /> },
      { path: ROUTES.EVENTS,                element: <EventsPage /> },
      { path: ROUTES.INCIDENTS,             element: <IncidentsPage /> },
      { path: ROUTES.CORRELATIONS,          element: <CorrelationsPage /> },
      { path: ROUTES.FORECASTS,             element: <ForecastsPage /> },
      { path: ROUTES.EXECUTIVE_CONSOLE,     element: <ExecutiveConsolePage /> },
      { path: ROUTES.REPORTS,               element: <ReportsPage /> },
      { path: ROUTES.KNOWLEDGE_BASE,        element: <KnowledgeBasePage /> },
      { path: ROUTES.ENTITIES,              element: <EntitiesPage /> },
      { path: ROUTES.CONNECTORS,            element: <ConnectorsPage /> },
      { path: ROUTES.ALERTS,                element: <AlertsPage /> },
      { path: ROUTES.USERS_ROLES,           element: <UsersRolesPage /> },
      { path: ROUTES.ORGANIZATION_SETTINGS, element: <OrganizationSettingsPage /> },
      { path: ROUTES.SECURITY_COMPLIANCE,   element: <SecurityCompliancePage /> },
      // The signed-in user's OWN account security, distinct from organization-wide policy above.
      { path: ROUTES.ACCOUNT_SECURITY,      element: <SecurityPage /> },
      { path: ROUTES.AUDIT_LOGS,            element: <AuditLogsPage /> },
      { path: ROUTES.PLATFORM_HEALTH,       element: <PlatformHealthPage /> },
      { path: ROUTES.USAGE_BILLING,         element: <UsageBillingPage /> },
      { path: ROUTES.DEVELOPER_PORTAL,      element: <DeveloperPortalPage /> },
    ],
  },
]);
