import { PlaceholderPage } from './_PlaceholderPage';

export function IncidentsPage() {
  return (
    <PlaceholderPage
      title="Incidents"
      subtitle="Open, assigned, and escalated incidents"
      breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Incidents' }]}
      description="Incident tracking from detection to resolution. Includes SLA risk indicators, root cause status, and business impact assessment."
      columns={[
        { key: 'id',          label: 'ID',          width: '90px' },
        { key: 'title',       label: 'Title' },
        { key: 'severity',    label: 'Severity',    width: '100px' },
        { key: 'status',      label: 'Status',      width: '110px' },
        { key: 'assigned',    label: 'Assigned To', width: '140px' },
        { key: 'opened',      label: 'Opened',      width: '130px' },
        { key: 'sla',         label: 'SLA Risk',    width: '90px' },
        { key: 'rca',         label: 'RCA',         width: '90px' },
      ]}
      rowCount={7}
    />
  );
}
