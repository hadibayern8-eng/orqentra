import { registerDecorator, ValidationOptions } from 'class-validator';

/**
 * PostgreSQL's canonical `uuid` textual form: 8-4-4-4-12 hexadecimal, case-insensitive.
 *
 * Deliberately does NOT require an RFC 4122 version nibble. `@IsUUID()` enforces a version, so
 * it rejects perfectly valid PostgreSQL uuid values whose 13th hex digit is not 1-5 — including
 * Orqentra's established development organization identifiers such as
 * `00000000-0000-0000-0000-000000000001`, which are already seeded and referenced throughout the
 * development and integration environment. Reseeding those identifiers to satisfy a validator
 * would be the wrong fix: they are real, stored, PostgreSQL-valid values.
 */
const POSTGRES_UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function isPostgresUuid(value: unknown): value is string {
  return typeof value === 'string' && POSTGRES_UUID.test(value);
}

/**
 * Validates that a value is a well-formed PostgreSQL UUID.
 *
 * This is a FORMAT check only. For an organization identifier it establishes nothing about
 * authority: the value remains a selector, and an active `organization_memberships` row is the
 * only thing that turns it into proof of membership. Never treat passing this validator as
 * authorization.
 */
export function IsPostgresUuid(validationOptions?: ValidationOptions) {
  return function (object: object, propertyName: string): void {
    registerDecorator({
      name: 'isPostgresUuid',
      target: object.constructor,
      propertyName,
      options: validationOptions,
      validator: {
        validate: (value: unknown) => isPostgresUuid(value),
        defaultMessage: () => `${propertyName} must be a valid UUID`,
      },
    });
  };
}
