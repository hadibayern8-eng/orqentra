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

### Backend legacy compatibility — REMOVED (Batch C2)

The transitional compatibility layer is gone. Not disabled by default, not gated behind an environment check — **deleted**, so there is no code path left for a configuration mistake to reach:

- `LegacyAnonymousTenantAccess` and the `TenantResourceAccess` policy no longer exist.
- The `TenantOrganizationResolver` `?organization_id=` fallback no longer exists, and no controller action binds an `organization_id` parameter.
- `Auth:BypassSignatureValidation` is not read anywhere. Setting it has no effect in any environment.

## Tenant endpoint authentication

Every tenant-scoped API endpoint requires an authenticated caller, in **every environment**. Requests without a valid token are rejected with **401 before any tenant database work is performed** — no tenant body, no configuration data, no 404-as-disclosure.

Authorization is now the standard ASP.NET model rather than a custom policy:

- **`[Authorize]` at controller level** on every tenant controller.
- **Fallback authorization policy** — any endpoint carrying no authorization attribute at all still requires an authenticated user. Forgetting an attribute cannot publish an endpoint anonymously, which is precisely how several tenant endpoints previously became reachable without a token.

`/health` and `/health/ready` remain deliberately anonymous infrastructure endpoints, opted out with explicit `[AllowAnonymous]`.

### Organization authority

The organization is resolved in one place (`TenantOrganizationResolver`) from exactly one source: the validated token's `org` claim.

- There is **no query parameter, header, or body field** that names a tenant. A client cannot express which organization it wants, so it cannot ask for the wrong one.
- An authenticated caller whose token carries no usable `org` claim is **rejected with 401**, never defaulted to a tenant. Any fallback would let a valid token reach an arbitrary organization — strictly worse than rejecting the token.
- `OrganizationContextMiddleware` publishes the resolved value for the log enricher, response envelopes, and the exception filter. It delegates to the resolver rather than re-deriving the claim, so there is only ever one answer to "which tenant is this request".

### JWT verification — no bypass exists

Tokens are issued exclusively by `orqentra-iam` (RS256) and verified by `orqentra-api` with the matching **public** key. The API never holds private signing material and never mints tokens.

- `ValidAlgorithms` is pinned to `RS256`. A second algorithm would permit downgrade; `none` would make signatures optional.
- Issuer validation is on and `ClockSkew` is zero.
- The API **refuses to start** without `Jwt:PublicKey` and `Jwt:Issuer`, and refuses to start on a malformed PEM. A service that boots without usable authentication configuration is worse than one that will not boot, because it looks healthy while authenticating nobody correctly.

`AuthBypassRemovedTests` asserts this from the outside: it sets the old flag, presents the exact `alg:none` token shape the bypass used to accept, and requires a 401.

### Audience and principal class — CURRENT STATE

Every token `orqentra-iam` mints carries `aud` (the services it may be presented to) and `token_use` (the kind of caller). **Both human resource servers now enforce both claims.**

| | Mints `aud` + `token_use` | Validates `aud` | Validates `token_use` |
|---|---|---|---|
| `orqentra-iam` | **yes** — on login, MFA verify and refresh alike | **yes** — requires `orqentra-iam` | **yes** — requires exactly `user` |
| `orqentra-api` | n/a — it never mints | **yes** — ordinal-exact custom `AudienceValidator` requiring `orqentra-api` | **yes** — requires exactly one `token_use` claim equal to `user` |
| `orqentra-ingest` | n/a | n/a — it validates no bearer token at all | n/a |

**`orqentra-api` now rejects a token that was not addressed to it, and a token of the wrong principal class, during AUTHENTICATION.** Wrong or missing audience → **401**. Wrong, missing or duplicated `token_use` → **401**. Never a 403: the rejection happens before a principal is constructed, so such a token cannot reach the `FallbackPolicy`, the organization context middleware or any handler — which matters because that policy admits any authenticated principal and would otherwise have let a wrong-resource token reach every endpoint carrying no explicit authorization attribute.

**The audience is matched as a COLLECTION, by a custom validator, and EXACTLY.** A human token names both `orqentra-api` and `orqentra-iam`; the API accepts it on membership — one of the token's audiences must be this service's own identity. That identity is a compiled protocol constant, deliberately not an environment variable: an operator must not be able to widen or re-aim what this API accepts. `ValidAudiences` listing a second resource would defeat the isolation and must never be introduced.

The matching is done by a custom `TokenValidationParameters.AudienceValidator`, **not** by the IdentityModel default matcher, and the custom validator is the load-bearing enforcement. `ValidateAudience = true` and `ValidAudience = orqentra-api` remain as declarative configuration and as the single place this service's identity is written down — the validator reads the accepted value from `ValidAudience` rather than repeating it — but the flag alone no longer decides the outcome: the custom validator runs regardless of it. Anyone reasoning about this boundary, or mutating it to test it, must target the validator.

**Comparison is ordinal, so a near miss is a miss.** `orqentra-api/`, `ORQENTRA-API`, `Orqentra-Api`, `orqentra-api ` and ` orqentra-api` are all rejected with **401**. The trailing-slash case is the one worth stating explicitly: IdentityModel's default audience matching treats a single trailing slash as insignificant, so under the default matcher `orqentra-api/` would have SATISFIED `orqentra-api`. Our resource identity is a protocol constant, not a URL, and has exactly one spelling. `IgnoreTrailingSlashWhenValidatingAudience = false` is also set as declarative defence in depth, though the custom validator is what enforces it.

**`token_use` is the class discriminator, and exactly one claim is required.** A JSON array claim materialises as one claim per element, so a token carrying `token_use: ["user","service"]` arrives as two claims; reading only the first would authenticate a machine credential as a human. The comparison is ordinal, so `User`, `USER` and `user ` are all rejected. Class is never inferred from `role`, `scope`, `platform_role` or the absence of service fields.

**A REJECTED AUDIENCE IS ATTACKER-CONTROLLED TEXT AND MUST NOT BE REPEATED BACK.** The audience is the one part of a refused token that the caller chose freely, and an unauthenticated caller can retry with any value at all. The default audience validator builds its rejection out of that value — `IDX10214: Audience validation failed. Audiences: '<whatever the caller sent>'` — and `JwtBearerHandler` then logs the resulting exception. Left alone, that lets an anonymous caller write text of their choosing into this service's authentication log, and (with the framework's default error-detail setting) have it returned to them in the challenge. The rule for the S1b audience path is therefore:

- the custom validator **throws its own** `SecurityTokenInvalidAudienceException` with a **fixed message**, `Token is not valid for this resource.`, and never interpolates the audiences, the token, the issuer, `org` or `sub`;
- `InvalidAudience` is deliberately **left unset** — populating it would put the caller's value straight back into the exception;
- the validator must **throw** rather than return `false`: returning `false` hands control back to the library, which raises `IDX10231` carrying the serialised audience list — the same disclosure by a different code path;
- a rejected audience value must appear in **neither** the authentication log, **nor** the response body, **nor** `WWW-Authenticate`.

**`JwtBearerOptions.IncludeErrorDetails = false`** closes the client half. At its default of `true` the handler renders the validation exception into `WWW-Authenticate`'s `error_description`; with it off, a 401 says only that the token was refused. Why is not the client's to learn from a challenge. This is a property of **this API's bearer scheme** — it is not a claim that IdentityModel failures are redacted platform-wide.

> **KNOWN DEBT — pre-existing framework authentication-log exposure (wrong issuer, expired token).** Measured during S1b verification: IdentityModel's **issuer** (`IDX10205`) and **lifetime** (`IDX10223`) failure messages still carry token-derived values into SERVER LOG text, and the issuer value is caller-supplied in the same way an audience is. This behaviour **predates S1b**, was **not introduced or worsened by it**, and is **not fixed by this slice**. It does not reach `WWW-Authenticate`, because `IncludeErrorDetails = false` covers the whole scheme. It is not excused by the values being non-secret. It remains separate API/framework authentication-log hardening debt, to be scheduled on its own — pre-existing, not Item 12 work, and not closed by the Item 12 closeout. It says nothing about `orqentra-ingest`.

**IAM's own protected routes are closed now.** `JwtStrategy` requires `aud` to contain `orqentra-iam` and `token_use` to equal `user`, both enforced by passport-jwt and `validate()` **during authentication** — before any guard, interceptor or authorization rule. An ingest service token presented to `/v1/auth/logout` or `/v1/auth/mfa/status` is a 401, not a later 403. `test/jwt-strategy.spec.ts` drives every case through the real passport chain over real HTTP.

**There is no compatibility path for pre-existing tokens.** A token minted before this change carries neither claim and is rejected by IAM's validator. Recovery is automatic and already built: `/v1/auth/refresh` is cookie-authenticated with no JWT guard, so an invalid access token cannot block it, and the replacement token carries the new claims. Refresh sessions, MFA sessions, session families and rotation are untouched.

**Deployment order is IAM first, then the API — never the reverse.** An API that required `aud` before IAM minted it would reject every token. The intermediate state (IAM updated, API not) is no less secure than the baseline: the extra claims are simply ignored by a validator that is not configured to read them.

> **PROMOTION SOAK — a deployment-runbook condition, not a test.** Promote the API-side enforcement to an environment only after the IAM change has been live there for at least one human access-token lifetime (`JWT_EXPIRES_IN`, default 900 s; two lifetimes recommended). After one lifetime every live token was minted by the new IAM, so enforcement produces no 401s at all rather than a recoverable burst. Skipping the soak is noisier, not unsafe — the dashboard's single-flight refresh recovers automatically.
>
> **THIS SOAK DOES NOT AUTHORIZE ENABLING THE SERVICE PRINCIPAL.** It is about human tokens only, and waiting it out grants nothing with respect to machine credentials. The service principal has its own, stricter gate — see below. The two rules are independent and must not be collapsed into one.

### SERVICE-PRINCIPAL ACTIVATION GATE — configuration must stay absent until the API validator is live

**The gate was honoured in real development and the principal is now configured there (Item 12 S5 cutover, 2026-09-29).** The gate was met by ordering, not by a separate runtime probe: the principal's material existed from cutover step 2, but the issuing route became reachable only in step 3, when IAM was restarted together with an API restarted from a tree containing the S1b enforcement (`f34bad0`, pinned by `CrossResourceTokenIsolationTests`); the cutover gate refused step 4 until both restarts had happened. The rule below still governs every other environment.

Two different claims are made here, and they are kept apart deliberately: what has actually been **observed**, and what is **required** of every deployment. The first is evidence; the second is a rule that evidence from one environment cannot establish for another.

| | | Kind |
|---|---|---|
| IAM service-token **code** | present; safe to deploy | observed |
| API audience/`token_use` enforcement (S1b) | running in real development: the API was restarted from a tree containing `f34bad0` in the same cutover step that made the issuing route reachable | **observed** |
| Service-principal **configuration** | **absent** from the repository and from every tracked launcher, compose file and manifest (no default credential); **configured** in real development since the S5 cutover (2026-09-29), client id `orqentra-api-connector-dispatch`, material held only in out-of-repository DPAPI stores | **observed** |
| `POST /v1/auth/service-token` | **mapped** in real development since the S5 cutover; the dispatcher acquires ingest tokens through it | **observed** |
| Service-principal **configuration** | **MUST REMAIN UNCONFIGURED IN EVERY DEPLOYED ENVIRONMENT** until API audience/`token_use` enforcement has been deployed and verified **there** | **required** |
| Activation permitted | **only after** that enforcement is deployed and verified **in that same environment** | **required** |

Nothing in this repository can prove the state of an environment it cannot see, so the observed rows are scoped to what was checked and the required rows are stated as obligations rather than as facts.

**Why the gate exists.** A service token is a correctly signed, correctly issued, unexpired IAM token carrying a real `org` claim. Until `orqentra-api` validates audience and `token_use` it will **authenticate** that token, and its `FallbackPolicy` admits any authenticated principal — so the token reaches every endpoint carrying no explicit authorization attribute, with `TenantOrganizationResolver` resolving the tenant from the token's own claim. Provisioning the principal before the API validator is live would therefore **create a new signed machine credential that the current API accepts as a tenant caller**. That is a strictly worse posture than not having the feature at all.

**What makes the gate real rather than advisory.** It is enforced by absence, not by a flag: with no principal configured, `ServicePrincipalModule.register()` contributes no controller, Nest never maps the path, and the endpoint answers an ordinary 404. There is nothing to switch off, nothing to probe, and **no default credential in the repository** — provisioning is a deliberate operator act.

**After the API validator is verified**, the configuration *may* be provisioned when something needs it. Nothing requires it to be enabled merely because the code exists. *(In real development the runtime caller — the S5 dispatcher — now exists and the principal was provisioned by the S5 cutover on 2026-09-29, with the issuing route reachable only once the enforcing API was running. Any other environment still waits on its own verification.)*

### Service principal — the one machine identity

`POST /v1/auth/service-token` authenticates a service principal with a client id and secret and mints a short-lived, organization-scoped token for `orqentra-ingest`.

- **IAM stores an Argon2id verifier, never the secret.** The configuration field is validated to be an Argon2id *encoded hash*, so a plaintext secret pasted there stops the service from starting rather than sitting in configuration unable to verify anything.
- **Absent configuration means no route.** The controller is registered through a `DynamicModule` whose decision reads the environment; with no principal configured it contributes no controller, Nest never maps the path, and the endpoint answers an ordinary 404. **Partial configuration is a boot failure.** There is no flag, and no mapped-but-disabled route to probe.
- **Audience and scope are code constants, not configuration.** There is deliberately no `SERVICE_PRINCIPAL_AUDIENCE` or `SERVICE_PRINCIPAL_SCOPE` variable: an operator must not be able to re-aim this principal at another service, and *unexpressible* is a stronger guarantee than *validated*.
- **An unknown client id and a wrong secret are indistinguishable.** Both run exactly one Argon2id verification against the configured verifier — the unknown-id branch discards the result — so there is no timing difference and no existence oracle. No dummy hash is prepared lazily, which would make the first unknown-id request measurably more expensive than a known-id one.
- **Root authority is platform-wide and explicitly accepted.** This principal may mint for any organization, because `orqentra-api` executes connectors for every tenant and already holds their connector records and Vault access. The credential adds no authority a compromised API would not already have. The leaf token is still bounded to one organization.
- **Rate limiting cannot be turned into a cross-tenant denial.** Failed authentications are counted per principal **per source address** and only on failure, so an attacker locks their own address rather than the real caller, and successful minting never accumulates lockout state. Successful issuance is counted per principal **per organization**, so one tenant's runaway minting cannot throttle another. There is deliberately **no global hard ceiling** — with a single principal it would be exactly that cross-tenant denial. Redis unavailable fails **closed**.
- **Transport.** The secret and the minted token are both bearer material. The caller must reach this endpoint over HTTPS, over a loopback address that cannot leave the host, or over plain HTTP to exactly `orqentra-iam.<namespace>.svc.cluster.local` under Istio mesh mTLS (frozen D4, Item 12 S4). The client-side validator is `IamServiceTokenDestination`; see "The API → IAM service-token provider" below.
- **No 403.** With one principal whose organization-minting authority is platform-wide *structurally*, there is no per-organization authorization branch that can fail, so the endpoint cannot answer 403. Its reachable statuses are **200, 400, 401, 429, 503**. A 403 will be documented when a real branch produces one — multi-principal or per-organization authority would be such a branch — and not before. Dead authorization code must not be written to make a contract look complete.

### The ingest service-token verifier (Item 12, S3a) — BUILT (S3a); MOUNTED BY S5a

> **SUPERSEDED (Item 12 S5 cutover, 2026-09-29):** the status paragraph below records S3a at the time it landed. The verifier is now mounted fail-closed on `POST /v1/events` (S5a) and active in real development; `orqentra-ingest` authenticates every dispatch. See "Authenticated ingest (Item 12, S5a)" below. The token contract that follows is current.

**`orqentra-ingest` still authenticates nothing.** S3a adds `ServiceTokenVerifier` (`services/orqentra-ingest/src/auth/`) as a foundation. No guard, interceptor or middleware calls it, `POST /v1/events` behaves exactly as before, and the service starts with no verification material. S5 mounts it fail-closed. Do not describe the ingest boundary as authenticated because this code exists.

**The contract a token must satisfy — every check exact and ordinal, with no trimming, case folding or aliasing:**

| Check | Rule |
|---|---|
| Size and shape | At most 8192 characters, three base64url segments, a header and a payload that each decode to a JSON **object** — checked before any cryptography |
| Duplicate member names | **Refused** in the header and in the payload, compared after JSON unescaping (so `"token_use"` duplicates `"token_use"`). `JSON.parse` keeps the last duplicate silently, so a body declaring `token_use` twice could mean `service` here and `user` to another parser. RFC 7519 §4 permits rejection; this boundary rejects. This is what "exactly one `token_use`" means for a JSON claim set |
| Algorithm | `RS256` only — `alg: none`, `HS256` (including the public-PEM-as-HMAC-secret forgery), `RS384` and `PS256` are refused even when the genuine IAM key signed them |
| Signature | IAM's RS256 public key, static PEM |
| Lifetime | `exp` **required** and numeric; `iat` required and numeric; `nbf` honoured when present and must be numeric. **Zero clock tolerance**, the posture `orqentra-api` already uses (`ClockSkew = TimeSpan.Zero`): a token is expired AT `exp` |
| `iss` | Exactly the configured IAM issuer |
| `aud` | Exactly the **single string** `orqentra-ingest`. An **array is refused even if it contains `orqentra-ingest`** — IAM never mints one for a service token, and membership matching is how a token addressed to several recipients would pass |
| `token_use` | Exactly the string `service`. `user`, case variants, whitespace variants and arrays are refused |
| `scope` | Exactly the string `events:publish`. Not a space-delimited list, not an array, no wildcard |
| Forbidden claims | `role`, `platform_role` or `amr` present at all → refused. IAM's service payload type makes them unexpressible; a signed body carrying one is not a service token |
| `org` | Canonical **lowercase** PostgreSQL UUID text, 8-4-4-4-12 hex, no version-nibble requirement (so seeded `00000000-…-000000000001` ids pass). Upper case, braces, no hyphens, whitespace, URN form and non-strings are refused |
| `sub`, `jti` | Non-empty strings |

A human access token fails on `aud` (an array naming `orqentra-api` and `orqentra-iam`), and a human claim shape re-aimed at `orqentra-ingest` fails on `token_use`; either would also fail on the forbidden `role`.

**Rejected values never leave the verifier.** A refused token is attacker-controlled text. The result is `{ ok: false, rejection }` with a closed classification only — no claim value, no library message, no exception, no log line. Tests inject canaries through `aud`, `iss`, `scope`, `org`, `token_use`, `jti`, the header `kid` and a forged signature, and assert them absent from every console and Nest `Logger` channel, from `stdout`/`stderr`, and from the result. Configuration errors are fixed sentences that never echo the key or the issuer.

> **KNOWN INTEROPERABILITY EDGE — fail-closed, recorded, not changed. Recorded fail-closed IAM hardening debt — not Item 12 closure work.** IAM validates `organizationId` with a case-INSENSITIVE PostgreSQL-UUID pattern and stamps the requested value into `org` verbatim. A token requested with an upper-case organization id is therefore minted by IAM and **refused** here. That is the safe direction: two spellings of one organization must not both authorize. The S4 token client must request the canonical lowercase form (which `Guid.ToString("D")` already produces).

