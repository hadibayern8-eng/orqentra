-- V011: Alert routing and notification rules defined per organization.
-- conditions: JSON object with severity filters, category filters, entity scopes.
-- delivery_channels: array of channel configs (Slack, email, PagerDuty, SMS, Teams, FCM).
-- escalation_chain: re-alert config triggered after an acknowledgment delay threshold.

CREATE TABLE alert_rules (
  id                 UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
  organization_id    UUID        NOT NULL REFERENCES organizations(id),
  name               TEXT        NOT NULL,
  conditions         JSONB       NOT NULL DEFAULT '{}',
  delivery_channels  JSONB       NOT NULL DEFAULT '[]',
  escalation_chain   JSONB       NOT NULL DEFAULT '{}',
  created_by         UUID        NOT NULL REFERENCES users(id),
  enabled            BOOLEAN     NOT NULL DEFAULT TRUE,
  created_at         TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  updated_at         TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_alert_rules_organization_id ON alert_rules (organization_id);
CREATE INDEX idx_alert_rules_enabled         ON alert_rules (organization_id, enabled);

CREATE TRIGGER set_updated_at
  BEFORE UPDATE ON alert_rules
  FOR EACH ROW EXECUTE FUNCTION trigger_set_updated_at();
