import { BrandVariants, createLightTheme, Theme } from '@fluentui/react-components';

/**
 * Orqentra brand color ramp.
 * Index 80 → colorBrandBackground (primary button fill, active states).
 * Built around Enterprise Blue #3478F6.
 */
const orqentraBrandVariants: BrandVariants = {
  10:  '#EBF3FE',
  20:  '#D4E5FD',
  30:  '#A8CBFB',
  40:  '#7DB1F9',
  50:  '#5298F7',
  60:  '#3D87F6',
  70:  '#3580F6',
  80:  '#3478F6',
  90:  '#2A68DC',
  100: '#1F57C1',
  110: '#1548A6',
  120: '#0E3A8B',
  130: '#082D70',
  140: '#042055',
  150: '#02143A',
  160: '#010A1E',
};

const baseTheme = createLightTheme(orqentraBrandVariants);

/** Orqentra light theme — Fluent 2 base with Orqentra brand tokens applied. */
export const orqentraLightTheme: Theme = {
  ...baseTheme,
  // Page and surface backgrounds
  colorNeutralBackground1: '#F8FAFC',
  colorNeutralBackground2: '#FFFFFF',
  colorNeutralBackground3: '#F1F5F9',
  colorNeutralBackground4: '#E9EEF4',
  // Borders
  colorNeutralStroke1: '#E5E7EB',
  colorNeutralStroke2: '#D1D5DB',
  // Text
  colorNeutralForeground1: '#111827',
  colorNeutralForeground2: '#374151',
  colorNeutralForeground3: '#6B7280',
  colorNeutralForeground4: '#9CA3AF',
};
