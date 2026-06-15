import { colors } from '@/theme/tokens';
import { SectionHeader } from '@/components/SectionHeader';
import { ModuleCard } from '@/components/ModuleCard';
import { productModules } from '@/data/productModules';
import type { CSSProperties } from 'react';

export function ProductModulesSection() {
  const sectionStyle: CSSProperties = {
    backgroundColor: colors.backgroundLight,
    padding: 'clamp(56px, 8vw, 96px) 24px',
  };

  const innerStyle: CSSProperties = {
    maxWidth: '1200px',
    margin: '0 auto',
  };

  const gridStyle: CSSProperties = {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fit, minmax(300px, 1fr))',
    gap: '24px',
    marginTop: '56px',
  };

  return (
    <section style={sectionStyle} id="modules" aria-labelledby="modules-heading">
      <div style={innerStyle}>
        <SectionHeader
          eyebrow="Product modules"
          title="Every capability you need. One platform."
          subtitle="Orqentra ships as a complete platform — not a collection of point tools. Every module is built to work together, sharing the same event layer, entity model, and AI engine."
          align="center"
        />

        <div style={gridStyle} role="list">
          {productModules.map((module) => (
            <div key={module.id} role="listitem">
              <ModuleCard module={module} />
            </div>
          ))}
        </div>
      </div>
    </section>
  );
}
