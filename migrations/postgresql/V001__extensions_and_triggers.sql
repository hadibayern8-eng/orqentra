-- V001: Enable required extensions and shared trigger utilities
-- gen_random_uuid() is native in PostgreSQL 13+; pgcrypto provides additional crypto functions.

CREATE EXTENSION IF NOT EXISTS pgcrypto;

-- Reusable trigger that stamps updated_at on every row mutation.
-- Applied to every mutable table via CREATE TRIGGER ... BEFORE UPDATE.
CREATE OR REPLACE FUNCTION trigger_set_updated_at()
RETURNS TRIGGER AS $$
BEGIN
  NEW.updated_at = NOW();
  RETURN NEW;
END;
$$ LANGUAGE plpgsql;
