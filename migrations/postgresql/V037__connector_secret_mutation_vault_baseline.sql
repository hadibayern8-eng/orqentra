-- V037 — Vault CAS baseline for a pending secret mutation
--
-- V036 made a pending secret mutation VISIBLE (the marker) so a concurrent verifier cannot certify
-- an epoch whose secret is still being written. It did not make that mutation FENCEABLE.
--
-- THE GAP V037 CLOSES
--
-- After a crash or an ambiguous Vault outcome the marker stays set, deliberately, and there is no
-- safe way back: nothing can prove the original request will not still arrive and apply. Elapsed
-- time is not proof — a client-side timeout says nothing about what a remote server will do next.
--
-- The proof has to come from Vault itself. Every Vault request belonging to mutation X is bound to
-- a compare-and-set version V, server-enforced. Recovery advances Vault away from V with its own
-- CAS-V operation; exactly one of the two can win, so afterwards a late X can never apply. That is
-- a fence, and it needs no clock.
--
-- Recovery therefore has to know WHICH version X was bound to, and that must survive the process
-- that started it. The operation id alone cannot say. This column records it.
--
-- MEASURED, NOT ASSUMED (VaultSharp 1.17.5.1 / Vault 1.17, disposable server, real runtime policy):
--   create with cas=0        first succeeds, second -> HTTP 400 check-and-set mismatch
--   write/patch with cas=V   correct succeeds, stale -> HTTP 400, no data change
--   two simultaneous cas=V   exactly one wins
--   soft-deleted / destroyed latest version: DATA read 404 and PATCH 404, but WRITE cas=V succeeds
--                            and does NOT resurrect the old values
--   metadata read is the authoritative version source - a soft-deleted path reads 404 on DATA
--                            while current_version is still V
--
-- THREE DIFFERENT COUNTERS. NEVER DERIVE ONE FROM ANOTHER:
--   configuration_revision                      Orqentra's logical configuration epoch
--   pending_secret_mutation_id                  identity of one secret-mutation attempt
--   pending_secret_mutation_vault_base_version  the Vault KV v2 version that attempt is CAS-bound to
--
-- V035 and V036 are FROZEN. This is an additive extension, never an edit.
--
-- Flyway runs each migration in its own transaction; per V033 no explicit BEGIN appears here.

-- ─────────────────────────────────────────────────────────────────────────────
-- Column
-- ─────────────────────────────────────────────────────────────────────────────
--
-- Nullable with NO default: a pure catalog change that cannot rewrite the table.
--
-- BIGINT although Vault reports the version as a 32-bit integer, so the column is never the thing
-- that runs out.

ALTER TABLE connectors
    ADD COLUMN IF NOT EXISTS pending_secret_mutation_vault_base_version BIGINT NULL;

-- ─────────────────────────────────────────────────────────────────────────────
-- Constraints
-- ─────────────────────────────────────────────────────────────────────────────

ALTER TABLE connectors DROP CONSTRAINT IF EXISTS connectors_pending_secret_mutation_baseline_paired;
ALTER TABLE connectors DROP CONSTRAINT IF EXISTS connectors_pending_secret_mutation_baseline_valid;

ALTER TABLE connectors
    -- ONE-DIRECTIONAL, AND DELIBERATELY SO.
    --
    -- A baseline without a marker is debris and is forbidden. A MARKER WITHOUT A BASELINE IS NOT:
    -- it is exactly what a mutation opened under V036 looks like, and such rows can legitimately
    -- exist when this migration runs.
    --
    -- The symmetric form was tried first and is wrong in a way that matters. A pending marker never
    -- clears itself by design, so a connector stuck under V036 would make this migration fail
    -- forever — and this migration is precisely the one that makes stuck markers recoverable. The
    -- constraint would have blocked the fix for the problem it is part of.
    --
    -- Such a row is honestly unfenceable: nothing recorded which Vault version its mutation was
    -- bound to, so no compare-and-set fence can exclude it. Recovery reports it as
    -- uninterpretable and leaves the marker, rather than inventing a baseline.
    ADD CONSTRAINT connectors_pending_secret_mutation_baseline_paired
        CHECK (pending_secret_mutation_vault_base_version IS NULL
               OR pending_secret_mutation_id IS NOT NULL),

    -- ZERO IS MEANINGFUL AND MUST BE ALLOWED. It records that the Vault path had never existed when
    -- the mutation was prepared, so the mutation is bound to Vault's create-only cas=0 rather than
    -- to an existing version. Treating 0 as "unset" would erase that distinction and leave the
    -- absent-path case unfenceable. Negative is not a version.
    ADD CONSTRAINT connectors_pending_secret_mutation_baseline_valid
        CHECK (pending_secret_mutation_vault_base_version IS NULL
               OR pending_secret_mutation_vault_base_version >= 0);

-- ─────────────────────────────────────────────────────────────────────────────
-- Documentation
-- ─────────────────────────────────────────────────────────────────────────────

COMMENT ON COLUMN connectors.pending_secret_mutation_vault_base_version IS
    'The exact Vault KV v2 version that the pending secret mutation is compare-and-set bound to. '
    'Recovery needs it to build a fence: it advances Vault away from this version with its own '
    'CAS operation, after which a late copy of the original request can never apply. 0 means the '
    'Vault path had never existed when the mutation was prepared (create-only cas=0), and is NOT '
    'the same as unset - NULL is unset. This is a VAULT concurrency version and has nothing to do '
    'with configuration_revision, which is Orqentra''s logical configuration epoch; the two must '
    'never be derived from one another. Written only by the begin-mutation CAS, in the same '
    'statement as the epoch advance and the marker.';
