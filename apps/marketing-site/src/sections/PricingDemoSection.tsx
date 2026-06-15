import { colors, typography } from '@/theme/tokens';
import { SectionHeader } from '@/components/SectionHeader';
import { PricingCard } from '@/components/PricingCard';
import { pricingPlans } from '@/data/pricingPlans';
import type { CSSProperties } from 'react';

export function PricingDemoSection() {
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
    alignItems: 'start',
  };

  const noteStyle: CSSProperties = {
    ...typography.bodySm,
    color: colors.textMuted,
    textAlign: 'center',
    marginTop: '28px',
  };

  return (
    <section style={sectionStyle} id="pricing" aria-labelledby="pricing-heading">
      <div style={innerStyle}>
        <SectionHeader
          eyebrow="Pricing"
          title="Plans built for enterprise scale"
          subtitle="All plans include the core Orqentra platform. Volume, retention, and governance features scale with your organization."
          align="center"
        />

        <div style={gridStyle} role="list">
          {pricingPlans.map((plan) => (
            <div key={plan.id} role="listitem">
              <PricingCard plan={plan} />
            </div>
          ))}
        </div>

        <p style={noteStyle}>
          All prices are negotiated annually. Volume discounts available for enterprise deployments.{' '}
          <a href="#" style={{ color: colors.primaryBlue, fontWeight: '500' }}>Contact sales</a> for a custom quote.
        </p>
      </div>
    </section>
  );
}
