-- V008: Canonical entity registry — one record per resolved organizational entity per org.
-- id uses the application-generated "ent_xxx" format (TEXT, not UUID).
-- criticality drives embedding policy and alert routing priority.

CREATE TABLE entity_canonical (
  id               TEXT        PRIMARY KEY,
  organization_id  UUID        NOT NULL REFERENCES organizations(id),
  name             TEXT        NOT NULL,
  type             TEXT        NOT NULL CHECK (type IN (
                                 'equipment', 'team', 'location', 'system', 'person'
                               )),
  department       TEXT        NULL,
  criticality      TEXT        NOT NULL DEFAULT 'medium' CHECK (criticality IN (
                                 'critical', 'high', 'medium', 'low'
                               )),
  created_at       TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  updated_at       TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_entity_canonical_organization_id ON entity_canonical (organization_id);
CREATE INDEX idx_entity_canonical_type            ON entity_canonical (organization_id, type);
CREATE INDEX idx_entity_canonical_criticality     ON entity_canonical (organization_id, criticality);

CREATE TRIGGER set_updated_at
  BEFORE UPDATE ON entity_canonical
  FOR EACH ROW EXECUTE FUNCTION trigger_set_updated_at();
