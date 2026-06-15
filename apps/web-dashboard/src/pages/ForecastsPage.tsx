import { PlaceholderPage } from './_PlaceholderPage';

export function ForecastsPage() {
  return (
    <PlaceholderPage
      title="Forecasts"
      subtitle="Evidence-backed forward-looking risk predictions"
      breadcrumbs={[{ label: 'Overview', path: '/' }, { label: 'Forecasts' }]}
      description="Active forecasts sorted by probability. Each forecast includes evidence chain, historical match count, recommended actions, and confidence level."
      columns={[
        { key: 'id',          label: 'Forecast ID',  width: '120px' },
        { key: 'risk',        label: 'Risk' },
        { key: 'probability', label: 'Probability',  width: '100px' },
        { key: 'confidence',  label: 'Confidence',   width: '100px' },
        { key: 'timeframe',   label: 'Timeframe',    width: '110px' },
        { key: 'evidence',    label: 'Evidence',     width: '90px' },
        { key: 'model',       label: 'Model',        width: '130px' },
        { key: 'updated',     label: 'Updated',      width: '120px' },
      ]}
      rowCount={5}
    />
  );
}
