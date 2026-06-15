import { colors, radius, shadows, typography } from '@/theme/tokens';
import type { ProductModule } from '@/data/productModules';
import type { CSSProperties } from 'react';

interface ModuleCardProps {
  module: ProductModule;
}

export function ModuleCard({ module }: ModuleCardProps) {
  const cardStyle: CSSProperties = {
    backgroundColor: colors.surfaceWhite,
    border: `1px solid ${colors.borderGray}`,
    borderRadius: radius.lg,
    padding: '28px',
    boxShadow: shadows.card,
    display: 'flex',
    flexDirection: 'column',
    gap: '12px',
  };

  const taglineStyle: CSSProperties = {
    ...typography.bodySm,
    color: colors.primaryBlue,
    fontWeight: '500',
  };

  return (
    <div style={cardStyle}>
      <h3 style={{ ...typography.headingSm, color: colors.textDark }}>{module.name}</h3>
      <p style={taglineStyle}>{module.tagline}</p>
      <p style={{ ...typography.bodyMd, color: colors.textMuted }}>{module.description}</p>
      <ul style={{ display: 'flex', flexDirection: 'column', gap: '6px', marginTop: '4px' }}>
        {module.capabilities.map((cap) => (
          <li
            key={cap}
            style={{
              ...typography.bodySm,
              color: colors.textMuted,
              display: 'flex',
              alignItems: 'flex-start',
              gap: '8px',
            }}
          >
            <span
              style={{
                display: 'inline-block',
                width: '5px',
                height: '5px',
                borderRadius: '50%',
                backgroundColor: colors.primaryBlue,
                marginTop: '6px',
                flexShrink: 0,
              }}
            />
            {cap}
          </li>
        ))}
      </ul>
    </div>
  );
}
