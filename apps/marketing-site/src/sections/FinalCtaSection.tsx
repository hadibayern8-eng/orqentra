import { colors, radius, typography } from '@/theme/tokens';
import { CTAButton } from '@/components/CTAButton';
import type { CSSProperties } from 'react';

export function FinalCtaSection() {
  const sectionStyle: CSSProperties = {
    background: colors.gradientCta,
    padding: 'clamp(72px, 10vw, 112px) 24px',
    position: 'relative',
    overflow: 'hidden',
  };

  const glowStyle: CSSProperties = {
    position: 'absolute',
    top: '50%',
    left: '50%',
    transform: 'translate(-50%, -50%)',
    width: '600px',
    height: '300px',
    background: `radial-gradient(ellipse, ${colors.primaryBlue}25 0%, transparent 70%)`,
    pointerEvents: 'none',
  };

  const innerStyle: CSSProperties = {
    maxWidth: '720px',
    margin: '0 auto',
    textAlign: 'center',
    position: 'relative',
    zIndex: 1,
  };

  const taglineStyle: CSSProperties = {
    ...typography.label,
    color: colors.cyan,
    display: 'block',
    marginBottom: '20px',
  };

  const headlineStyle: CSSProperties = {
    ...typography.headingLg,
    color: '#F9FAFB',
    marginBottom: '20px',
    letterSpacing: '-0.02em',
  };

  const subStyle: CSSProperties = {
    ...typography.bodyLg,
    color: 'rgba(249,250,251,0.65)',
    marginBottom: '40px',
    maxWidth: '520px',
    margin: '0 auto 40px',
  };

  const ctaRowStyle: CSSProperties = {
    display: 'flex',
    gap: '12px',
    justifyContent: 'center',
    flexWrap: 'wrap' as const,
    marginBottom: '40px',
  };

  const trustRowStyle: CSSProperties = {
    display: 'flex',
    gap: '28px',
    justifyContent: 'center',
    flexWrap: 'wrap' as const,
  };

  const trustItemStyle: CSSProperties = {
    display: 'flex',
    alignItems: 'center',
    gap: '6px',
    fontSize: '13px',
    color: 'rgba(255,255,255,0.5)',
  };

  return (
    <section style={sectionStyle} id="demo" aria-labelledby="final-cta-heading">
      <div style={glowStyle} aria-hidden="true" />
      <div style={innerStyle}>
        <span style={taglineStyle}>Every system. Every signal. One intelligence.</span>
        <h2 id="final-cta-heading" style={headlineStyle}>
          See how Orqentra connects every system into one intelligence layer
        </h2>
        <p style={subStyle}>
          Schedule a live demo with a solutions engineer. We'll walk through your specific environment, connectors, and use cases — no generic decks.
        </p>
        <div style={ctaRowStyle}>
          <CTAButton variant="primary" size="lg" href="#">
            Book a Demo
          </CTAButton>
          <CTAButton variant="outline-dark" size="lg" href="#">
            Talk to Sales
          </CTAButton>
        </div>
        <div style={trustRowStyle}>
          {[
            '30-minute live session',
            'Your environment, not a demo tenant',
            'No commitment required',
          ].map((item) => (
            <div key={item} style={trustItemStyle}>
              <span
                style={{
                  width: '16px',
                  height: '16px',
                  borderRadius: '50%',
                  backgroundColor: 'rgba(52,120,246,0.3)',
                  display: 'flex',
                  alignItems: 'center',
                  justifyContent: 'center',
                  fontSize: '9px',
                  color: colors.cyan,
                  fontWeight: '700',
                  flexShrink: 0,
                }}
                aria-hidden="true"
              >
                ✓
              </span>
              {item}
            </div>
          ))}
        </div>
      </div>
    </section>
  );
}
