-- V031: retire the legacy connector_secrets table (Vault Phase D).
--
-- connector_secrets (V021) stored AES-GCM-encrypted connector credentials in PostgreSQL. Since
-- Phase D the API reads and writes connector credentials ONLY through HashiCorp Vault, contains
-- no PostgresSecretStore and no AES encryptor, and never touches this table.
--
-- THIS MIGRATION DELETES NOTHING.
--
-- It is a GUARDED drop: if any legacy row still exists, the migration ABORTS and leaves the table
-- and every row untouched. Destroying a credential that was never migrated to Vault would be
-- unrecoverable, so the operator must retire rows explicitly and verifiably first, using:
--
--     tools/OrqentraConnectorSecretMigration
--         retire            (dry run  - verifies each row against Vault, deletes nothing)
--         retire --yes      (destructive - deletes only rows proven byte-identical to Vault)
--
-- That tool decrypts each legacy value, reads the canonical Vault secret with the migration
-- identity, and compares them in memory with a fixed-time comparison. It refuses on any mismatch,
-- missing reference, missing Vault secret, or ownership error.
--
-- V021 is applied history and is NEVER rewritten.

DO $$
DECLARE
    legacy_rows BIGINT;
BEGIN
    -- Idempotent/no-op when the table is already gone (fresh installs that ran V021..V031 in one
    -- chain still see it, so this is mainly for re-entrant or partially-upgraded environments).
    IF to_regclass('public.connector_secrets') IS NULL THEN
        RAISE NOTICE 'connector_secrets is already absent - nothing to retire.';
        RETURN;
    END IF;

    EXECUTE 'SELECT count(*) FROM public.connector_secrets' INTO legacy_rows;

    IF legacy_rows > 0 THEN
        RAISE EXCEPTION
            'Refusing to drop connector_secrets: % legacy credential row(s) remain. '
            'Run the connector secret migration/retirement tool before upgrading: '
            'tools/OrqentraConnectorSecretMigration retire (dry run), then retire --yes. '
            'This migration never deletes credentials.',
            legacy_rows
            USING ERRCODE = 'raise_exception';
    END IF;

    -- Empty and verified: safe to drop. The tenant_isolation RLS policy and both indexes are
    -- removed with the table. connector_secrets has no foreign keys in either direction and no
    -- dependent views, functions or triggers.
    DROP TABLE public.connector_secrets;
    RAISE NOTICE 'connector_secrets was empty and has been dropped.';
END
$$;
