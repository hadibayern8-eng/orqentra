import { colors, radius, shadows, typography } from '@/theme/tokens';
import { SectionHeader } from '@/components/SectionHeader';
import type { CSSProperties } from 'react';

const SECURITY_FEATURES = [
  {
    title: 'Tenant Isolation',
    description: 'Every organization\'s data is logically separated at every layer — event store, AI models, and API endpoints — with `organization_id` enforced on every query.',
    icon: '🔒',
  },
  {
    title: 'Role-Based Access Control',
    description: 'Granular permission model with predefined roles (Analyst, Manager, Admin, Executive) and custom role configuration. Every action is gated and audited.',
    icon: '👤',
  },
  {
    title: 'MFA & SSO',
    description: 'Multi-factor authentication required for all accounts. SAML 2.0 and OIDC SSO integration with your existing identity provider. SCIM provisioning for automated lifecycle management.',
    icon: '🔑',
  },
  {
    title: 'Encryption',
    description: 'TLS 1.3 for all data in transit. AES-256 for data at rest. Connector credentials are stored only as Vault references — never as plaintext in any database.',
    icon: '🛡',
  },
  {
    title: 'Immutable Audit Logs',
    description: 'Every user action, system event, and AI operation is logged to an append-only audit trail with tenant-scoped export. Tamper-evident, export-ready for regulatory review.',
    icon: '📋',
  },
  {
    title: 'Data Residency & Retention',
    description: 'Choose your data region. Configure retention policies per event type. Automated GDPR deletion workflows with confirmation audit trail for right-to-erasure requests.',
    icon: '🌍',
  },
];

const COMPLIANCE_FRAMEWORKS = [
  { name: 'ISO 27001', status: 'In progress' },
  { name: 'SOC 2 Type II', status: 'In progress' },
  { name: 'GDPR', status: 'Compliant' },
  { name: 'CCPA', status: 'Compliant' },
  { name: 'NIST CSF', status: 'Aligned' },
  { name: 'NIS2', status: 'Aligned' },
];

export function SecurityComplianceSection() {
  const sectionStyle: CSSProperties = {
    backgroundColor: colors.darkNavy,
    padding: 'clamp(56px, 8vw, 96px) 24px',
  };

  const innerStyle: CSSProperties = {
    maxWidth: '1200px',
    margin: '0 auto',
  };

  const gridStyle: CSSProperties = {
    display: 'grid',
    gridTemplateColumns: 'repeat(auto-fit, minmax(300px, 1fr))',
    gap: '20px',
    marginTop: '56px',
    marginBottom: '48px',
  };

  const cardStyle: CSSProperties = {
    backgroundColor: 'rgba(255,255,255,0.04)',
    border: '1px solid rgba(255,255,255,0.08)',
    borderRadius: radius.lg,
    padding: '24px',
    display: 'flex',
    flexDirection: 'column',
    gap: '10px',
  };

  const frameworkRowStyle: CSSProperties = {
    display: 'flex',
    flexWrap: 'wrap' as const,
    gap: '12px',
    justifyContent: 'center',
  };

  return (
    <section style={sectionStyle} id="security" aria-labelledby="security-heading">
      <div style={innerStyle}>
        <SectionHeader
          eyebrow="Security & compliance"
          title="Enterprise-grade trust, by design"
          subtitle="Security is not an add-on. Every architectural decision in Orqentra — from connector credentials to AI audit trails — was made with enterprise governance requirements in mind."
          align="center"
          onDark
        />

        <div style={gridStyle} role="list">
          {SECURITY_FEATURES.map((feature) => (
            <div key={feature.title} style={cardStyle} role="listitem">
              <div style={{ fontSize: '24px' }} aria-hidden="true">{feature.icon}</div>
              <h3 style={{ ...typography.headingSm, color: '#F9FAFB' }}>{feature.title}</h3>
              <p style={{ ...typography.bodyMd, color: 'rgba(249,250,251,0.6)', fontSize: '14px' }}>
                {feature.description}
              </p>
            </div>
          ))}
        </div>

        {/* Compliance frameworks */}
        <div
          style={{
            backgroundColor: 'rgba(255,255,255,0.03)',
            border: '1px solid rgba(255,255,255,0.06)',
            borderRadius: radius.lg,
            padding: '32px',
            textAlign: 'center',
          }}
        >
          <div style={{ ...typography.label, color: 'rgba(255,255,255,0.4)', marginBottom: '20px' }}>
            Compliance frameworks
          </div>
          <div style={frameworkRowStyle}>
            {COMPLIANCE_FRAMEWORKS.map((fw) => (
              <div
                key={fw.name}
                style={{
                  backgroundColor: 'rgba(255,255,255,0.06)',
                  border: '1px solid rgba(255,255,255,0.08)',
                  borderRadius: radius.md,
                  padding: '10px 20px',
                  display: 'flex',
                  flexDirection: 'column',
                  alignItems: 'center',
                  gap: '4px',
                  minWidth: '120px',
                }}
              >
                <span style={{ fontSize: '14px', fontWeight: '600', color: '#F9FAFB' }}>{fw.name}</span>
                <span
                  style={{
                    fontSize: '11px',
                    fontWeight: '500',
                    color: fw.status === 'Compliant' ? '#4ADE80' : fw.status === 'Aligned' ? colors.cyan : '#FCD34D',
                  }}
                >
                  {fw.status}
                </span>
              </div>
            ))}
          </div>
          <p style={{ ...typography.bodySm, color: 'rgba(255,255,255,0.35)', marginTop: '20px' }}>
            Certification timelines are subject to audit completion. Contact your Orqentra account team for the current compliance status report.
          </p>
        </div>
      </div>
    </section>
  );
}
