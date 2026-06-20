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

Structure placeholder — implementation begins at Build Step 3 per `/docs/02_BUILD_ORDER.md`.

The current TypeScript scaffold reflects an earlier **single-row `refreshTokenHash`** session design. That model is **superseded** by the approved target: a session family plus an **append-only refresh-token history** keyed by a `selector` with an Argon2id `secret` verifier, with replay detection, idle expiry, and absolute expiry. The approved target is **planned architecture only — not yet implemented**; its schema (a future shared-stream migration) has not been authored.
