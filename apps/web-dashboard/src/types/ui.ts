export type Severity = 'critical' | 'high' | 'warning' | 'info' | 'resolved' | 'unclassified';

export type ConnectorHealth = 'healthy' | 'degraded' | 'failed' | 'disabled';

export type IncidentStatus = 'open' | 'in_progress' | 'awaiting_rca' | 'resolved' | 'closed';

export type SyncStatus = 'syncing' | 'synced' | 'error' | 'disabled';

export interface KpiCardData {
  label: string;
  value: string | number;
  /** Positive = improvement, negative = regression */
  trend?: number;
  trendLabel?: string;
  onClick?: () => void;
}

export interface BreadcrumbItem {
  label: string;
  path?: string;
}

export interface PageMeta {
  title: string;
  subtitle?: string;
  breadcrumbs?: BreadcrumbItem[];
}
