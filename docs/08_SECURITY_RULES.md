# 08 — Security Rules

Security requirements for all Orqentra services, APIs, and infrastructure.

Source: Section 14 of `/docs/Orqentra_Master_Documentation.md`.

---

## Non-Negotiable Rules

These rules apply everywhere with no exceptions:

| Rule | Detail |
|------|--------|
| No hardcoded secrets | Never hardcode credentials, API keys, tokens, tenant IDs, passwords, or connection strings in code or config files |
| Vault for connector credentials | Connector credentials stored only as Vault path references in PostgreSQL — never the credential value |
| No credential logging | Never log credentials, tokens, refresh tokens, Vault secrets, or sensitive payload data |
| RBAC on every endpoint | Every API endpoint enforces role + org + resource permissions via OPA |
| Tenant isolation everywhere | Every database query on tenant data includes `WHERE organization_id = $org_id`. Never return data across org boundaries. |
| Audit logging | Every significant user and system action is written to the immutable `audit_log` table |

---

## Web dashboard authentication

The dashboard authenticates against real `orqentra-iam`. It is no longer an anonymous client.

| Concern | Implementation |
|---|---|
| Access token | **Memory only** — a module-scoped variable. Never localStorage, sessionStorage, IndexedDB, or a cookie. Lost on reload by design. |
| Refresh token | **HttpOnly cookie only** (`orqentra_refresh`). Never returned in response JSON, never readable by JavaScript. |
| Bootstrap | On startup the app exchanges the refresh cookie for a new access token before rendering any protected page, so reload is transparent and no request fires anonymously. |
| Transport | One central authenticated client attaches `Authorization: Bearer …`. Resource modules never build the header themselves. |
| Refresh coordination | **Single-flight**: concurrent 401s share one in-flight refresh promise, with a single retry. This is a security requirement — independent refreshes would reuse a consumed token and the backend would correctly revoke the session family as a replay. |
| 401 vs 403 | 401 triggers refresh once. **403 does not** — a new token carries identical claims, so refreshing would burn a rotation and turn an authorization denial into an authentication loop. |
| Logout | Calls the real IAM logout endpoint; server-side family revocation is authoritative. Clearing local memory alone is not logout, and the UI warns rather than claiming success if the server call fails. |
| Organization context | `GET /v1/organizations/me`, resolved server-side from the token. |
| Tenant authority | Frontend tenant-resource calls send **no `organization_id`**. The only remaining `organizationId` in the UI is the login form's selector, which membership still has to authorize. |
| Route visibility | Navigation entries marked `platformOnly` are hidden unless the token carries `platform_role`. An organization role of `super_admin` does **not** satisfy it. This is **UX only** — `PlatformAdminPolicy` on the backend remains authoritative and answers 403 regardless of what the sidebar renders. |
| Sign-out control | The avatar menu's Sign Out calls the real IAM logout endpoint. If server-side revocation cannot be confirmed, local state is still cleared but the login page shows a warning — the user is never told their session was revoked when it was not. The menu shows the authenticated role rather than a fabricated display name, because the access token carries no name or email. |

### Known limitation — rapid navigation retry

Refresh-token rotation is **strict and fail-closed**: once token `A` has been consumed, any later
valid presentation of `A` is a replay and revokes the whole session family. This is intentional.

The consequence is that a browser can occasionally trip its own defence. A hard reload destroys
the JavaScript context, so the single-flight coordinator cannot span page loads. If a reload is
issued after the server has consumed `A` but before the browser commits the `Set-Cookie` for its
successor, the next load presents `A` again and the family is correctly revoked.

- **Ordinary single reload is reliable** — verified with 12 sequential rotations, all successful,
  family intact with exactly one active token.
- **Rapid repeated reloads can trip it.** This is a navigation/retry limitation of strict
  rotation, not a defect in the authentication implementation and not a regression.

A grace/overlap window was designed and **rejected**: allowing a consumed token brief reuse would
let an attacker holding the immediately previous token obtain a live descendant during the
interval. Fail-closed was chosen deliberately over that trade-off.

**Future design item — "Refresh request idempotency / navigation retry recovery."** The preferred
direction to investigate is a client-generated refresh-attempt identifier (retry nonce) letting
IAM distinguish retries of one logical refresh from independent reuse. It requires its own design
review covering reload persistence, multiple tabs, concurrent refresh, delayed responses, cookie
ordering, PostgreSQL serialization, replay semantics, and attacker analysis. Note that returning
the *same* successor is not available as a mechanism: only Argon2id verifiers are stored, never a
recoverable refresh secret.

