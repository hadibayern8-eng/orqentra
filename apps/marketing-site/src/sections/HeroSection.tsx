import { colors, typography } from '@/theme/tokens';
import { CTAButton } from '@/components/CTAButton';
import type { CSSProperties } from 'react';

export function HeroSection() {
  const sectionStyle: CSSProperties = {
    background: colors.gradientHero,
    padding: 'clamp(72px, 10vw, 120px) 24px',
    position: 'relative',
    overflow: 'hidden',
  };

  const gridBgStyle: CSSProperties = {
    position: 'absolute',
    inset: 0,
    backgroundImage: `
      linear-gradient(rgba(52,120,246,0.04) 1px, transparent 1px),
      linear-gradient(90deg, rgba(52,120,246,0.04) 1px, transparent 1px)
    `,
    backgroundSize: '48px 48px',
    pointerEvents: 'none',
  };

  const innerStyle: CSSProperties = {
    maxWidth: '1200px',
    margin: '0 auto',
    position: 'relative',
    zIndex: 1,
    display: 'grid',
    gridTemplateColumns: '1fr',
    gap: '48px',
    alignItems: 'center',
  };

  const contentStyle: CSSProperties = {
    maxWidth: '720px',
    margin: '0 auto',
    textAlign: 'center',
  };

  const eyebrowStyle: CSSProperties = {
    display: 'inline-flex',
    alignItems: 'center',
    gap: '8px',
    fontSize: '12px',
    fontWeight: '600',
    letterSpacing: '0.08em',
    textTransform: 'uppercase',
    color: colors.cyan,
    backgroundColor: 'rgba(0,194,255,0.1)',
    border: '1px solid rgba(0,194,255,0.2)',
    borderRadius: '9999px',
    padding: '5px 14px',
    marginBottom: '24px',
  };

  const headlineStyle: CSSProperties = {
    ...typography.headingXl,
    color: '#F9FAFB',
    marginBottom: '20px',
    letterSpacing: '-0.02em',
  };

  const subheadlineStyle: CSSProperties = {
    ...typography.bodyLg,
    color: 'rgba(249,250,251,0.72)',
    marginBottom: '36px',
    maxWidth: '600px',
    margin: '0 auto 36px',
  };

  const ctaRowStyle: CSSProperties = {
    display: 'flex',
    flexWrap: 'wrap' as const,
    gap: '12px',
    justifyContent: 'center',
  };

  const diagramStyle: CSSProperties = {
    maxWidth: '800px',
    margin: '0 auto',
    padding: '32px',
    backgroundColor: 'rgba(255,255,255,0.04)',
    border: '1px solid rgba(255,255,255,0.08)',
    borderRadius: '12px',
    backdropFilter: 'blur(4px)',
  };

  const systemNodes = [
    { label: 'SAP ERP', color: colors.primaryBlue },
    { label: 'MS Teams', color: '#8B5CF6' },
    { label: 'SCADA', color: '#D97706' },
    { label: 'ServiceNow', color: '#0891B2' },
    { label: 'Datadog', color: '#EA580C' },
    { label: 'Oracle ERP', color: colors.primaryBlue },
  ];

  return (
    <section style={sectionStyle} aria-labelledby="hero-headline" id="hero">
      <div style={gridBgStyle} aria-hidden="true" />
      <div style={innerStyle}>
        <div style={contentStyle}>
          <div style={eyebrowStyle}>
            <span>●</span>
            Enterprise AI Platform
          </div>
          <h1 id="hero-headline" style={headlineStyle}>
            The AI operating system<br />for organizational intelligence
          </h1>
          <p style={subheadlineStyle}>
            Connect ERP, collaboration, IT infrastructure, industrial systems, and operational data into one intelligence layer. Detect, diagnose, forecast, and advise — automatically.
          </p>
          <div style={ctaRowStyle}>
            <CTAButton variant="primary" size="lg" href="#demo">
              Book a Demo
            </CTAButton>
            <CTAButton variant="outline-dark" size="lg" href="#solution">
              Explore Platform
            </CTAButton>
          </div>
        </div>

        {/* Connected systems diagram */}
        <div style={diagramStyle} aria-hidden="true">
          <div style={{ textAlign: 'center', marginBottom: '24px' }}>
            <div style={{ fontSize: '12px', fontWeight: '600', letterSpacing: '0.06em', textTransform: 'uppercase', color: 'rgba(255,255,255,0.4)', marginBottom: '16px' }}>
              Connected sources
            </div>
            <div style={{ display: 'flex', flexWrap: 'wrap', justifyContent: 'center', gap: '10px', marginBottom: '20px' }}>
              {systemNodes.map((node) => (
                <div
                  key={node.label}
                  style={{
                    backgroundColor: 'rgba(255,255,255,0.05)',
                    border: `1px solid ${node.color}40`,
                    borderRadius: '8px',
                    padding: '8px 16px',
                    fontSize: '13px',
                    fontWeight: '500',
                    color: 'rgba(255,255,255,0.8)',
                  }}
                >
                  {node.label}
                </div>
              ))}
            </div>
            <div style={{ display: 'flex', justifyContent: 'center', alignItems: 'center', gap: '0', marginBottom: '20px' }}>
              <div style={{ width: '40%', height: '1px', background: 'linear-gradient(90deg, transparent, rgba(52,120,246,0.5))' }} />
              <div style={{
                width: '48px', height: '48px', borderRadius: '50%',
                background: `linear-gradient(135deg, ${colors.primaryBlue}, ${colors.cyan})`,
                display: 'flex', alignItems: 'center', justifyContent: 'center',
                boxShadow: `0 0 24px ${colors.primaryBlue}60`,
              }}>
                <svg width="22" height="22" viewBox="0 0 18 18" fill="none">
                  <circle cx="9" cy="9" r="3" fill="white" />
                  <circle cx="9" cy="3" r="1.5" fill="white" opacity="0.7" />
                  <circle cx="15" cy="9" r="1.5" fill="white" opacity="0.7" />
                  <circle cx="3" cy="9" r="1.5" fill="white" opacity="0.7" />
                  <circle cx="9" cy="15" r="1.5" fill="white" opacity="0.7" />
                </svg>
              </div>
              <div style={{ width: '40%', height: '1px', background: 'linear-gradient(90deg, rgba(52,120,246,0.5), transparent)' }} />
            </div>
            <div style={{ fontSize: '14px', fontWeight: '600', color: '#F9FAFB', letterSpacing: '-0.01em' }}>
              Orqentra Intelligence Layer
            </div>
            <div style={{ fontSize: '12px', color: 'rgba(255,255,255,0.45)', marginTop: '4px' }}>
              Detect · Correlate · Forecast · Advise
            </div>
          </div>
        </div>

        {/* Social proof numbers */}
        <div style={{ display: 'flex', justifyContent: 'center', gap: '40px', flexWrap: 'wrap' as const }}>
          {[
            { value: '22+', label: 'Native connectors' },
            { value: '10B+', label: 'Events processed' },
            { value: '< 15 min', label: 'Avg. diagnosis time' },
          ].map((stat) => (
            <div key={stat.label} style={{ textAlign: 'center' }}>
              <div style={{ fontSize: '28px', fontWeight: '700', color: '#F9FAFB', letterSpacing: '-0.02em' }}>
                {stat.value}
              </div>
              <div style={{ fontSize: '13px', color: 'rgba(255,255,255,0.45)', marginTop: '4px' }}>
                {stat.label}
              </div>
            </div>
          ))}
        </div>
      </div>
    </section>
  );
}
