import { colors, typography } from '@/theme/tokens';
import type { CSSProperties } from 'react';

interface SectionHeaderProps {
  eyebrow?: string;
  title: string;
  subtitle?: string;
  align?: 'left' | 'center';
  onDark?: boolean;
}

export function SectionHeader({
  eyebrow,
  title,
  subtitle,
  align = 'center',
  onDark = false,
}: SectionHeaderProps) {
  const textAlign = align === 'center' ? 'center' : 'left';
  const maxWidth = align === 'center' ? '680px' : undefined;
  const margin = align === 'center' ? '0 auto' : undefined;

  const eyebrowStyle: CSSProperties = {
    ...typography.label,
    color: onDark ? colors.cyan : colors.primaryBlue,
    marginBottom: '12px',
    display: 'block',
  };

  const titleStyle: CSSProperties = {
    ...typography.headingLg,
    color: onDark ? '#F9FAFB' : colors.textDark,
    marginBottom: subtitle ? '16px' : '0',
  };

  const subtitleStyle: CSSProperties = {
    ...typography.bodyLg,
    color: onDark ? colors.textMutedOnDark : colors.textMuted,
    maxWidth: '600px',
    margin: align === 'center' ? '0 auto' : undefined,
  };

  return (
    <div style={{ textAlign, maxWidth, margin, marginBottom: '0' }}>
      {eyebrow && <span style={eyebrowStyle}>{eyebrow}</span>}
      <h2 style={titleStyle}>{title}</h2>
      {subtitle && <p style={subtitleStyle}>{subtitle}</p>}
    </div>
  );
}
