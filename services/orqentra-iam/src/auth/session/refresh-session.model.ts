/**
 * Represents a refresh token session as stored in the `user_sessions` table.
 *
 * Security properties enforced by this model:
 * - refreshTokenHash is an Argon2id hash — the plaintext token is never stored.
 * - The plaintext token is issued once in an HttpOnly Secure cookie and never
 *   read back from the database.
 * - Sessions are invalidated by setting revokedAt (soft revoke), not by deletion.
 *   This preserves the audit trail.
 * - Expired/revoked sessions are cleaned up by a scheduled job.
 *
 * Full implementation is in Stream 2 (auth login + refresh endpoints).
 */
export interface RefreshSession {
  id: string;
  userId: string;
  organizationId: string;
  /** Argon2id hash of the opaque refresh token. Never the plaintext token. */
  refreshTokenHash: string;
  issuedAt: Date;
  expiresAt: Date;
  revokedAt: Date | null;
  ipAddress: string | null;
  userAgent: string | null;
}

/**
 * Input for creating a new session after successful authentication.
 * refreshTokenHash must be computed by the caller before passing here.
 */
export interface CreateRefreshSessionInput {
  userId: string;
  organizationId: string;
  refreshTokenHash: string;
  expiresAt: Date;
  ipAddress: string | null;
  userAgent: string | null;
}
