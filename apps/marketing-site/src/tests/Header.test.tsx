import { describe, it, expect } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Header } from '@/layouts/Header';

describe('Header', () => {
  it('renders the Orqentra brand name', () => {
    render(<Header />);
    expect(screen.getByLabelText('Orqentra home')).toBeInTheDocument();
  });

  it('renders all main navigation links', () => {
    render(<Header />);
    const nav = screen.getByRole('navigation', { name: 'Main navigation' });
    expect(nav).toBeInTheDocument();
    expect(screen.getByText('Platform')).toBeInTheDocument();
    expect(screen.getByText('Integrations')).toBeInTheDocument();
    expect(screen.getByText('Use Cases')).toBeInTheDocument();
    expect(screen.getByText('Security')).toBeInTheDocument();
    expect(screen.getByText('Pricing')).toBeInTheDocument();
    expect(screen.getByText('Resources')).toBeInTheDocument();
  });

  it('renders the Book a Demo CTA button', () => {
    render(<Header />);
    expect(screen.getAllByText('Book a Demo').length).toBeGreaterThan(0);
  });

  it('renders the Contact Sales link', () => {
    render(<Header />);
    expect(screen.getAllByText('Contact Sales').length).toBeGreaterThan(0);
  });

  it('renders the mobile menu toggle button', () => {
    render(<Header />);
    const toggle = screen.getByTestId('mobile-menu-toggle');
    expect(toggle).toBeInTheDocument();
    expect(toggle).toHaveAttribute('aria-label', 'Open menu');
  });

  it('toggles mobile menu open and closed', async () => {
    const user = userEvent.setup();
    render(<Header />);
    const toggle = screen.getByTestId('mobile-menu-toggle');
    expect(toggle).toHaveAttribute('aria-expanded', 'false');

    await user.click(toggle);
    expect(screen.getByTestId('mobile-menu-toggle')).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByTestId('mobile-menu-toggle')).toHaveAttribute('aria-label', 'Close menu');

    await user.click(screen.getByTestId('mobile-menu-toggle'));
    expect(screen.getByTestId('mobile-menu-toggle')).toHaveAttribute('aria-expanded', 'false');
    expect(screen.getByTestId('mobile-menu-toggle')).toHaveAttribute('aria-label', 'Open menu');
  });

  it('renders the header as a banner landmark', () => {
    render(<Header />);
    expect(screen.getByRole('banner')).toBeInTheDocument();
  });
});
