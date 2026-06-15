-- V013: Auto-generated post-incident intelligence reports.
-- causal_chain_id references ClickHouse causal_chain_id (no FK — cross-database reference).
-- generated_by is NULL for system-generated reports; set to a user UUID for manual reports.
-- Reports require approval before they are published to executive consumers.

CREATE TABLE incident_reports (
  id                  UUID           PRIMARY KEY DEFAULT gen_random_uuid(),
  organization_id     UUID           NOT NULL REFERENCES organizations(id),
  causal_chain_id     UUID           NULL,
  title               TEXT           NOT NULL,
  summary             TEXT           NOT NULL,
  root_cause          TEXT           NULL,
  timeline            JSONB          NOT NULL DEFAULT '[]',
  affected_entities   JSONB          NOT NULL DEFAULT '[]',
  business_impact     JSONB          NOT NULL DEFAULT '{}',
  estimated_cost_usd  NUMERIC(14, 2) NULL,
  resolution_notes    TEXT           NULL,
  generated_by        UUID           NULL REFERENCES users(id),
  generated_at        TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
  approved_by         UUID           NULL REFERENCES users(id),
  approved_at         TIMESTAMPTZ    NULL,
  created_at          TIMESTAMPTZ    NOT NULL DEFAULT NOW(),
  updated_at          TIMESTAMPTZ    NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_incident_reports_organization_id  ON incident_reports (organization_id);
CREATE INDEX idx_incident_reports_causal_chain_id  ON incident_reports (causal_chain_id) WHERE causal_chain_id IS NOT NULL;
CREATE INDEX idx_incident_reports_generated_at     ON incident_reports (organization_id, generated_at DESC);
CREATE INDEX idx_incident_reports_approval_status  ON incident_reports (organization_id, approved_at) WHERE approved_at IS NULL;

CREATE TRIGGER set_updated_at
  BEFORE UPDATE ON incident_reports
  FOR EACH ROW EXECUTE FUNCTION trigger_set_updated_at();
