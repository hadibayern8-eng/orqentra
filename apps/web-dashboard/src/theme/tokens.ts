/** Orqentra design tokens — source of truth for brand colors and spacing. */

export const orqentraColors = {
  // Brand
  enterpriseBlue: '#3478F6',
  cyan: '#00C2FF',
  darkNavy: '#0B1020',

  // Backgrounds
  backgroundLight: '#F8FAFC',
  surfaceWhite: '#FFFFFF',

  // Borders
  borderGray: '#E5E7EB',

  // Text
  textDark: '#111827',
  textMuted: '#6B7280',

  // Severity
  severityCritical: '#DC2626',
  severityHigh: '#EA580C',
  severityWarning: '#D97706',
  severityInfo: '#3B82F6',
  severityResolved: '#16A34A',
  severityUnclassified: '#6B7280',
} as const;

/** Severity badge background colors (12% opacity equivalent as hex alpha). */
export const severityBgColors = {
  critical: 'rgba(220, 38, 38, 0.12)',
  high: 'rgba(234, 88, 12, 0.12)',
  warning: 'rgba(217, 119, 6, 0.12)',
  info: 'rgba(59, 130, 246, 0.12)',
  resolved: 'rgba(22, 163, 74, 0.12)',
  unclassified: 'rgba(107, 114, 128, 0.12)',
} as const;

export const orqentraSpacing = {
  xs: '4px',
  sm: '8px',
  md: '16px',
  lg: '24px',
  xl: '32px',
  xxl: '48px',
} as const;

export const orqentraBorderRadius = {
  sm: '4px',
  md: '6px',
  lg: '8px',
  pill: '9999px',
} as const;

export const sidebarWidth = {
  expanded: 240,
  collapsed: 48,
} as const;

export const topBarHeight = 48;
