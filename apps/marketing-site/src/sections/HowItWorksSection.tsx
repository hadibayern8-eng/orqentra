import { colors, radius, typography } from '@/theme/tokens';
import { SectionHeader } from '@/components/SectionHeader';
import type { CSSProperties } from 'react';

const STEPS = [
  {
    number: '01',
    label: 'Connect',
    title: 'Connect every system',
    description: 'Deploy pre-built connectors for ERP, collaboration, IT, and industrial systems. Credentials are vault-managed. Events begin flowing in minutes.',
    accent: colors.primaryBlue,
  },
  {
    number: '02',
    label: 'Normalize',
    title: 'Normalize to a universal schema',
    description: 'Every event — regardless of source format — is normalized into a unified schema with enriched metadata: severity, department, entity references, and timestamps.',
    accent: '#8B5CF6',
  },
  {
    number: '03',
    label: 'Detect',
    title: 'Detect anomalies automatically',
    description: 'Orqentra\'s AI engine monitors baselines across all connected systems simultaneously, surfacing deviations with severity classification and cross-system context.',
    accent: '#EA580C',
  },
  {
    number: '04',
    label: 'Correlate',
    title: 'Correlate root causes',
    description: 'The correlation engine traces causal chains across system boundaries, linking SCADA sensor faults to ERP production failures to IT infrastructure events.',
    accent: '#D97706',
  },
  {
    number: '05',
    label: 'Forecast',
    title: 'Forecast risks ahead of time',
    description: 'Pattern models generate probability-ranked risk forecasts with 7–30 day outlook. Every forecast includes contributing signals and recommended mitigations.',
    accent: '#0891B2',
  },
  {
    number: '06',
    label: 'Advise',
    title: 'Advise leadership with evidence',
    description: 'The Executive AI Console answers any organizational question in natural language, backed by live data and historical intelligence — not summaries and dashboards.',
    accent: '#16A34A',
  },
];

export function HowItWorksSection() {
  const sectionStyle: CSSProperties = {
    backgroundColor: colors.surfaceWhite,
    padding: 'clamp(56px, 8vw, 96px) 24px',
  };

  const innerStyle: CSSProperties = {
    maxWidth: '1200px',
    margin: '0 auto',
  };

  const stepsStyle: CSSProperties = {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fit, minmax(280px, 1fr))',
    gap: '2px',
    marginTop: '56px',
    position: 'relative',
  };

  return (
    <section style={sectionStyle} id="how-it-works" aria-labelledby="how-it-works-heading">
      <div style={innerStyle}>
        <SectionHeader
          eyebrow="How it works"
          title="From raw events to boardroom intelligence"
          subtitle="Six steps that transform operational noise across every system into organizational clarity."
          align="center"
        />

        <div style={stepsStyle}>
          {STEPS.map((step, i) => (
            <div
              key={step.number}
              style={{
                padding: '32px 28px',
                backgroundColor: colors.backgroundLight,
                border: `1px solid ${colors.borderGray}`,
                borderRadius: i === 0 ? `${radius.lg} 0 0 ${radius.lg}` : i === STEPS.length - 1 ? `0 ${radius.lg} ${radius.lg} 0` : '0',
                display: 'flex',
                flexDirection: 'column',
                gap: '14px',
                position: 'relative',
              }}
            >
              <div style={{ display: 'flex', alignItems: 'flex-start', justifyContent: 'space-between' }}>
                <span
                  style={{
                    fontSize: '11px',
                    fontWeight: '700',
                    letterSpacing: '0.08em',
                    color: step.accent,
                    textTransform: 'uppercase',
                    backgroundColor: step.accent + '14',
                    padding: '3px 10px',
                    borderRadius: radius.pill,
                  }}
                >
                  {step.label}
                </span>
                <span
                  style={{
                    fontSize: '32px',
                    fontWeight: '800',
                    color: colors.borderLight,
                    lineHeight: '1',
                    letterSpacing: '-0.04em',
                  }}
                  aria-hidden="true"
                >
                  {step.number}
                </span>
              </div>

              <h3 style={{ ...typography.headingSm, color: colors.textDark }}>{step.title}</h3>
              <p style={{ ...typography.bodyMd, color: colors.textMuted, fontSize: '14px' }}>{step.description}</p>
            </div>
          ))}
        </div>
      </div>
    </section>
  );
}
