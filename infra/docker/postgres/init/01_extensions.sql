-- =============================================================================
-- PostgreSQL initialization — extensions
-- Runs once when the container is first created.
-- =============================================================================

-- UUID generation
CREATE EXTENSION IF NOT EXISTS "uuid-ossp";

-- pg_trgm for fuzzy entity matching (Jaro-Winkler approximation in PG)
CREATE EXTENSION IF NOT EXISTS "pg_trgm";

-- Case-insensitive text type
CREATE EXTENSION IF NOT EXISTS "citext";

-- pgcrypto for Argon2id password hashing support (via pgcrypto digest functions)
CREATE EXTENSION IF NOT EXISTS "pgcrypto";
