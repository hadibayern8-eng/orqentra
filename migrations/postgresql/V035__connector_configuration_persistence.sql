-- V035 — Connector configuration persistence + revision semantics
--
-- Adds durable, per-connector-instance storage for NON-SECRET configuration, the adapter
-- configuration-schema version it conforms to, a monotonic configuration epoch, and the exact
-- epoch that most recently passed verification.
--
-- FOUR DIFFERENT THINGS, DELIBERATELY NOT THREE
--
--   connectors.version               source/product version, e.g. Odoo "17.0". NEVER repurposed.
--   configuration_schema_version     version of the ADAPTER's configuration DEFINITION
--   configuration_revision           monotonic epoch / optimistic-concurrency token for THIS
--                                    connector instance's effective configuration
--   verified_configuration_revision  the exact epoch that most recently passed verification
--
-- HEALTH IS NOT CONFIGURATION VERIFICATION. health_status is unrelated to every column below, and
-- no rule here or in any later phase may treat health_status = 'healthy' as evidence that a
-- connector's configuration was verified.
--
-- THIS MIGRATION IS DORMANT ON ARRIVAL
--
-- No application code reads or writes these columns when this migration applies. The existing Odoo
-- connector keeps its configuration in ues_mapping['_odoo_config'] and its credential in Vault via
-- credential_ref, and both remain authoritative and completely untouched. Immediately after this
-- migration the existing connector must behave exactly as it did before it.
--
-- Expected legacy state for every pre-existing row, from column defaults alone:
--
--     configuration                   = {}
--     configuration_schema_version    = NULL     -- has NOT adopted any adapter schema
--     configuration_revision          = 0        -- generic persistence is not yet authoritative
--     verified_configuration_revision = NULL     -- nothing generic has been verified
--
-- schema_version starts NULL ON PURPOSE. Stamping the existing Odoo connector with schema 1 would
-- claim it had adopted the generic Odoo configuration schema, which it has not. NULL is the honest
-- description.
--
-- THERE IS NO BACKFILL HERE, AND THERE MUST NOT BE.
--
-- Copying _odoo_config into `configuration` is the Odoo cutover and belongs to a separate,
-- controlled, separately approved phase. Doing it here would create two independently writable
-- configuration stores with no defined authority between them. This migration contains no INSERT,
-- UPDATE, DELETE, MERGE or TRUNCATE of any kind.
--
-- REVISION 0 DOES NOT MEAN "UNCONFIGURED". It means "generic configuration persistence is not yet
-- authoritative for this connector". The live Odoo connector is fully configured and working at
-- revision 0.
--
-- Flyway runs each migration in its own transaction; per V033 no explicit BEGIN appears here.

-- ─────────────────────────────────────────────────────────────────────────────
-- Columns
-- ─────────────────────────────────────────────────────────────────────────────
--
-- One ALTER TABLE for all four: a single ACCESS EXCLUSIVE lock acquisition and one catalog update
-- rather than four. Every default is a constant, so PostgreSQL 11+ records it as a catalog missing
-- value (pg_attribute.atthasmissing / attmissingval) and does NOT rewrite the table.

ALTER TABLE connectors
    ADD COLUMN IF NOT EXISTS configuration                   JSONB   NOT NULL DEFAULT '{}'::jsonb,
    ADD COLUMN IF NOT EXISTS configuration_schema_version    INTEGER NULL,
    ADD COLUMN IF NOT EXISTS configuration_revision          BIGINT  NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS verified_configuration_revision BIGINT  NULL;

-- ─────────────────────────────────────────────────────────────────────────────
-- Constraints
-- ─────────────────────────────────────────────────────────────────────────────
--
-- A separate statement, so the catalog-only column addition above is not mixed with the validating
-- scan these require. DROP IF EXISTS first, matching V034, so a rehearsal re-run is safe.
--
-- These enforce only invariants no legitimate connector could ever need to violate. Adapter field
-- validation stays in the application, where the schema definition lives — PostgreSQL must not
-- learn what an Odoo URL is.

ALTER TABLE connectors DROP CONSTRAINT IF EXISTS connectors_configuration_is_object;
ALTER TABLE connectors DROP CONSTRAINT IF EXISTS connectors_configuration_schema_version_positive;
ALTER TABLE connectors DROP CONSTRAINT IF EXISTS connectors_configuration_revision_non_negative;
ALTER TABLE connectors DROP CONSTRAINT IF EXISTS connectors_configuration_revision_has_schema;
ALTER TABLE connectors DROP CONSTRAINT IF EXISTS connectors_configuration_without_schema_is_empty;
ALTER TABLE connectors DROP CONSTRAINT IF EXISTS connectors_verified_revision_range;

