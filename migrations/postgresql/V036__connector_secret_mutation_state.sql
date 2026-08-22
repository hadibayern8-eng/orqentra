-- V036 — Connector secret-mutation coordination state
--
-- Closes a race that V035's epoch model cannot express on its own.
--
-- THE RACE
--
-- Advancing the configuration epoch before mutating Vault correctly invalidates the PREVIOUS
-- verification. But it also publishes a NEW epoch whose secret material has not been written yet,
-- and that new epoch is immediately verifiable:
--
--     revision 10 / verified 10 / vault = S_old
--       writer   : CAS 10 -> 11              (verified 10 is now stale — correct so far)
--       verifier : reads revision 11, reads vault -> still S_old
--       verifier : test succeeds (a real Odoo round trip takes seconds)
--       verifier : CAS marks verified = 11
--       writer   : Vault PATCH -> S_new
--     FINAL: revision 11 / verified 11 / vault = S_new
--            but epoch 11 was verified against S_old.
--
-- No ordering of two independent writes can fix this, because the hazard is a THIRD concurrent
-- actor. The epoch is a token for WHICH configuration, not for whether that configuration's
-- material has settled.
--
-- THE FIX
--
-- pending_secret_mutation_id is set in the SAME UPDATE that advances the epoch. A verifier that
-- can see epoch 11 therefore necessarily sees the marker — they are one row version, and there is
-- no interleaving in which a newly published epoch appears without its mutation state. Verification
-- and configuration writes both require the marker to be NULL.
--
-- A STUCK MARKER IS THE SAFE FAILURE
--
-- If a Vault outcome is UNKNOWN, or the process dies mid-mutation, the marker stays set. That
-- blocks configuration writes, further secret mutations, and verification for that connector. The
-- connector becomes unusable-but-honest rather than falsely certified. Nothing in this phase clears
-- a marker on a timer, on restart, or because Vault became reachable again — a client-side timeout
-- is not proof that the server did not apply the mutation. Safe recovery/fencing is a separate,
-- separately approved piece of work.
--
-- V035 IS FROZEN. This is an additive extension, never an edit.
--
-- Flyway runs each migration in its own transaction; per V033 no explicit BEGIN appears here.

-- ─────────────────────────────────────────────────────────────────────────────
-- Columns
-- ─────────────────────────────────────────────────────────────────────────────
--
-- Both nullable with NO DEFAULT: a pure catalog change. PostgreSQL needs no missing-value entry at
-- all, so this is cheaper than V035 and cannot rewrite the table.

ALTER TABLE connectors
    ADD COLUMN IF NOT EXISTS pending_secret_mutation_id         UUID        NULL,
    ADD COLUMN IF NOT EXISTS pending_secret_mutation_started_at TIMESTAMPTZ NULL;

-- ─────────────────────────────────────────────────────────────────────────────
-- Constraints
-- ─────────────────────────────────────────────────────────────────────────────

ALTER TABLE connectors DROP CONSTRAINT IF EXISTS connectors_pending_secret_mutation_paired;
ALTER TABLE connectors DROP CONSTRAINT IF EXISTS connectors_pending_secret_mutation_needs_epoch;
ALTER TABLE connectors DROP CONSTRAINT IF EXISTS connectors_pending_secret_mutation_not_verified;

ALTER TABLE connectors
    -- Both or neither. A marker with no start time is undiagnosable during an incident; a start
    -- time with no marker is debris from a completion that half-applied.
    ADD CONSTRAINT connectors_pending_secret_mutation_paired
        CHECK ((pending_secret_mutation_id IS NULL)
             = (pending_secret_mutation_started_at IS NULL)),

    -- A connector that has not adopted generic configuration cannot have a generic secret
    -- mutation. This is what keeps the live Odoo connector — configuration {}, schema NULL,
    -- revision 0 — structurally outside the generic secret-routing path. Not a promise not to call
    -- it: the database refuses the state.
    ADD CONSTRAINT connectors_pending_secret_mutation_needs_epoch
        CHECK (pending_secret_mutation_id IS NULL OR configuration_revision > 0),

    -- DEFENCE IN DEPTH for the invariant this migration exists to protect.
    --
    -- V035 already guarantees verified_configuration_revision <= configuration_revision, so this
    -- reduces to: while a mutation is pending, the verified epoch may not EQUAL the current one.
    -- There is no legitimate state in which secret material is in flux while that same epoch is
    -- simultaneously certified as verified.
    --
    -- The CAS predicates in the application are the primary mechanism; this constraint means a bug
    -- that bypassed them would abort the transaction rather than quietly produce a connector that
    -- claims verified credentials it never had.
    ADD CONSTRAINT connectors_pending_secret_mutation_not_verified
        CHECK (pending_secret_mutation_id IS NULL
               OR verified_configuration_revision IS NULL
               OR verified_configuration_revision < configuration_revision);

-- ─────────────────────────────────────────────────────────────────────────────
-- Documentation
-- ─────────────────────────────────────────────────────────────────────────────

COMMENT ON COLUMN connectors.pending_secret_mutation_id IS
    'Non-NULL while a secret mutation for the CURRENT configuration epoch is in flight. Set in the '
    'SAME statement that advances the epoch, so a newly published epoch is never visible without '
    'it - that atomicity is the whole mechanism. Verification and configuration writes both require '
    'this to be NULL. Only the operation owning this id may clear it; there is no force-clear. A '
    'stuck marker is SAFE: it leaves the connector blocked and honestly unverified rather than '
    'falsely certified.';

COMMENT ON COLUMN connectors.pending_secret_mutation_started_at IS
    'When the pending mutation began. DIAGNOSTIC ONLY - operational visibility into how long a '
    'connector has been stuck. It is explicitly NOT a fencing primitive: age is not proof that a '
    'mutation can safely be cleared, because a client-side timeout says nothing about whether the '
    'Vault server already applied an in-flight request. Nothing may clear a marker on the basis of '
    'this value.';
