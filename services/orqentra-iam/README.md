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
- Manages refresh-token session families with replay detection (HttpOnly Secure cookie)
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
| Refresh Token | Opaque `selector.secret`, Argon2id verifier — **implemented (V032)** | 7-day absolute, 12h idle (dev default) |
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
| Refresh session families + append-only history + replay detection | implemented (V032) |
| Atomic refresh rotation, deterministic under concurrency | implemented |
| Idle + absolute expiry (absolute never extends) | implemented |
| Logout revokes the whole family | implemented |
| Refresh token delivery | **HttpOnly cookie `orqentra_refresh`**, never in response JSON |

Deviations between this README's aspirational sections and the code, kept explicit so they are not mistaken for working features:

The session-family model described in the Authentication Flow section **is now implemented** (migration V032): a family root in `user_sessions` plus an append-only `session_refresh_tokens` history keyed by a non-secret `selector` with an Argon2id verifier, with atomic rotation, replay detection, family revocation, and both idle and absolute expiry. Refresh tokens travel only as the HttpOnly `orqentra_refresh` cookie.

Remaining deviation from the aspirational sections above: the idle window is a **12-hour development default** (`REFRESH_IDLE_TIMEOUT_MINUTES`), not the "7-day sliding" figure, and the absolute ceiling remains 7 days. Production durations require explicit approval. "Log out all devices" is not implemented.

### Configuration

`JWT_ISSUER` is **required** and must equal the API's `Jwt:Issuer`. For local development the pair is generated and loaded by `scripts/iam-jwt-keys.ps1`; the private key lives only in a DPAPI-protected file outside the repository and is never printed or committed.
