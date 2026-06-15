import { describe, it, expect } from 'vitest';
import { render, screen } from '@testing-library/react';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { SeverityBadge } from '@/components/SeverityBadge';

const theme = createLightTheme({ 10: '#fff', 20: '#fff', 30: '#fff', 40: '#fff', 50: '#fff', 60: '#fff', 70: '#fff', 80: '#3478F6', 90: '#fff', 100: '#fff', 110: '#fff', 120: '#fff', 130: '#fff', 140: '#fff', 150: '#fff', 160: '#fff' });
const wrapper = ({ children }: { children: React.ReactNode }) => (
  <FluentProvider theme={theme}>{children}</FluentProvider>
);

describe('SeverityBadge', () => {
  const severities = ['critical', 'high', 'warning', 'info', 'resolved', 'unclassified'] as const;

  it.each(severities)('renders %s severity with correct label', (severity) => {
    render(<SeverityBadge severity={severity} />, { wrapper });
    const badge = screen.getByRole('status');
    expect(badge).toBeInTheDocument();
    expect(badge).toHaveAttribute('data-severity', severity);
  });

  it('renders Critical label for critical severity', () => {
    render(<SeverityBadge severity="critical" />, { wrapper });
    expect(screen.getByText('Critical')).toBeInTheDocument();
  });

  it('renders High label for high severity', () => {
    render(<SeverityBadge severity="high" />, { wrapper });
    expect(screen.getByText('High')).toBeInTheDocument();
  });

  it('renders Warning label for warning severity', () => {
    render(<SeverityBadge severity="warning" />, { wrapper });
    expect(screen.getByText('Warning')).toBeInTheDocument();
  });

  it('renders Info label for info severity', () => {
    render(<SeverityBadge severity="info" />, { wrapper });
    expect(screen.getByText('Info')).toBeInTheDocument();
  });

  it('has aria-label matching severity', () => {
    render(<SeverityBadge severity="critical" />, { wrapper });
    expect(screen.getByRole('status')).toHaveAccessibleName('Severity: Critical');
  });

  it('accepts size prop without error', () => {
    render(<SeverityBadge severity="info" size="small" />, { wrapper });
    expect(screen.getByRole('status')).toBeInTheDocument();
  });
});