ALTER TABLE connectors
    -- The application contract is a configuration DOCUMENT: a key/value object. An array, a bare
    -- scalar or a JSON null root has no representation in ConnectorConfigurationDocument, so
    -- storing one could only be corruption. An adapter needing list-valued configuration expresses
    -- it as an array UNDER A KEY, which this permits. The '{}' default satisfies it, so no existing
    -- row needs changing.
    ADD CONSTRAINT connectors_configuration_is_object
        CHECK (jsonb_typeof(configuration) = 'object'),

    -- NULL = no adapter schema adopted. Schema versions are 1-based; 0 and negatives are meaningless.
    ADD CONSTRAINT connectors_configuration_schema_version_positive
        CHECK (configuration_schema_version IS NULL
               OR configuration_schema_version > 0),

    -- BIGINT permits negatives; a monotonic epoch must never hold one. Structural, not conventional.
    ADD CONSTRAINT connectors_configuration_revision_non_negative
        CHECK (configuration_revision >= 0),

    -- AUTHORITATIVE configuration must record WHICH SCHEMA it conforms to. A row whose generic
    -- configuration is live and whose schema version is unknown cannot be interpreted by any
    -- provider version, and has no recovery except guessing.
    --
    -- Deliberately ONE-DIRECTIONAL. The biconditional (revision = 0 <=> schema IS NULL) was
    -- considered and REJECTED: it would forbid `revision 0 / schema 1`, which is the approved shape
    -- for a future D5 shadow / read-comparison state where the document is populated for
    -- comparison but is not yet authoritative.
    ADD CONSTRAINT connectors_configuration_revision_has_schema
        CHECK (configuration_revision = 0
               OR configuration_schema_version IS NOT NULL),

    -- A NON-EMPTY document must always declare its schema, whether or not it is authoritative yet.
    --
    -- The constraint above only governs documents that have been ADOPTED (revision > 0). This one
    -- closes the remaining hole: `{...} / schema NULL / revision 0`. Such a row is uninterpretable
    -- even though it is non-authoritative — nothing records which definition produced those keys —
    -- so the shadow state must carry its schema version to be worth anything at all.
    --
    -- Permits:  {}     / NULL     / rev 0     legacy, not adopted
    --           {}     / schema 1 / rev 0     staged schema, empty
    --           {...}  / schema 1 / rev 0     future D5 non-authoritative shadow
    --           {...}  / schema 1 / rev 1+    adopted generic configuration
    -- Rejects:  {...}  / NULL     / rev 0     non-empty and uninterpretable
    ADD CONSTRAINT connectors_configuration_without_schema_is_empty
        CHECK (configuration_schema_version IS NOT NULL
               OR configuration = '{}'::jsonb),

    -- An epoch that was never reached cannot have been verified. NULL means nothing generic has
    -- been verified; 0 is NOT used for that, because 0 is a real epoch value meaning "generic
    -- persistence not yet authoritative" and overloading it would make the two indistinguishable.
    ADD CONSTRAINT connectors_verified_revision_range
        CHECK (verified_configuration_revision IS NULL
               OR (verified_configuration_revision > 0
                   AND verified_configuration_revision <= configuration_revision));

-- ─────────────────────────────────────────────────────────────────────────────
-- Documentation
-- ─────────────────────────────────────────────────────────────────────────────

COMMENT ON COLUMN connectors.configuration IS
    'Non-secret configuration of THIS connector instance: a flat JSON object mapping declared '
    'field keys to string/integer/boolean scalars. NEVER contains a secret - credentials live only '
    'in Vault, reached through credential_ref. Emptiness here is NOT proof of "unconfigured"; an '
    'adapter whose fields are all secret or all optional is fully configured with {}. '
    'configuration_revision carries that distinction.';

COMMENT ON COLUMN connectors.configuration_schema_version IS
    'Version of the ADAPTER CONFIGURATION DEFINITION that `configuration` conforms to. NULL means '
    'generic configuration has never been adopted (legacy). Never auto-changed by deploying new '
    'application code: a row stamped 1 stays 1 when a provider moves to 2, and becomes '
    'migration-required until a deliberate update. This is NOT connectors.version, which holds the '
    'source product version such as Odoo "17.0".';

COMMENT ON COLUMN connectors.configuration_revision IS
    'Monotonic per-instance configuration EPOCH / optimistic-concurrency token. Advanced by '
    'accepted non-secret configuration writes, and advanced BEFORE a secret mutation is attempted '
    'so that prior verification becomes stale before the credential can change. A failed '
    'downstream secret mutation may therefore consume an epoch without changing the effective '
    'secret: this is deliberate and conservative, and GAPS ARE EXPECTED. It is NOT a count of '
    'successful changes. Never decremented, and never chosen by application code - PostgreSQL '
    'increments it inside a compare-and-set UPDATE. 0 means generic configuration persistence is '
    'not yet authoritative for this connector, NOT that the connector is unconfigured.';

COMMENT ON COLUMN connectors.verified_configuration_revision IS
    'The EXACT configuration_revision that most recently passed verification. NULL = none ever; '
    'never 0. Written only by a compare-and-set requiring the stored epoch to still equal the '
    'tested one, so a slow test-connection cannot certify a newer configuration. Deliberately NOT '
    'cleared when configuration changes: the epoch moves past it, current verification becomes '
    'stale by derivation, and the record of what was last proven good survives. Unrelated to '
    'health_status - a healthy connector is not a verified one.';
