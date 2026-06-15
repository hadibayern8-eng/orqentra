import { useState } from 'react';
import { colors, typography } from '@/theme/tokens';
import { CTAButton } from '@/components/CTAButton';
import type { CSSProperties } from 'react';

const NAV_LINKS = [
  { label: 'Platform', href: '#solution' },
  { label: 'Integrations', href: '#integrations' },
  { label: 'Use Cases', href: '#use-cases' },
  { label: 'Security', href: '#security' },
  { label: 'Pricing', href: '#pricing' },
  { label: 'Resources', href: '#' },
];

export function Header() {
  const [mobileOpen, setMobileOpen] = useState(false);

  const headerStyle: CSSProperties = {
    position: 'sticky',
    top: 0,
    zIndex: 100,
    backgroundColor: 'rgba(255,255,255,0.96)',
    backdropFilter: 'blur(8px)',
    borderBottom: `1px solid ${colors.borderGray}`,
  };

  const innerStyle: CSSProperties = {
    maxWidth: '1200px',
    margin: '0 auto',
    padding: '0 24px',
    height: '64px',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    gap: '24px',
  };

  const logoStyle: CSSProperties = {
    display: 'flex',
    alignItems: 'center',
    gap: '10px',
    textDecoration: 'none',
    flexShrink: 0,
  };

  const logoMarkStyle: CSSProperties = {
    width: '32px',
    height: '32px',
    borderRadius: '8px',
    background: `linear-gradient(135deg, ${colors.primaryBlue} 0%, ${colors.cyan} 100%)`,
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
  };

  const logoTextStyle: CSSProperties = {
    fontSize: '17px',
    fontWeight: '700',
    color: colors.textDark,
    letterSpacing: '-0.02em',
  };

  const navStyle: CSSProperties = {
    display: 'flex',
    alignItems: 'center',
    gap: '4px',
    flex: 1,
    justifyContent: 'center',
  };

  const navLinkStyle: CSSProperties = {
    ...typography.bodyMd,
    fontSize: '14px',
    fontWeight: '500',
    color: colors.textMuted,
    padding: '6px 12px',
    borderRadius: '6px',
    transition: 'color 150ms ease, background 150ms ease',
    textDecoration: 'none',
  };

  const actionsStyle: CSSProperties = {
    display: 'flex',
    alignItems: 'center',
    gap: '10px',
    flexShrink: 0,
  };

  const hamburgerStyle: CSSProperties = {
    display: 'none',
    flexDirection: 'column',
    gap: '5px',
    cursor: 'pointer',
    padding: '8px',
    border: 'none',
    background: 'none',
  };

  return (
    <header style={headerStyle} role="banner">
      <div style={innerStyle}>
        {/* Logo */}
        <a href="#" style={logoStyle} aria-label="Orqentra home">
          <div style={logoMarkStyle}>
            <svg width="18" height="18" viewBox="0 0 18 18" fill="none" aria-hidden="true">
              <circle cx="9" cy="9" r="3" fill="white" />
              <circle cx="9" cy="3" r="1.5" fill="white" opacity="0.7" />
              <circle cx="15" cy="9" r="1.5" fill="white" opacity="0.7" />
              <circle cx="3" cy="9" r="1.5" fill="white" opacity="0.7" />
              <circle cx="9" cy="15" r="1.5" fill="white" opacity="0.7" />
              <line x1="9" y1="6" x2="9" y2="4.5" stroke="white" strokeWidth="1" opacity="0.5" />
              <line x1="12" y1="9" x2="13.5" y2="9" stroke="white" strokeWidth="1" opacity="0.5" />
              <line x1="6" y1="9" x2="4.5" y2="9" stroke="white" strokeWidth="1" opacity="0.5" />
              <line x1="9" y1="12" x2="9" y2="13.5" stroke="white" strokeWidth="1" opacity="0.5" />
            </svg>
          </div>
          <span style={logoTextStyle}>Orqentra</span>
        </a>

        {/* Desktop nav */}
        <nav style={navStyle} aria-label="Main navigation">
          {NAV_LINKS.map((link) => (
            <a key={link.label} href={link.href} style={navLinkStyle}>
              {link.label}
            </a>
          ))}
        </nav>

        {/* Desktop actions */}
        <div style={actionsStyle}>
          <CTAButton variant="ghost" size="md" href="#">
            Contact Sales
          </CTAButton>
          <CTAButton variant="primary" size="md" href="#demo">
            Book a Demo
          </CTAButton>
        </div>

        {/* Mobile hamburger */}
        <button
          type="button"
          style={hamburgerStyle}
          aria-label={mobileOpen ? 'Close menu' : 'Open menu'}
          aria-expanded={mobileOpen}
          onClick={() => setMobileOpen((v) => !v)}
          className="mobile-menu-btn"
          data-testid="mobile-menu-toggle"
        >
          <span style={{ width: '22px', height: '2px', background: colors.textDark, borderRadius: '2px' }} />
          <span style={{ width: '22px', height: '2px', background: colors.textDark, borderRadius: '2px' }} />
          <span style={{ width: '22px', height: '2px', background: colors.textDark, borderRadius: '2px' }} />
        </button>
      </div>

      {/* Mobile menu */}
      {mobileOpen && (
        <nav
          style={{
            borderTop: `1px solid ${colors.borderGray}`,
            padding: '16px 24px 24px',
            display: 'flex',
            flexDirection: 'column',
            gap: '4px',
            backgroundColor: colors.surfaceWhite,
          }}
          aria-label="Mobile navigation"
        >
          {NAV_LINKS.map((link) => (
            <a
              key={link.label}
              href={link.href}
              style={{ ...navLinkStyle, display: 'block', padding: '10px 12px' }}
              onClick={() => setMobileOpen(false)}
            >
              {link.label}
            </a>
          ))}
          <div style={{ display: 'flex', flexDirection: 'column', gap: '8px', marginTop: '12px' }}>
            <CTAButton variant="ghost" size="md" href="#">Contact Sales</CTAButton>
            <CTAButton variant="primary" size="md" href="#demo">Book a Demo</CTAButton>
          </div>
        </nav>
      )}
    </header>
  );
}
