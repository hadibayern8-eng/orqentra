export const colors = {
  primaryBlue: '#3478F6',
  primaryBlueDark: '#2563d8',
  primaryBlueLight: '#EBF2FF',
  cyan: '#00C2FF',
  darkNavy: '#0B1020',
  darkNavyAlt: '#131929',
  backgroundLight: '#F8FAFC',
  surfaceWhite: '#FFFFFF',
  borderGray: '#E5E7EB',
  borderLight: '#F3F4F6',
  textDark: '#111827',
  textMuted: '#6B7280',
  textLight: '#9CA3AF',
  textOnDark: '#F9FAFB',
  textMutedOnDark: '#94A3B8',
  gradientHero: 'linear-gradient(160deg, #0B1020 0%, #0d1a35 55%, #0f2348 100%)',
  gradientCta: 'linear-gradient(135deg, #0B1020 0%, #0d1f40 100%)',
} as const;

export const spacing = {
  xs: '4px',
  sm: '8px',
  md: '16px',
  lg: '24px',
  xl: '32px',
  xxl: '48px',
  section: '80px',
  sectionSm: '56px',
} as const;

export const typography = {
  fontFamily: "'Segoe UI', 'SF Pro Display', Inter, -apple-system, BlinkMacSystemFont, sans-serif",
  fontFamilyMono: "'Cascadia Code', 'SF Mono', 'Fira Code', monospace",
  headingXl: { fontSize: 'clamp(36px, 5vw, 56px)', fontWeight: '700', lineHeight: '1.1' },
  headingLg: { fontSize: 'clamp(28px, 3.5vw, 40px)', fontWeight: '700', lineHeight: '1.15' },
  headingMd: { fontSize: 'clamp(22px, 2.5vw, 28px)', fontWeight: '600', lineHeight: '1.25' },
  headingSm: { fontSize: '18px', fontWeight: '600', lineHeight: '1.35' },
  bodyLg: { fontSize: '18px', fontWeight: '400', lineHeight: '1.65' },
  bodyMd: { fontSize: '16px', fontWeight: '400', lineHeight: '1.6' },
  bodySm: { fontSize: '14px', fontWeight: '400', lineHeight: '1.55' },
  label: { fontSize: '12px', fontWeight: '600', lineHeight: '1.4', letterSpacing: '0.08em', textTransform: 'uppercase' as const },
} as const;

export const radius = {
  sm: '4px',
  md: '6px',
  lg: '10px',
  xl: '16px',
  pill: '9999px',
} as const;

export const shadows = {
  card: '0 1px 3px rgba(0,0,0,0.06), 0 1px 2px rgba(0,0,0,0.04)',
  cardHover: '0 4px 16px rgba(52,120,246,0.10), 0 2px 6px rgba(0,0,0,0.06)',
  elevated: '0 8px 32px rgba(0,0,0,0.10)',
} as const;

export const breakpoints = {
  sm: '640px',
  md: '768px',
  lg: '1024px',
  xl: '1280px',
  xxl: '1440px',
} as const;
