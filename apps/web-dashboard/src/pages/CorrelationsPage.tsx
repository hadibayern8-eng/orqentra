import { PlaceholderPage } from './_PlaceholderPage';

export function CorrelationsPage() {
  return (
    <PlaceholderPage
      title="Correlations"
      subtitle="Active root cause analysis results"
      breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Correlations' }]}
      description="AI-generated root cause analysis results. Each correlation shows the causal chain, evidence, and confidence level. Click to expand the full causal chain viewer."
      columns={[
        { key: 'id',          label: 'Correlation ID', width: '130px' },
        { key: 'root_cause',  label: 'Root Cause' },
        { key: 'events',      label: 'Events',         width: '80px' },
        { key: 'confidence',  label: 'Confidence',     width: '100px' },
        { key: 'systems',     label: 'Systems',        width: '160px' },
        { key: 'detected',    label: 'Detected',       width: '130px' },
        { key: 'status',      label: 'Status',         width: '100px' },
      ]}
      rowCount={5}
    />
  );
}
