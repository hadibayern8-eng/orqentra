-- V012: AI forecast model definitions — managed by orqentra-forecast service.
-- id uses the application-generated "fcast_xxx" format (TEXT, not UUID).
-- entity_scope: JSON array of entity IDs this model was trained on or applies to.
-- parameters: model hyperparameters and training config; schema is model_type-specific.

CREATE TABLE forecast_models (
  id               TEXT        PRIMARY KEY,
  organization_id  UUID        NOT NULL REFERENCES organizations(id),
  name             TEXT        NOT NULL,
  model_type       TEXT        NOT NULL CHECK (model_type IN (
                                 'failure_prediction', 'capacity_forecast',
                                 'risk_trend', 'anomaly_baseline'
                               )),
  entity_scope     JSONB       NOT NULL DEFAULT '[]',
  parameters       JSONB       NOT NULL DEFAULT '{}',
  enabled          BOOLEAN     NOT NULL DEFAULT TRUE,
  last_trained_at  TIMESTAMPTZ NULL,
  created_at       TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  updated_at       TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_forecast_models_organization_id ON forecast_models (organization_id);
CREATE INDEX idx_forecast_models_type            ON forecast_models (organization_id, model_type);
CREATE INDEX idx_forecast_models_enabled         ON forecast_models (organization_id, enabled);

CREATE TRIGGER set_updated_at
  BEFORE UPDATE ON forecast_models
  FOR EACH ROW EXECUTE FUNCTION trigger_set_updated_at();
