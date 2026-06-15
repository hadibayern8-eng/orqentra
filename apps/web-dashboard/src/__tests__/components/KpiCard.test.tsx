import { describe, it, expect, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, createLightTheme } from '@fluentui/react-components';
import { KpiCard } from '@/components/KpiCard';

const theme = createLightTheme({ 10: '#fff', 20: '#fff', 30: '#fff', 40: '#fff', 50: '#fff', 60: '#fff', 70: '#fff', 80: '#3478F6', 90: '#fff', 100: '#fff', 110: '#fff', 120: '#fff', 130: '#fff', 140: '#fff', 150: '#fff', 160: '#fff' });
const wrapper = ({ children }: { children: React.ReactNode }) => (
  <FluentProvider theme={theme}>{children}</FluentProvider>
);

describe('KpiCard', () => {
  it('renders label and value', () => {
    render(<KpiCard label="Total Events" value="1,234" />, { wrapper });
    expect(screen.getByText('Total Events')).toBeInTheDocument();
    expect(screen.getByText('1,234')).toBeInTheDocument();
  });

  it('renders placeholder dash value', () => {
    render(<KpiCard label="Open Incidents" value="—" />, { wrapper });
    expect(screen.getByText('—')).toBeInTheDocument();
  });

  it('does not render trend row when trend is undefined', () => {
    render(<KpiCard label="Score" value="95" />, { wrapper });
    expect(screen.queryByText(/%/)).toBeNull();
  });

  it('renders positive trend correctly', () => {
    render(<KpiCard label="Score" value="95" trend={12} trendLabel="vs last month" />, { wrapper });
    expect(screen.getByText(/\+12%/)).toBeInTheDocument();
  });

  it('renders negative trend correctly', () => {
    render(<KpiCard label="Score" value="95" trend={-5} />, { wrapper });
    expect(screen.getByText(/-5%/)).toBeInTheDocument();
  });

  it('calls onClick when clicked', async () => {
    const handler = vi.fn();
    render(<KpiCard label="Score" value="42" onClick={handler} />, { wrapper });
    await userEvent.click(screen.getByRole('button'));
    expect(handler).toHaveBeenCalledOnce();
  });

  it('does not have role=button when onClick is absent', () => {
    render(<KpiCard label="Score" value="42" />, { wrapper });
    expect(screen.queryByRole('button')).toBeNull();
  });
});
