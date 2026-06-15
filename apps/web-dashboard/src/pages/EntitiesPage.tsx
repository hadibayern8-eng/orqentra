import { PlaceholderPage } from './_PlaceholderPage';

export function EntitiesPage() {
  return (
    <PlaceholderPage
      title="Entities"
      subtitle="Canonical entity registry"
      breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Entities' }]}
      description="Canonical entity registry showing all resolved entities, their aliases, source systems, and dependency relationships. Includes merge proposal management for unresolved entities."
      columns={[
        { key: 'name',       label: 'Entity Name' },
        { key: 'type',       label: 'Type',         width: '110px' },
        { key: 'aliases',    label: 'Aliases',      width: '80px' },
        { key: 'sources',    label: 'Source Systems', width: '140px' },
        { key: 'risk',       label: 'Risk Score',   width: '100px' },
        { key: 'last_event', label: 'Last Event',   width: '130px' },
        { key: 'status',     label: 'Status',       width: '100px' },
      ]}
    />
  );
}