### Backend legacy compatibility — STILL PRESENT

The frontend no longer depends on any of the following, but they have **not** been removed and are scheduled for a separate batch:

- `LegacyAnonymousTenantAccess` still exists.
- The `TenantOrganizationResolver` `?organization_id=` fallback still exists.
- `Auth:BypassSignatureValidation` is still enabled in the committed Development configuration.

Until those are retired, Development still *permits* anonymous tenant access even though nothing in the dashboard uses it.

## Tenant endpoint authentication

Every tenant-scoped API endpoint requires an authenticated caller. Requests without a valid token are rejected with **401 before any tenant database work is performed** — no tenant body, no configuration data, no 404-as-disclosure.

Two structural guarantees back this up in `orqentra-api`:

- **`TenantResourceAccess` policy** — applied to every tenant resource endpoint. It allows authenticated callers, and allows an anonymous caller *only* in the transitional development mode described below.
- **Fallback authorization policy** — any endpoint carrying no authorization attribute at all still requires an authenticated user. Forgetting an attribute can no longer publish an endpoint anonymously, which is precisely how several tenant endpoints previously became reachable without a token.

`/health` and `/health/ready` remain deliberately anonymous infrastructure endpoints.

### Organization authority

The organization is resolved in one place (`TenantOrganizationResolver`) with fixed precedence:

1. **Authenticated caller** → the JWT `org` claim is authoritative. Any client-supplied `?organization_id=` is **ignored**. An authenticated caller can never switch tenants via a query parameter.
2. **Anonymous caller in transitional development mode** → `?organization_id=` is accepted.
3. **Anything else** → fail closed.

An authenticated caller presenting a token with no `org` claim is rejected rather than falling through to the query parameter — otherwise any valid token could select an arbitrary tenant.

### Transitional development mode (temporary)

Anonymous tenant access is possible **only** when both conditions hold:

```
environment is Development or Test
AND  Auth:BypassSignatureValidation == true
```

Production cannot satisfy the environment half, so no configuration change alone can enable anonymous tenant access there. Independently, the application **refuses to start** if the bypass flag is set while running in Production. The two guards fail closed separately; neither depends on the other. The decision is resolved once at startup and never re-read per request, so a reloading configuration provider cannot flip it in a live process.

This mode exists for one reason: the web dashboard has **no IAM login yet** and currently calls the API with no `Authorization` header, passing `?organization_id=` instead. **It is transitional and will be removed once frontend IAM integration lands**, at which point the policy collapses to a plain authenticated-user requirement and the query-parameter fallback is deleted.

**The real IAM → API path now works and is proven**: IAM issues an RS256 token carrying `iss`, the API validates signature and issuer with the matching public key, and the `org` claim drives the PostgreSQL RLS context. It is exercised by starting the API with `Jwt:PublicKey` and `Jwt:Issuer` set and the bypass off.

The committed Development configuration still runs with the bypass on, because **frontend authentication does not exist yet** — the dashboard calls the API with no `Authorization` header. Removing the bypass and the query-parameter fallback happens after frontend IAM integration, not before.

## Membership and role authority

**`organization_memberships` is the authoritative source of organization membership and organization role.** `orqentra-iam` reads it on every login and every refresh, and is its only writer.

- `users.organization_id` and `users.role` are **transitional compatibility fields**. They are still written and still populated, but authentication no longer trusts them. They are not removed.
- `users.platform_role` remains the only source of the platform role. An organization-level `super_admin` never becomes a platform operator.
- The `organizationId` on a login request is a **selector, not proof**. A correct password alone is insufficient: an active membership for that organization must exist, or login fails closed with a generic error.
- **Refresh re-checks current authority** before issuing a new access token: the account must not be deactivated, and the membership must still be active. A deactivated account has its session revoked. A changed membership role appears in the very next refreshed token rather than persisting until re-login.

## Refresh session families

The single-hash session model is **retired** (V032). A login now creates a session **family**
(`user_sessions`) plus an **append-only refresh-token history** (`session_refresh_tokens`).

