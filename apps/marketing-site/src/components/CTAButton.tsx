import { colors, radius, typography } from '@/theme/tokens';
import type { CSSProperties, ReactNode } from 'react';

interface CTAButtonProps {
  children: ReactNode;
  variant?: 'primary' | 'outline' | 'ghost' | 'outline-dark';
  size?: 'md' | 'lg';
  href?: string;
  onClick?: () => void;
  'aria-label'?: string;
}

const baseStyle: CSSProperties = {
  display: 'inline-flex',
  alignItems: 'center',
  justifyContent: 'center',
  gap: '8px',
  fontFamily: typography.fontFamily,
  fontWeight: '600',
  borderRadius: radius.md,
  cursor: 'pointer',
  transition: 'background 180ms ease, border-color 180ms ease, box-shadow 180ms ease',
  textDecoration: 'none',
  border: '1.5px solid transparent',
  whiteSpace: 'nowrap',
};

const sizeStyles: Record<string, CSSProperties> = {
  md: { fontSize: '15px', padding: '10px 22px', height: '40px' },
  lg: { fontSize: '16px', padding: '13px 28px', height: '48px' },
};

const variantStyles: Record<string, CSSProperties> = {
  primary: {
    backgroundColor: colors.primaryBlue,
    color: '#FFFFFF',
    borderColor: colors.primaryBlue,
  },
  outline: {
    backgroundColor: 'transparent',
    color: colors.primaryBlue,
    borderColor: colors.primaryBlue,
  },
  ghost: {
    backgroundColor: 'transparent',
    color: colors.textMuted,
    borderColor: colors.borderGray,
  },
  'outline-dark': {
    backgroundColor: 'transparent',
    color: '#FFFFFF',
    borderColor: 'rgba(255,255,255,0.35)',
  },
};

export function CTAButton({
  children,
  variant = 'primary',
  size = 'md',
  href,
  onClick,
  'aria-label': ariaLabel,
}: CTAButtonProps) {
  const style: CSSProperties = {
    ...baseStyle,
    ...sizeStyles[size],
    ...variantStyles[variant],
  };

  if (href) {
    return (
      <a href={href} style={style} aria-label={ariaLabel}>
        {children}
      </a>
    );
  }

  return (
    <button type="button" style={style} onClick={onClick} aria-label={ariaLabel}>
      {children}
    </button>
  );
}
