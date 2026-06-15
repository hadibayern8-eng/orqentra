import { PlaceholderPage } from './_PlaceholderPage';

export function KnowledgeBasePage() {
  return (
    <PlaceholderPage
      title="Knowledge Base"
      subtitle="Resolved incident memory and operational patterns"
      breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Knowledge Base' }]}
      description="Searchable archive of resolved incidents, root cause analyses, and operational patterns. The AI uses this memory as context when generating new correlations and forecasts."
      columns={[
        { key: 'title',     label: 'Title' },
        { key: 'category',  label: 'Category',     width: '120px' },
        { key: 'systems',   label: 'Systems',      width: '140px' },
        { key: 'resolved',  label: 'Resolved',     width: '130px' },
        { key: 'ttr',       label: 'TTR',          width: '80px' },
        { key: 'matches',   label: 'Times Matched', width: '110px' },
      ]}
    />
  );
}
