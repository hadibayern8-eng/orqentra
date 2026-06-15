import { PlaceholderPage } from './_PlaceholderPage';

export function AlertsPage() {
  return (
    <PlaceholderPage
      title="Alerts"
      subtitle="Alert rules and escalation chains"
      breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Alerts' }]}
      description="Configure alert rules, notification channels, and escalation chains. Manage delivery logs and silence windows."
      columns={[
        { key: 'name',       label: 'Rule Name' },
        { key: 'condition',  label: 'Condition',    width: '160px' },
        { key: 'severity',   label: 'Severity',     width: '100px' },
        { key: 'channel',    label: 'Channel',      width: '120px' },
        { key: 'status',     label: 'Status',       width: '90px' },
        { key: 'last_fired', label: 'Last Fired',   width: '130px' },
      ]}
    />
  );
}
