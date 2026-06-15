-- V021: connector_secrets — encrypted secret storage per connector per tenant.
--
-- encrypted_value stores AES-GCM ciphertext (format: v1:<base64(nonce||ciphertext||tag)>).
-- Raw secrets are never stored. Encryption is handled exclusively by the API layer.
-- RLS enforces tenant isolation using the same pattern as all other tenant tables.
-- The scheduler queries secrets via the org-scoped GetSecretAsync path (not BYPASSRLS).

CREATE TABLE connector_secrets (
    secret_id          UUID        NOT NULL DEFAULT gen_random_uuid() PRIMARY KEY,
    organization_id    UUID        NOT NULL,
    connector_id       UUID        NOT NULL,
    secret_name        TEXT        NOT NULL,
    encrypted_value    TEXT        NOT NULL,
    encryption_version TEXT        NOT NULL DEFAULT 'v1',
    created_at         TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at         TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT uq_connector_secret UNIQUE (organization_id, connector_id, secret_name)
);

ALTER TABLE connector_secrets ENABLE ROW LEVEL SECURITY;
ALTER TABLE connector_secrets FORCE ROW LEVEL SECURITY;

CREATE POLICY tenant_isolation ON connector_secrets
  AS PERMISSIVE FOR ALL
  USING      (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID)
  WITH CHECK (organization_id = NULLIF(current_setting('app.current_organization_id', TRUE), '')::UUID);