- **Token format** — `{selector}.{secret}`. The selector is a non-secret lookup value; only an
  Argon2id verifier of the secret is stored. Plaintext refresh credentials never reach the
  database or the logs. The selector is independent of the session id, so the token discloses
  nothing about the session.
- **Atomic rotation** — locating the token, replay detection, expiry checks, secret
  verification, the account/membership re-check, and appending the successor all happen in one
  transaction, with `SELECT … FOR UPDATE` on the token row. Two concurrent refreshes of the same
  token cannot both succeed: exactly one rotates and the other is classified as a replay. There
  is no `token A → {B, C}` fan-out.
- **Replay detection** — history rows are never deleted or overwritten, so an already-consumed
  token stays recognisable. Presenting one revokes the **entire family**, including the
  legitimate descendant. That is deliberate: once a token has demonstrably leaked, the attacker
  may hold the newer one, so ending the session is the only safe outcome.
- **Idle and absolute expiry** — a refresh advances `last_activity_at` but **never** extends
  `absolute_expires_at`, so a session cannot be kept alive indefinitely by using it.
- **Logout** revokes the family in the database. Clearing the browser cookie alone is not
  logout; every issued token in the family is invalidated.

`user_sessions.refresh_token_hash` is retained nullable and marked legacy for one release. New
code never reads or writes it. **Migrating to V032 invalidates any pre-existing session** — an
Argon2id hash cannot be reinterpreted as a family member — so affected users must log in again.
This was verified safe before application: the table held zero rows.

### Refresh transport

The refresh token is delivered **only** as an HttpOnly cookie (`orqentra_refresh`) and is
**never** returned in response JSON. Login and refresh return the access token and its expiry;
the refresh credential is invisible to JavaScript, so an XSS cannot exfiltrate it.

| Attribute | Value |
|---|---|
| `HttpOnly` | always |
| `Secure` | on by default; disabled only by the exact literal `REFRESH_COOKIE_SECURE=false` for a local HTTP dev origin |
| `SameSite` | `Strict` |
| `Path` | `/v1/auth` — ordinary resource calls never carry the refresh credential |
| `Domain` | host-only, never shared with sibling subdomains |

**CSRF.** `SameSite=Strict` is what addresses CSRF on the cookie-authenticated refresh and logout
endpoints, and it is viable only because Orqentra is same-site: in development the dashboard and
IAM are both on `localhost` (differing ports do not make a request cross-site), and in production
Kong is the documented single entry point. **If the deployment ever becomes genuinely cross-site,
`Strict` stops working and a dedicated CSRF mechanism is required — relaxing this to
`SameSite=None` without one would reintroduce the exposure.**

CORS uses an explicit origin allowlist with `credentials: true`. A wildcard origin is never used:
browsers reject it with credentials, and it would expose the refresh cookie to any site.

Still pending, deliberately out of scope: "log out all devices", MFA, invitation acceptance, and
the `orqentra_iam` least-privilege database role — IAM still connects as the privileged
development role, so its RLS posture is proven by a disposable restricted-role test rather than
by its runtime identity.

### Organization identifiers

Organization ids are validated as **PostgreSQL UUID text** (8-4-4-4-12 hex), not as
RFC-versioned UUIDs. `@IsUUID()` requires a version nibble and therefore rejected established
seeded identifiers such as `00000000-0000-0000-0000-000000000001`, which are real stored values.
The shared `IsPostgresUuid` validator accepts them and normal v4 alike while still rejecting
malformed text. It is a **format** check only: the organization id remains a selector, and an
active `organization_memberships` row is the only thing that confers authority.

## JWT contract

| Claim | Source | Notes |
|---|---|---|
| `sub` | `users.id` | |
| `org` | **verified membership** `organization_id` | never `users.organization_id` |
| `role` | **verified membership** `role` | never `users.role` |
| `platform_role` | `users.platform_role` | emitted **only** when held; absent otherwise |
| `iss` | `JWT_ISSUER` (IAM) / `Jwt:Issuer` (API) | must match exactly |
| `jti` | random UUID per issuance | |
| `iat`, `exp` | 15-minute access token | |

Signed **RS256**; the algorithm is pinned on both sides and must never be widened. No `aud` claim is emitted: Orqentra has not defined an approved audience value, so the API leaves audience validation disabled rather than validating an invented one. Adopting an audience is a deliberate future decision.