> **ACCEPTED TRUST-BOUNDARY LIMITATION — a service token is ORGANIZATION-scoped, not CONNECTOR-scoped.** A verified token proves only that IAM authenticated its service principal and bound the token to one organization. It names no connector, and IAM performs no connector lookup — IAM is not the connector authority and must not become one. A holder of a valid token for organization X can therefore present it for ANY connector id; nothing in the token distinguishes one of X's connectors from another. **This is accepted by design and is not to be closed by redesigning the token to carry connector authority.** The connector-level binding — does this connector id exist, is it enabled, and does its `source_system` match, under RLS scoped to the token's organization — is **S3b**, and the comparison of the request body's `organization_id` with the token's `org` is orchestration **S5** mounts. Until both land and are mounted, the verifier by itself authorizes nothing. *(S3b has since built both the connector binding and the body-versus-token organization comparison — see the next section — and neither is mounted yet.)* *(Both are now mounted by S5a and active in real development since the 2026-09-29 cutover.)*

### The ingest connector binding (Item 12, S3b) — BUILT (S3b); MOUNTED BY S5a

> **SUPERSEDED (Item 12 S5 cutover, 2026-09-29):** the status and "No real-development activation" paragraphs below record S3b at the time it landed. The binder is now on the request path of `POST /v1/events` (S5a), and `orqentra_ingest` exists in real development (provisioned by the cutover). The binding rules that follow are current.

**Status: S3a is BUILT, PUSHED and NOT MOUNTED. S3b is BUILT and NOT MOUNTED.** `ConnectorBinder` and `PgConnectorBindingLookup` (`services/orqentra-ingest/src/auth/`) are not reachable from `POST /v1/events`, which still authenticates nothing. **S5 is the fail-closed request-path cutover**, and the public HTTP mapping of every refusal below is S5's decision. **S4 still owns `orqentra-api` → `orqentra-iam` token acquisition**, including requesting the canonical lowercase organization id.

**Authority.** The verified service token's `org` is the ONLY tenant authority. The request body's `organization_id` is **equality-only**: compared exactly and ordinally with the token's organization — no trimming, case folding, UUID normalization or fallback — and then discarded. The lookup never receives it.

**The order is the control.** Everything that needs no database is decided first, and a refusal there borrows **no connection at all** (proved against a real pool: zero checkouts, zero physical connections opened):

1. principal organization must be canonical (a programming error otherwise);
2. body `organization_id` must EQUAL the token's organization;
3. `connector_id` must be canonical lowercase PostgreSQL UUID text;
4. `source_system` must be a non-empty string;
5. only then: ONE connection, ONE transaction, the tenant context set transaction-locally from the **token's** organization, the connector read under RLS, COMMIT (ROLLBACK on any failure);
6. persisted state decides: the connector must exist **in the token's organization**, be `enabled`, and have `source_system` **exactly** equal to the request's.

**A foreign connector is indistinguishable from a missing one.** The read runs under the token organization's RLS context, so another tenant's row is never visible to be told apart from an absent one; both yield the same closed `connector_not_found`, byte-for-byte. There is no global query, no application-side organization comparison of a fetched row, no second role, no retry as anything else.

**Closed internal outcomes:** `invalid_principal`, `organization_mismatch`, `malformed_connector_id`, `malformed_source_system`, `connector_not_found`, `connector_disabled`, `source_system_mismatch`, `unavailable`. None carries an organization id, a connector id, a source-system value, SQL, a database message or a connection detail. **A database failure is `unavailable` — never a binding.** Nothing logs.

**Connection discipline.** The connection returns to the pool only after COMMIT or a successful ROLLBACK has ended the transaction — which is also what clears the tenant context. If BEGIN or ROLLBACK fails, the transaction state of that physical connection is unknown, so it is **destroyed** rather than returned. `set_config(..., true)` only; no session-level setting, no `SET ROLE`, no second connection between the context and the read, every value a bound parameter.

**Least privilege held.** The binding needs exactly `CONNECT`, `USAGE` on `public` and `SELECT` on `connectors` — the S2 surface, unchanged. Proved as a **direct login of the literal `orqentra_ingest` role** (`session_user = current_user = orqentra_ingest`, NOSUPERUSER, NOBYPASSRLS, NOINHERIT, no memberships, owns nothing), with every write and every other table refused by execution, not only by catalog inspection.

**No real-development activation.** The role exists only inside the throwaway cluster `scripts/test-ingest-binding-rls-harness.ps1` creates and destroys; the harness reads real development only to prove the role is still absent there, before and after.

### The API → IAM service-token provider (Item 12, S4) — BUILT (S4); WIRED BY S5a

> **SUPERSEDED (Item 12 S5 cutover, 2026-09-29):** the status paragraph below records S4 at the time it landed. The provider is now registered and wired into `ConnectorRawEventDispatcher` (S5a), `IamServiceToken__*` is required `orqentra-api` configuration, and every dispatch carries `Authorization: Bearer`. The provider rules that follow are current.

**Status: S4 is built and unwired.** Nothing registers the provider or the client, nothing binds or requires IAM configuration, and `ConnectorRawEventDispatcher` still sends **no** `Authorization` header — so `orqentra-ingest` still receives anonymous dispatches, exactly as before. **S5** wires the provider into the dispatcher and mounts S3a/S3b on ingest.

**The organization is refused, never rewritten.** `CanonicalOrganizationId` accepts a value only when `Guid.TryParseExact(value, "D")` succeeds AND the GUID re-renders to exactly that text (ordinal). Upper case, braces, the compact form, whitespace and anything malformed are refused **before IAM is contacted**. The same string will be the IAM `organizationId`, the event body's `organization_id` and one side of S3b's exact equality, so it must already be canonical; tidying it here would make S3b fail.

**Credentials are platform configuration.** `IamServiceToken__BaseUrl`, `__ClientId`, `__ClientSecret` — delivered by deployment secret injection (local development may use the established out-of-repository DPAPI convention). Never tracked appsettings, never source, never PostgreSQL, never a connector row or tenant Vault credential, never a log line or exception text. `IamServiceTokenOptions` is a class with a redacting `ToString()`, not a record, precisely so no generated member prints the secret.

**The request.** Exactly one `POST /v1/auth/service-token` with exactly three JSON properties (`clientId`, `clientSecret`, `organizationId`). Credentials only in the body — never the URI, the query or a header — and **no `Authorization` header to IAM**. No retry.

**The destination (frozen D4).** `https`; `http` to loopback; or `http` to exactly `orqentra-iam.<namespace>.svc.cluster.local` under Istio mesh mTLS. Never another plain-HTTP host, never a sibling `.svc.cluster.local` service, never userinfo, query, fragment, a path of its own, dot-segments or a backslash. The named client's primary handler has redirects, cookies, proxy and decompression OFF and certificate validation at platform defaults; **a redirect is a classified status, never a second request**, so the credentials in the body can never be replayed to the redirect target.

**The response.** Only a 200 is read — `{ accessToken, expiresIn }`, exactly those two members, each once — under a **16 KiB** cap enforced on the declared length and on the bytes actually streamed. The token must look like a compact JWS no longer than ingest's 8192-character bound; `expiresIn` must be an integer in IAM's 120–900 contract. **Error bodies are never read.** The read buffer that held the token is cleared.

**One deadline.** A 5-second acquisition deadline covers DNS, connect, TLS, request, headers AND streamed body, linked to the caller's token; `HttpClient.Timeout` is infinite, so there is no second timer. Caller cancellation stays caller cancellation (an `OperationCanceledException` carrying the caller's token); the provider's own timeout is the closed kind `Timeout`. In S5 the exchange runs INSIDE the existing 15-second dispatch deadline; neither that deadline nor the Odoo claim lease is enlarged.

**The token cannot be printed.** `IngestServiceToken` exposes the raw value through no property: the only use is `ApplyTo(headers)`, which writes `Authorization: Bearer`. `ToString()` and the debugger display are fixed text, equality is by reference, and a JSON serializer sees only the organization and expiry. No log line interpolates a token, a secret, a body or a URI with credentials; no exception object reaches a logger.

**The internal service-token cache — a DELIBERATE EXCEPTION to "a vendor token is not cached" (frozen D1).** That rule stands unchanged for every connector/vendor credential. The exception covers ONLY Orqentra's own short-lived, organization-scoped, `orqentra-ingest`-audience service tokens, and exists because IAM allows 60 issuances per 15 minutes per client and organization, each costing a 64 MiB Argon2id verification: a token per dispatch would be rate-limited mid-run.
- **Process-local memory only.** Never PostgreSQL, never a distributed cache, never a log. A restart loses it and re-acquires.
- **Keyed by the exact canonical organization string**; a token is filed only under, and returned only for, the organization it was issued for. One organization can never receive another's token.
- **Conservative expiry**: the instant the IAM request STARTED plus `expiresIn`.
- **30-second refresh floor**: a token with 30 seconds or less remaining is never returned; it is dropped and a new one acquired. Expired entries are removed on access and swept when an acquisition starts.
- **Single flight**: one in-flight acquisition per organization, shared by concurrent callers. Each caller keeps its own cancellation; the shared acquisition is bound to none of them, so one caller giving up never cancels the others, and it remains bounded by the client's 5-second deadline.
- **A failure is never cached as a token.**

**Credential back-off (frozen D2).** IAM 401 or 403 means the SHARED service-principal credential was refused, and IAM's failure budget is keyed per client and SOURCE ADDRESS — shared by every tenant. So a 401/403 starts a **process-wide 60-second back-off**: no credential request is sent; a still-valid cached token keeps being served until it reaches the 30-second floor; an organization without one fails closed (`CredentialBackoff`). When the window ends, **one re-probe at a time** is allowed across the whole process — other organizations missing a token fail closed meanwhile rather than stampeding IAM. A re-probe failing with 401/403 starts a new window; one that succeeds releases the gate. Transport, 429 and 5xx failures never start the back-off. Nothing about the refusal is retained: not the body, not the credential, not the raw error.

**Failure kinds and their S5 mapping.** `Transport`, `Timeout`, `RateLimited` (429) and `Unavailable` (5xx/503) are transient → `TransientFailed + DefinitelyNotSent`. `BadRequest`, `CredentialsRejected`, `Forbidden`, `NotFound`, `Redirected`, `UnexpectedStatus`, `MalformedResponse`, `InvalidExpiry`, `ResponseTooLarge`, `NonCanonicalOrganization`, `ConfigurationInvalid` and `CredentialBackoff` are credential/protocol/configuration failures → `ProtocolFailedBeforeSend` (frozen D5: ONE narrowly named factory with the FIXED pairing `ProtocolFailed + DefinitelyNotSent`; the existing `ProtocolFailed()` for an ingest HTTP answer stays unchanged and conservative). Caller cancellation → `ConnectorDispatchCanceledException(DefinitelyNotSent)`. Every one is provably before the ingest send, and **nothing maps to `Accepted`**. S4 performs none of this mapping.

### Authenticated ingest (Item 12, S5a) — PUSHED; ACTIVE IN REAL DEVELOPMENT

**Status.** S5a (`74f2030`) mounts S3a and S3b on `orqentra-ingest` and wires S4 into `orqentra-api`'s generic dispatcher. It is pushed, and it has been **active in real development since the S5 cutover on 2026-09-29** (a runtime-only operator run of the S5b tooling; no commit). The deployed ingest boundary is authenticated: an anonymous `POST /v1/events` is refused with 401 (observed live). *(Before that cutover this paragraph read: committed locally only, and the deployed boundary still unauthenticated until S5b.)*

**Route-local, never global.** `ServiceTokenGuard` is applied with `@UseGuards` to `POST /v1/events` alone; `GET /health` and `GET /health/ready` stay anonymous (pinned by composition and HTTP tests). There is no global guard, interceptor or middleware, and no "authentication optional" mode of any kind.

**The trusted carrier.** The guard requires exactly `Authorization: Bearer <token>`, hands the token to the real S3a verifier, and on success attaches the frozen principal to the request under a MODULE-PRIVATE `Symbol` (non-enumerable, non-writable), then DELETES the `Authorization` header so nothing downstream can re-parse the token. `@VerifiedPrincipal()` returns only that attached principal and otherwise fails with an internal 500 — it never reads a JWT, a header or the body.

**Authority and order.** Guard (401) → the global `ValidationPipe` (existing 400) → the S3b binder with the VERIFIED principal and the DTO's `organization_id`, `connector_id`, `source_system` → only on success, the existing ingestion and Kafka publish, using the BINDING's organization, connector and persisted source system. The body is never tenant authority; it is compared for equality and discarded. Nothing reaches Kafka before a successful binding.

**The public failure contract** (full table in `docs/05_API_SPEC.md`). Every authentication failure is the SAME `401 {"statusCode":401,"message":"Unauthorized"}` with `WWW-Authenticate: Bearer` and no error detail — no issuer, signature, audience or expiry oracle. Organization mismatch, missing connector, ANOTHER TENANT'S connector (byte-identical to missing), disabled connector and source mismatch are the same `403 {"statusCode":403,"message":"Forbidden"}`. A malformed connector id is a generic `400`. A binding-database failure is `503` — never an authorization answer. A Kafka failure after binding keeps the pre-existing 500.

**Logging.** Only closed categories are logged (`missing`, `scheme`, the S3a rejection class, the S3b rejection class), with pino-http's own request id — never the caller's `X-Request-Id` text, a token, a claim, a rejected organization, connector id or source system, SQL, database prose or an exception object. The access log records method, url and id only and redacts `req.headers.authorization`, proved by driving the real options object with a bearer canary.

