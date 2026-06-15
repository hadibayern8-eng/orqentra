import { colors, radius, shadows, typography } from '@/theme/tokens';
import type { UseCase } from '@/data/useCases';
import type { CSSProperties } from 'react';

interface UseCaseCardProps {
  useCase: UseCase;
}

export function UseCaseCard({ useCase }: UseCaseCardProps) {
  const cardStyle: CSSProperties = {
    backgroundColor: colors.surfaceWhite,
    border: `1px solid ${colors.borderGray}`,
    borderRadius: radius.lg,
    padding: '28px',
    boxShadow: shadows.card,
    display: 'flex',
    flexDirection: 'column',
    gap: '14px',
  };

  const industryStyle: CSSProperties = {
    ...typography.label,
    color: colors.primaryBlue,
  };

  const systemsStyle: CSSProperties = {
    display: 'flex',
    flexWrap: 'wrap' as const,
    gap: '6px',
  };

  const systemChipStyle: CSSProperties = {
    fontSize: '12px',
    fontWeight: '500',
    color: colors.textMuted,
    backgroundColor: '#F3F4F6',
    borderRadius: radius.pill,
    padding: '3px 10px',
  };

  const outcomeStyle: CSSProperties = {
    ...typography.bodySm,
    color: '#15803D',
    backgroundColor: '#DCFCE7',
    padding: '10px 14px',
    borderRadius: radius.md,
    fontWeight: '500',
    borderLeft: `3px solid #16A34A`,
  };

  return (
    <div style={cardStyle}>
      <div style={industryStyle}>{useCase.industry}</div>
      <h3 style={{ ...typography.headingSm, color: colors.textDark }}>{useCase.title}</h3>
      <p style={{ ...typography.bodyMd, color: colors.textMuted }}>{useCase.description}</p>
      <div style={systemsStyle}>
        {useCase.systems.map((s) => (
          <span key={s} style={systemChipStyle}>{s}</span>
        ))}
      </div>
      <div style={outcomeStyle}>{useCase.outcome}</div>
    </div>
  );
}
