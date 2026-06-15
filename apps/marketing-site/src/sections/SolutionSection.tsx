import { colors, radius, shadows, typography } from '@/theme/tokens';
import { SectionHeader } from '@/components/SectionHeader';
import type { CSSProperties } from 'react';

const PILLARS = [
  {
    id: 'detect',
    label: 'Detect',
    color: colors.primaryBlue,
    bg: colors.primaryBlueLight,
    title: 'Surface anomalies the moment they emerge',
    description: 'Orqentra ingests and normalizes events from every connected system in real time. Machine learning baselines identify deviations before they become incidents — across system boundaries, not just within a single tool.',
    points: [
      'Cross-system anomaly detection',
      'Real-time event normalization',
      'Severity classification and routing',
      'Connector health monitoring',
    ],
  },
  {
    id: 'forecast',
    label: 'Forecast',
    color: '#D97706',
    bg: '#FFFBEB',
    title: 'Know what will fail before it does',
    description: 'Pattern recognition across historical incident data, operational telemetry, and external signals generates probability-ranked risk forecasts with 7–30 day outlook. Every forecast includes evidence and recommended mitigation.',
    points: [
      'Probability-ranked risk forecasts',
      '7–30 day operational outlook',
      'Evidence-linked predictions',
      'Recommended mitigation actions',
    ],
  },
  {
    id: 'advise',
    label: 'Advise',
    color: '#0891B2',
    bg: '#ECFEFF',
    title: 'Answer any organizational question in seconds',
    description: 'The Executive AI Console accepts natural language queries and returns evidence-backed answers drawn from live operational data, resolved incident history, and cross-system correlations — with citations, not hallucinations.',
    points: [
      'Natural language query interface',
      'Evidence-cited answers',
      'Cross-domain reasoning',
      'Board-ready export',
    ],
  },
];

export function SolutionSection() {
  const sectionStyle: CSSProperties = {
    backgroundColor: colors.backgroundLight,
    padding: 'clamp(56px, 8vw, 96px) 24px',
  };

  const innerStyle: CSSProperties = {
    maxWidth: '1200px',
    margin: '0 auto',
  };

  const gridStyle: CSSProperties = {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fit, minmax(300px, 1fr))',
    gap: '24px',
    marginTop: '56px',
  };

  return (
    <section style={sectionStyle} id="solution" aria-labelledby="solution-heading">
      <div style={innerStyle}>
        <SectionHeader
          eyebrow="The Orqentra platform"
          title="One intelligence layer. Three capabilities."
          subtitle="Orqentra is the AI operating system that connects every system into a single intelligence layer — giving every person in your organization a clear, evidence-backed view of what's happening, what will happen, and what to do."
          align="center"
        />

        <div style={gridStyle}>
          {PILLARS.map((pillar) => (
            <div
              key={pillar.id}
              style={{
                backgroundColor: colors.surfaceWhite,
                border: `1px solid ${colors.borderGray}`,
                borderRadius: radius.xl,
                padding: '32px',
                boxShadow: shadows.card,
                display: 'flex',
                flexDirection: 'column',
                gap: '16px',
              }}
            >
              <div style={{ display: 'flex', alignItems: 'center', gap: '12px' }}>
                <div
                  style={{
                    width: '40px',
                    height: '40px',
                    borderRadius: radius.md,
                    backgroundColor: pillar.bg,
                    display: 'flex',
                    alignItems: 'center',
                    justifyContent: 'center',
                  }}
                >
                  <span style={{ fontSize: '12px', fontWeight: '800', color: pillar.color, letterSpacing: '-0.01em' }}>
                    {pillar.label[0]}
                  </span>
                </div>
                <span
                  style={{
                    ...typography.label,
                    color: pillar.color,
                    fontSize: '13px',
                  }}
                >
                  {pillar.label}
                </span>
              </div>

              <h3 style={{ ...typography.headingSm, color: colors.textDark, fontSize: '17px' }}>
                {pillar.title}
              </h3>
              <p style={{ ...typography.bodyMd, color: colors.textMuted }}>
                {pillar.description}
              </p>

              <ul style={{ display: 'flex', flexDirection: 'column', gap: '8px', marginTop: '4px' }}>
                {pillar.points.map((point) => (
                  <li key={point} style={{ display: 'flex', alignItems: 'flex-start', gap: '8px' }}>
                    <span
                      style={{
                        width: '16px',
                        height: '16px',
                        borderRadius: '50%',
                        backgroundColor: pillar.bg,
                        color: pillar.color,
                        fontSize: '10px',
                        fontWeight: '700',
                        display: 'flex',
                        alignItems: 'center',
                        justifyContent: 'center',
                        flexShrink: 0,
                        marginTop: '2px',
                      }}
                    >
                      ✓
                    </span>
                    <span style={{ ...typography.bodySm, color: colors.textMuted }}>{point}</span>
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </div>
      </div>
    </section>
  );
}
