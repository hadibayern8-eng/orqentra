import { PlaceholderPage } from './_PlaceholderPage';

export function ReportsPage() {
  return (
    <PlaceholderPage
      title="Reports"
      subtitle="Generated incident, executive, and compliance reports"
      breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Reports' }]}
      description="Report library for Incident Reports, Executive Weeklies, SLA Compliance, Audit Exports, and GDPR Deletion Confirmations. Schedule recurring reports or generate on demand."
      columns={[
        { key: 'name',      label: 'Report Name' },
        { key: 'type',      label: 'Type',       width: '140px' },
        { key: 'date',      label: 'Generated',  width: '140px' },
        { key: 'trigger',   label: 'Trigger',    width: '100px' },
        { key: 'size',      label: 'Size',       width: '80px' },
        { key: 'actions',   label: 'Actions',    width: '120px' },
      ]}
    />
  );
}
