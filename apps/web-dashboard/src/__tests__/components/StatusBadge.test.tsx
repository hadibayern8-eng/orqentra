import { describe, it, expect } from 'vitest';
import { render, screen } from '@testing-library/react';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { StatusBadge } from '@/components/StatusBadge';

const theme = createLightTheme({ 10: '#fff', 20: '#fff', 30: '#fff', 40: '#fff', 50: '#fff', 60: '#fff', 70: '#fff', 80: '#3478F6', 90: '#fff', 100: '#fff', 110: '#fff', 120: '#fff', 130: '#fff', 140: '#fff', 150: '#fff', 160: '#fff' });
const wrapper = ({ children }: { children: React.ReactNode }) => (
  <FluentProvider theme={theme}>{children}</FluentProvider>
);

describe('StatusBadge', () => {
  it('renders healthy status', () => {
    render(<StatusBadge status="healthy" />, { wrapper });
    const badge = screen.getByRole('status');
    expect(badge).toHaveAttribute('data-status', 'healthy');
    expect(badge).toHaveAccessibleName('Status: Healthy');
  });

  it('renders failed status', () => {
    render(<StatusBadge status="failed" />, { wrapper });
    expect(screen.getByText('Failed')).toBeInTheDocument();
  });

  it('renders degraded status', () => {
    render(<StatusBadge status="degraded" />, { wrapper });
    expect(screen.getByText('Degraded')).toBeInTheDocument();
  });

  it('renders open incident status', () => {
    render(<StatusBadge status="open" />, { wrapper });
    expect(screen.getByText('Open')).toBeInTheDocument();
  });

  it('renders resolved status', () => {
    render(<StatusBadge status="resolved" />, { wrapper });
    expect(screen.getByText('Resolved')).toBeInTheDocument();
  });

  it('renders active status', () => {
    render(<StatusBadge status="active" />, { wrapper });
    expect(screen.getByText('Active')).toBeInTheDocument();
  });

  it('renders inactive status', () => {
    render(<StatusBadge status="inactive" />, { wrapper });
    expect(screen.getByText('Inactive')).toBeInTheDocument();
  });

  it('accepts size prop small', () => {
    render(<StatusBadge status="healthy" size="small" />, { wrapper });
    expect(screen.getByRole('status')).toBeInTheDocument();
  });
});
