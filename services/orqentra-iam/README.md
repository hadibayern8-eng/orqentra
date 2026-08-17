# orqentra-iam

**Layer:** Ingestion  
**Language:** TypeScript / NestJS  
**Replicas:** 3

## Responsibility

All authentication and identity/session writes. `orqentra-iam` is the **sole writer** of `users` and session tables (`user_sessions`, plus the approved future refresh-token-history table), and it owns organization-membership writes, user activation/deactivation, and invitation acceptance. It is the only service that issues JWT access tokens (RS256); verification keys are distributed as a static PEM today, with a JWKS endpoint as the approved target for production key distribution (not yet implemented). `orqentra-api` only validates IAM-issued tokens.

## Capabilities

- Issues JWT access tokens (RS256, 15-minute expiry)
- Validates credentials using Argon2id password hashing
- Manages TOTP multi-factor authentication (mandatory for admin and executive roles)
- Manages refresh token sessions (7-day sliding, HttpOnly Secure cookie)
- Handles SSO/SAML/OIDC federation (Okta, Azure AD, Google Workspace, any SAML 2.0 / OIDC provider)
- Provides SCIM 2.0 endpoints for automated user provisioning from enterprise IdPs

## Authentication Flow

```
POST /v1/auth/login    → { access_token, expires_in: 900 } + Set-Cookie: orqentra_refresh
GET  /v1/events        → Authorization: Bearer {access_token}
POST /v1/auth/refresh  → { access_token } (cookie auto-sent, token rotated)
POST /v1/auth/logout   → session revoked and refresh cookie cleared
```

## Token Types

| Token | Format | Expiry |
|-------|--------|--------|
| Access Token | JWT RS256 | 15 minutes |
| Refresh Token | Opaque `selector.secret`, Argon2id verifier (approved target — not yet implemented) | 7 days sliding |
| Machine Token | JWT RS256 | 1–730 days |
| Agent Certificate | X.509 mTLS | 1 year |

## Primary Dependencies

- PostgreSQL (users, user_sessions, organizations)
- Redis (session cache, rate limit counters)

## Status

**What is actually implemented today** (the capability list above is the target, not current state):

| Area | State |
|---|---|
| Org-admin registration, login, refresh, logout | implemented |
| Argon2id password hashing (64 MiB, t=3, p=1) | implemented |
| RS256 access tokens with `sub`/`org`/`role`/`platform_role`/`iss`/`jti` | implemented |
| Membership as authority for `org` + `role` | implemented |
| Registration creates the `organization_memberships` row | implemented |
| Refresh re-checks account activation and current membership | implemented |
| **MFA / TOTP** | **not implemented** — only the `users.mfa_secret` and `mfa_enabled` columns exist. `mfa_enabled = true` is currently enforced nowhere. |
| **Invitation acceptance** | **not implemented** — the `invitations` table exists but no service writes it |
| **Password reset / recovery** | **not implemented**; no email infrastructure exists |
| **Activation / deactivation endpoints** | **not implemented** — the column exists and login/refresh honour it |
| **SSO / SAML / OIDC, SCIM** | **not implemented** |
| **JWKS** | **not implemented** — verification keys are distributed as a static PEM |
| Refresh token delivery | **JSON response body**, not an HttpOnly cookie (see below) |

Two documented gaps between this README's aspirational sections and the code, kept explicit so they are not mistaken for working features:

- The Authentication Flow block shows `Set-Cookie: orqentra_refresh`. The implementation returns the refresh token in the JSON body. Moving to an HttpOnly Secure cookie is pending and is a prerequisite for frontend auth.
- "7-day sliding" describes the target. The implementation uses a fixed 7-day absolute expiry with **no idle expiry**.

The current TypeScript scaffold reflects an earlier **single-row `refreshTokenHash`** session design. That model is **superseded** by the approved target: a session family plus an **append-only refresh-token history** keyed by a `selector` with an Argon2id `secret` verifier, with replay detection, idle expiry, and absolute expiry. The approved target is **planned architecture only — not yet implemented**; its schema (a future shared-stream migration) has not been authored. Concurrent refresh is likewise not yet deterministic.

### Configuration

`JWT_ISSUER` is **required** and must equal the API's `Jwt:Issuer`. For local development the pair is generated and loaded by `scripts/iam-jwt-keys.ps1`; the private key lives only in a DPAPI-protected file outside the repository and is never printed or committed.

The current TypeScript scaffold reflects an earlier **single-row `refreshTokenHash`** session design. That model is **superseded** by the approved target: a session family plus an **append-only refresh-token history** keyed by a `selector` with an Argon2id `secret` verifier, with replay detection, idle expiry, and absolute expiry. The approved target is **planned architecture only — not yet implemented**; its schema (a future shared-stream migration) has not been authored.