Never place passwords, refresh tokens, MFA secrets, Vault references, or any other secret in a JWT claim.

### Signing keys

IAM holds the RSA **private** key and is the sole issuer. The API receives the **public** key only and never mints tokens. For local development, `scripts/iam-jwt-keys.ps1` generates the pair and stores it DPAPI-encrypted under the user profile, outside the repository; the private PEM is never printed or committed. **That is a development workflow only** — production signing-key custody belongs in a real key manager with rotation and audit.

## Authentication & Authorization

- **JWT RS256** access tokens — 15-minute expiry. Issued only by `orqentra-iam`.
- **HttpOnly Secure cookie** for refresh tokens — never accessible from JavaScript.
- **TOTP MFA** mandatory for all `admin` and `executive` role accounts — enforced at org policy level.
- **OPA** (Open Policy Agent) at the API gateway (Kong) is the **primary** edge enforcement for role + org + resource authorization. Gateway fails closed (DENY) if OPA is unavailable.
- **Defense in depth** — `orqentra-iam` and `orqentra-api` each independently validate the JWT signature and claims, the organization (tenant) context, and authorization as applicable. Backend authorization is never delegated wholly to Kong/OPA.
- **mTLS** for Native Agent connections to `orqentra-ingest`.
- **Istio mTLS** between all internal services — zero-trust network; no implicit trust.

---

## Token Storage Rules

| Token Type | Allowed Storage | Forbidden Storage |
|-----------|----------------|------------------|
| Access Token | JavaScript memory only | localStorage, sessionStorage, cookies |
| Refresh Token | HttpOnly Secure cookie | JavaScript memory, localStorage |
| Machine Token | Environment variable / Key Vault | Code, config files, version control |
| Agent Certificate | Agent binary (pinned) | Shared file systems |

---

## Network Security

- **TLS 1.3** on all external connections. TLS 1.2 minimum for legacy systems.
- **Istio service mesh** enforces mTLS between all internal pods — cleartext inter-service traffic is rejected.
- **Kong gateway** is the single entry point for all external traffic. Internal services are not exposed.
- **VPC** with private subnets for all databases and internal services. Only the gateway and load balancers in public subnets.

---

## Encryption

- **In transit:** TLS 1.3 everywhere
- **At rest:** AES-256 for all databases, S3, and backups
- **Key management:** Orqentra manages encryption keys on behalf of tenants by default. BYOK via AWS KMS is designed and ready — available for Enterprise tier.
- **Connector credentials:** Encrypted in HashiCorp Vault using Vault's transit secrets engine.

---

## Tenant Isolation

| Layer | Mechanism |
|-------|-----------|
| PostgreSQL | Row-Level Security (RLS) policies — every table with tenant data has an RLS policy |
| ClickHouse | Per-org user with `max_concurrent_queries` + `max_execution_time` + row policies |
| Kafka | Per-org byte-rate quotas (1 MB/s Starter, 10 MB/s Growth). Dedicated topics for Enterprise. |
| Redis | Per-org memory budget with key TTL discipline. All keys namespaced by `org_id`. |
| Pinecone | Per-org vector count limit. All queries filtered by `organization_id` metadata. |
| Neo4j | Dedicated instance for Enterprise tier. AGE namespace per org for Starter/Growth. |

---

## Database Roles (Target Production Model)

PostgreSQL access uses separate, least-privilege roles. These are the **approved target**.

**`orqentra_api` is now the live runtime identity for `orqentra-api` on the local database.** The API connects as `orqentra_api` (`SUPERUSER=false`, `BYPASSRLS=false`, `CREATEDB=false`, `CREATEROLE=false`, no role memberships, no table ownership, no `CREATE` on `public`) and is fully subject to Row-Level Security. The transitional superuser role `orqentra_dev` remains the schema owner and migration/operator identity only — it is no longer an application runtime identity.

`orqentra_iam`, `orqentra_auth` and `orqentra_migrator` remain approved-but-not-yet-created; they are required only for the deferred IAM/auth-function work.

| Role | Type | Purpose |
|------|------|---------|
| `orqentra_iam` | runtime (login) | `orqentra-iam` runtime. Non-superuser, no BYPASSRLS. Narrowly allowed to execute IAM auth functions and write identity/session records. |
| `orqentra_api` | runtime (login) | `orqentra-api` runtime. Non-superuser, no BYPASSRLS. No cross-tenant auth-function execution. |
| `orqentra_auth` | NOLOGIN owner | Owns the hardened `SECURITY DEFINER` auth functions. |
| `orqentra_migrator` | deployment | Flyway/deployment role only. |

