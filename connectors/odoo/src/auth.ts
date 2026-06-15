/**
 * Odoo credential retrieval.
 *
 * Credentials are fetched from Vault at runtime for each request.
 * They are NEVER cached in memory beyond the single call that uses them.
 * The `credential_ref` from connector.manifest.json is the Vault path.
 */

export interface OdooCredentials {
  url: string;
  database: string;
  apiKey: string;
}

/**
 * Fetches Odoo credentials from Vault using the connector's credential_ref.
 *
 * @param vaultRef - Vault path from connector registration, e.g.
 *   vault://orqentra/connectors/odoo/{organization_id}/credentials
 * @returns Resolved credentials for the current request only.
 *
 * TODO: implement Vault HTTP API call using the platform Vault client.
 * The caller is responsible for not storing the returned object beyond the request.
 */
export async function resolveCredentials(vaultRef: string): Promise<OdooCredentials> {
  // Placeholder — real implementation calls the Vault API
  // and returns the parsed secret fields.
  throw new Error(
    `resolveCredentials: not implemented. Vault ref: ${vaultRef}. ` +
      'Implement using the platform Vault client before deploying.',
  );
}
