/**
 * The generic connector configuration contract, as the API actually returns it.
 *
 * SOURCE-AGNOSTIC BY CONSTRUCTION. Nothing here names Odoo. The editor is built from the schema the
 * server describes, so a second connector needs no frontend change — which is the whole reason the
 * Odoo-specific configure form is being retired rather than generalised in place.
 *
 * WHAT IS DELIBERATELY ABSENT, and must stay absent: the credential reference, any Vault path or
 * version, pending mutation ids, the legacy `_odoo_config` snapshot, the runtime hints, and above
 * all any secret VALUE. The server does not send them; there is no field here for one to land in.
 */

/** Scalar shapes the backend schema declares. */
export type ConfigurationFieldType = 'String' | 'Integer' | 'Boolean' | 'Uri' | 'Enum';

export interface ConfigurationFieldConstraints {
  min_length?: number | null;
  max_length?: number | null;
  minimum?: number | null;
  maximum?: number | null;
  pattern?: string | null;
  allowed_uri_schemes?: string[] | null;
}

export interface ConfigurationField {
  key: string;
  label: string;
  description?: string | null;
  type: ConfigurationFieldType;
  required: boolean;
  /** Secret is a CHARACTERISTIC of a field, not a separate type — mirroring the backend. */
  secret: boolean;
  allowed_values?: string[] | null;
  default?: unknown;
  group?: string | null;
  order?: number | null;
  advanced?: boolean | null;
  constraints?: ConfigurationFieldConstraints | null;
}

export interface ConfigurationSchemaResponse {
  connector_id: string;
  source_system: string;
  schema_version: number;
  configuration_schema_version: number | null;
  adoption_state: AdoptionState;
  fields: ConfigurationField[];
}

/**
 * WHO OWNS this connector's configuration. Six values, derived server-side from the connector's own
 * row — the dashboard renders this, it does not compute it.
 *
 * `recovery_required` is a SEPARATE boolean that overlays these, because a connector can be
 * generic_active AND blocked by a pending credential change, and an operator needs to see both.
 */
export type AdoptionState =
  | 'legacy_managed'
  | 'legacy_adoption_candidate'
  | 'generic_initial_unverified'
  | 'generic_unverified_update'
  | 'generic_active'
  | 'unconfigured';

/** What a read could determine about stored secrets — never anything about the material itself. */
export type SecretsStatus =
  | 'available'
  | 'not_configured'
  | 'unavailable'
  | 'credential_reference_invalid'
  | 'recovery_required';

/** Structurally incapable of carrying a secret: there is a `configured` flag and nothing else. */
export interface SecretState {
  key: string;
  configured: boolean;
}

export interface ConfigurationResponse {
  connector_id: string;
  source_system: string;
  provider_schema_version: number;
  configuration_schema_version: number | null;
  configuration_revision: number;
  verified_configuration_revision: number | null;
  configuration_verified: boolean;
  adoption_state: AdoptionState;
  recovery_required: boolean;
  values: Record<string, unknown>;
  secrets_status: SecretsStatus;
  secrets: SecretState[] | null;
}

/** Configuration plus the ETag it must be written back with. */
export interface ConfigurationWithETag {
  configuration: ConfigurationResponse;
  /** The exact `cfg-1:<revision>` tag the server sent. Echoed verbatim as If-Match. */
  etag: string | null;
}

/**
 * EXPLICIT SECRET INTENT. The three actions exist so that "the user did not type anything" and
 * "the user wants this removed" can never be confused — which is exactly what an omitted field
 * would leave ambiguous.
 */
export type SecretAction = 'retain' | 'set' | 'clear';

export interface SecretWrite {
  key: string;
  action: SecretAction;
  /** Present ONLY for `set`. The server rejects a value on retain or clear. */
  value?: string;
}

export interface ConfigurationWriteRequest {
  schema_version: number;
  values: Record<string, unknown>;
  secrets?: SecretWrite[];
}

/** A field-scoped validation failure, as the server reports it. */
export interface ConfigurationFieldError {
  code: string;
  message: string;
  field?: string | null;
}