**No service may run with `SUPERUSER` or `BYPASSRLS` in production.** Runtime roles are subject to Row-Level Security; tenant isolation is enforced by RLS, never bypassed.

### Applying the runtime grant model

Role creation and runtime grants are applied **out-of-band by a privileged operator, never by Flyway** (see `migrations/postgresql/README.md`). The versioned grant model for `orqentra_api` is:

```
infra/docker/postgres/operator/orqentra_api_grants.sql
```

It is declarative and idempotent: it revokes the role's table privileges in `public`, then grants back exactly the approved matrix, so re-running it also removes privilege drift. It refuses to run if the role is `SUPERUSER` or has `BYPASSRLS`, contains no password or secret, and never grants `ALL`, changes ownership, or creates roles. The runtime password is supplied out-of-band through `ORQENTRA_PG_APP_PASSWORD` and appears in no file in this repository.

Two tables are intentional exceptions worth stating explicitly:

- **`audit_log` is INSERT-only** for `orqentra_api` — no `SELECT`, `UPDATE` or `DELETE`. Audit immutability is enforced by privilege, not convention.
- **`organizations` has no RLS policy.** This is a deliberate, pinned exception: the only organization routes are `GET /v1/organizations/me` and `PATCH /v1/organizations/me/settings`, which resolve the organization from the authenticated JWT and never from client input. Isolation is enforced at the API resource-authorization layer, and a test pins the exception so it cannot change silently.

### Rollback

If the restricted runtime role must be backed out, the **only** permitted rollback is to temporarily launch the API under the previous privileged development identity:

```
.\scripts\run-api-local.ps1 -PostgresUser orqentra_dev
```

(supplying that role's password through `ORQENTRA_PG_APP_PASSWORD`). This is a launch-time change only and leaves the database security model untouched.

Rollback must **never** disable Row-Level Security, grant `BYPASSRLS` or `SUPERUSER`, alter or drop an RLS policy, or transfer table ownership to a runtime role. Any of those would silently remove tenant isolation for every service, not just the one being rolled back. If the restricted role cannot serve a code path, the correct response is to fix the grant matrix for that specific path — with a reviewed code path to justify it — not to re-privilege the runtime.

---

## Audit Logging

Every audit log entry must include:
- `actor_user_id` (null for system actions)
- `action` (machine-readable, e.g., `connector.created`, `user.role_changed`)
- `resource_type` and `resource_id`
- `changes` (before/after for mutations)
- `ip_address`
- `created_at` (immutable — no update or delete on audit_log table)

AI audit entries additionally include:
- Input event IDs
- Retrieved KB entries
- Graph context summary
- Model name and version
- Prompt template version
- Confidence score
- Full output

Retention: 7 years (subject to legal review per jurisdiction — see master documentation Section 14).

---

## GDPR Deletion (72-hour SLA)

Deletion order from request receipt:

1. PostgreSQL — `DELETE WHERE organization_id = $org`
2. ClickHouse — `DROP PARTITION` per-org per-month
3. Neo4j/AGE — `DETACH DELETE` all nodes for org
4. Redis — `SCAN + DEL` all `orqentra:*:{org_id}:*` keys
5. Pinecone — `deleteMany` by `organization_id` filter
6. S3 — `aws s3 rm` prefix recursive
7. Kafka — log compaction removes org records within retention window

The audit trail of the deletion operation itself is retained.

---

## Compliance Targets

| Framework | Applicability |
|-----------|--------------|
| GDPR | EU clients — data residency, right to deletion, consent |
| SOC 2 Type II | US enterprise clients |
| ISO 27001 | Global enterprise standard |
| PDPL | Saudi Arabia clients |
| DIFC / ADGM | UAE financial services clients |
| HIPAA | Healthcare clients |

---

## Employee Intelligence Safeguards

Any feature that analyzes employee-level data (Slack activity, email patterns, workload) requires:
- Explicit org-level consent configuration
- Per-employee transparency notification
- Data minimization — aggregate signals only, never raw message content stored
- GDPR-compliant deletion when employee data is deleted
