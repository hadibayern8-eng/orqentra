import { describe, it, expect } from 'vitest';
import { render, screen } from '@testing-library/react';
import { HeroSection } from '@/sections/HeroSection';

describe('HeroSection', () => {
  it('renders the main headline', () => {
    render(<HeroSection />);
    expect(screen.getByRole('heading', { level: 1 })).toBeInTheDocument();
    expect(screen.getByText(/AI operating system/i)).toBeInTheDocument();
  });

  it('renders the subheadline', () => {
    render(<HeroSection />);
    expect(screen.getByText(/Connect ERP/i)).toBeInTheDocument();
  });

  it('renders the primary Book a Demo CTA', () => {
    render(<HeroSection />);
    expect(screen.getByText('Book a Demo')).toBeInTheDocument();
  });

  it('renders the Explore Platform secondary CTA', () => {
    render(<HeroSection />);
    expect(screen.getByText('Explore Platform')).toBeInTheDocument();
  });

  it('renders the section with correct id for anchor navigation', () => {
    render(<HeroSection />);
    const section = document.getElementById('hero');
    expect(section).not.toBeNull();
  });

  it('renders stat figures in the hero', () => {
    render(<HeroSection />);
    expect(screen.getByText('22+')).toBeInTheDocument();
    expect(screen.getByText('10B+')).toBeInTheDocument();
  });

  it('labels the section for accessibility', () => {
    render(<HeroSection />);
    expect(screen.getByRole('region', { name: /AI operating system/i })).toBeInTheDocument();
  });
});
