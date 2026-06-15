import { colors, typography } from '@/theme/tokens';
import { SectionHeader } from '@/components/SectionHeader';
import type { CSSProperties } from 'react';

const PROBLEMS = [
  {
    stat: '4.2 hrs',
    label: 'Average time to diagnose a production incident',
    detail: 'Operations teams manually query 5–8 separate systems to reconstruct what happened — losing critical response time.',
  },
  {
    stat: '$2.3M',
    label: 'Average annual cost of unplanned production downtime',
    detail: 'Compounding across lost throughput, emergency labor, supply chain disruption, and customer penalties.',
  },
  {
    stat: '73%',
    label: 'Of operational failures had visible signals 48 hours earlier',
    detail: 'The signals were there — scattered across SCADA alarms, ERP exceptions, and IT alerts — but no system was connecting them.',
  },
  {
    stat: '6–8',
    label: 'Systems a manager must query to answer one risk question',
    detail: 'No single system knows how an IT incident affects manufacturing output, or how an ERP anomaly signals a procurement failure.',
  },
];

export function ProblemSection() {
  const sectionStyle: CSSProperties = {
    backgroundColor: colors.darkNavy,
    padding: 'clamp(56px, 8vw, 96px) 24px',
  };

  const innerStyle: CSSProperties = {
    maxWidth: '1200px',
    margin: '0 auto',
  };

  const gridStyle: CSSProperties = {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fit, minmax(240px, 1fr))',
    gap: '2px',
    marginTop: '56px',
    backgroundColor: 'rgba(255,255,255,0.06)',
    border: '1px solid rgba(255,255,255,0.06)',
    borderRadius: '12px',
    overflow: 'hidden',
  };

  const cellStyle: CSSProperties = {
    backgroundColor: colors.darkNavyAlt,
    padding: '32px',
    display: 'flex',
    flexDirection: 'column',
    gap: '10px',
  };

  const statStyle: CSSProperties = {
    fontSize: 'clamp(32px, 4vw, 44px)',
    fontWeight: '700',
    color: '#F9FAFB',
    letterSpacing: '-0.03em',
    lineHeight: '1',
  };

  const accentBar: CSSProperties = {
    width: '32px',
    height: '3px',
    backgroundColor: colors.primaryBlue,
    borderRadius: '2px',
    marginBottom: '4px',
  };

  return (
    <section style={sectionStyle} id="problem" aria-labelledby="problem-heading">
      <div style={innerStyle}>
        <SectionHeader
          eyebrow="The cost of siloed visibility"
          title="Complexity you can't see is complexity you can't manage"
          subtitle="Every enterprise runs on dozens of connected systems. When something goes wrong, the signals are there — but they're locked in separate tools, separate teams, and separate workflows."
          align="center"
          onDark
        />

        <div style={gridStyle} role="list">
          {PROBLEMS.map((p) => (
            <div key={p.stat} style={cellStyle} role="listitem">
              <div style={accentBar} aria-hidden="true" />
              <div style={statStyle}>{p.stat}</div>
              <div style={{ ...typography.headingSm, color: '#F9FAFB', fontSize: '15px' }}>{p.label}</div>
              <p style={{ ...typography.bodyMd, color: 'rgba(249,250,251,0.55)', fontSize: '14px' }}>{p.detail}</p>
            </div>
          ))}
        </div>
      </div>
    </section>
  );
}
