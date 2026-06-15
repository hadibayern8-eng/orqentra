import { colors, typography } from '@/theme/tokens';
import type { CSSProperties } from 'react';

const FOOTER_LINKS = {
  Platform: ['Overview', 'Live Dashboard', 'Root Cause Engine', 'Forecast Engine', 'Executive Console', 'Mobile App'],
  Integrations: ['ERP Systems', 'Collaboration Tools', 'IT Infrastructure', 'Industrial / SCADA', 'Connector SDK', 'API Reference'],
  Company: ['About Orqentra', 'Careers', 'Security & Trust', 'Contact Sales', 'Press & Media'],
  Resources: ['Documentation', 'API Docs', 'SDK Downloads', 'Status Page', 'Support'],
};

const LEGAL_LINKS = ['Privacy Policy', 'Terms of Service', 'Cookie Settings', 'Accessibility'];

export function Footer() {
  const footerStyle: CSSProperties = {
    backgroundColor: colors.darkNavy,
    borderTop: `1px solid rgba(255,255,255,0.06)`,
    paddingTop: '64px',
    paddingBottom: '32px',
  };

  const innerStyle: CSSProperties = {
    maxWidth: '1200px',
    margin: '0 auto',
    padding: '0 24px',
  };

  const gridStyle: CSSProperties = {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fit, minmax(160px, 1fr))',
    gap: '40px',
    marginBottom: '48px',
  };

  const logoAreaStyle: CSSProperties = {
    display: 'flex',
    flexDirection: 'column',
    gap: '16px',
  };

  const logoMarkStyle: CSSProperties = {
    width: '36px',
    height: '36px',
    borderRadius: '8px',
    background: `linear-gradient(135deg, ${colors.primaryBlue} 0%, ${colors.cyan} 100%)`,
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
  };

  const brandNameStyle: CSSProperties = {
    fontSize: '16px',
    fontWeight: '700',
    color: '#F9FAFB',
    letterSpacing: '-0.02em',
  };

  const taglineStyle: CSSProperties = {
    ...typography.bodySm,
    color: 'rgba(255,255,255,0.45)',
    fontStyle: 'italic',
  };

  const columnHeadStyle: CSSProperties = {
    ...typography.label,
    color: 'rgba(255,255,255,0.55)',
    marginBottom: '14px',
    display: 'block',
  };

  const linkStyle: CSSProperties = {
    ...typography.bodyMd,
    fontSize: '14px',
    color: 'rgba(255,255,255,0.65)',
    display: 'block',
    padding: '4px 0',
    textDecoration: 'none',
    transition: 'color 150ms ease',
  };

  const dividerStyle: CSSProperties = {
    height: '1px',
    backgroundColor: 'rgba(255,255,255,0.08)',
    marginBottom: '24px',
  };

  const bottomRowStyle: CSSProperties = {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    flexWrap: 'wrap' as const,
    gap: '12px',
  };

  const copyrightStyle: CSSProperties = {
    ...typography.bodySm,
    color: 'rgba(255,255,255,0.4)',
  };

  const legalLinksStyle: CSSProperties = {
    display: 'flex',
    gap: '20px',
    flexWrap: 'wrap' as const,
  };

  const legalLinkStyle: CSSProperties = {
    ...typography.bodySm,
    color: 'rgba(255,255,255,0.4)',
    textDecoration: 'none',
    transition: 'color 150ms ease',
  };

  return (
    <footer style={footerStyle} role="contentinfo">
      <div style={innerStyle}>
        <div style={gridStyle}>
          {/* Brand column */}
          <div style={logoAreaStyle}>
            <a href="#" style={{ display: 'flex', alignItems: 'center', gap: '10px', textDecoration: 'none' }} aria-label="Orqentra home">
              <div style={logoMarkStyle}>
                <svg width="20" height="20" viewBox="0 0 18 18" fill="none" aria-hidden="true">
                  <circle cx="9" cy="9" r="3" fill="white" />
                  <circle cx="9" cy="3" r="1.5" fill="white" opacity="0.7" />
                  <circle cx="15" cy="9" r="1.5" fill="white" opacity="0.7" />
                  <circle cx="3" cy="9" r="1.5" fill="white" opacity="0.7" />
                  <circle cx="9" cy="15" r="1.5" fill="white" opacity="0.7" />
                </svg>
              </div>
              <span style={brandNameStyle}>Orqentra</span>
            </a>
            <p style={taglineStyle}>Every system.<br />Every signal.<br />One intelligence.</p>
          </div>

          {/* Link columns */}
          {Object.entries(FOOTER_LINKS).map(([category, links]) => (
            <div key={category}>
              <span style={columnHeadStyle}>{category}</span>
              <ul>
                {links.map((link) => (
                  <li key={link}>
                    <a href="#" style={linkStyle}>{link}</a>
                  </li>
                ))}
              </ul>
            </div>
          ))}
        </div>

        <div style={dividerStyle} />

        <div style={bottomRowStyle}>
          <span style={copyrightStyle}>
            © {new Date().getFullYear()} Orqentra, Inc. All rights reserved.
          </span>
          <nav aria-label="Legal links">
            <div style={legalLinksStyle}>
              {LEGAL_LINKS.map((link) => (
                <a key={link} href="#" style={legalLinkStyle}>{link}</a>
              ))}
            </div>
          </nav>
        </div>
      </div>
    </footer>
  );
}
