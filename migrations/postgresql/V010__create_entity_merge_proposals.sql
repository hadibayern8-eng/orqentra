-- V010: AI-generated entity merge suggestions awaiting admin review.
-- proposed_by is 'system' for AI proposals or a user UUID string for manual proposals.
-- source_entity_id is the alias candidate; target_entity_id is the canonical target.
-- A proposal must be reviewed (approved or rejected) before it becomes effective.

CREATE TABLE entity_merge_proposals (
  id                UUID        PRIMARY KEY DEFAULT gen_random_uuid(),
  organization_id   UUID        NOT NULL REFERENCES organizations(id),
  source_entity_id  TEXT        NOT NULL REFERENCES entity_canonical(id),
  target_entity_id  TEXT        NOT NULL REFERENCES entity_canonical(id),
  confidence_score  FLOAT       NOT NULL CHECK (confidence_score >= 0.0 AND confidence_score <= 1.0),
  status            TEXT        NOT NULL DEFAULT 'pending' CHECK (status IN ('pending', 'approved', 'rejected')),
  proposed_by       TEXT        NOT NULL,
  reviewed_by       UUID        NULL REFERENCES users(id),
  reviewed_at       TIMESTAMPTZ NULL,
  created_at        TIMESTAMPTZ NOT NULL DEFAULT NOW(),

  CONSTRAINT chk_different_entities CHECK (source_entity_id <> target_entity_id)
);

CREATE INDEX idx_entity_merge_proposals_organization_id ON entity_merge_proposals (organization_id);
CREATE INDEX idx_entity_merge_proposals_status          ON entity_merge_proposals (organization_id, status);
CREATE INDEX idx_entity_merge_proposals_source          ON entity_merge_proposals (source_entity_id);
CREATE INDEX idx_entity_merge_proposals_target          ON entity_merge_proposals (target_entity_id);
