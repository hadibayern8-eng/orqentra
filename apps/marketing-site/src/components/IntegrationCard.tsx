import { colors, radius, typography } from '@/theme/tokens';
import type { Integration } from '@/data/integrations';
import type { CSSProperties } from 'react';

interface IntegrationCardProps {
  integration: Integration;
}

const categoryColors: Record<string, string> = {
  ERP: '#3478F6',
  Collaboration: '#8B5CF6',
  'IT Infrastructure': '#0891B2',
  Industrial: '#D97706',
};

const categoryBg: Record<string, string> = {
  ERP: '#EBF2FF',
  Collaboration: '#F5F3FF',
  'IT Infrastructure': '#ECFEFF',
  Industrial: '#FFFBEB',
};

function getInitials(name: string): string {
  return name
    .split(/[\s/]+/)
    .slice(0, 2)
    .map((w) => w[0])
    .join('')
    .toUpperCase();
}

export function IntegrationCard({ integration }: IntegrationCardProps) {
  const accent = categoryColors[integration.category] ?? colors.primaryBlue;
  const bg = categoryBg[integration.category] ?? colors.primaryBlueLight;

  const cardStyle: CSSProperties = {
    backgroundColor: colors.surfaceWhite,
    border: `1px solid ${colors.borderGray}`,
    borderRadius: radius.lg,
    padding: '20px',
    display: 'flex',
    flexDirection: 'column',
    gap: '10px',
    position: 'relative',
  };

  const logoStyle: CSSProperties = {
    width: '40px',
    height: '40px',
    borderRadius: radius.md,
    backgroundColor: bg,
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    fontSize: '13px',
    fontWeight: '700',
    color: accent,
    letterSpacing: '-0.02em',
  };

  const badgeStyle: CSSProperties = {
    display: 'inline-block',
    fontSize: '11px',
    fontWeight: '600',
    letterSpacing: '0.05em',
    textTransform: 'uppercase',
    padding: '2px 8px',
    borderRadius: radius.pill,
    backgroundColor: integration.status === 'available' ? '#DCFCE7' : '#F3F4F6',
    color: integration.status === 'available' ? '#15803D' : colors.textMuted,
  };

  return (
    <div style={cardStyle}>
      <div style={{ display: 'flex', alignItems: 'flex-start', justifyContent: 'space-between', gap: '8px' }}>
        <div style={logoStyle}>{getInitials(integration.name)}</div>
        <span style={badgeStyle}>
          {integration.status === 'available' ? 'Available' : 'Coming soon'}
        </span>
      </div>
      <div>
        <div style={{ ...typography.headingSm, fontSize: '15px', color: colors.textDark, marginBottom: '4px' }}>
          {integration.name}
        </div>
        <div style={{ ...typography.bodySm, color: colors.textMuted }}>{integration.description}</div>
      </div>
    </div>
  );
}
