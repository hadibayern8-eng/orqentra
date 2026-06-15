# orqentra-iam

**Layer:** Ingestion  
**Language:** TypeScript / NestJS  
**Replicas:** 3

## Responsibility

All authentication and session management. The only service that writes to the `users` and `user_sessions` PostgreSQL tables.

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
POST /v1/auth/logout   → session deleted, cookie cleared
```

## Token Types

| Token | Format | Expiry |
|-------|--------|--------|
| Access Token | JWT RS256 | 15 minutes |
| Refresh Token | Opaque (SHA-256 hashed) | 7 days sliding |
| Machine Token | JWT RS256 | 1–730 days |
| Agent Certificate | X.509 mTLS | 1 year |

## Primary Dependencies

- PostgreSQL (users, user_sessions, organizations)
- Redis (session cache, rate limit counters)

## Status

Structure placeholder. Implementation begins at Build Step 3 per `/docs/02_BUILD_ORDER.md`.
