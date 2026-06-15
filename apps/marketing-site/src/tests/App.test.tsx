import { describe, it, expect } from 'vitest';
import { render, screen } from '@testing-library/react';
import { App } from '@/App';

describe('App', () => {
  it('renders the hero headline', () => {
    render(<App />);
    expect(
      screen.getByRole('heading', { level: 1, name: /AI operating system/i }),
    ).toBeInTheDocument();
  });

  it('renders the site header with the brand name', () => {
    render(<App />);
    expect(screen.getByRole('banner')).toBeInTheDocument();
    expect(screen.getAllByText('Orqentra').length).toBeGreaterThan(0);
  });

  it('renders the footer', () => {
    render(<App />);
    expect(screen.getByRole('contentinfo')).toBeInTheDocument();
  });

  it('renders the main navigation landmark', () => {
    render(<App />);
    const navs = screen.getAllByRole('navigation');
    expect(navs.length).toBeGreaterThan(0);
  });

  it('renders the Book a Demo CTA in the hero', () => {
    render(<App />);
    const demoLinks = screen.getAllByText('Book a Demo');
    expect(demoLinks.length).toBeGreaterThan(0);
  });
});
