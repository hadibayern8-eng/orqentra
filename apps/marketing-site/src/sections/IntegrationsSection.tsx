import { useState } from 'react';
import { colors, radius, typography } from '@/theme/tokens';
import { SectionHeader } from '@/components/SectionHeader';
import { IntegrationCard } from '@/components/IntegrationCard';
import { integrations } from '@/data/integrations';
import type { IntegrationCategory } from '@/data/integrations';
import type { CSSProperties } from 'react';

const CATEGORIES: Array<'All' | IntegrationCategory> = ['All', 'ERP', 'Collaboration', 'IT Infrastructure', 'Industrial'];

export function IntegrationsSection() {
  const [activeCategory, setActiveCategory] = useState<'All' | IntegrationCategory>('All');

  const filtered = activeCategory === 'All'
    ? integrations
    : integrations.filter((i) => i.category === activeCategory);

  const sectionStyle: CSSProperties = {
    backgroundColor: colors.backgroundLight,
    padding: 'clamp(56px, 8vw, 96px) 24px',
  };

  const innerStyle: CSSProperties = {
    maxWidth: '1200px',
    margin: '0 auto',
  };

  const filterRowStyle: CSSProperties = {
    display: 'flex',
    flexWrap: 'wrap' as const,
    gap: '8px',
    justifyContent: 'center',
    marginTop: '40px',
    marginBottom: '32px',
  };

  const gridStyle: CSSProperties = {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fill, minmax(220px, 1fr))',
    gap: '16px',
  };

  const sdkBannerStyle: CSSProperties = {
    marginTop: '40px',
    padding: '24px 32px',
    backgroundColor: colors.surfaceWhite,
    border: `1px solid ${colors.borderGray}`,
    borderRadius: radius.lg,
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    flexWrap: 'wrap' as const,
    gap: '16px',
  };

  return (
    <section style={sectionStyle} id="integrations" aria-labelledby="integrations-heading">
      <div style={innerStyle}>
        <SectionHeader
          eyebrow="Native integrations"
          title="Connect every system in your organization"
          subtitle="Pre-built connectors for the platforms your enterprise already runs. Vault-managed credentials. No custom ETL required."
          align="center"
        />

        <div style={filterRowStyle} role="group" aria-label="Filter integrations by category">
          {CATEGORIES.map((cat) => (
            <button
              key={cat}
              type="button"
              onClick={() => setActiveCategory(cat)}
              aria-pressed={activeCategory === cat}
              style={{
                fontSize: '14px',
                fontWeight: '500',
                padding: '7px 18px',
                borderRadius: radius.pill,
                border: `1.5px solid ${activeCategory === cat ? colors.primaryBlue : colors.borderGray}`,
                backgroundColor: activeCategory === cat ? colors.primaryBlueLight : colors.surfaceWhite,
                color: activeCategory === cat ? colors.primaryBlue : colors.textMuted,
                cursor: 'pointer',
                transition: 'all 150ms ease',
              }}
            >
              {cat}
            </button>
          ))}
        </div>

        <div style={gridStyle} role="list" aria-label={`${activeCategory} integrations`}>
          {filtered.map((integration) => (
            <div key={integration.id} role="listitem">
              <IntegrationCard integration={integration} />
            </div>
          ))}
        </div>

        <div style={sdkBannerStyle}>
          <div>
            <div style={{ ...typography.headingSm, color: colors.textDark, marginBottom: '4px' }}>
              Need a custom connector?
            </div>
            <p style={{ ...typography.bodyMd, color: colors.textMuted }}>
              The Orqentra Connector SDK lets your team build any source integration in hours, not weeks.
            </p>
          </div>
          <a
            href="#"
            style={{
              fontSize: '14px',
              fontWeight: '600',
              color: colors.primaryBlue,
              textDecoration: 'none',
              whiteSpace: 'nowrap',
              display: 'flex',
              alignItems: 'center',
              gap: '6px',
            }}
          >
            View SDK Documentation →
          </a>
        </div>
      </div>
    </section>
  );
}
