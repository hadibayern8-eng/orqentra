-- V009: Source-side identifiers mapped to canonical entities with confidence scores.
-- A single canonical entity may have many aliases across multiple source systems.
-- (organization_id, source_system, source_id) must be unique — prevents duplicate alias ingestion.

CREATE TABLE entity_aliases (
  id               UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
  canonical_id     TEXT        NOT NULL REFERENCES entity_canonical(id),
  organization_id  UUID        NOT NULL REFERENCES organizations(id),
  source_system    TEXT        NOT NULL,
  source_id        TEXT        NOT NULL,
  confidence_score FLOAT       NOT NULL CHECK (confidence_score >= 0.0 AND confidence_score <= 1.0),
  created_at       TIMESTAMPTZ NOT NULL DEFAULT NOW(),

  CONSTRAINT uq_entity_alias_source UNIQUE (organization_id, source_system, source_id)
);

CREATE INDEX idx_entity_aliases_organization_id ON entity_aliases (organization_id);
CREATE INDEX idx_entity_aliases_canonical_id    ON entity_aliases (canonical_id);
CREATE INDEX idx_entity_aliases_source          ON entity_aliases (organization_id, source_system, source_id);