**Startup fails closed.** `prepareIngestRuntime` (before Nest exists) requires `JWT_PUBLIC_KEY` (RSA ≥ 2048, public only — the verifier's own construction is the check), `JWT_ISSUER`, and `POSTGRES_*` with `POSTGRES_USER` = exactly `orqentra_ingest`, then verifies the PostgreSQL posture of that login from the catalog (see `docs/04_DATABASE_SCHEMA.md`). Any failure exits with a message naming requirements, never values. `orqentra-api` likewise refuses to start without a valid `IamServiceToken` configuration.

**The dispatcher** acquires ONE token per dispatch inside the single 15-second deadline, BEFORE building the request; every acquisition failure is `DefinitelyNotSent` (transient → `TransientFailed`, otherwise the narrow `ProtocolFailedBeforeSend()`); after the send, classification is unchanged, and there is no refresh-and-replay.

**Proved end to end** by `scripts/test-ingest-auth-e2e-harness.ps1`: real IAM issuance (real Argon2id, real RS256, AuthModule's own JwtModule factory) → the real S4 client and provider → the real dispatcher with its real header → the real mounted Nest route → the real verifier and binder → real PostgreSQL as the literal `orqentra_ingest` under real RLS. The ONLY seams are IAM's Redis rate limiter (an in-memory stub) and ingest's Kafka producer (a recorder); no request reaches a development service.

### Authenticated ingest activation tooling (Item 12, S5b) — LOCAL DEVELOPMENT

**Status.** S5b (`a92e7f7`) adds the operator tooling that activates S5a in local development; it was built and tested in disposable infrastructure. **Real development was cut over on 2026-09-29** by an explicitly authorised run of the playbook below: `orqentra_ingest` was provisioned by `ingest-db-credential.ps1 -Action provision-role`, the service principal `orqentra-api-connector-dispatch` was created, IAM and the API run with their halves of it, and the ingest container runs the S5 image through `docker-compose.ingest-auth.yml` via `ingest-runtime.ps1 -Action activate`. *(Before the cutover this paragraph read: real development NOT cut over — no role, no principal.)*

**Service-secret isolation, at the OS process boundary.** Each process receives only its own half:

| Process | Receives | Never receives |
|---|---|---|
| `orqentra-iam` | `SERVICE_PRINCIPAL_CLIENT_ID`, `SERVICE_PRINCIPAL_SECRET_HASH` (the Argon2id **verifier**) | the raw client secret: `run-iam-local.ps1` **refuses to start** if `IamServiceToken__ClientSecret` is in its environment |
| `orqentra-api` | `IamServiceToken__BaseUrl`, `__ClientId`, `__ClientSecret` (the **raw** secret), environment only, never argv | the verifier: `run-api-local.ps1` **refuses to start** if `SERVICE_PRINCIPAL_SECRET_HASH` is present |
| `orqentra-ingest` (container) | `JWT_PUBLIC_KEY` (public half), `JWT_ISSUER`, `POSTGRES_*` with the literal `orqentra_ingest` and its own password | any service-principal half, IAM's or the API's database credential, any private key. `ingest-runtime.ps1` refuses to run while any of those is in its environment |
| frontend | nothing secret | everything above (asserted by `start-local-dev.ps1` before it starts the dashboard) |

`scripts/test-start-local-dev.ps1` proves the split from each real child process's own environment block and command line.

**The service principal** (`scripts/ingest-service-principal.ps1`: `status | create | rotate | disable | load-iam | load-api`):

- **One platform client id**, `orqentra-api-connector-dispatch`. It is not a secret and is not configurable, so IAM and the API cannot disagree about it.
- **One 64-character CSPRNG secret.**
- **One verifier**, derived by IAM's own compiled `hashSecret` (the secret goes on stdin, never argv) rather than by Argon2 parameters re-implemented in PowerShell.
- **Storage.** The two halves live in two separate DPAPI (CurrentUser) files outside the repository, `.orqentra-sp-api.xml` and `.orqentra-sp-iam.xml`, which share a random generation id.
- **Fail-closed loading.** A missing, corrupt or mismatched half is **partial**, and every load refuses it. `create` never overwrites. `rotate` always yields a new secret and verifier under the same client id.
- **No secret output.** Nothing prints the secret or the verifier.

**The ingest runtime role** (`scripts/ingest-db-credential.ps1`: `status | load | provision-role | rotate-password | verify-role`):

- **Provisioning is one-way.** `provision-role` refuses unless the committed S2 grant script is byte-identical to its `HEAD` blob. It **refuses if `orqentra_ingest` already exists and never alters an existing role into compliance**.
- **Creation.** It creates exactly `LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT` with a fresh 48-character password.
  - The SQL goes over stdin, with statement and error logging suppressed for that session, and the password is stored (DPAPI) immediately.
  - The committed S2 grant script, sent byte-for-byte, is the **only** source of privileges. The wrapper contains no grant matrix of its own.
- **Verification.** It then checks the posture read-only and proves a direct login: `session_user` = `current_user` = `orqentra_ingest`, zero rows without tenant context, and writes, other tables and `SET ROLE` denied. It also proves a wrong password is refused.
- **Proofs never use loopback.** Inside the postgres image `pg_hba.conf` **trusts** `127.0.0.1`/`::1` and requires `scram-sha-256` everywhere else. This was verified on real development. A loopback login would therefore succeed with any password, so every runtime-role proof connects to the container's own network address, the path the ingest container itself uses.

**Injecting the ingest container's configuration** (`scripts/ingest-runtime.ps1`, `infra/docker/docker-compose.ingest-auth.yml`):

- **Source.** The password comes from its DPAPI store and the public key and issuer from the IAM key tool. They reach ONE `docker compose` child through its environment and are interpolated by `${VAR:?}` into the overlay. They never pass through arguments, a file or `.env`.
- **The overlay.** It is never auto-merged and hard-codes `POSTGRES_USER: orqentra_ingest`.
- **Refusals.** The tool refuses if `.env` defines an injected name, or if a bypass variable (`AUTH_OPTIONAL`, `ALLOW_ANONYMOUS_INGEST`, `DISABLE_SERVICE_TOKEN_VALIDATION`, `INGEST_AUTH_DISABLED`) is set. No such switch exists anywhere.
- **Accepted local limitation.** A container's environment is readable through `docker inspect`, the same trust boundary that already exposes the database owner's `POSTGRES_PASSWORD`.

**Cutover** (`scripts/ingest-auth-cutover.ps1 -Action plan | preflight | run -Step N [-Execute]`). The frozen order is:

1. role
2. principal
3. IAM, then the S5 API (the old ingest ignores the header, so this step is compatible on its own)
4. ingest, **refused until IAM serves the service-token endpoint and both IAM and the API have restarted after the principal was created**
5. an authenticated delivery proof

Every step first re-checks the standing preconditions, and any refusal stops before anything changes. There is no automatic fallback to anonymous ingest. The preconditions are:

- `HEAD` is the S5a commit or a descendant touching only approved tooling
- `origin/main` is still S4
- the tracked working tree is clean
- the V040 hash is unchanged and no V041 exists
- the real Flyway head is 040
- no unexpected `orqentra_ingest*` role exists
- the service principal is not partial
- the IAM and API port owners are known
- the continuity documents are outside Git

> **The cutover ran in real development on 2026-09-29. `ingest-auth-cutover.ps1` (with `scripts/lib/ingest-cutover-checks.ps1`) is now a ONE-SHOT HISTORICAL CUTOVER TOOL.** Its preconditions are a frozen gate: once the S5 commits were pushed, `origin/main` is no longer S4 (`f941b3a`), so the tool now refuses by design. That frozen-origin guard **must not be weakened** to make the tool runnable again; container recreation, rotation and disable go through the retained runtime, credential and principal tools.

**Rollback — explicit operator actions only:**

- **Ingest image.** `ingest-runtime.ps1 -Action rollback -ConfirmRollbackToPreS5Image` restores the image snapshotted before activation. That is the previous **build**, not an auth-optional mode, and it is never taken automatically.
- **Principal.** Use `-Action rotate`, or `-Action disable -ConfirmDisable` together with `run-iam-local.ps1 -NoServicePrincipal`. That flag is refused while principal material is present. **Accepted limitation:** service tokens already issued stay valid until their own expiry, at most `SERVICE_TOKEN_EXPIRES_IN` (≤ 900 s).
- **Ingest role.** Use `-Action rotate-password`. **No tool drops `orqentra_ingest`.** Removing it is a destructive, auditable manual decision:
  1. record who decided and why
  2. stop ingest
  3. `DROP ROLE orqentra_ingest` as the owner
  4. delete `.orqentra-pg-ingest.xml`

**Rollback-asset disposition after the cutover (2026-09-29):**

- **`orqentra-ingest:pre-s5` image — RETAINED** until a later, explicit operator decision closes the rollback window. Rolling back to it restores the previous build only; it never enables an optional-auth mode, never touches RLS or grants, and never drops the role.
- **DPAPI credential stores** (`.orqentra-sp-api.xml`, `.orqentra-sp-iam.xml`, `.orqentra-pg-ingest.xml`) — **RETAINED**; they hold live credentials and are never committed.
- **`ingest-runtime.ps1`, `ingest-db-credential.ps1`, `ingest-service-principal.ps1` — RETAINED** for container recreation, rotation and disable.
- **Issued service tokens** stay valid until their own expiry (≤ 900 s) after a principal disable or rotation.
- **Role removal** remains the manual, recorded decision above.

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

### Connector outbound integrations

These rules bind every connector that calls an external source system. They were established by the
Business Central OAuth slice, which was the first connector to contact a vendor from `orqentra-api`.

| Rule | Detail |
|------|--------|
| Destination policy is enforced PER REQUEST | A message handler validates scheme, host, port, userinfo, method and path on every outgoing request — not once on a base address at startup. "We built the URL ourselves" stops being true the moment a redirect, a relative URI or a later code path exists. A violation is an internal fault, never a source failure. |
| Redirects are not followed | `AllowAutoRedirect = false` on the primary handler, and any 3xx becomes a sanitized source failure. A `Location` header is never dereferenced and never logged whole. Enabling redirects for a connector requires its own review, because a redirect is the one mechanism that moves a request off an approved host after the code chose it. |
| Tenant configuration must never reach the destination | A connector's configuration schema may hold no URL, host, base-URL or proxy field. An operator supplies IDENTIFIERS that can only become validated path segments, which makes an SSRF target unexpressible rather than merely validated. |
| A fixed SaaS vendor origin may be a code constant | Where the vendor's identity IS the endpoint — a single documented global origin, with no national-cloud or on-premises variant in scope — pinning it in adapter code is the security control, not a hardcoding defect. This is distinct from internal service discovery; see `docs/03_BACKEND_RULES.md`. |
| Credentials and tokens are never logged | Not the secret, not the access token, not the `Authorization` header, not the OAuth form body, not the raw token or source response, and not a vendor's human-readable error text. Safe structured fields are connector id, source system, operation, HTTP status, a sanitized failure class and elapsed time. |
| Vendor responses are read under a byte cap | An external peer decides how much it sends, so a response body is bounded before it is materialised. A declared over-limit `Content-Length` is refused before reading, and the stream itself is capped. |
| Certificate validation stays at platform defaults | No `ServerCertificateCustomValidationCallback`, no trust override, no pinning, and no explicit protocol downgrade. Pinning a protocol list is how TLS 1.3 gets excluded by accident. |
| A vendor token is not cached | An access token derived from a Vault credential is the same material as the credential, so it lives for one operation only — no static field, no `IMemoryCache`, no distributed cache, and never in the runtime configuration or the database. *(Unchanged by Item 12 S4: the process-local cache of Orqentra's OWN internal service tokens is a separate, documented exception and never applies to a connector or vendor credential.)* |
| A vendor CONTINUATION URL is validated, never trusted | A paging link returned inside a response body is attacker-reachable input the moment the source is compromised or spoofed. Before it is dereferenced it must satisfy the same origin policy as a self-built URL (HTTPS, exact host, DNS host, default port, no userinfo, no traversal) AND resolve to the EXACT collection path the operation is already reading — an equality check, never a prefix match, so a deeper or sibling resource is refused. A scheme-relative link is refused outright rather than resolved. Its query is allowlisted, duplicate keys fail closed, and any option the connector itself sent must come back unchanged. An opaque continuation token is passed through verbatim: never decoded, never interpreted, and NEVER PERSISTED — a stored URL is a destination a later process would dereference without the context that validated it. The request then passes through the ordinary per-request outbound guard again. |
| A bounded extraction is re-proven per record | Query validation alone is not the boundary. Every record a paged read returns is re-checked against the operation's own bounds and ordering invariant, so a source that ignores, reorders or widens the requested window ends the read instead of silently enlarging what leaves the tenant. |
| Source projections are allowlists, and PII is excluded by construction | A connector selects named fields, never "everything the resource exposes": sources support extensions, so an open projection widens what leaves a tenant the moment somebody installs an app. Personal data — names, contacts, addresses, phone numbers, email, and free-text descriptions — is excluded from the projection itself rather than filtered later, so it never enters the process. Pseudonymous identifiers may be selected where entity resolution genuinely needs them. Record identifiers may appear in an event payload and in an idempotency preimage, but never in an ordinary log line. |

**The rules above constrain connectors whose destination is fixed by the vendor. A connector whose HOST IS
TENANT INPUT is governed by the table below** (Item 11, O2a), which Odoo is the first connector to implement.

### Connectors whose destination is tenant configuration

| Rule | Detail |
|------|--------|
| Tenant input selects the destination; only an OPERATOR authorizes a private one | A tenant may configure which instance to read. It may never authorize reach into a private network: private destinations execute only when operator-owned application configuration names that destination, never a connector row field or anything derived from the organization, role or request. The allowlist is empty by default. |
| A private authorization is an EXACT ENDPOINT: host or address AND port | The allowlist grants an exception to the private-network deny boundary, so least privilege applies to the service, not the machine: `10.20.30.40:8069` authorizes Odoo there and NOT `:22`, `:5432`, `:6379` or `:8200`, and a host authorization never covers unrelated services on the same box. A portless entry is INVALID configuration — never "any port", never a scheme default, never a guess — and the deployment stops at startup rather than starting broader than intended. Matching is exact on both halves: canonical host or normalized address, and the request's effective port (its own, or the scheme default its URI implies). No CIDR, no wildcard, no suffix or subdomain inheritance, no port fallback. |
| Runtime is authoritative, save time is a courtesy | Save-time validation refuses new unsafe shapes, but every request is judged again at the transport boundary: DNS moves, allowlists change, and stored rows predate the rule. A row that is already stored is never grandfathered, and never silently rewritten. |
| No credentials in the URL | Userinfo is REFUSED at save time and at runtime, never stripped: a secret pasted into a non-secret field would otherwise be stored in the clear, returned by the configuration read and sent on every request line. |
| Every resolved address is classified, and the strictest answer decides | One resolution per request, ALL answers judged. Loopback, unspecified, link-local (including every cloud metadata address), multicast and broadcast are refused whatever an operator listed; IPv4-mapped IPv6 is normalized first. One forbidden answer refuses the whole destination — picking the convenient public answer is the rebinding trick, not a mitigation. |
| The validated address is the address dialled | The connection is pinned to the address the policy classified (`SocketsHttpHandler.ConnectCallback`), so no second, unchecked resolution can rebind it. The request URI keeps its host name, so SNI and certificate hostname validation stay at platform defaults. |
| Orqentra's own CONFIGURED dependencies are never a destination | The protected set is DERIVED from the service's own configuration — database, secret store, event store, ingest, pipeline stages, broker — not from a hard-coded list of development host names, and it outranks the operator allowlist: an operator cannot authorize them even by exact endpoint. It is derived, so it covers what THIS service configures. A dependency it holds no endpoint for is not in that set, and the honest statement is narrower: tenant input can never reach it, while an operator who names that exact host and port deliberately can. That is the operator's decision to make, and it is why entries are exact endpoints rather than hosts. |
| Plain HTTP is not a tenant's decision | HTTPS is the norm. HTTP executes only for an allowlisted PRIVATE destination, and only when the operator has additionally switched insecure HTTP on; that switch defaults to off and no tenant input can change it. TLS validation is never weakened for either. |
| Redirects, cookies and proxies are off | `AllowAutoRedirect = false` (any 3xx is a sanitized failure, `Location` never dereferenced or logged), `UseCookies = false` (no handler-wide container replaying one tenant's session for another), `UseProxy = false` (an ambient proxy would be an unvalidated second path around the destination decision). |
| A refusal names a class, never a value | The refusal message and the log line carry a classification only — never the URL, host, port, resolved address, userinfo, redirect target or vendor text. |
| One exchange is bounded by ONE deadline, and it is not `HttpClient.Timeout` | A streamed response (`ResponseHeadersRead`) leaves `HttpClient.Timeout` governing only up to the headers — measured on this runtime, a 2-second client timeout was still reading a stalled body twelve seconds later. Each request therefore links its own cancellation source to the caller's and cancels it after the category deadline, covering DNS, connect, TLS, send, headers and every byte of the body. The named client carries an infinite timeout, because two timers racing to classify one stall is a bug, not redundancy. |
| Bounds are ceilings, not tuning knobs | Deadlines and byte caps are fixed in code and bound to the call category (authentication, metadata, data page, dispatch). Nothing binds them from appsettings, environment, tenant configuration or a connector row: a limit an operator can raise is not a limit. They are injected only so tests can drive millisecond and byte-sized values through the real path. |
| An enclosing operation budget bounds work ALREADY IN FLIGHT | A budget checked only between units cannot stop the unit that is running, which is exactly where a slow source spends its time. The budget is a token linked to the caller's, so every exchange beneath it is bounded by `min(category deadline, remaining budget)`, and no call is started after it expires. |
| A budget expiry is Orqentra's limit, never a source fault | It writes no source-health failure, invents no per-source error, and never records what was not attempted as unavailable — an unreached resource is OMITTED from the result, which is reported as partial with fixed text. Whose token fired decides the classification: a cancelled caller propagates, our deadline is a fixed-message transport failure, a budget is partial. |
| Pooled response memory is returned cleared | A body read into a pooled buffer holds tenant records, metadata or authentication answers. Every release path — success, over-cap refusal and an abandoned read — returns the array with clearing on, so the next renter cannot read it. |
| A vendor XML response is parsed with DTDs prohibited | No doctype is processed and no resolver is configured, so entity expansion and external entities are refused before they can be resolved. The refusal reports as a fixed string: the parser's own message names the construct, line and column of attacker-supplied content. |

**Odoo's legacy SSRF debt is closed by O2a for the destination boundary, its transport bounds by O2b**
(one linked deadline per exchange, per-category byte ceilings, pooled bodies cleared on return, DTDs prohibited,
and the sync, backfill and discovery budgets extended over work in flight), **and its error surface by O2c.**

### A connector's error surface

These rules bind every connector, and O2c brought Odoo to them. They are not new policy: the two rules above —
a refusal names a class rather than a value, and a vendor's human-readable error text is never logged — always
said this. Odoo predates them, Business Central was built to them, and O2c is the compliance slice.

| Rule | Detail |
|------|--------|
| Raw vendor detail is CLASSIFIED, then DROPPED | A vendor fault, RPC error object or response body may be read only long enough to decide what it MEANT, in the expression that reads it. It is never logged, never persisted, never returned, never stored on an exception and never placed in a structured log property. Odoo's XML-RPC `faultString` is the case that forces the rule: for a server-side error it is a full Python traceback carrying file paths, module versions, the database name and, for a validation error, the record values that failed. |
| NON-COLLECTION, NOT REDACTION | Where the detail is not needed, it is not captured, not decoded and not interpolated — rather than captured and filtered. A redactor for arbitrary vendor prose is a filter that must be right every time against content the source controls. Redaction is reserved for metadata that is legitimately retained. |
| Failure text is a CLOSED CATALOG | Every operator-facing sentence is a compile-time constant chosen from a switch over a closed kind. The carrier type holds no free-form string — no `Details`, no metadata dictionary, no inner exception, no constructor that accepts text — so "no raw detail" is a property of the type rather than a convention. One catalog per connector: a second set of sentences for the same facts is how two catalogs start. |
| The classification is an IMPLEMENTATION DETAIL, and its accessibility says so | The kind, the catalog and the carrier are assembly-private. They are not a DTO, not a persisted column, not an API contract and not a framework contract, so no other assembly may take a dependency on them. A namespace is not an accessibility boundary: use across namespaces inside one assembly never justifies `public`. Neither does a test project without `InternalsVisibleTo` — a public member is a promise to every future consumer, and a test is not a consumer worth making one to. Tests reach an internal catalog by reflection, or assert through the public operation that uses it. |
| A framework exception is not safe because the framework produced it | An `XmlException` names the construct, line and column of attacker-supplied content; a `JsonException` can quote the document; a database exception carries the server's own message. Parser and platform exception text is classified like vendor text, not passed through. |
| An exception OBJECT reaches a logger only with a STRUCTURAL proof | `LogError(exception, "safe template")` emits the exception's message, its stack and every inner exception, whatever the template says. It is permitted only where the catch is narrowly typed AND the exception TYPE cannot carry unsafe content — which requires more than "every throw site is safe today": a type exposing a `(string)` or `(string, Exception)` constructor can be thrown with arbitrary text or an arbitrary inner exception by code written later, and `ToString()` prints inners. A current-throw-site survey is a convention; a closed constructor set is a property. An unbounded `catch (Exception)` can never satisfy this, and "it is an internal path" is an assertion, not a proof. The Odoo connector logs ZERO exception objects. |
| A source HTTP status is a log property, never a sentence | A status integer classifies an answer and is useful to an operator reading logs. It is not persisted for its own sake, not added to a public field, and not rendered into fixed error text: a number in a tenant's face is not an action. |
| Internal topology is never in a tenant-facing failure | No public or persisted message names an internal service, its host, its port, its framework or its broker, and no internal response body leaves the transport boundary. A connector error must not become an oracle for the platform's own architecture. A dispatch that was not acknowledged says exactly that, and never that the event was not delivered. |
| A record identifier is not ordinary log material | It may appear in an event payload and in an idempotency preimage. It may appear in a RESULT an operator acts on, such as a backfill's failed-record list. It does not appear in an ordinary log line. |
| Sanitizing text must not move truth | Statuses, health transitions, claim state, watermarks and the attempted-versus-unattempted distinction are unchanged by an error-surface slice. O2c changed what failures SAY and nothing about what they MEAN. |

### The platform dispatch boundary (Item 11, O3a)

The rules above bind a connector talking to a VENDOR. These bind every connector talking to Orqentra's own
ingest service, and they live in the shared dispatcher so a connector cannot get them wrong individually.

| Rule | Detail |
|------|--------|
| The same error-surface rules apply INWARD | An internal dependency is not a trusted narrator. A transport failure reaching the ingest boundary is classified and then dropped exactly as a vendor fault is: no exception object reaches a logger, because `HttpRequestException.ToString()` prints inner exceptions and the inner one typically names the internal ingest address and port. What survives is a closed enum and an HTTP status integer. |
| Acceptance is ONE status, and everything else is conservative | Exactly HTTP 202 is acknowledgement, because ingest answers 202 only after its publish resolves. No other 2xx is a quiet success. And no status — 4xx included — is ever proof of NON-delivery: ingest has no try/catch around its producer, and the configured address may traverse a gateway that synthesises a status, so a received code proves only that some endpoint answered. |
| Proof of non-delivery is STRUCTURAL and narrow | Only a resolved-nothing or never-connected transport shape may claim a request was not sent: `NameResolutionError`, or a `ConnectionError` carrying a DIRECT `SocketException` of `ConnectionRefused` or `AddressNotAvailable`. Never exception prose, never a walked exception chain — depth means another layer handled the failure first and may itself have been mid-exchange — and never an ICMP-derived code such as `HostUnreachable`, which the socket API permits on a send over an already-connected socket. Unknown and future enum values are ambiguous. The cost of being narrow is a delay; the cost of being broad is a duplicate. |
| ONE deadline, and it belongs to the component that classifies | Two timers cannot both be authoritative. The dispatcher owns one linked deadline covering DNS, connect, TLS, request body and response headers; the named client carries `Timeout.InfiniteTimeSpan`. A client-owned timer surfaces as a bare cancellation carrying no evidence about whether the request was transmitted — precisely the fact a claim-owning caller needs. |
| A redirect is a DELIVERY risk, not a routing preference | `AllowAutoRedirect` is off on the dispatch client because a 307 or 308 REPLAYS the POST body at a new location: an internal service answering a redirect could re-send a raw event to a destination the operator never configured, a second delivery the connector would never learn about. Cookies, ambient proxy and decompression are off for the same class of reason. |
| One dispatch is one attempt | No retry policy, no resilience handler, no manual loop. A re-send is a later run's decision under the same idempotency key, where downstream dedup can absorb it — not a silent second POST inside one attempt. |
| The destination is application configuration, and fail-closed | Required, validated at startup, with no repository default and no fallback address. A deployment that forgets it must stop, not quietly publish to a default. Nothing tenant-supplied can reach it. |
| `event_time` is IDENTITY, so changing its spelling is a data change | orqentra-ingest hashes the `event_time` string VERBATIM into an event's downstream identity. A connector may preserve its existing wire text, but only through a bounded, exactly-parsed, UTC value that denotes the SAME INSTANT as the typed timestamp — a disagreement fails closed. There are never two unchecked sources of event-time truth. The UTC designator is checked against the TEXT, never inferred from a parsed offset: a format specifier that accepts an ABSENT timezone hands the value the HOST's local offset, so an offset-only rule would reject a timezone-less timestamp on a developer machine and ACCEPT it in a UTC container. A validation answer that changes with the deployment's time zone is not a validation. |
| A consumer must not trust the boundary's DEFAULT (Item 11, O3b) | `ConnectorDispatchOutcome.Accepted` is that enum's pre-existing ZERO value, so `default(ConnectorDispatchResult)` reads as an acceptance carrying a null message. A caller that turns an acceptance into a TERMINAL state — Odoo Backfill writes a `dispatched` row the reclaim path never revisits — must therefore require the CLOSED PAIR, `Accepted` **and** `Acknowledged`, never `IsAccepted` alone. `Acknowledged` is reachable only through the dispatcher's own `Accepted()` factory, which is reachable only from an exact 202. |
| Delivery certainty is not an instruction (Item 11, O3b) | It answers "may this already have been published?", which only a caller holding a CLAIM needs. Odoo Backfill is dispatch-first and holds none, so it neither releases on `DefinitelyNotSent` nor retains on `PossiblyDelivered`: everything that is not an acknowledgement is simply not one, and writes nothing. A consumer that turns the dispatcher's failure vocabulary into a state machine has adopted someone else's ownership model. |
| An identity-bearing byte is not a formatting choice (Item 11, O3b) | Where a connector already emits events, convergence must preserve the exact `event_time` text and the exact `payload` serialization — property order and explicit nulls included — because ingest hashes them verbatim. Decomposing an existing envelope is safe; re-authoring one silently re-identifies every event that connector has ever sent. |
| A converged consumer holds no transport (Item 11, O3b) | Odoo Backfill no longer holds `IHttpClientFactory`, `IConfiguration` or a transport deadline, and its private ingest URL resolver — which fell back to `http://localhost:3001` — is deleted. An executor that cannot resolve an address or open a connection cannot route a raw event around the configured destination, cannot read a response body, and cannot acquire its own timeout. The absence IS the control. |
| Releasing a CLAIM needs affirmative proof, and the complete pair (Item 11, O3c) | Odoo Sync is claim-first: when the dispatcher answers, a fenced row is already owned, and releasing it makes the record immediately re-dispatchable while downstream duplicate suppression is only a finite Redis window. Release therefore requires the CLOSED PAIR `TransientFailed` **and** `DefinitelyNotSent` — the complete shape the dispatcher can actually construct, since the transport classifier's certainty reaches a result through that one factory. **Certainty alone must never authorize a release:** the public struct permits `Accepted + DefinitelyNotSent`, and a predicate reading one field would treat that contradictory value as proof of non-delivery and free a live claim on it. A false "never sent" duplicates a published event; a false "ambiguous" costs one lease of delay. |
| A contradictory verdict fails CLOSED (Item 11, O3c) | Every result matching neither closed pair — including `default(...)`, every `PossiblyDelivered`, every non-202 and every pair no factory produces — writes NOTHING. The row keeps `status = 'claimed'` and its owner's token, and the lease decides when it is retried. A consumer that writes terminal state on a verdict it does not recognise has invented an outcome the boundary never gave it. |
| Cancellation carries certainty, never an outcome (Item 11, O3c) | `ConnectorDispatchCanceledException` says only whether the send had begun, because that is the one fact nothing observable afterwards can reconstruct. `DefinitelyNotSent` releases the claim, `PossiblyDelivered` retains it, and BOTH rethrow — a cancellation is never converted into a record outcome and never swallowed. A consumer must not approximate this boundary with a pre-send check of its own: such a check runs before the call and misclassifies everything cancelled between the check and the send. |
| Lease arithmetic must name the deadline that actually governs (Item 11, O3c) | `OdooClaimLease.AssumedIngestTimeout` bounds how long a worker may legitimately own a record, so it must reference the deadline that bounds the dispatch a claim-owning path really takes — after O3b and O3c that is `ConnectorRawEventDispatcher.DispatchDeadline`, not Odoo's own. **At the O3c checkpoint** `OdooHttpDeadlines.Ingest` still existed and both values happened to be 15 seconds, so a VALUE assertion could not tell them apart, and a probe repointing the lease back at the Odoo deadline went undetected until the test pinned the SYMBOL in source. **O4 has since removed `OdooHttpDeadlines.Ingest` outright: there is no second live deadline today, and the lease authority is `ConnectorRawEventDispatcher.DispatchDeadline` alone.** The rule stands for the next coincidence — where two constants coincide numerically, pin the reference, not the number, and land the repoint in the SAME commit as the cutover, so no revision exists in which the arithmetic tracks a deadline that governs nothing. |
| A dead DISPATCH consumer does not make a config key dead (Item 11, O4) | `Odoo:IngestUrl` once named the legacy ingest destination AND seeded `OdooProtectedDestinations` — the set of Orqentra's own dependencies a tenant-configured Odoo URL may never reach, which deliberately OUTRANKS the operator private-destination allowlist. O4 deleted the dispatch resolver and KEPT the seed: the two ingest keys do not resolve to the same host token (`Odoo:IngestUrl` ships as the NAME `localhost`, `Connectors:IngestBaseUrl` is environment-supplied and typically an address or service hostname), so removing the legacy key would be a strict REDUCTION of the protected set rather than a cleanup. **Before deleting configuration whose consumer died, enumerate every OTHER reader — a security control that merely reads the same key is easy to miss and expensive to lose.** |
| A config-presence proof must read the FILE, not the composed view (Item 11, O4) | The test host runs Development, so `appsettings.Development.json` masks a deletion from `appsettings.json` — the file a production deployment actually reads. A probe removed the key from the production file and the suite stayed green. Assert security-relevant configuration in EACH shipped file on disk, not only in `IConfiguration`. |
| One policy shape across every tenant table (Item 11, O5) | `FORCE ROW LEVEL SECURITY`, a `NULLIF(current_setting(...), '')::uuid` comparison and an explicit `WITH CHECK` are the canonical shape. Three Odoo tables diverged on all three for eighteen migrations. It cost nothing at runtime — FORCE binds only the TABLE OWNER, and `orqentra_api` is neither owner, SUPERUSER nor BYPASSRLS — which is exactly the trap: the safety came from facts about the ROLE, not from the policies. **Do not let a policy's correctness depend on who happens to be connecting.** Normalise the shape, then assert it in the catalog. |
| A guarantee no runtime query can observe must be asserted in the catalog (Item 11, O5) | Removing `FORCE ROW LEVEL SECURITY` changes nothing any behavioural test can see while the runtime role is not the owner — a probe confirmed it failed the catalog assertion and NO cross-tenant test. So `relforcerowsecurity`, the policy `qual` and a non-null `with_check` are read from `pg_class`/`pg_policy` directly. Match semantically (key present, `NULLIF` present, `with_check` equals `qual`), never on raw expression text: `pg_get_expr` normalises casts and whitespace, so a literal-string assertion is fragile, not strict. |
| RLS is the ORGANIZATION boundary; the connector-instance boundary is keys and predicates (Item 11, O5) | `odoo_synced_records` has a GLOBAL primary key on `idempotency_key` alone. Two connector instances of one tenant sit inside the same organization, so no policy could ever separate them — and a collision would not raise, it would return AlreadyDispatched and be counted as a duplicate skip. Silent data loss, one tenant, green suite. `connectorId` therefore belongs in the idempotency preimage and in the application predicates, and **must not be added to an RLS policy for symmetry**. |
| An unrestored backup is not a backup (Item 11, O5) | Before an irreversible migration touches real development, take a fresh custom-format dump, keep it outside the repository, and **restore it into a disposable database and verify it** — migration head, the absence of the pending version, the shape the migration is about to change, and row counts against the live baseline. `pg_restore --list` proves a file is readable, not that a database can be rebuilt from it. Apply through Flyway alone, never by running the statements by hand, with the application stack stopped and zero client sessions against the target. |
| Ingest authentication — **DELIVERED (Item 12 closed)** | **Current:** delivered by Item 12 and active in real development since the S5 cutover (2026-09-29): every dispatch carries an IAM organization-scoped service token, `POST /v1/events` verifies it (S3a) and binds the connector under the token organization's RLS (S3b), and an anonymous request is a 401. See the Item 12 closeout in `docs/06_CONNECTOR_FRAMEWORK.md`. *Historical record, kept as written before S5:* No connector authenticates to `orqentra-ingest`, because the service enforces nothing and a token nothing validates would hide the gap. This is HIGH-PRIORITY Item 12 security and tenant-isolation debt. A hardening slice may neither worsen it nor pretend to have closed it. Retiring the dead Odoo-specific ingest client in O4 neither closed nor altered it. Item 12 S3a added an **unmounted** service-token verifier to `orqentra-ingest`, and S3b an **unmounted** tenant-scoped connector binder; neither is on the request path, so neither closed nor altered this debt. S5 closes it. *(S5 did close it — see above.)* |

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

### Tenant-owned foreign keys

**A foreign key does not prove tenant ownership.** PostgreSQL performs referential-integrity checks
internally, **outside** the querying role's RLS policies. A child row whose own `organization_id` is
genuinely the session's tenant satisfies `WITH CHECK`, and a single-column reference such as
`(connector_id) → connectors(id)` is then satisfied by *any* tenant's connector — the check sees rows
RLS hides. The link lands inside the tenant's own visible data, and the constraint doubles as an
oracle: success reveals whether an arbitrary identifier exists in any tenant.

**Rule:** a tenant-owned child that references a tenant-owned parent must encode organization identity
in the foreign-key path — directly, as `(organization_id, parent_id) → parent (organization_id, id)`,
or transitively, through another composite reference that already carries the tenant. Where the parent
lacks a unique key on `(organization_id, id)`, add a redundant one purely as the FK target; it adds no
business uniqueness when `id` is already unique.

RLS and an explicit repository predicate remain necessary as well: RLS separates tenants, a
`connector_id` predicate separates two instances inside one tenant, and the composite key stops a row
from pointing across tenants — three mechanisms defending three different things. V038 applies this to
all four generic connector-persistence tables, proven by real-PostgreSQL tests that attempt the
cross-tenant and cross-connector references as the restricted role.

---

## Database Roles (Target Production Model)

PostgreSQL access uses separate, least-privilege roles. These are the **approved target**.

**Both application services now run as least-privilege roles.** `orqentra-api` connects as `orqentra_api` and `orqentra-iam` as `orqentra_iam` — each `SUPERUSER=false`, `BYPASSRLS=false`, `CREATEDB=false`, `CREATEROLE=false`, no role memberships, no table ownership, no `CREATE` on `public` — and both are fully subject to Row-Level Security. The superuser role `orqentra_dev` remains the schema owner and migration/operator identity only; it is not an application runtime identity for either service.

**No committed configuration can put a service back on the privileged role.** Neither ships a working credential, and both fail closed: the API refuses to start without `ConnectionStrings:Postgres` and rejects any connection string naming `orqentra_dev`; IAM's configuration schema requires a database password and its launcher fixes the role to `orqentra_iam`. Local development passwords live in **separate** DPAPI CurrentUser artifacts outside the repository, so compromising one service's local credential does not yield the other's database identity.

`orqentra_bootstrap_resolver` (V033) is a NOLOGIN, non-superuser, non-BYPASSRLS role that exists solely to own the two `SECURITY DEFINER` routing functions for `refresh_token_tenant_index`. Its only privilege anywhere is `SELECT, INSERT` on that one routing table; it can reach no tenant table. `orqentra_auth` and `orqentra_migrator` remain approved-but-not-yet-created.

### `orqentra_ingest` — the read-only connector-binding identity (Item 12, S2)

**A live identity in real development since the S5 cutover (2026-09-29).** S2 delivered the grant script and its proof; the cutover created the role with `ingest-db-credential.ps1 -Action provision-role` and applied that same committed script byte-for-byte. The role is `LOGIN NOSUPERUSER NOBYPASSRLS NOINHERIT NOCREATEDB NOCREATEROLE NOREPLICATION`, with no memberships and owning nothing, and its Item 12 privilege surface is exactly `CONNECT` on the database, `USAGE` on `public` and table-level `SELECT` on `connectors` (which has RLS enabled and forced, policy `tenant_isolation`). PostgreSQL's built-in `PUBLIC` defaults still apply to it as to every role — for example `TEMP` on the database, `USAGE` on `public` and `EXECUTE` on functions granted to `PUBLIC` — and are **not** Item 12 grants. The committed S2 script (unchanged since `b1d402c`) remains the **only** grant authority; no Flyway migration creates the role or owns its grants. *(Before the cutover this paragraph read: repository model only — role not created, grants not applied in real development.)*

**The posture is checked BEFORE anything is granted, and the script refuses rather than reports.** Verifying posture afterwards would mean the privileges had already landed on an identity the script then declared unacceptable. The pre-grant guard refuses unless the out-of-band role is exactly:

`LOGIN` · `NOSUPERUSER` · `NOCREATEDB` · `NOCREATEROLE` · `NOREPLICATION` · `NOBYPASSRLS` · `NOINHERIT` · **zero role memberships** · **owns nothing** in the target database.

Three of those deserve their reasons stated, because they are the ones an ordinary least-privilege review misses:

- **`NOREPLICATION`.** A replication role streams the cluster and reads every tenant's rows without ever issuing a `SELECT`, so no table grant matrix constrains it. It is a total RLS bypass wearing a different name than `BYPASSRLS`.
- **Zero memberships, in ANY role.** `REVOKE ALL … FROM <role>` removes only what the role holds *directly*. Anything reachable through a parent survives the revoke and never appears in the role's own ACL entry, so the approved matrix would describe part of its privileges rather than all of them. The rule is zero, not a whitelist of known-dangerous parents: a whitelist needs maintaining forever and misses whatever is added next.
- **Owns nothing.** An owner holds implicit rights over its object regardless of the matrix, and without `FORCE` would bypass that object's own RLS. The check is per-database, which is what `pg_class` can honestly answer; apply the script to each database the role should hold privileges in.

**The granted matrix is one line:** `CONNECT` on the current database, `USAGE` on `public`, and `SELECT` on `connectors`. No write verb, no second table, no sequence, no function, no `GRANT OPTION`, no `ALTER DEFAULT PRIVILEGES`. The script never creates or alters a role.

**Table-level `SELECT` is safe here only because `connectors` carries `FORCE ROW LEVEL SECURITY`.** The grant decides access to the *table*; the `tenant_isolation` policy decides which *rows*. Column-level grants were considered and rejected: the policy itself reads `organization_id`, so a column list would have to include it anyway, and pinning one would turn every future column addition into a privilege question.

**Grants are not Flyway.** Role creation is a privileged operator action out-of-band; the grant script is applied by hand to an already-migrated database. S2 adds no migration.

### `orqentra_validate` — the column-scoped connector-contract read identity (runtime event-type enforcement, E1)

**Defined, proved, NOT PROVISIONED.** E1 delivered `infra/docker/postgres/operator/orqentra_validate_grants.sql` and its
proofs only. No `orqentra_validate` role, grant or credential exists in real development, and no service connects
as it: runtime event-type enforcement is NOT IMPLEMENTED. Creating the role and its credential is E5, and the
real-development cutover (E6) is BLOCKED until a discovery-coverage guard exists (approved D4).

**Posture.** Refused before anything is granted, as for `orqentra_ingest`:

- `LOGIN` · `NOSUPERUSER` · `NOCREATEDB` · `NOCREATEROLE` · `NOREPLICATION` · `NOBYPASSRLS` · `NOINHERIT`;
- **zero role memberships**;
- **owns nothing** in the target database: no database, schema, relation, sequence or function.

**Surface — COLUMN-level, deliberately narrower than `orqentra_ingest`:**

- `CONNECT`;
- `USAGE` on `public`;
- **since H1c-F5 (the F5 posture):** `SELECT (id, organization_id, source_system)` on `connectors` and
  `SELECT (organization_id, connector_id, fence_generation, event_type_definitions)` on
  `connector_event_type_declaration_generations`, and nothing else. (E1 granted `connectors.event_type_definitions`
  instead of the history; re-running the F5 script REVOKES it. The script refuses a database without V042 before
  any privilege changes, so it never leaves a partial authority.)

That means no table-level `SELECT` on either table. `credential_ref`, `configuration`, `ues_mapping`, the
connector's CURRENT declaration and CURRENT generation, the history's hash and timestamps, and every other column,
including columns added later, are unreadable. Both tables are RLS `ENABLE` + `FORCE`. There is no write verb, no other table, no sequence, no function,
no `CREATE`, and PUBLIC is untouched.

`orqentra_ingest` chose table-level SELECT because a column list must include the `organization_id` the policy
reads. The validate list includes it on purpose, and the harness proves the column grant works under the
`tenant_isolation` policy (`ENABLE` + `FORCE`).

**The script is one transaction.** It checks the posture guard, normalizes, grants, and then verifies the
effective privilege by any route (direct, PUBLIC or membership). A failed assertion rolls back every grant it had
already issued; the harness proves this with a PUBLIC-widening case.

**No enforcement record is written to the database** (approved D2). A refusal is recorded on the canonical
pipeline DLQ plus closed logs, so this role never needs a write grant.

#### The connector-contract lookup that uses it (E2 built it; E3 MOUNTED it in source — NOT DEPLOYED)

E2 added `services/orqentra-validate/src/contract/`: `PgConnectorContractLookup`, the stored-declaration parser,
the `payload._source_event_type` carrier reader and the pure decision core. *(At E2 nothing in the running service
imported them.)* **E3 mounted them in validate's committed source** (see "E3 — the mounted runtime identity" below).
No role exists in real development and E3 is not deployed, so **no real-development service connects as
`orqentra_validate` yet**. The security properties of the lookup:

- **Lookup key:** the VERIFIED organization (header = body, canonical) plus the body `connector_id`. The
  organization is applied twice: as the transaction-local RLS context (`set_config(…, true)` inside
  `BEGIN READ ONLY`) and as an explicit `organization_id = $2` predicate. Session-level context is never used,
  and the client is destroyed when BEGIN or ROLLBACK fails.
- **Narrow read:** only `source_system` and `event_type_definitions` are selected; `id` / `organization_id`
  appear only in the predicate. Every column touched is inside the E1 grant, so a regression to a forbidden
  column or `SELECT *` is a 42501 at runtime — which the lookup throws, never answers.
- **No enumeration:** missing, foreign-tenant and RLS-hidden connectors are the same frozen `NotFound` value,
  reached through the same statements. A non-canonical `connector_id` is `NotFound` without a query.
- **Infrastructure failure is never a decision:** every connect, BEGIN, statement, row-shape and ROLLBACK failure
  throws `ConnectorContractLookupFailed` (fixed message, closed failure code, driver error neither wrapped nor
  chained). The closed result union has no error member, and the decision core throws on any input outside it.
  E3's consumer must let that throw propagate: no DLQ record, no offset commit.
- **No sensitive outputs:** results, refusals and errors never carry the event-type value, the payload,
  `source_raw`, the stored declaration, SQL, parameters, connection details or credential fields. Nothing in
  `src/contract/` logs.

#### E3 — the mounted runtime identity (in source; NOT DEPLOYED)

- **Fail-closed startup.** `prepareValidateRuntime` runs before Nest: `POSTGRES_HOST/PORT/DB/USER/PASSWORD` are
  mandatory and `POSTGRES_USER` must be EXACTLY `orqentra_validate` (refusals name variables, never values); then
  PostgreSQL itself must report the F5 posture (H1c-F5) — `session_user = current_user = orqentra_validate`, LOGIN,
  NOSUPERUSER, NOBYPASSRLS, NOINHERIT, NOCREATEDB, NOCREATEROLE, NOREPLICATION, zero memberships, owns nothing,
  CONNECT, USAGE without CREATE on `public`, no table-level privilege on `connectors` or the declaration history,
  readable columns EXACTLY the three connectors columns and the four history columns, the history present (V041 is
  refused), no column write, no privilege on any other relation or sequence, RLS enabled and forced on both.
  Any deviation ends the pool and exits; the service never grants, repairs or widens anything, and there is no
  "warn and continue" and no permissive fallback.
- **No credential in Git.** The password is read only from the environment (`config/validate-env.ts`); E5's tooling
  delivers it (below). A rebuilt validate image without that configuration refuses to start.
- **Infrastructure failure is never a refusal at the consumer boundary.** A lookup failure is logged once with a
  closed `lookup_failure` code and RETHROWN: no DLQ record, no dedup mark, no offset commit.
- **Closed refusal logging.** A declaration refusal logs only `failure_reason`, `failure_detail_code`,
  `refusal_cause`, the verified organization, the canonical connector id and the request id — never the event type,
  payload, `source_raw`, declaration, configuration, `credential_ref` or a database message. Proved with seven
  planted canaries across every DLQ record, log line and thrown error of the mounted end-to-end run.
- **One declaration authority (E4).** Classify holds none: no lookup, no database, no declaration refusal, and the
  retired placeholder's log line that wrote the event type on every event is gone. A second authority would re-judge
  an accepted event against a possibly narrowed declaration; guards refuse its return.
- **Defence in depth, proved.** With RLS deliberately defeated by an always-true policy (harness probe
  `permissive-policy`), the mounted path still never sees a foreign connector: the explicit organization predicate
  holds on its own. With the predicate mutated away under the same probe, the foreign connector becomes visible and
  the run fails.

#### Validate credential and runtime tooling (E5) — proven only in disposable infrastructure

**Status.** Tooling only. **Real-development `orqentra_validate`, its credential and its grants are NOT PROVISIONED,
and E3/E4 are NOT DEPLOYED.** Running these tools against real development is the E6 cutover, BLOCKED until H1 (D4).

**The role and its credential** (`scripts/validate-db-credential.ps1`: `status | load | provision-role |
rotate-password | verify-role`):
- The role name is the literal `orqentra_validate` — not a parameter. The password (48 CSPRNG bytes over a 64-symbol
  alphabet) is stored DPAPI CurrentUser at `%USERPROFILE%\.orqentra-pg-validate.xml`, outside the repository; it is
  never printed, never an argument, never in `.env` or a plaintext file, never in an exception message.
- `provision-role` refuses an existing role (it never ALTERs one into compliance), an existing stored credential and a
  pending rotation artifact. It stores the credential FIRST (and removes it if `CREATE ROLE` fails), creates the role
  `LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT` over stdin with statement logging
  suppressed for that session (failure output is withheld because it could echo the statement), then applies the
  committed E1 grant script byte-for-byte — refused unless the working file equals its `HEAD` blob. There is no
  PowerShell grant matrix.
- Proofs: the exact E1 posture from the catalog; a direct login over the container's NETWORK address (scram) — never
  trusted loopback, where any password is accepted; denials of `credential_ref`, `SELECT *`, a write, another table and
  `SET ROLE orqentra_dev`; a wrong password refused.
- `rotate-password` requires the exact posture first, stages the new password in a pending DPAPI file, `ALTER ROLE …
  PASSWORD` only (no attribute or grant change), then promotes it atomically and proves the previous one is refused.
  `status -IncludeDatabase` reports `consistent`, `absent`, `MISMATCH` or `POSTURE DRIFT`; plain `status` makes no
  database call.

**The container** (`scripts/validate-runtime.ps1`: `validate | render | snapshot | barrier-capture | barrier-status | activate | rollback | status` — the two barrier actions and the activation gate since H1c-F5;
`infra/docker/docker-compose.validate-db.yml`):
- The overlay is never auto-merged (not `docker-compose.override.yml`); it sets the literal role and
  `${ORQENTRA_PG_VALIDATE_PASSWORD:?…}` — no default password, no fallback role. The tool pins its reviewed digest.
- The password is loaded from the DPAPI store and passed ONLY in the environment of the one `docker compose` child
  that renders or recreates `orqentra-validate` (`--no-deps`); never an argument, `.env` or a generated file.
  Accepted limitation: like any container environment, it is visible to `docker inspect` on the host.
- Fail closed on contamination: another service's or a privileged secret in the caller's environment
  (`POSTGRES_PASSWORD`, `PGPASSWORD`, `FLYWAY_PASSWORD`, the API / IAM / ingest database passwords, Vault tokens,
  private keys), a pre-set `POSTGRES_USER` or validate password, or any enforcement-bypass name — in the environment or
  the env file. There is no permissive mode (validate reads an allowlisted, reviewed set of variables).
- `activate` requires a pre-E3 snapshot, the committed grant script and a passing `verify-role` (the owner password is
  read in memory from the env file for that child only), then waits for `/health/ready` with
  `contract_database_verified` and checks the recreated container records the literal role. `status` is read-only.
  `rollback` needs `-ConfirmRollbackToPreE3Image` and restores the previous IMAGE — not a permissive mode.

#### Runtime Event-Type H1 — Discovery / Declaration Coverage Guard (designed; NOT IMPLEMENTED)

- **Audit finding:** `PUT /v1/connectors/{id}` can replace (narrow) `event_type_definitions` with no lock, no CAS and
  **no audit row**; H1c makes declaration replacement row-locked, observed-value-predicated and fail-closed audited
  (`connector.event_type_definitions.updated`, safe facts only).
- **No bypass:** no force flag, environment switch or override for coverage. Refusals carry catalog identifiers and
  counts only — never model names, field lists, configuration, URLs or credentials — and are tenant-scoped.
- **Refusal precedes secrets:** an under-covered run is refused before any Vault read or vendor call.
- **H1a (DONE, NOT WIRED):** the coverage result type is API-safe by construction — outcome, missing catalog
  identifiers and closed codes only; Odoo model names stay in an internal diagnostic that is never part of it.
- **H1b (DONE):** a coverage refusal happens before ANY credential presence check or read, source client, run row or
  dispatch; its 409 message and its configuration-fault health text carry only the closed reason and catalog
  identifiers (five planted canaries — URL, secret, model name, field name, declaration JSON — proven absent). The
  `backfill_started` request-intent audit is intentionally written before eligibility / coverage, so refused requests
  stay audited; no source work precedes coverage.
- **H1c-F1 (DESIGNED, NOT IMPLEMENTED):** the advisory-lock fence was REJECTED — a dropped lock connection lets a live
  executor emit after a narrowing. The approved fence is a monotonic generation persisted with the declaration (V042),
  frozen at run admission, verified by ingest in its tenant-scoped binding read (409, no publish, no cache), and bound by
  validate to the declaration of that generation. No new ingest grant. Validate's E1 grant gains exactly one 4-column read
  on the history table (E1 v2). The fence value is protocol state: never logged, and never accepted from a body.
- **H1c-F2a (DONE, operator tooling; NOT run in real development):** the fence functions' SECURITY DEFINER owner is
  `orqentra_event_type_fence` — NOLOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT, no
  password, no membership in either direction, no grant, owns nothing before V042. Its bootstrap refuses every
  dangerous drift instead of repairing it (only INHERIT → NOINHERIT is normalized, as it only removes privilege), and
  never creates, reads, requests, stores or emits a password. V042 asserts the posture and refuses without it, so the
  triggers can never run as the SUPERUSER + BYPASSRLS migration identity.
- **H1c-F4 (DONE in committed source; NOT DEPLOYED):** ingest checks the fence only after authentication and a
  successful tenant binding, so a foreign connector — even with its real generation — gets the existing
  byte-identical 403 and the fence is never an existence oracle; a database failure stays 503. Every fence defect
  is one fixed 409 that names no generation and never distinguishes stale from future; the closed category alone is
  logged. The generation is read under the existing transaction-local tenant context and RLS with no grant change,
  no cache and no history access, and is never converted through a JavaScript number. The raw header carries the
  VERIFIED persisted value — the only fence-value transport after ingest. F4 is not a standalone control: validate
  stays generation-unaware until F5.
- **H1c-F5 (DONE in committed source; NOT DEPLOYED):** validate's raw fence is a structural input — missing,
  repeated or non-canonical is refused before dedup and lookup, so a duplicate can never bypass it — and is never
  defaulted ("generation 1") or replaced by the current declaration. Its single lookup binds the verified
  organization (transaction-local context + explicit predicates on BOTH tables + RLS on both), the body connector and
  the exact generation; a foreign or missing connector is one NotFound whatever the generation (no generation-existence
  oracle); an unknown generation is a closed `fence_generation_unknown` cause that carries no number. The generation
  never reaches a log, DLQ record, metric, health response or downstream header. The validate role is least-privilege
  for exactly this read (above). ACTIVATION is fail-closed: `scripts/validate-runtime.ps1 -Action activate` refuses
  an F5 validate until a raw-backlog barrier captured with legacy ingest quiesced is proven drained from the validate
  group's committed Kafka offsets (exact BigInt; cluster id, topic set, partition set and group must match the
  artifact; corrupt artifacts, missing offsets and Kafka errors refuse). There is no force, skip or environment
  bypass. The artifact holds no secret (no broker address or credential).
- **Runtime Event-Type H1 — DONE + VERIFIED (2026-10-03), NOT DEPLOYED.** The closeout re-verified: no credential,
  declaration, configuration or fence-generation logging; no caller-controlled fence; no cross-tenant generation
  oracle; no BYPASSRLS runtime role; validate history access column-scoped (no table-level SELECT, no write); no
  runtime history writer; no allow-all declaration; no barrier bypass. Live provisioning (fence owner, V042, validate
  F5 grants and credential) and activation are E6 only.
- **E6-P1 (2026-10-03, read only, PASSED; nothing provisioned).** Every live read went through the container's own
  owner environment or in-memory credentials forwarded by name — no password, connection string, token, credential
  reference, connector configuration, declaration, raw payload or fence generation was printed or recorded; the
  cluster id, PostgreSQL system identifier, image IDs and organization / connector ids are recorded as safe operator
  metadata. Live: `orqentra_ingest` LOGIN / NOSUPERUSER / NOBYPASSRLS / NOINHERIT with table-level `SELECT` on
  `connectors` only; `orqentra_validate` and `orqentra_event_type_fence` absent; no validate credential store and no
  barrier artifact under `%USERPROFILE%`. The final validate posture E6-P2 must reach (and `verify-role` proves) is
  LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION NOINHERIT, no membership, no ownership, column
  `SELECT` on exactly `connectors(id, organization_id, source_system)` and
  `connector_event_type_declaration_generations(organization_id, connector_id, fence_generation,
  event_type_definitions)`, no table-level SELECT, no write. **Security-relevant constraint:**
  `scripts/ingest-runtime.ps1 -Action rollback` restores `orqentra-ingest:pre-s5`, the pre-AUTHENTICATION image; it
  is forbidden for E6 (it would reopen anonymous ingest AND reintroduce an unfenced producer).
- **E6-P2A (2026-10-03, DONE): the live database authority now exists, inert.** `orqentra_event_type_fence`: NOLOGIN,
  NOSUPERUSER, NOBYPASSRLS, NOINHERIT, no password, no membership, owns exactly the five V042 functions, holds only
  history SELECT / INSERT / UPDATE, no schema CREATE. `orqentra_validate`: exactly the F5 posture above, proven by
  `verify-role` (scram direct login over the container network address, 11 denials, wrong password refused); its
  password exists only in the DPAPI store `%USERPROFILE%\.orqentra-pg-validate.xml` and is used by NO running
  service until P2C. No runtime role holds any history privilege. The pre-V042 backup lives outside the repository
  (`%USERPROFILE%\orqentra-backups`) and contains the database's data — treat it with the database's sensitivity;
  only its size and SHA-256 are recorded. Every credential (owner, Flyway, restore container) was read or generated in
  memory, forwarded to docker by name, and never printed.
- **E6-P2B (2026-10-03, DONE): the barrier is crossed.** F4 ingest is live with its S5 authentication intact (anonymous
  `POST /v1/events` → 401) and no history privilege; the F3 API is live with the scheduler disabled and no fence value in
  its logs. The Vault IAM runtime token is human-gated (`mfa-transit` requires a typed CONFIRM) — the operator ran it;
  automation must never answer that prompt. The barrier artifact holds only cluster id, topic pattern, group and
  offsets (no broker address, no credential). Forbidden for the rest of E6: starting `orqentra-ingest:pre-f4` or
  `:pre-s5` (`ingest-runtime.ps1 -Action rollback`), which would reintroduce an unfenced — and for `pre-s5`
  unauthenticated — producer.
- **SI-1 — scheduler database authority (DONE 2026-10-03; NOT provisioned or applied live).** The approved authority
  now exists in source: `orqentra_scheduler_bootstrap.sql` (refuses SUPERUSER / BYPASSRLS / CREATEDB / CREATEROLE /
  REPLICATION / NOLOGIN / membership / ownership / any privilege outside the approved surface; never sets or reads a
  password), V043 (the one role-scoped SELECT policy; refuses a missing or privileged role and a non-owner identity) and
  `orqentra_scheduler_grants.sql` (exact four columns; refuses a drifted role or policy topology). Proven on disposable
  PostgreSQL with real denials of every other column and table and every write, and with the API's tenant view
  byte-identical before and after. Static guards forbid BYPASSRLS, SECURITY DEFINER, a password, a membership and any
  extra grant in all three files. Until SI-2 / SI-3 the role has no credential and no runtime code uses it.
- **SI-2 — scheduler credential + launcher (DONE 2026-10-03; NOT provisioned live).** The `orqentra_scheduler`
  password is generated by `scripts/scheduler-db-credential.ps1` (48-character CSPRNG; a literal role, never a
  parameter), stored ONLY as a DPAPI CurrentUser CLIXML outside the repository (`%USERPROFILE%\.orqentra-pg-scheduler.xml`,
  written temp-file + atomic move BEFORE the database changes), and set with `ALTER ROLE … PASSWORD` on psql stdin with
  statement logging disabled for that session. It is never printed, never on a command line, never in `.env`,
  appsettings, compose or Git (guarded), and a file written for another role or another profile is refused, never
  coerced or regenerated. Provisioning refuses a database without V043 and ANY SI-1 posture drift, and changes only the
  password. The login is proven over scram on the container network address (loopback is trusted, so it proves
  nothing). The launcher handles it only when Odoo polling is effectively enabled: `verify-login` runs with no owner
  credential, failure stops the launch BEFORE the API child exists with no fallback identity, and
  `ConnectionStrings__Scheduler` is set in the child's process environment only and removed afterwards. With polling
  off (today) the credential is neither read nor decrypted, and a stray inherited scheduler secret is stripped.
- **D-SI-1 — disabled connector admission (APPROVED 2026-10-03; implemented in SI-3).** `connectors.enabled = false` is
  an authoritative EXECUTION KILL-SWITCH: a disabled connector cannot begin a new emitting execution, Manual or
  Scheduled, for every adapter. The check uses the SAME tenant-bound ownership observation as the rest of H1b (tenant
  binding first, so another tenant's connector is 404 and never reveals "disabled"), and refuses before Vault, vendor
  clients, source calls and dispatch; backfill's `backfill_started` request audit is the only side effect allowed
  before it. No caller can override it (no force flag exists or may be added). Fleet enumeration keeps filtering
  `enabled = true` and is NOT authority: a disable after enumeration is refused at admission. Ingest's F4
  disabled-binding refusal stays as independent defense in depth and must not be weakened. Already-admitted runs are
  not cancelled; their later dispatches are refused by ingest. **IMPLEMENTED by SI-3 (2026-10-04).**
- **SI-3 — scheduler runtime (DONE 2026-10-04; Polling OFF by default; NOT provisioned or enabled live).** The cross-tenant
  read exists ONLY behind the dedicated `orqentra_scheduler` login: an unpooled data source built by the scheduler itself
  (never registered in DI, never reachable from a controller, request service or repository), refused before connecting
  unless the configured username is exactly `orqentra_scheduler`, and verified (session/current user, the exact SI-1
  posture read as itself, the four-column read) at startup and on every leader tick — any failure refuses the scheduler,
  with NO fallback identity, while manual traffic continues. Its statements are server constants: identity pair only,
  `source_system = 'odoo'` bound from a constant, `enabled = true`. Authority ends at the identity pair: every candidate
  re-enters the tenant-scoped H1b funnel as `orqentra_api` under its own organization. Multi-replica safety is a
  session-level advisory lock on one connection for the whole tick (released in `finally`; a lost connection stops the
  tick). Logs carry only ids, closed outcomes and closed reasons — never configuration, `credential_ref`, connection
  strings, declarations, fence generations or exception text. `orqentra_api` gained nothing (no context → 0 fleet rows).
- **SI-4 — disposable end-to-end (DONE 2026-10-04; tests / harness / docs only; nothing live).** The whole chain was
  rehearsed from a clean disposable cluster with no real system participating (own container and label, loopback-only
  ephemeral port, 5432 / 5433 refused, a per-run database marker checked before any fixture write, no Kafka / Vault /
  IAM / Odoo / ingest; the operator's profile scheduler credential hashed before and after and untouched). The scheduler
  credential reached the API only through SI-2 provisioning and the unmodified launcher; polling off left a corrupt
  scheduler store unread. The database's own statement log proved the scheduler pool ran only identity / posture / lock /
  fleet statements as `orqentra_scheduler`, and that H1b reads and run rows were `orqentra_api`'s — authority ends at the
  identity pair. Unusable identities never fell back. Every output and the database log were scanned: no password,
  DPAPI payload, connection string or source credential.
- **SI-5A — live cutover preflight (PASSED 2026-10-04; read only; nothing live changed).** Operational boundary for SI-5B:
  Polling=true is forbidden until V043, the exact scheduler grants, the SI-2 credential and a Polling=false SI-3 API are
  all proven; the scheduler credential reaches the API only through the launcher's verify-login path, child-scoped; the
  obsolete pre-SI-3 API is never restored; emergency stop is a relaunch with `-DisableOdooPolling` (V043 is never
  down-migrated; revoke the role / credential only on suspected exposure).
- **SI-5B — live cutover (DONE + VERIFIED 2026-10-04).** `orqentra_scheduler` is live with exactly the SI-1 posture and
  four-column grant, V043 applied, and its DPAPI-stored credential verified (direct SCRAM; 14 denials; wrong password
  refused). Observed live: the scheduler session ran only as `orqentra_scheduler` / `orqentra-scheduler`, held the leader
  lock for the tick and sat idle while `orqentra_api` performed H1b and the run write; no fallback identity; the API
  still has no fleet view. Vault was unsealed and IAM confirmed by the human operator; no unseal material, password,
  token, connection string, configuration, payload or fence value was exposed. Polling is an operational override;
  disabling it is a relaunch with `-DisableOdooPolling`.
- **Connector Scheduler Identity — DESIGN COMPLETE (2026-10-03), NOT IMPLEMENTED.** Cross-tenant connector
  enumeration stays FENCED (`ListAllEnabledBySourceSystemAsync` throws unconditionally) and `Odoo:PollingEnabled` stays
  `false` until SI-1 … SI-3 are verified. Approved authority: a dedicated `orqentra_scheduler` LOGIN role — NOSUPERUSER,
  NOBYPASSRLS, NOCREATEDB, NOCREATEROLE, NOREPLICATION, NOINHERIT, no membership, owns nothing — with column SELECT on
  exactly `connectors(id, organization_id, source_system, enabled)` and one `FOR SELECT TO orqentra_scheduler` RLS
  policy; no write, no other relation, no secret, configuration, declaration or history column. **Rejected:**
  BYPASSRLS for any runtime role; any cross-tenant grant or policy for `orqentra_api`; a SECURITY DEFINER enumeration
  function (extra definer surface and a second instance of the `orqentra_migrator` ownership-transfer debt for no
  material gain). The scheduler credential is DPAPI-stored, loaded into its own connection string only when Polling
  is enabled, and is used for enumeration and the advisory leader lock only; every execution runs as `orqentra_api`
  under the candidate's organization through the gate and H1b. Scheduler logs carry ids, source and a closed outcome
  category only. Full threat model: docs/06, "Connector Scheduler Identity".
- **E6-P2C / R1 (2026-10-03) — E6 DONE + VERIFIED.** F5 validate is live with ONLY the `orqentra_validate` posture
  (`contract_database_verified`; activation re-ran `verify-role` with 11 denials). The controlled smokes were run by the
  operator through a single-use wrapper: the account password (and any MFA code) was typed by the operator, the access
  token stayed in memory and was never printed or written, and the agent never answered a credential prompt. Proven on
  live traffic: no fence value, declaration, configuration, credential or payload in API / ingest / validate logs;
  the fence header names were inspected with a non-committing, header-names-only read (no consumer group created). A
  failed login is not written to `audit_log`; successful logins are (`auth.login.success`). Organization display names
  are selectors, not authority — the `…0001` rename to `Int` changed the login company name, not any identity.
- **H1d (DONE in committed source; the real-development fleet scan has since PASSED, 2026-10-02):** the fleet coverage
  preflight is read-only by construction and by PostgreSQL (one `REPEATABLE READ` transaction with `SET TRANSACTION
  READ ONLY` confirmed; writes refused `25006`), fleet identity only (a restricted RLS-scoped identity is refused —
  it would see zero rows and report a false pass), no new role or grant, and no Vault, vendor, discovery, run,
  dispatch or Kafka path. Its output is identifiers, flags, closed statuses, counts and — for
  `COVERAGE_INCOMPLETE` only — the ordinal-sorted missing catalog identifiers; never the declaration, configuration,
  URLs, credentials, discovery model or field names, snapshot JSON, fence generation, history or the connection
  string. There is no repair, fix, apply, widen or refresh option; a failing connector is fixed through the audited
  declaration PUT.
- **H1c (DONE in committed source; NOT DEPLOYED):** a declaration replacement is tenant-bound end to end (RLS +
  explicit `organization_id` predicates + transaction-local context, which V042's history trigger also checks); a
  foreign connector is the same 404 as a missing one. Its refusal message carries only the closed reason and catalog
  identifiers — never model names, configuration, URLs, credentials, the submitted or stored declaration, a fence
  generation or a hash — and submitted unsafe values are not echoed (422 stays 422). The success audit
  (`connector.event_type_definitions.updated`) holds only generations, canonical-text hashes, counts, the added/removed
  catalog identifiers and the request id, is written in the same transaction (an audit failure rolls back the change),
  and is the only record of the change; no response, log or audit ever includes the raw declaration, `default_*`
  metadata, configuration, credentials, `source_raw` or discovery model fields. The API role gains no privilege: it
  never reads or writes the declaration history. The discovery `event_type_coverage` report exposes only the same
  closed status and catalog identifiers.
- **H1c-F3 (DONE in committed source; NOT DEPLOYED):** the fence is protocol state derived ONLY from the persisted
  connector row, in the same tenant-scoped ownership statement as the declaration. No request header, body field,
  query parameter or configuration value can produce or override it (a forged header and body canary are proved
  ignored); it is never logged (pinned), never in an event payload, never in run history, health or a response, and
  the run failure reason names no generation. A corrupt persisted generation fails closed as an infrastructure fault.
  F3 alone is NOT a safety control — ingest does not verify the fence until F4 — so it must never be activated in
  isolation.
- **H1c-F2 (V042 DONE in source; NOT applied to real development):** the fence's SECURITY DEFINER trigger functions
  run as `orqentra_event_type_fence`, never as the SUPERUSER + BYPASSRLS migration identity — ownership moves inside
  V042 before any trigger exists, every function pins `search_path = pg_catalog`, schema-qualifies application objects
  and has no PUBLIC EXECUTE, and trigger functions cannot be called directly. The history is RLS-forced and its writer
  is NOBYPASSRLS: the trigger inherits the caller's tenant context, refuses a mismatching one, and sets one
  (transaction-locally, restored) only when absent — reachable only by a superuser/BYPASSRLS writer, since
  `connectors` RLS is forced. Superseded generations are immutable for every writer, including the owner. No runtime
  role gained any grant; `orqentra_ingest`'s existing table-level `connectors` SELECT now covers the new column
  (recorded, not broadened). Only a superuser migrator can run V042 (ownership transfer); a non-superuser migrator is
  refused before any object exists.
- **D-H1-3 amendment:** a declaration narrowing must be refused while ANY execution can still emit a removed type;
  the run lease is an acceptable boundary only if H1c proves expired runs are fenced from publishing.

| Role | Type | Purpose |
|------|------|---------|
| `orqentra_iam` | runtime (login) | `orqentra-iam` runtime. Non-superuser, no BYPASSRLS. Narrowly allowed to execute IAM auth functions and write identity/session records. |
| `orqentra_api` | runtime (login) | `orqentra-api` runtime. Non-superuser, no BYPASSRLS. No cross-tenant auth-function execution. |
| `orqentra_auth` | NOLOGIN owner | Owns the hardened `SECURITY DEFINER` auth functions. |
| `orqentra_event_type_fence` | NOLOGIN owner (H1c-F2a bootstrap; owns the V042 fence functions) | Owns only the five V042 `event_type_fence_*` functions; holds only `public` USAGE + history SELECT/INSERT/UPDATE. NOINHERIT, no memberships, no password. Not created in real development. |
| `orqentra_migrator` | deployment | Flyway/deployment role only. |

**No service may run with `SUPERUSER` or `BYPASSRLS` in production.** Runtime roles are subject to Row-Level Security; tenant isolation is enforced by RLS, never bypassed.

### Refresh bootstrap under RLS

Moving IAM off `BYPASSRLS` exposed one genuine circular dependency. The refresh flow begins with a bare selector from an HttpOnly cookie that carries no tenant identifier, and the organization is a column of the very row RLS is hiding — so `SELECT … WHERE selector = $1` returned nothing and refresh, rotation, replay detection and logout all became impossible.

`refresh_token_tenant_index` (V033) resolves it, and is **routing only**:

```
selector -> bootstrap organization lookup -> SET app.current_organization_id
         -> RLS-scoped session_refresh_tokens SELECT ... FOR UPDATE
         -> Argon2id refresh-secret verification
         -> session-family validity  -> account-active re-check
         -> current membership re-check -> refresh / replay / logout
```

A bootstrap hit authorizes nothing. If the real row is absent under the resolved organization, or the secret fails verification, the request is denied with the same generic response as every other failure — an unknown selector is indistinguishable from a wrong secret, so it cannot be used to probe which tenant a selector belongs to. The table deliberately has no RLS (it must be readable before a tenant context exists) and holds only a random selector plus an organization id: no user id, session id, token hash, secret, email, role, address or device data. `orqentra_iam` holds **no** privilege on it — reads go through a `SECURITY DEFINER` resolver returning only `organization_id`, writes through a `SECURITY DEFINER` trigger — so the service cannot enumerate it, cannot repoint a selector at another tenant, and cannot delete a mapping to defeat replay detection.

Batch B replay semantics are unchanged: `A → B`, replaying `A` revokes the family including the legitimate descendant `B`. Consumed mappings are retained precisely so that remains true.

### Applying the runtime grant model

Role creation and runtime grants are applied **out-of-band by a privileged operator, never by Flyway** (see `migrations/postgresql/README.md`). The versioned grant model for `orqentra_api` is:

```
infra/docker/postgres/operator/orqentra_api_grants.sql
```

It is declarative and idempotent: it revokes the role's table privileges in `public`, then grants back exactly the approved matrix, so re-running it also removes privilege drift. It refuses to run if the role is `SUPERUSER` or has `BYPASSRLS`, contains no password or secret, and never grants `ALL`, changes ownership, or creates roles. The runtime password is supplied out-of-band through `ORQENTRA_PG_APP_PASSWORD` and appears in no file in this repository.

The same model, with a stricter pre-grant guard, covers `orqentra_ingest`:

```
infra/docker/postgres/operator/orqentra_ingest_grants.sql
```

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

### Current compliance debt — `ip_address`

**The rule above stands as written.** Four `orqentra-api` audit writers do not yet satisfy it:
`ConnectorConfigurationAuditWriter`, `ConnectorSecretRecoveryAuditWriter`, `OdooBackfillService` and
`OrganizationAudit` omit `ip_address` from their INSERT column list entirely, so the field is not
part of those records at all. `orqentra-iam` already complies. The generic Test Connection audit
writer complies from birth. This is recorded as debt, not resolved by weakening the requirement.

Note the distinction the column preserves: naming `ip_address` and binding NULL — an in-process
caller with no socket peer — is a truthful record. Omitting the column is not a record.

### Client address provenance — current limitation

`ip_address` is taken from `HttpContext.Connection.RemoteIpAddress`, the immediate socket peer.
`X-Forwarded-For`, `Forwarded` and `X-Real-IP` are deliberately **not** read: no trusted
ForwardedHeaders configuration exists in `orqentra-api`, and honouring them would let any caller
assert its own address into a permanent trail. **Behind an unconfigured gateway this therefore
records the gateway, not an asserted end client.** Audit IP is descriptive — being wrong is a
reporting defect — and is never an authorization input. A security identity would have to come from
a socket-only accessor, as IAM's rate limiter already does.

---

## Connector verification authority

`POST /v1/connectors/{connectorId}/test-connection` is **ConnectorOperate**: `admin`, `executive`,
`manager`. On a successful REAL connection test it certifies the exact configuration epoch tested.

A ConnectorOperate user MAY:
- invoke Test Connection and exercise the organization's stored connector identity;
- cause `verified_configuration_revision` to be set to the **exact** epoch that was tested.

A ConnectorOperate user MAY NOT:
- author or edit connector configuration (**ConnectorManage**);
- adopt or activate legacy configuration (**ConnectorManage**, plus `If-Match` and a pre-action audit);
- mutate credentials;
- choose which epoch is certified — the compare-and-set binds the exact tested revision and schema;
- certify a stale or newer configuration.

This is deliberate. Authoring configuration is a Manage act; observing that an already-authored
configuration genuinely connects is an Operate act, and verification records that observation. The
lifecycle already depends on it: after a secret recovery the documented next step is a fresh
test-connection, which is only meaningful if Operate can verify.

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

## Vault connector-secret metadata (operator)

An operator sometimes needs to prove that a maintenance action did **not** change a connector's
credential — most often after an ownership transition such as the D5 legacy adoption/activation
cutover. The evidence for that is the KV version number, and reading it must not require, or risk,
touching the credential itself.

```
. .\infra\docker\vault\bootstrap-local.ps1 -Action status      # unauthenticated seal check
& .\infra\docker\vault\bootstrap-local.ps1 -Action metadata `
      -OrganizationId <org-uuid> -ConnectorId <connector-uuid>
```

Dot-sourcing is unnecessary here and best avoided: unlike `api-token`, this action sets no
environment variable, so calling it normally keeps the script's internals out of the caller's scope.
It returns a structured object (`CurrentVersion`, `OldestVersion`, `CreatedTime`, `UpdatedTime`,
`VersionCount`, `Versions[]`) so automation need not scrape the console.

**Metadata only.** KV v2 stores a secret's value under `secret/data/...` and its version bookkeeping
under `secret/metadata/...`, and Vault treats those as separate ACL targets. The
`orqentra-metadata-<env>` policy grants `read` on the metadata path and **nothing else** — no data
read, no create/update/patch, no delete/destroy/undelete, no policy or token administration.
`secret/data` read is deliberately not granted "for convenience": it would make a routine version
check indistinguishable from a credential read in the Vault audit log, and would make the token
worth stealing.

**Two trust levels: root bootstraps once, routine reads are non-root.**

```
& .\infra\docker\vault\bootstrap-local.ps1 -Action metadata-bootstrap   # ONE-TIME, uses root
```

`metadata-bootstrap` is the only place root appears. Vault cannot mint a token without a token, so
the initial issuance is unavoidably privileged — but it is a deliberate operator ceremony. It writes
the policy and issues one operator credential carrying **only** that policy, then refuses to persist
it if it turns out to hold `root` or any unexpected policy.

The operator credential deliberately has **no token-creation capability**. With no ability to mint
children there is no `allowed_policies` surface to get wrong, and the credential simply cannot be
escalated — `-Action metadata` reads with it directly.

`-Action metadata` resolves **no root at all**. If the bootstrap has not been run it fails with an
instruction; it never falls back to root, because a command that silently escalated when its narrow
credential was missing would make the routine case indistinguishable from a privileged one.

**It does not disturb a running stack.** Unlike `-Action api-token`, which mints a runtime token and
revokes the one it replaces via accessor tracking — the token the running API holds — this action
mints nothing durable, revokes nothing, and never reads or writes
`%USERPROFILE%\.orqentra-vault-api-state.xml`. It is safe to run against a live API.

**Addressing.** The Vault path is derived from environment + `organization_id` + `connector_id`, all
validated (environment lower-case letters, both ids UUIDs). Operators never hand-type a Vault path:
a typo landing on another tenant's prefix would be a cross-tenant read, and free-text paths cannot be
validated. The resolved path is deliberately *not* returned — it embeds identifiers the caller
already supplied, and echoing it invites logging a tenant-identifying Vault location.

**Credential storage.** The operator token is persisted as a DPAPI-protected SecureString in
`%USERPROFILE%\.orqentra-vault-metadata-state.xml` — a **separate file** from the API runtime token
state. Two different trust domains: the API's token can read and write connector secret *values*;
this one can read version bookkeeping and nothing else. Sharing a file would let tooling for the
weaker credential overwrite or revoke the stronger one. The metadata tooling never reads, writes,
revokes or renews the API token or its accessor state.

Covered by `scripts/test-vault-metadata-tooling.ps1`, which runs against a **disposable** Vault
(port 8221; 8210 is refused outright). Beyond the happy path it asserts denials: the narrow token
cannot read secret data, write, delete metadata, destroy a version, rewrite its own policy, mint a
token, or read another environment — and proves those denials are the policy rather than an
impossible operation by showing root *can* destroy the same version.

**Root-non-vacuity.** Proving the narrow token works would not, by itself, prove the routine command
isn't quietly falling back to root. So the harness **discards root** after bootstrap and runs every
remaining assertion on the persisted credential alone, then removes that credential and confirms a
read becomes impossible. If a hidden fallback existed, neither step would fail.

## Local test-harness database credentials

The disposable PostgreSQL harnesses under `scripts/` (`test-connector-config-migration.ps1`,
`test-connector-config-rehearsal.ps1`, `test-iam-rls-harness.ps1`, `test-mfa-proof-harness.ps1`)
**must not** carry a database password in committed source. They resolve it at runtime:

```powershell
. "$PSScriptRoot\lib\local-postgres-credential.ps1"
$OwnerPw = Get-LocalPostgresOwnerPassword     # reads POSTGRES_PASSWORD from infra/docker/.env
Set-LocalPostgresPassword -Password $OwnerPw  # sets PGPASSWORD + FLYWAY_PASSWORD for this process
```

**Why it is read rather than generated.** These harnesses do not create the database server. They
attach to the existing `orqentra-postgres` container and authenticate as a role whose password they
do not control, in order to dump and clone the real development database. A per-run random value
cannot authenticate against it. The credential therefore has to come from the existing out-of-band
store — `infra/docker/.env`, which is gitignored and is what docker compose and
`scripts/start-local-dev.ps1` already consume. There is no committed default and no fallback: a
missing or empty file is a hard error, because a harness that invents a credential when it cannot
find one is a harness that silently tests the wrong thing.

**Never put the value on a command line.** `docker exec -e "PGPASSWORD=$pw"` and Flyway's
`-password=<value>` both place the plaintext in the child process's argv, where any local process can
read it from the process table. Pass the NAME only and let the value be inherited:

```powershell
docker exec -e PGPASSWORD <container> psql ...                     # value forwarded, not passed
docker run --rm -e FLYWAY_PASSWORD ... flyway/flyway:10 migrate    # same, into the container
```

The container does not inherit the host environment implicitly — `-e NAME` is what forwards it.

Historical note: these four scripts previously hardcoded this value as a literal, each commented
"local disposable container credential". That comment was wrong. The value was the long-lived
container's superuser password, identical in all four files and in `infra/docker/.env`.

**Harness assertions must not depend on live connector state, or print it.** A rehearsal harness
that asserted "every existing connector row is unadopted" broke the moment a real cutover
legitimately adopted one — and its failure label interpolated the raw configuration document,
printing a real instance URL and username to the console. Both are now prohibited: rehearsals assert
against a **deterministic fixture the harness itself seeds into the disposable clone**, and failure
messages carry booleans or field *names* only. Never emit a connector's URL, database, username,
`credential_ref`, secret, Vault path, or full configuration JSON.

**Do not pin migration counts.** Assertions like `Successfully applied 1 migration` are not durable
invariants — they break as soon as another migration is added. Assert that Flyway exited without
error and that the database **reached the expected version**, deriving that version from the
migrations directory where the test is not about a specific historical boundary.

**Guard the invariant, not the environment.** The MFA proof harness used to refuse to run unless the
development database was at V033. That was an environmental assumption, not a safety property, and
it stopped being true at V034 — leaving the harness permanently unrunnable, which is a worse
security outcome than the check ever bought. A target guard must assert the thing that actually
matters:

- the proof database is never the development database, and must name itself as a proof database;
- every mutating statement targets the disposable proof database (`postgres` only for administrative
  CREATE/DROP of that database and its role);
- the development database is fingerprinted before and after, and the run **fails** if identity,
  schema version or successful-migration count changed.

That last check is strictly stronger than pinning a version, because it holds at *any* version. The
guard is also injectable (`-ProofDatabase`) specifically so it can be exercised: passing the
development database name must abort before any database operation whatsoever. A guard nobody can
trigger is a guard nobody knows still works.

- **Add Connector (design 2026-10-04; not implemented).** Source secrets enter the browser only in the existing
  configuration step (password inputs, `autocomplete=new-password`), travel once in the `PUT …/configuration` body and
  are dropped on success and close — never stored in `localStorage` / `sessionStorage`, never in a URL, log, analytics
  event or error text, never re-displayed, never sent to `POST /v1/connectors`. `credential_ref` and Vault paths are
  never user-controlled (the server refuses a supplied `credential_ref`). The organization comes only from the
  authenticated context — no organization field or selector. `source_system` is a catalog lookup key, never a module
  path or a component registration from a server string. Permission hiding is UX; the API (`ConnectorManage` /
  `ConnectorOperate`) stays the boundary.

- **AC-0 registration catalog (2026-10-04).** `GET /v1/connector-types` is `ConnectorManage`-only product metadata:
  no tenant, connector, credential, Vault, configuration, secret, health, fence or scheduler data, and no database, Vault or
  source access (tripwire-tested). It cannot widen or narrow registration: validation never reads the catalog profile.

- **AF-2 Add Connector registration (2026-10-04).** The browser never supplies `credential_ref`, an organization or any
  server-owned field: the POST body is built field by field from the server catalog entry and pinned against the backend DTO.
  There is no credential / Vault-path / organization input. Secrets are entered only in the existing write-only configuration
  editor (one coordinated PUT with If-Match; plaintext dropped on save and on every close; never stored in browser storage,
  the URL, history or logs — tested). Registration is never auto-retried (no idempotency key exists); an uncertain result is
  shown as uncertain. No client-side delete or rollback exists. `ConnectorManage` remains the boundary; the flow renders only
  for `canManage`.

- **AF-3 Add Connector verification (2026-10-04).** Test Connection and Discovery send no body — they use the
  configuration and secrets the server already holds; nothing from browser state is re-sent. The declaration repair sends only
  `event_type_definitions` built from the server's current declaration plus the catalog's own definitions; it never sends a
  fence generation, an organization or `credential_ref`, and an unknown event type fails closed. No mutation is retried
  automatically; ambiguous outcomes re-read server state. Authorization stays server-side (ConnectorOperate for Test /
  Discovery, ConnectorManage for the update).

---

## Entity registry authority, tenancy and privacy (Step 13 design 2026-10-05; resolver S13-3 … S13-5, API S13-6 and UI S13-7 IMPLEMENTED IN SOURCE, nothing live)

Full design: `docs/03_BACKEND_RULES.md` → "Build Order Step 13". Schema and grants: `docs/04_DATABASE_SCHEMA.md` → "Step
13". Nothing here is provisioned.

- **Tenant isolation is layered.** (1) RLS: `tenant_isolation` FOR ALL with FORCE on `entity_canonical`,
  `entity_aliases` and `entity_merge_proposals` (V016, unchanged). (2) An explicit `organization_id` predicate in every
  query. (3) V044 composite FKs: an alias, a proposal or a merge pointer cannot reference another organization's entity,
  even for a privileged writer. (4) The cache key's first component is the verified organization. The resolver's
  organization is the **verified envelope organization** (header == body). The API's is the **validated JWT**. Neither ever
  comes from a body field.
- **Resolver identity `orqentra_resolve`** (S13-2 — IMPLEMENTED IN SOURCE 2026-10-06 as `infra/docker/postgres/operator/orqentra_resolve_bootstrap.sql` + `orqentra_resolve_grants.sql`; NOT provisioned live; no password, credential, connection string or launcher injection exists — S13-5): LOGIN NOSUPERUSER **NOBYPASSRLS** NOCREATEDB NOCREATEROLE
  NOREPLICATION NOINHERIT, no membership, owns nothing. Column-scoped SELECT + INSERT on the three entity tables only,
  plus column-scoped `UPDATE (subject_evidence_digest)` on `entity_aliases` (the evidence marker; 2026-10-05) and
  `UPDATE (status, superseded_at, superseded_reason)` on `entity_merge_proposals`. The V044 transition guard limits that
  second right to `pending → superseded (evidence_changed)` (2026-10-06). It cannot approve, reject, set review columns,
  retire canonicals, re-point aliases or delete anything. No DELETE / TRUNCATE, no schema CREATE, no other table.
  It is created by an operator bootstrap that refuses any other posture, and granted by a declarative, idempotent operator
  script that refuses a SUPERUSER / BYPASSRLS target (the `orqentra_validate` / `orqentra_scheduler` precedent). No
  SECURITY DEFINER function and no role-scoped policy are needed.
- **Merge-review authority stays in `orqentra-api`** under `orqentra_api`, with narrowly column-scoped UPDATE (proposal
  review fields, alias `canonical_id`, canonical status / merge pointer). It is gated by `EntityManage` (admin). Analysts
  (`EntityRead`) cannot mutate. `platform_role` is never a tenant bypass.
- **Foreign entity existence never leaks:** authorization runs before lookup, a cross-tenant id gets a 404 byte-identical
  to an unknown id, and a malformed id (including `ent_proposed_*`) is also a 404.
- **PII.** Entity names and source record ids are customer / vendor / product data:
  - The resolver never logs a name, normalized key, `source_id`, `source_raw` or payload. It logs ids, counts and closed
    decision codes only, and the existing `source_raw` log line is removed with S13-4.
  - Redis keys hash the source model and id.
  - DLQ records are unchanged (still no payload).
  - API errors carry codes only.
  - Audit rows carry entity / proposal ids and counts, never names or source ids.
  - Search runs server-side within the tenant, and pagination is bounded (≤ 100).
- **Data minimization:** the registry stores one canonical name (the founding source name) and its normalized key. Aliases
  store identifiers, not names. GDPR deletion of the registry is part of the existing tenant-offboarding deletion and is
  not redesigned here.
- **S13-1 carriers (implemented 2026-10-06).** `_source_entity_type` is an adapter assertion taken only from the closed
  `EntitySubjectTypes` vocabulary through the model's catalog descriptor. `_source_entity_name` is the catalog-named Odoo
  field, verbatim, and only when it is a non-blank string, with no fallback. A mapper's leaked reserved keys are removed
  before stamping, and vendor record keys never reach the envelope (tested fleet-wide). The carriers contain no
  organization, connector or credential identity. S13-1 added no logging, metric label, Kafka header, configuration or
  Vault use; `_source_entity_name` (business naming data) travels only inside the event payload, under the existing
  payload privacy rules.
- **Secrets / connectors:** unaffected. The registry never reads Vault or connector credentials. The connector model
  changes only through slice S13-1 (two catalog-owned payload carriers, approved mapping `res.partner` → `party`,
  `product.template` → `product`), which is separately authorized.
- **Evidence fingerprints (D-S13-16; closeout 2026-10-05).**
  - `entity_merge_proposals.evidence_fingerprint` and `entity_aliases.subject_evidence_digest` store only
    `v<policy>:<SHA-256 hex>`. The hashed material is a versioned, length-prefixed tuple that always contains the tenant
    UUID and non-public random identifiers. It never contains raw payload, `source_raw`, connector configuration,
    secrets or vendor responses.
  - No raw or normalized name is persisted as fingerprint material outside the existing canonical `name` / `name_key`
    columns.
  - Unkeyed SHA-256 is a deliberate, recorded choice. The threat analysis is in `docs/03` D-S13-16.5: dictionary attacks
    are infeasible without those identifiers, and the only residual is same-database confirmation of a renamed name. HMAC
    was rejected because it would add a new runtime secret.
  - Fingerprints, digests and their inputs never appear in logs (any level), API responses, Kafka, the DLQ or
    `audit_log`.
- **Operator decisions are immutable.** Approved, rejected and superseded proposals are never edited back to pending and
  never deleted. The reviewer and review time are never overwritten, and a future V044 guard trigger enforces this in the
  database. **Authority separation (correction 2026-10-06, `docs/03` D-S13-17).** The V044 transition guard is SECURITY
  INVOKER and binds each transition to `current_user`:
  - `orqentra_resolve` may perform only `pending → superseded (evidence_changed)`, on columns `status`, `superseded_at`,
    `superseded_reason`.
  - `orqentra_api` may perform `pending → approved | rejected` (review columns) and `pending → superseded
    (entity_merged)`.
  - Any other role is refused.
  So the resolver cannot impersonate a human decision, and the API cannot impersonate automatic evidence supersession.
  Automatic supersession never writes `reviewed_by` / `reviewed_at`. Column-scoped grants are the second layer, and there
  is no DELETE for anyone. `subject_alias_id` (a tenant-safe composite FK) holds only an identifier and is not
  API-exposed. Rejection suppression is evidence-versioned: it is neither permanent nor reopened by mere redelivery.
- **RLS unchanged:** `tenant_isolation` with ENABLE + FORCE on all entity tables, no new policy, no BYPASSRLS, no SECURITY
  DEFINER. pg_trgm (D-S13-12, approved for the future V044) adds an extension and indexes, not an authority path.

### S13-2 — entity registry database authority, as delivered (2026-10-06)

- **V044 never creates a role or grants runtime privilege.** Its only privilege statement revokes PUBLIC's EXECUTE on the
  guard function. Its empty-table refusal requires a SUPERUSER / BYPASSRLS runner precisely so FORCE RLS cannot make the
  check vacuous.
- **The transition guard is SECURITY INVOKER with `search_path = pg_catalog` and no dynamic SQL.** It binds each
  transition to `current_user`:
  - `orqentra_resolve` may only perform `pending → superseded (evidence_changed)`;
  - `orqentra_api` may perform `pending → approved | rejected` and `pending → superseded (entity_merged)`;
  - everything else is refused, including the owner and superusers.
  Terminal rows and the identity / evidence columns are immutable.
- **Column grants are the second, independent boundary.** The resolver has no table-level privilege and no DELETE /
  TRUNCATE / REFERENCES / TRIGGER, sequence, function, unrelated-table or schema CREATE. Its matrix is one byte-identical
  block in its bootstrap (the drift check) and its grant script (the grant set and the verification). The API reads
  every entity column except `subject_evidence_digest` and `evidence_fingerprint`, never inserts or deletes an entity
  row, and its other grants are unchanged.
- **RLS is unchanged** (`tenant_isolation`, ENABLE + FORCE, asserted by both grant scripts). No BYPASSRLS anywhere. Tenant
  safety is also structural: every entity cross-reference is a composite `(organization_id, …)` FK, so a cross-tenant
  link is refused even for a privileged writer.
- Proved only on disposable PostgreSQL: `scripts/test-entity-registry-authority-harness.ps1`. Real development is
  untouched.

### S13-3 — resolver registry core security, as delivered (2026-10-07; NOT MOUNTED)

- **Not reachable.** The core (`services/orqentra-resolve/src/entity-registry/`) is imported by tests only. A permanent
  guard proves it is outside the transitive import closure of `main.ts`, outside the Nest provider graph of `AppModule`,
  and that the runtime does not load `pg`; `EntityRegistryDatabaseAuthorityGuardTests` keeps `orqentra_resolve` and the
  driver out of every mounted resolver file.
- **No credential, anywhere.** The core reads no environment and receives its pool by construction. No password,
  connection string, Vault secret, DPAPI blob, compose overlay or launcher injection was created (S13-5). The disposable
  harness gives the role a per-run password inside its own container only, never printed or placed on a command line.
- **Tenant isolation.** Every operation is one transaction with a TRANSACTION-LOCAL `app.current_organization_id`
  (echo-verified); every statement also repeats the organization predicate; RLS stays FORCE, and the role has no
  BYPASSRLS. A subject naming another tenant's connector is refused by the composite FK (proved: 23503, nothing
  persisted). A client whose transaction state is unknown is destroyed, so no tenant context can leak to the next borrower.
- **Parameterized SQL only.** Every statement is a frozen constant (`ENTITY_REGISTRY_SQL`, pinned by test); organization,
  connector, model, source id, names, digests and fingerprints are always bound parameters.
- **Least privilege holds in code.** The core touches only the S13-2 column matrix: no canonical UPDATE, no alias re-point,
  no DELETE, no review metadata; its only proposal UPDATE is `pending → superseded (evidence_changed)`, which the V044
  guard enforces again for the role.
- **Fail closed.** Infrastructure, tenant-context, row-shape and invariant failures throw `EntityRegistryFailure`
  (closed code + SQLSTATE; the driver message is never wrapped or chained) — never "not found", never a new canonical.
  `ON CONFLICT DO NOTHING` absorbs only the unique indexes (U1 / U2 / U3); FK, RLS, CHECK and connection errors throw.
- **No PII in logs, keys or results.** The core contains no logger (pinned). The cache key hashes `source_model U+0000
  source_id` under the organization and connector UUIDs, so no name, model or record id appears in a key. Digests and
  fingerprints are unkeyed SHA-256 over the frozen tenant- and identifier-bound tuples (D-S13-16.5) and are never logged
  or returned in the resolution result.
- **Redis is not authority.** A cache hit is honoured only when its stored subject digest equals the one computed from the
  event; a read failure or corrupt value is a miss; nothing negative is cached; a write never precedes the PostgreSQL
  commit. *(Tightened by S13-4: the MOUNTED path never honours a hit without PostgreSQL — see below.)*

### S13-4 — resolver mount security, as delivered (2026-10-07; activation checked in OFF)

- **Explicit, fail-closed activation.** `ENTITY_REGISTRY_PERSISTENT_ENABLED` is OFF by the code default (absent =
  disabled) and appears in no tracked runtime configuration (`infra/docker/docker-compose.yml`, `infra/docker/.env.example`;
  pinned by `EntityRegistryDatabaseAuthorityGuardTests` and `mount-boundary.spec.ts`; service `.env.example` files are
  untracked by repository convention); only the exact string `true`
  enables it and any other value refuses startup. Disabled needs no database configuration and constructs no pool.
- **No credential, anywhere.** No password, connection string, Vault secret, DPAPI blob, overlay or launcher injection was
  added (S13-5); no tracked file carries a resolver database value. The disposable harness generates per-run passwords
  inside its own containers, passes them through process environment (never argv) and clears them.
- **Least-privilege identity proved by PostgreSQL itself at startup:** `session_user` = `current_user` =
  `orqentra_resolve`, NOSUPERUSER, NOBYPASSRLS, NOINHERIT, no membership, no schema CREATE, exactly the S13-2 column
  matrix and nothing else, FORCE RLS on all three entity tables. A drifted role (SUPERUSER / BYPASSRLS), the owner role, a
  V043 database, a wrong password or an unreachable host refuses startup (proved on the disposable stack). Refusals name
  properties or variables, never values; driver text is never surfaced.
- **Tenant isolation.** Every registry transaction uses the header-verified organization (envelope organization ==
  body organization, refused otherwise before any lookup) as its transaction-local RLS context; connector_id is passed
  through so instances never collapse onto source_system.
- **Infrastructure failure never degrades identity.** A PostgreSQL, RLS, statement or unexpected failure on an eligible
  subject throws: no legacy `ent_proposed_*`, no resolved event, no DLQ conversion, the offset stays uncommitted.
- **Cache cannot decide identity.** The mounted orchestrator asks PostgreSQL for every eligible subject (merged
  canonicals resolve one hop to the active survivor) and only then confirms or overwrites the cached hint; a retired id
  can never be emitted from a TTL. Keys stay the S13-3 hashed source identity.
- **Readiness exposes booleans only** (`entity_registry_persistent`, `entity_registry_database_healthy`), never a host,
  user or connection string.
- **Logs:** closed codes and the canonical id only; never a subject name, normalized key, source id, payload, digest or
  fingerprint (asserted in the unit suite and over every log line of the mounted E2E).

### S13-5 — resolver credential + runtime tooling security, as delivered (2026-10-07; nothing provisioned or activated live)

- **One store, one role, one user.** `%USERPROFILE%\.orqentra-pg-resolve.xml`, CurrentUser DPAPI (CLIXML SecureString),
  outside the repository, written atomically (temp + move); the role is the literal `orqentra_resolve` and cannot be
  selected by any parameter. No plaintext file, no `.env` credential, no Vault secret, no tracked value. No real store was
  created: every proof used a temporary `-StoreDir`, and the operator profile's `.orqentra*` files were fingerprinted
  (read-only) unchanged before and after.
- **Password handling.** 48-character CSPRNG password (the repository's runtime-role alphabet); stored before the
  database changes; set with `ALTER ROLE ... PASSWORD` on psql STDIN in a session that suppresses statement / error
  logging; never printed, never in argv (PGPASSWORD is forwarded to docker BY NAME), never in an exception message.
  Rotation stages a pending file and promotes it only after the ALTER; the old password must then fail.
- **Fail-closed verification, no repair.** Dangerous drift (SUPERUSER, BYPASSRLS, widened grants, missing V044 / pg_trgm /
  invoker guard, a V043 database) refuses provisioning, rotation, verification and activation; the tools never
  normalize posture or grants (the S13-2 scripts own them) and never run Flyway.
- **Real scram proof.** Health requires a direct login over the container network address (pg_hba scram), never the
  trusted loopback; the proof asserts `session_user` / `current_user`, NOSUPERUSER, NOBYPASSRLS, RLS-zero rows, denials
  and a refused wrong password. Stale, corrupt, missing and foreign-role stores fail closed.
- **Child-only injection.** The runtime tool decrypts the password into one hashtable, passes it (with the explicit
  target) ONLY as the environment of the single `docker compose` child, and clears it; the overlay interpolates it with
  `:?`. Nothing is written to any file. The caller's environment and `.env` are refused if they carry the gate, the
  password, `POSTGRES_*`, another service's secret or a privileged credential. `render` shows only a 12-hex fingerprint.
- **Explicit activation only.** Base compose never enables the gate (static guard + C# guard); a stored credential never
  activates (the credential tool never composes or calls the runtime tool); status actions are read-only; activation is
  complete only when readiness proves the persistent registry healthy. `deactivate` injects nothing.
- **Accepted limitation (unchanged from E5):** a container's environment is visible to whoever can `docker inspect` it.
- **Proof:** `scripts/test-resolve-credential-runtime-harness.ps1` scans every tool output, the resolver and PostgreSQL
  logs, the container command line, the generated project files and the whole temporary root (including the DPAPI store
  file) for every password used — none found.
- **Least-privilege grant gate — non-vacuity DIRECTLY PROVED (verification closeout, 2026-10-08).** The gate that the
  resolver's effective privileges equal EXACTLY the committed column matrix is now proved on its own: one unauthorized
  privilege outside the matrix (`UPDATE (status)` on `entity_canonical` — a column grant no direct-login denial probe
  exercises) with a valid credential and scram makes verify-role, rotate-password and the activation preflight each
  exit non-zero with exactly `[refusal: GRANT_DRIFT]`, BEFORE anything starts, with the store and the database password
  unchanged and the drift left for the operator (never repaired). With ONLY that comparison removed, the same fixture
  passes verify-role (known exit 0, no class) and the targeted assertion catches the mutant directly. Refusals are
  classified by a closed, secret-free token (`ROLE_ABSENT`, `ROLE_DRIFT`, `GRANT_DRIFT`, `V044_CONTRACT`,
  `PASSWORD_STATE`) because verification prose also appears in success output. The S13-5 implementation record's
  "caught indirectly" grant-mutation evidence is SUPERSEDED / NOT AUTHORITATIVE.
- **Documentation hygiene (2026-10-08).** Two accidental C0 control bytes in this file (VT and BS where `\vault` and
  `\bootstrap` had been decoded as escapes, in the Vault metadata-bootstrap command) were restored to the intended path
  `.\infra\docker\vault\bootstrap-local.ps1`; the file now contains no C0 control character other than TAB / LF / CR.

### S13-6 — entity / proposal API security, as delivered (2026-10-08; disposable-proven, NOT deployed)

- **RBAC.** `EntityRead` (admin, analyst) gates every read; `EntityManage` (admin) additionally gates approve / reject.
  Explicit role sets on the shared `OrganizationRoleRequirement` (exact ordinal match; a missing role claim fails closed;
  `platform_role=super_admin` is never a tenant bypass). Authorization precedes every lookup, so 401 / 403 say nothing
  about any target. No IAM, token, claim, issuer, audience or service-principal change.
- **Tenancy.** The organization is the validated token's `org` claim only; every operation is one transaction as the
  literal `orqentra_api` with transaction-local `set_config('app.current_organization_id', ..., true)` first; FORCE RLS is
  the boundary and `organization_id` predicates are defence in depth. No route, query parameter, body or cursor can name a
  tenant: the cursor carries none, and a smuggled field is refused.
- **Privacy-safe 404.** Unknown, foreign and impossible (malformed, `ent_proposed_*`) ids give one fixed 404 per resource
  (`ENTITY_NOT_FOUND` / `ENTITY_PROPOSAL_NOT_FOUND`), byte-identical apart from the per-request meta; impossible ids never
  reach the database. Errors never carry names, source ids, organization ids or database text; every database or audit
  failure is the fixed 500 `INTERNAL_ERROR`.
- **Data minimization.** Explicit DTOs; `subject_evidence_digest` and `evidence_fingerprint` are not granted to
  `orqentra_api` at all; `subject_alias_id` is read only inside the approval transaction (the lock order) and never
  returned; `founding_canonical_id` and alias row ids are never returned. Audit rows hold ids, counts, the score and the
  request id only.
- **Decision integrity.** Pending-only, row-locked, bodiless decisions: the caller can choose neither the survivor (the
  proposal's target always survives) nor the reviewer (`reviewed_by` is the token's `sub`; a non-UUID subject is 401,
  never a fake or system reviewer). Terminal history is immutable (API pending checks + the V044 transition guard, the
  final authority). The API never uses the resolver-only `evidence_changed` supersede (permanent guard; the guard would
  refuse it anyway). Merge and audit commit atomically or not at all.
- **No new secret, grant, role or migration.** The API uses the existing `orqentra_api` login and the committed S13-2 entity
  section; the disposable harness generates per-run passwords and passes connection strings only through the test child's
  environment. Nothing live was contacted, deployed or activated.

### S13-7 — merge review UI privacy boundary, as delivered (2026-10-09; frontend only, NOT deployed)

- **The browser has no model for internal evidence.** `src/types/entity.ts` carries exactly the S13-6 DTO fields; no
  frontend type, component, log or storage names `evidence_fingerprint`, `subject_evidence_digest`, `subject_alias_id` or the
  founding canonical id (permanent static guard `entityContractGuard.test.ts`). Browser tests feed sentinel values for all
  of them plus a connector secret and prove none reaches the DOM, the console, `localStorage` or `sessionStorage`.
- **Role gating is UX, never authority.** `auth/entityPermissions.ts` mirrors EntityRead (admin, analyst) / EntityManage
  (admin) by exact membership, fails closed and ignores `platform_role`. Other roles get no navigation, no functional page
  and no request; analysts get no action controls (absent, not disabled). The API remains the boundary.
- **No tenant data in the client's requests or URLs.** No organization parameter is ever sent; filters are the only query
  values; the cursor is opaque, sent back verbatim and never decoded; proposal ids appear only in the decision POST path.
  Nothing is written to browser storage.
- **Decisions are bodiless and never optimistic.** Approve / reject send no body; nothing is finalized on screen before the
  server confirms; 409 / 404 re-read; 5xx / network leave everything unchanged with no automatic retry. Error UI shows fixed
  copy plus the backend error code only, never server message text.
- **No new secret, route, grant or migration.** Browser proofs run on the fail-closed mocked network only (unexpected
  requests fail the test); nothing live was contacted, deployed or restarted.

### S13-8 — disposable cross-service E2E security boundary (2026-10-10; nothing live)

- **Real authorization, no bypass.** The API ran with its real JWT validation (RS256, issuer, exact audience, `token_use`)
  against a PER-RUN public key; the private half existed only in the temporary root and signed test principals. Analyst
  approve → 403, manager → 403, no token → 401, foreign ids → the unknown-id 404, a decision body → 400. No production
  authentication change, test header, role override or test controller exists.
- **Restricted runtime identities.** The resolver ran only as `orqentra_resolve`, activated only by the reviewed S13-5
  overlay through `resolve-runtime.ps1` (a modified overlay or an owner substitution is refused); the API only as
  `orqentra_api`. Both NOSUPERUSER NOBYPASSRLS, FORCE RLS retained; tenant isolation held across resolver, API and browser.
- **Credential isolation.** The resolver credential lived only in a TEMPORARY DPAPI store; the operator's stores were
  fingerprinted before and after (byte-identical) and no `$HOME/.orqentra-pg-resolve.xml` was created. Passwords travel
  only in a child process's environment.
- **Browser privacy against real responses.** The real API's responses, the DOM, the console and browser storage never
  carried an evidence digest, fingerprint, attributed alias id, a database password, the Redis password or a credential
  reference. Unknown network failed the test; nothing reached real development or the internet.

### S13-9A — real-development cutover preflight security boundary (2026-10-11; read only)

- **Human-only Vault unseal.** The durable Vault (`orqentra-vault-persistent`, :8210) was found SEALED. The operator ran
  the existing manual unseal (`infra/docker/vault/bootstrap-local.ps1 -Action unseal`) in their own terminal; Claude never
  requested, received, typed or stored unseal material, and only re-read the unauthenticated health / seal-status
  endpoints afterwards (unsealed, raft, no restart). The same rule binds S13-9B.
- **Docker health is not seal state.** The durable Vault's healthcheck maps "sealed" to 200, so `docker ps` showed it
  healthy while sealed: readiness gates must read `/v1/sys/health` (or seal-status), never the container health flag.
- **No secret surfaced.** Database work used read-only transactions (`default_transaction_read_only=on`) as the
  migration owner over the container's loopback; the one Flyway `info` / `validate` received `FLYWAY_PASSWORD` in memory,
  forwarded by name, cleared afterwards. The Redis password was redacted from the one container-command read; dev-mode
  Vault log lines naming tokens or keys were filtered before display. No connection string, token, key or DPAPI plaintext
  was printed.
- **Operator stores unchanged and attributed.** The 13 `%USERPROFILE%/.orqentra*` files were hashed before, after the
  read-only tools and after the unseal — identical; no resolver store exists. No unrelated launcher ran concurrently.
- **Runtime identities found exact:** `orqentra_resolve` absent; `orqentra_api` = the committed non-entity grant set, no
  entity privilege; `orqentra_scheduler` = its four `connectors` columns + the fleet policy, credential consistent over
  scram. S13-9B provisions the resolver credential only through `resolve-db-credential.ps1` and injects it only into the
  `docker compose` child of `resolve-runtime.ps1 -Action activate`.
- **Preflight artifacts disposed.** The rehearsal dump (development tenant data) was deleted after its restore proof
  (SHA-256 recorded); the disposable restore container ran with `--network none` and was removed with its volume.

### S13-9B1 — live restricted resolver identity and credential (2026-10-11)

- **`orqentra_resolve` is LIVE + VERIFIED** in real development: LOGIN, NOSUPERUSER, NOBYPASSRLS, NOCREATEDB,
  NOCREATEROLE, NOREPLICATION, NOINHERIT, no membership, owns nothing; column-level grants exactly the committed matrix
  (no table-level, DELETE, TRUNCATE, REFERENCES, schema CREATE, sequence or routine privilege). Seven forbidden operations
  are denied and zero entity rows are visible without tenant context (FORCE RLS).
- **Credential: LIVE DPAPI + SCRAM VERIFIED.** Created only by `scripts/resolve-db-credential.ps1 -Action provision-password`
  at `%USERPROFILE%/.orqentra-pg-resolve.xml` (CurrentUser DPAPI); stored before the `ALTER ROLE`, which received the value
  on STDIN in a logging-suppressed session. Never in argv, stdout, stderr, `.env`, a compose file, the repository or a log.
  Direct scram login proved `session_user = current_user = orqentra_resolve`; a wrong password is refused.
- **Child-only injection.** `resolve-runtime.ps1 -Action activate` moved the value into the environment of one
  `docker compose` child, interpolated by the reviewed overlay; nothing was written to a file. Accepted local limitation
  (unchanged): a container's environment is visible to `docker inspect`. The resolver log (23 lines at activation)
  carries no secret-shaped string.
- **API grants widened only as frozen.** `orqentra_api` gained exactly the S13-2 entity columns (no evidence digest or
  fingerprint, no INSERT / DELETE) while the API was DOWN; its other grants are byte-identical.
- **Operator stores.** The 13 pre-existing `%USERPROFILE%/.orqentra*` files are unchanged; the only new store is the
  intended `.orqentra-pg-resolve.xml`. The durable Vault stayed unsealed throughout; no unseal material was involved.

### S13-9B2A — application activation security boundary (2026-10-12)

- **Human gates kept.** The durable Vault (re-sealed by the overnight sleep) was unsealed by the operator by hand; the IAM
  Vault token was minted by the operator's own `start-local-dev.ps1` run at the `CONFIRM` prompt. Claude handled no unseal
  material, no Vault token, no JWT private key, no database password and no operator login.
- **Service secret isolation unchanged:** IAM and API received only their own secrets through the existing launcher;
  the frontend received none (its served configuration holds only the two local URLs). Launcher log lines naming
  `JWT_PRIVATE_KEY` carry the launcher's "(not displayed)" text, never a value.
- **No authorization shortcut.** No test header, role override or bypass was added; anonymous entity requests are refused
  (401). The authenticated admin / analyst / unauthorized-role proof waits for B2B's operator browser session.
- **Restricted identities unchanged:** the API connects only as `orqentra_api` (NOSUPERUSER, NOBYPASSRLS, the B1 grants);
  the resolver stays `orqentra_resolve`; no grant, role or credential changed; the resolver credential was not rotated.
- **Operator stores:** only the two Vault-token state files the launcher documents were rewritten (attributed by time to
  the operator's run); every other store, including `.orqentra-pg-resolve.xml`, is byte-identical.

### S13-9B2B — live authorization and credential boundary (2026-10-12)

- **Authorization verified live without a bypass:** admin EntityRead (UI + `GET /v1/entities` 200); analyst EntityRead
  without EntityManage (no controls; body-less approve → 403 before existence); manager without EntityRead (Entities not
  offered). All with existing principals and normal logins; no account, role or test authentication was created.
- **No credential crossed to Claude:** Odoo edits and syncs were operator actions; the analyst's direct API check used the
  operator's own session token in the operator's own terminal. Claude saw no password, token, key or unseal material.
- **Polling override is process-scoped:** `Odoo__PollingEnabled=true` existed only in the API launcher's process (and its
  API child); the scheduler password reached the API only through `run-api-local.ps1`'s verified, child-scoped path. The
  scheduler connects as `orqentra_scheduler` (NOSUPERUSER, NOBYPASSRLS); the API as `orqentra_api`.
- **No internal evidence exposed:** the registry digest is present in the database but never printed; the browser showed no
  digest, fingerprint or subject-alias id; logs (86 API lines at relaunch) carry no secret-shaped value.
- **Operator stores:** only `.orqentra-vault-api-state.xml` was rewritten (the API Vault-token rotation of the Polling
  relaunch, documented launcher behaviour); the resolver, scheduler, API, IAM, ingest and validate stores are unchanged.

### S12-G0 — graph-engine security requirements (2026-10-12; design only)

Frozen for every future graph slice (full design: `docs/03_BACKEND_RULES.md` → "S12-G0"):

- **Tenant isolation is not inherited from RLS.** An AGE graph is a separate schema per org; PostgreSQL FORCE RLS on the
  relational tables does not protect it, and a role able to use two org graphs can read both. Isolation = one graph
  namespace per org (source truth: "AGE namespace per org"), the graph name derived only from the validated org id,
  `organization_id` on every node and edge, and isolation tests; defense-in-depth RLS on AGE label tables to be proven in
  S12-G1. Enterprise = a dedicated Neo4j instance per tenant.
- **No arbitrary Cypher.** No tenant-facing client, API or UI submits Cypher. Queries are fixed templates with parameters
  (AGE `cypher()` parameter argument; Neo4j driver parameters); graph names and labels are never built from input;
  traversal is bounded (≤ 5 hops, result cap, timeout); no cross-org traversal; no unbounded scan.
- **Service-mediated access only.** `orqentra-graph` is the sole writer; enrich / correlate read through a read-only
  identity; no graph editing surface exists or is planned in Step 12.
- **Least privilege.** Future `orqentra_graph` (writer) and a read-only traversal identity: LOGIN, NOSUPERUSER,
  NOBYPASSRLS, NOINHERIT, no membership, own nothing; labels pre-created by bootstrap authority. If AGE cannot be loaded
  without privilege, that is a blocker to escalate — SUPERUSER is never an answer.
- **Credentials.** Neo4j credentials only as Vault references in a per-org routing record, never as environment
  variables. The gitignored local `infra/docker/.env` currently has a `NEO4J_PASSWORD` value and a placeholder
  `NEO4J_URI` that nothing reads; remove them when graph credentials are designed (recorded, not changed by S12-G0).
- **Network.** Neo4j only over TLS (`neo4j+s`); its browser / admin endpoint is never published; local engines bind to
  loopback or the compose network only.
- **Data minimization.** Graph properties carry canonical ids, entity type and operational metadata only — never names,
  aliases, source ids, evidence digests, fingerprints or raw payloads; graph logs carry ids and counts, never properties.

### S12-G1 — AGE engine foundation: security evidence and rules (2026-10-12; source + disposable proof)

D-G1 Option A (local development) and **D-G2 Option A are APPROVED**; AWS topology DEFERRED. Proven in a disposable
cluster only (full record: `docs/03_BACKEND_RULES.md` → "S12-G1"):

- **Namespace from trusted identity only.** `orq_g_<32 hex of the org UUID>` from a `TrustedOrganizationId` (canonical,
  non-nil, re-validated at every entry; a cast string fails). Display names, slugs, namespace strings and injection text
  are refused before the engine is contacted. The port accepts no raw Cypher / SQL, graph name, schema, label string or
  endpoint; labels come only from a closed, code-defined vocabulary (identity-checked objects).
- **Values are parameters.** Every value travels in AGE's agtype parameter; the non-parameterizable tokens (graph name,
  labels, property names, hop bound, LIMIT) are produced from validated sources and re-checked at one assembly site.
- **Two-org isolation proven** through the production adapter: identical keys never mix; no traversal crosses orgs.
- **Defense in depth on AGE storage:** ENABLE + FORCE RLS with a per-org policy on every AGE label table (direct SQL and
  Cypher reads across orgs see nothing; direct-SQL writes are refused), **plus** the `orq_graph_org_stamp` CHECK, because
  **AGE's CREATE / MERGE / SET bypass RLS WITH CHECK** (direct tuple writes) but do evaluate CHECK constraints. Never rely
  on RLS alone for AGE writes.
- **AGE enforces INSERT privilege only:** a SELECT-only role can Cypher-`SET` / `DETACH DELETE` visible rows, even in a
  READ ONLY transaction (confined to its own tenant context by RLS). **Do not claim a graph identity is read-only on the
  strength of grants** until S12-G2 resolves this.
- **Least privilege holds for runtime:** AGE works for NOSUPERUSER / NOBYPASSRLS roles that own nothing, via
  `LOAD '$libdir/plugins/age'` (the image's plugins symlink); plain `LOAD 'age'` stays superuser-only (42501). Only
  `CREATE EXTENSION age` and namespace provisioning use bootstrap authority. Nothing is preloaded server-wide.
- **Timeout:** AGE's variable-length traversal does not check for interrupts; the adapter's client deadline is the bound
  that always holds and it destroys the connection; a runaway backend can outlive it server-side (residual risk for
  S12-G2 health and the S12-G5 cutover decision).
- **Failure never reads as data:** typed `GraphClientError` (code + SQLSTATE only, no driver text); no failure maps to
  `[]`; any failed connection is destroyed.
- **Supply chain:** base pinned by digest; AGE source pinned by version + SHA-512 (re-verified every build), signature
  checked against the Apache KEYS file when pinned; no `latest`, no `curl | sh`, no third-party prebuilt image, no secret
  in build args or history; no toolchain in the final image. Scanner (docker-scout) deferred by the 16 GB resource rule.
- **No credential was created:** proof roles and passwords were per-run, disposable, never printed; no DPAPI store, Vault
  secret, graph role or `.env` value. The unused local `NEO4J_*` values recorded in S12-G0 remain untouched.

### S12-G2 — AGE runtime security rules (2026-10-12; source + disposable proof)

Full record: `docs/03_BACKEND_RULES.md` → "S12-G2". Frozen for every graph runtime:

- **No runtime identity reaches AGE directly.** `orqentra_graph_reader` / `orqentra_graph_writer` have no usage on
  `ag_catalog`, no AGE entry point (PUBLIC EXECUTE revoked on cypher, create / drop / alter graph, labels, loaders,
  generators, prepare), no graph schema or table and no registry write — only EXECUTE on an exact `orq_graph` wrapper
  allowlist. Grants and READ ONLY are NOT a read-only boundary for AGE (S12-G1); this is.
- **Wrappers:** SECURITY DEFINER, owned by NOLOGIN NOSUPERUSER NOBYPASSRLS executors that own no table (so RLS and the
  org-stamp CHECK apply inside them); `search_path` pinned with `pg_temp` last; no organization / graph / schema / Cypher /
  identifier parameter; namespace only from `app.current_organization_id`; labels only from the bootstrap registry;
  values only as parameters; reader wrappers carry no mutation template.
- **No variable-length AGE traversal** in production code (static guard); bounded single hops under a server
  `statement_timeout` — proven cancelled by the server (57014) with no lingering backend. Runtime roles never get
  `pg_signal_backend`, `pg_terminate_backend` or SUPERUSER; emergency termination is an operator act.
- **Exact verification** (`orq_graph.runtime_posture`): role posture, memberships, ownership, schema / relation / function
  privileges, executor posture, wrapper ownership / SECURITY DEFINER / search_path, PUBLIC EXECUTE. Used by the grants
  script (aborts), the credential tool (refuses with classes) and readiness (not ready).
- **Credentials:** separate writer / reader CurrentUser-DPAPI stores (operator-only ACL), CSPRNG 48 chars, store-first,
  STDIN-only ALTER in a log-suppressed session, scram network-login proof, cross-role reuse refused, Process-scope load
  only. **No real-development graph credential was created.**

### S12-G3 — graph routing authority rules (2026-10-13; source + disposable proof)

Full record: `docs/03_BACKEND_RULES.md` → "S12-G3". Frozen:

- **The per-organization route is tenant data:** RLS + FORCE RLS, canonical tenant policy; no unscoped or pre-tenant
  route lookup exists. The resolver reads it only under the verified event organization's transaction-local context.
- **Read-only for every runtime:** `orqentra_resolve` holds column SELECT on three columns; nothing holds INSERT / UPDATE /
  DELETE except the migration identity; there is no API or UI surface for graph routing. Future transitions belong to the
  provisioning path.
- **No secret in a route:** the Neo4j endpoint is TLS-only with no user info / query / fragment, and the credential is a
  fixed-shape Vault reference bound to the organization (DB CHECK + TS validation). Vault references are sensitive
  operational metadata: never logged, never in Kafka, UES, audit payloads or API responses; the resolver cannot read them.
- **Fail closed, no fallback:** missing / invalid / unprovisioned / unsupported routes and absent adapters are typed
  failures; never `age`, never the plan, never neo4j → AGE, never an empty graph answer. No Redis routing cache.

### S12-G4 — Neo4j adapter security rules (2026-10-13; source + disposable proof)

Full record: `docs/03_BACKEND_RULES.md` → "S12-G4". Frozen:

- **Enterprise RBAC is mandatory** for separated reader / writer / provisioner authority (Community cannot enforce it).
  Runtime principals hold exactly their model; PUBLIC is hardened to home-database access (no `LOAD CSV`, no procedure
  or UDF wildcard); the initial admin is operator-only.
- **TLS only:** `neo4j+s://<dns name>[:port]`, chain + hostname verified, no trust override, no IP literal, no user
  info / query / fragment; Bolt TLS REQUIRED on the server; HTTP / HTTPS (Browser) connectors disabled; Bolt never
  exposed beyond the private network (127.0.0.1 in the proof).
- **One tenant per instance:** the binding node is checked before every operation; the endpoint is never the tenant
  authority.
- **Credentials:** never in a route row; derived Vault references `<root>/reader`, `<root>/writer` (separate policies);
  the provider must return the role's exact principal; nothing logged; no Vault secret created in S12-G4.
- **No vendor telemetry:** `dbms.usage_report.enabled=false` on every instance (one spike container ran ~30 s before it
  was set — disclosed in the S12-G4 record).
- **Bounded work:** server-side transaction timeouts with `db.transaction.monitor.check.interval` ≤ 50 ms; no runtime
  kill / terminate privilege.

### S12-G5A — live-cutover security constraints (2026-10-13; preflight)

- One dedicated Neo4j instance per Enterprise tenant also in local development; never shared to save memory.
- Persistent Enterprise containers need their own explicit licence approval (the S12-G4 disposable approval does not
  extend); the acceptance lives only in the container configuration, never a user / machine environment variable.
- Local Neo4j credentials: per instance and per principal CurrentUser-DPAPI stores (8), child-process injection only,
  no `.env`, no Vault write; TLS names `g-<32 hex>.graph.orqentra.internal` (no parser change, no OS trust-store change;
  `hosts` entries are an operator action).
- Fence before routing changes: API (scheduler, manual sync, Add Connector) and resolver stopped; no event is ever
  published through an unproven route.

### S12-G5M — measurement-window rules (2026-10-13)

- A live measurement window needs explicit operator approval and returns the stack to its prior state afterwards.
- Human-only steps stay human: the operator unsealed Vault and confirmed the IAM start; the agent never received unseal
  material or tokens.
- Resource tuning must never weaken tenant isolation: one dedicated Neo4j instance per Enterprise tenant is not traded
  for memory; WSL / Docker settings are changed only by the operator, in a separately approved slice.
