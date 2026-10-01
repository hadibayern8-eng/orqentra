/**
 * RUNTIME EVENT-TYPE ENFORCEMENT, E3 — orqentra-validate's MANDATORY database configuration, validated before Nest
 * is created.
 *
 * Declaration enforcement is not optional, so neither is its configuration: a missing or malformed value stops the
 * process. There is no default, no fallback role, no permissive fallback lookup and no tracked credential.
 *
 *   POSTGRES_HOST / POSTGRES_PORT / POSTGRES_DB / POSTGRES_USER / POSTGRES_PASSWORD
 *       a DIRECT LOGIN for the connector-contract read. POSTGRES_USER must be EXACTLY orqentra_validate — never the
 *       schema owner, never another runtime role.
 *
 * Every refusal names the VARIABLE, never its value: a host, a user or a password must not surface in a startup log.
 */
export const VALIDATE_DATABASE_ROLE = 'orqentra_validate';

export interface ValidateDatabaseConfig {
  readonly host: string;
  readonly port: number;
  readonly database: string;
  readonly user: typeof VALIDATE_DATABASE_ROLE;
  readonly password: string;
}

/** A startup refusal. The message names requirements only — never a configured value. */
export class ValidateStartupError extends Error {
  constructor(message: string) {
    super(message);
    this.name = 'ValidateStartupError';
  }
}

const nonEmpty = (value: string | undefined): value is string => typeof value === 'string' && value.length > 0;

export function loadValidateEnv(env: NodeJS.ProcessEnv): ValidateDatabaseConfig {
  const invalid: string[] = [];

  const host = env.POSTGRES_HOST;
  if (!nonEmpty(host)) invalid.push('POSTGRES_HOST');

  // Digits only, then a range check: no coercion of '', ' 5432', '5432abc' or '0x1538'.
  const portText = env.POSTGRES_PORT;
  const port = typeof portText === 'string' && /^[0-9]{1,5}$/.test(portText) ? Number(portText) : NaN;
  if (!(Number.isInteger(port) && port >= 1 && port <= 65535)) invalid.push('POSTGRES_PORT');

  const database = env.POSTGRES_DB;
  if (!nonEmpty(database)) invalid.push('POSTGRES_DB');

  if (env.POSTGRES_USER !== VALIDATE_DATABASE_ROLE) invalid.push('POSTGRES_USER');

  const password = env.POSTGRES_PASSWORD;
  if (!nonEmpty(password)) invalid.push('POSTGRES_PASSWORD');

  if (invalid.length > 0) {
    throw new ValidateStartupError(
      `orqentra-validate configuration is missing or invalid: ${invalid.join(', ')}. ` +
        `POSTGRES_USER must be ${VALIDATE_DATABASE_ROLE}.`,
    );
  }

  return Object.freeze({
    host: host as string,
    port,
    database: database as string,
    user: VALIDATE_DATABASE_ROLE,
    password: password as string,
  });
}
