import { MarketingLayout } from '@/layouts/MarketingLayout';
import { HeroSection } from '@/sections/HeroSection';
import { ProblemSection } from '@/sections/ProblemSection';
import { SolutionSection } from '@/sections/SolutionSection';
import { HowItWorksSection } from '@/sections/HowItWorksSection';
import { IntegrationsSection } from '@/sections/IntegrationsSection';
import { UseCasesSection } from '@/sections/UseCasesSection';
import { ProductModulesSection } from '@/sections/ProductModulesSection';
import { SecurityComplianceSection } from '@/sections/SecurityComplianceSection';
import { PricingDemoSection } from '@/sections/PricingDemoSection';
import { FinalCtaSection } from '@/sections/FinalCtaSection';

export function App() {
  return (
    <MarketingLayout>
      <HeroSection />
      <ProblemSection />
      <SolutionSection />
      <HowItWorksSection />
      <IntegrationsSection />
      <UseCasesSection />
      <ProductModulesSection />
      <SecurityComplianceSection />
      <PricingDemoSection />
      <FinalCtaSection />
    </MarketingLayout>
  );
}
