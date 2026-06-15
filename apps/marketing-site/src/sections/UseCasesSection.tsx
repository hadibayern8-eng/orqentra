import { colors } from '@/theme/tokens';
import { SectionHeader } from '@/components/SectionHeader';
import { UseCaseCard } from '@/components/UseCaseCard';
import { useCases } from '@/data/useCases';
import type { CSSProperties } from 'react';

export function UseCasesSection() {
  const sectionStyle: CSSProperties = {
    backgroundColor: colors.surfaceWhite,
    padding: 'clamp(56px, 8vw, 96px) 24px',
  };

  const innerStyle: CSSProperties = {
    maxWidth: '1200px',
    margin: '0 auto',
  };

  const gridStyle: CSSProperties = {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fit, minmax(340px, 1fr))',
    gap: '24px',
    marginTop: '56px',
  };

  return (
    <section style={sectionStyle} id="use-cases" aria-labelledby="use-cases-heading">
      <div style={innerStyle}>
        <SectionHeader
          eyebrow="Use cases"
          title="Built for enterprise complexity"
          subtitle="Orqentra solves the cross-system operational intelligence problems that no single-domain tool can address."
          align="center"
        />

        <div style={gridStyle} role="list">
          {useCases.map((useCase) => (
            <div key={useCase.id} role="listitem">
              <UseCaseCard useCase={useCase} />
            </div>
          ))}
        </div>
      </div>
    </section>
  );
}
