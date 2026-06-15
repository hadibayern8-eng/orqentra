import { PlaceholderPage } from './_PlaceholderPage';

export function AuditLogsPage() {
  return (
    <PlaceholderPage
      title="Audit Logs"
      subtitle="Immutable activity log for all user and system actions"
      breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Audit Logs' }]}
      description="All significant user actions and system events are recorded here. Logs are immutable, tenant-scoped, and exportable for compliance audits. Filter by actor, action, resource, and time range."
      columns={[
        { key: 'timestamp', label: 'Timestamp',     width: '160px' },
        { key: 'actor',     label: 'Actor' },
        { key: 'action',    label: 'Action',         width: '180px' },
        { key: 'resource',  label: 'Resource',       width: '160px' },
        { key: 'result',    label: 'Result',         width: '90px' },
        { key: 'ip',        label: 'IP Address',     width: '130px' },
        { key: 'session',   label: 'Session ID',     width: '120px' },
      ]}
    />
  );
}
