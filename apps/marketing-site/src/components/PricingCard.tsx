import { colors, radius, shadows, typography } from '@/theme/tokens';
import type { PricingPlan } from '@/data/pricingPlans';
import { CTAButton } from './CTAButton';
import type { CSSProperties } from 'react';

interface PricingCardProps {
  plan: PricingPlan;
}

export function PricingCard({ plan }: PricingCardProps) {
  const highlighted = plan.highlighted;

  const cardStyle: CSSProperties = {
    backgroundColor: highlighted ? colors.primaryBlue : colors.surfaceWhite,
    border: `1.5px solid ${highlighted ? colors.primaryBlue : colors.borderGray}`,
    borderRadius: radius.xl,
    padding: '32px',
    boxShadow: highlighted ? shadows.cardHover : shadows.card,
    display: 'flex',
    flexDirection: 'column',
    gap: '24px',
    position: 'relative',
  };

  const nameStyle: CSSProperties = {
    ...typography.headingSm,
    color: highlighted ? '#FFFFFF' : colors.textDark,
    fontSize: '20px',
  };

  const taglineStyle: CSSProperties = {
    ...typography.bodyMd,
    color: highlighted ? 'rgba(255,255,255,0.75)' : colors.textMuted,
    marginTop: '6px',
  };

  const priceStyle: CSSProperties = {
    ...typography.headingMd,
    color: highlighted ? '#FFFFFF' : colors.textDark,
    fontSize: '22px',
  };

  const priceNoteStyle: CSSProperties = {
    ...typography.bodySm,
    color: highlighted ? 'rgba(255,255,255,0.6)' : colors.textMuted,
    marginTop: '4px',
  };

  const dividerStyle: CSSProperties = {
    height: '1px',
    backgroundColor: highlighted ? 'rgba(255,255,255,0.15)' : colors.borderGray,
  };

  const featureLabelStyle: CSSProperties = {
    ...typography.bodyMd,
    color: highlighted ? 'rgba(255,255,255,0.85)' : colors.textMuted,
    flex: 1,
  };

  const featureValueStyle: CSSProperties = {
    ...typography.bodySm,
    fontWeight: '500',
    color: highlighted ? '#FFFFFF' : colors.textDark,
    textAlign: 'right' as const,
  };

  const checkmark = highlighted ? '✓' : '✓';
  const dash = '—';

  const ctaVariant: 'primary' | 'outline' | 'outline-dark' =
    plan.ctaVariant === 'enterprise'
      ? highlighted ? 'outline-dark' : 'outline'
      : plan.ctaVariant === 'primary'
      ? highlighted ? 'outline-dark' : 'primary'
      : 'outline';

  return (
    <div style={cardStyle}>
      {highlighted && (
        <div
          style={{
            position: 'absolute',
            top: '-13px',
            left: '50%',
            transform: 'translateX(-50%)',
            backgroundColor: '#0B1020',
            color: '#FFFFFF',
            fontSize: '12px',
            fontWeight: '600',
            letterSpacing: '0.06em',
            textTransform: 'uppercase',
            padding: '4px 14px',
            borderRadius: radius.pill,
          }}
        >
          Most Popular
        </div>
      )}

      <div>
        <div style={nameStyle}>{plan.name}</div>
        <div style={taglineStyle}>{plan.tagline}</div>
      </div>

      <div>
        <div style={priceStyle}>{plan.priceLabel}</div>
        <div style={priceNoteStyle}>{plan.priceNote}</div>
      </div>

      <CTAButton variant={ctaVariant} size="lg">
        {plan.ctaLabel}
      </CTAButton>

      <div style={dividerStyle} />

      <ul style={{ display: 'flex', flexDirection: 'column', gap: '12px' }}>
        {plan.features.map((feature) => (
          <li key={feature.label} style={{ display: 'flex', alignItems: 'center', gap: '10px' }}>
            <span
              style={{
                width: '18px',
                height: '18px',
                borderRadius: '50%',
                backgroundColor: feature.included
                  ? highlighted ? 'rgba(255,255,255,0.2)' : '#DCFCE7'
                  : highlighted ? 'rgba(255,255,255,0.08)' : '#F3F4F6',
                display: 'flex',
                alignItems: 'center',
                justifyContent: 'center',
                fontSize: '11px',
                fontWeight: '700',
                color: feature.included
                  ? highlighted ? '#FFFFFF' : '#15803D'
                  : highlighted ? 'rgba(255,255,255,0.3)' : colors.textLight,
                flexShrink: 0,
              }}
            >
              {feature.included ? checkmark : dash}
            </span>
            <span style={featureLabelStyle}>{feature.label}</span>
            {typeof feature.included === 'string' && (
              <span style={featureValueStyle}>{feature.included}</span>
            )}
          </li>
        ))}
      </ul>
    </div>
  );
}
