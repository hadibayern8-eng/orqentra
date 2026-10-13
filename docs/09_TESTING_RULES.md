# 09 — Testing Rules

Testing requirements for all Orqentra services, APIs, and connectors.

---

## Non-Negotiable Rules

| Rule | Detail |
|------|--------|
| Every backend feature must have tests | No feature is marked complete without passing tests |
| Every API endpoint must have validation tests | Every endpoint tested for: valid request success, invalid input rejection, missing auth rejection, wrong role rejection, org isolation (no cross-tenant data leakage) |
| Every connector must have mock-source tests | Every connector tested against a mock source server — real external systems are never required in CI |
| Tests must pass before marking work done | Do not declare a task complete if any test is failing |

---

## Test Categories

### Unit Tests

- Test individual functions, classes, and utilities in isolation
- No external dependencies (database, Kafka, Redis, HTTP) — all mocked
- Fast — must run in < 5 seconds total per service
- Coverage: business logic, rule engine, UES mapping, entity matching algorithms

### Integration Tests

- Test a service's interaction with its real dependencies
- Use Docker Compose to spin up real instances: Kafka, PostgreSQL, Redis, ClickHouse
- Do not mock databases — integration tests must hit real databases
- Test: Kafka message consumption, database writes, cache interactions

### End-to-End Tests (Pipeline)

- Test the full normalization pipeline: raw event → `normalized.events`
- Run against a local Docker Compose stack with all pipeline services
- Verify the complete event transformation through all four normalization stages

### API Tests

- Every REST endpoint tested with the standard response envelope shape
- Tests for: authentication (valid token, expired token, missing token), authorization (correct role, wrong role, different org), input validation (required fields, format validation, enum validation), pagination behavior, idempotency key behavior

### Cross-Resource Token Tests (Required Wherever a Token Is Validated)

A token that is correctly signed, correctly issued and unexpired is **not** thereby a token this
service should accept. Every resource server must prove it rejects a valid token that was addressed
to a different service, and must prove it **at authentication** rather than at authorization.

- **Assert the status from a real guarded route, not from a direct call to a validator method.**
  Audience, algorithm, issuer and lifetime are enforced by the JWT middleware *before* any
  application code runs, so a unit call to `validate()` proves nothing about them — and can pass a
  token the real chain rejects, or fail one it accepts. `test/jwt-strategy.spec.ts` drives every
  case through the real passport chain over real HTTP.
- **A 403 is a failing result.** "Authenticates, then fails a role check" is not rejection; it is
  one careless authorization attribute away from acceptance. Require 401.
- **Include the endpoints that carry no authorization attribute at all.** Where a fallback policy
  admits any authenticated principal, those routes are the ones a wrong-audience token reaches
  first. `AnonymousTenantAccessTests` already enumerates them for `orqentra-api`.
- **Test absent claims as absent, not empty.** `includeRole`-style flags on the test token builder
  exist so a genuinely missing claim can be distinguished from a falsy one; only the former proves
  there is no default.
- **Test the legacy shape.** A token minted before a claim was introduced must be rejected, and the
  recovery path (refresh) must be proved to mint a compliant replacement. A compatibility window is
  not an acceptable substitute.
- **Machine credentials: prove the failures are indistinguishable.** An unknown principal and a
  wrong secret must return the same status and the same body, and must perform the same
  verification work — a lazily prepared dummy hash creates a first-request timing difference that
  is itself an existence oracle.
- **Rate limits on a single-principal endpoint need a cross-tenant isolation test.** With one
  principal, a bucket keyed on the principal alone is a global bucket; prove that one organization
  exhausting its allowance does not throttle another.
- **A published contract must never be stricter than the runtime validator.** Where a schema
  constrains a field the service also validates, assert the two agree across the same vector set.
  `format: uuid` is the worked example: it refers to RFC 4122 and a strict consumer would reject
  Orqentra's seeded `00000000-...-0001` organization ids, which the service genuinely accepts.

### A verifier built before its mount point (Item 12, S3a)

> **SUPERSEDED (Item 12 S5 cutover, 2026-09-29):** the "deliberate and temporary" direct-call state and the "unmounted state" proof below are the S3a checkpoint. S5a mounted the verifier and inverted the fence (`ingest-auth-mounted.spec.ts`); see "A cross-service authentication cutover (Item 12, S5a)" → "Invert the fences; never delete them". The signing, clock, canary and vocabulary rules below still apply.

`orqentra-ingest`'s `ServiceTokenVerifier` is tested by calling `verify()` directly, which the
first rule above says proves nothing about a guarded route. That is deliberate and temporary: S3a
has **no route to guard**, and it does its own algorithm, lifetime, issuer and audience checks, so a
direct call does exercise the whole decision. **It does not discharge the rule.** When S5 mounts the
verifier, every case must also be driven through the real `POST /v1/events` over HTTP.

- **Sign the positive case the way the issuer does.** One accepted token is minted with jsonwebtoken
  `sign()` using IAM `ServicePrincipalService`'s exact payload and options, so compatibility is
  proven against the issuer's library path rather than a hand-written imitation. Every negative
  case is assembled byte-by-byte, because that is the only way to express what no honest signer
  produces: duplicate member names, `alg: none`, HS256 keyed with the public PEM, a claim of the wrong
  primitive type.
- **Use a fixed clock for lifetime boundaries.** The verifier takes an injectable clock; tests pin
  exactly-at-`exp`, one second either side, and `nbf` one second ahead. A real-clock case also runs,
  so the default clock is not left untested.
- **Prove the unmounted state three ways, because each can break alone.** A source fence (no
  production file outside `src/auth` reaches the verifier or `jsonwebtoken`), a composition check
  (the real `AppModule` registers no `APP_GUARD`, no `APP_INTERCEPTOR` and no verifier instance, and
  the ingest handler carries no guard metadata), and a behavioural check over real HTTP (no token, a
  garbage token and a valid service token for another organization are all still a 202). The
  behavioural check is written for S5 to **invert**, not delete.
- **Canary every rejected claim through every channel.** A hostile value is non-vacuously present in
  the token, and then asserted absent from console, the Nest `Logger` (instance and static),
  `stdout`/`stderr`, the returned result and any exception.
- **Pin a local copy of a cross-service vocabulary against its sources.** The ingest copy of the
  audience, `token_use` and scope values is asserted equal to both `@orqentra/shared-auth` and IAM's
  own minting vocabulary.
- **Prove the REAL issuer against the REAL verifier, on the issuer's side.** A verifier stricter
  than "a valid JWT" (required `iat`, single-string `aud`, forbidden `role`) can reject every token
  production actually mints while passing every hand-built one.
  `services/orqentra-iam/test/ingest-verifier-compatibility.spec.ts` builds the signer from the
  JwtModule factory registered in the real `AuthModule` (read from its module metadata, not
  restated), issues through `ServicePrincipalService.issueToken` with a real Argon2id secret check
  and through `AuthService.issueAccessToken`, and feeds both to the real ingest verifier. It pins
  the EXACT service header and claim key set, so a claim added or removed on either side fails. It
  lives in IAM's suite because IAM's source cannot be compiled under ingest's test configuration.
  The ingest import is test-only and relative: neither service gains a package or runtime
  dependency on the other.

### An outbound credential client and its cache (Item 12, S4)

`tests/OrqentraApi.Tests/Connectors/IngestAuthentication/` proves the API → IAM service-token client
and provider before anything wires them.

- **Prove a redirect was not followed by asking the TARGET.** A real loopback server answers 302/307/308
  pointing at a second loopback server; the assertion is that the second server received ZERO requests,
  through the production `SocketsHttpHandler`. A redirect a handler silently followed would replay the
  credential-bearing body.
- **Error bodies are proven unread, not assumed unread.** Non-200 statuses carry a `PoisonContent` that
  throws if serialized; a declared-oversize 200 does too. "We never read it" is then a property the test
  observes.
- **Cap tests need both a declared length and none.** Exactly 16 KiB is accepted (with and without a
  `Content-Length`); cap+1 streamed with no length is refused, which is the case a `Content-Length`
  check alone would miss.
- **Stall the body, not only the headers.** A deadline that covers only the headers lets a peer that
  sends headers and then nothing hold the caller forever. Both stalls run against a real socket with a
  millisecond deadline seam, and every test awaits with its own outer timeout so a regression fails
  rather than hangs.
- **Anchor expiry at request START and prove it.** The scripted IAM advances the clock before answering;
  the token's expiry must still be start + `expiresIn`.
- **Single flight and independent cancellation are two tests.** Sixteen concurrent callers behind a
  gated exchange must produce ONE exchange; separately, one waiter cancelling must not cancel another.
- **The back-off boundary is a concurrency test.** After the window, twelve DIFFERENT organizations call
  at once behind a gate: exactly one re-probe may reach IAM, the rest fail closed, and after the probe
  succeeds other organizations acquire normally. A per-organization back-off, or an ungated boundary,
  passes the single-caller tests and fails this one.
- **Canary every secret-bearing value through every sink** — the client secret, the returned token and
  error/malformed bodies — against logs (template, state values and exception object), result and token
  `ToString()`, JSON serialization and the request URI.
- **The unwired fence is three facts.** The production container resolves none of the S4 types and
  configures no IAM named client; no production file outside the S4 folder names them; and a
  hand-built `ConnectorRawEventDispatcher` still sends no `Authorization` header — a test S5 must
  INVERT, not delete.
  > **SUPERSEDED (Item 12 S5a):** S5a inverted this fence into `IngestServiceTokenCompositionTests`; see "Invert the fences; never delete them" below.

### A cross-service authentication cutover (Item 12, S5a)

- **Invert the fences; never delete them.** The S3a/S3b "not mounted" spec became
  `ingest-auth-mounted.spec.ts` and the S4 "unwired" test became `IngestServiceTokenCompositionTests`
  (committed as delete + add: the rewrite left too little shared text — 37% and 6% — for Git's rename
  detection, and content was not massaged to fake one): what they pinned as absent is now pinned as present — and the old
  "unauthenticated POST is a 202" assertion is now "is a 401". Older fences that pinned "no
  Authorization is sent" were inverted in place.
- **Prove the whole chain once, across processes, with only approved seams.**
  `scripts/test-ingest-auth-e2e-harness.ps1` starts IAM from its BUILT production modules and ingest
  through its PRODUCTION startup path (`prepareIngestRuntime`, `configureIngestApp`), then drives the
  real .NET client, provider and dispatcher at them. Only IAM's Redis limiter and ingest's Kafka producer
  are replaced; every other security component is the production one.
- **Real defective roles, not rows.** The startup posture check is unit-tested against scripted catalog
  rows AND against real roles in the throwaway cluster — superuser, BYPASSRLS, INHERIT with a membership,
  a writer, an owner — and against a privileged login that `SET ROLE`s, which only `session_user` catches.
- **Byte-identical means comparing bytes.** Every authentication failure's body is collected into a set
  that must hold exactly one value; missing and foreign connectors are compared as whole responses.
- **An outage is a real outage.** The 503 proof stops the throwaway PostgreSQL container under a running
  ingest and sends a valid, bound request.
- **One process per state.** A harness that runs its steps inside another harness's hook must not use
  `$script:` scope for its counters or process list: that names the INNER script's variables. Use one
  shared object found by dynamic scoping, and wait for started processes to exit before deleting their
  log directory.

### Activation tooling for a credentialed cutover (Item 12, S5b)

- **Prove secret isolation where the OS enforces it.** `test-start-local-dev.ps1` launches REAL child
  processes and reads what each one actually received: its environment block and its own command line.
  The IAM child must hold the verifier and never the raw secret. The API child must hold the raw secret
  and never the verifier. The frontend must hold neither, and no command line may carry any secret.
- **Never touch the operator's real stores.** Every suite points its DPAPI stores at a TEMP directory
  or supplies sentinels through the environment. A store-directory parameter exists on each tool for
  exactly this purpose.
- **Use the production primitive for a derived credential.** The service-principal verifier is checked
  with IAM's OWN compiled `verifySecret`, and its Argon2id parameters are compared with IAM's source. A
  second implementation would only prove that the test agrees with itself.
- **Test the hermetic seam against the real thing, too.** Stubs cannot know that the postgres image
  trusts loopback. `test-ingest-activation-harness.ps1` drives the REAL role wrapper against a disposable
  cluster, and that is the run that found a login proof over `127.0.0.1` accepting a wrong password.
  The hermetic suite now pins that every runtime-role login goes over the network address.
- **Bytes, not text, for frozen SQL.** The committed grant script must reach psql unmodified. The stub
  records the SHA-256 of the exact stdin bytes. A PowerShell pipe (which re-encodes) and a redirected
  stdin that emits a BOM are both avoided (`scripts/lib/native-stdin.ps1`).
- **Make the gate a pure function.** The cutover's ordering and preconditions are decided by
  `Get-CutoverRefusals(facts, step)`. That lets every standing precondition and the ordering rule be
  tested with fabricated facts. A single read-only preflight against real development then proves that
  facts collection mutates nothing, by comparing catalog snapshots taken before and after.
- **Render, don't recreate.** The container environment is proven through `docker compose config` from
  a fixture `.env` built from the tracked template. That runs the real interpolation without touching
  a daemon's state. Secrets are compared by SHA-256 fingerprint, never printed.
- **Refuse every bypass name, by name.** `test-ingest-runtime.ps1` asserts that `ingest-runtime.ps1`
  refuses each forbidden auth-bypass name — `AUTH_OPTIONAL`, `ALLOW_ANONYMOUS_INGEST`,
  `DISABLE_SERVICE_TOKEN_VALIDATION` and `INGEST_AUTH_DISABLED` — and that none reaches the overlay or
  the container.

### Phase-aware real-development fences (Item 12, S6)

- **A fence that was right before activation is false by design after it.** The real-PostgreSQL
  harnesses (`test-ingest-rls-harness.ps1`, `test-ingest-binding-rls-harness.ps1`,
  `test-ingest-activation-harness.ps1`) no longer assert that real development has no `orqentra_ingest`
  role. They share `scripts/lib/ingest-dev-role-state.ps1`: real development must hold either no
  `orqentra_ingest*` role or exactly the literal role that `ingest-db-credential.ps1 -Action verify-role`
  accepts; a full role snapshot must be identical before and after; and the pre-flight refuses to mutate
  anything if the state is unsafe. The S2 harness, which shares the real cluster, excludes only its own
  `orqentra_ingest_rls_*` namespace, which it fences empty before and after. The hermetic proof of the
  rule is `scripts/test-ingest-dev-role-state.ps1`.
- Final S6 counts supersede earlier Item 12 totals; they are recorded in docs/06 → Item 12 closeout.

### Connector Tests

- Every connector tested with a mock server that simulates the source system
- Tests for: successful poll/webhook, rate limit handling, auth failure, retry behavior, malformed response handling, event type contract compliance
- Never call real external APIs in CI

---

## Test File Location Convention

```
/services/orqentra-ingest/
  src/
    ingest.service.ts
  test/
    unit/
      ingest.service.spec.ts
    integration/
      ingest.integration.spec.ts

/connectors/odoo/
  src/
    odoo.connector.ts
  test/
    odoo.connector.spec.ts          (unit)
    odoo.mock-server.spec.ts        (integration with mock Odoo server)
```

---

## Kafka Consumer Testing

- Use `kafkajs` test helpers or in-memory Kafka for unit tests
- Use a real Kafka broker (Docker) for integration tests
- Test: message deserialization, header validation (`organization_id`, `schema_version`), DLQ routing on failure, offset commit only after confirmed processing
- **Consumer-offset and redelivery behaviour is proved against a REAL broker, never a mock.** Whether a
  failed downstream publish leaves the source offset uncommitted and the SAME record comes back is
  broker and client behaviour. `scripts/test-validate-delivery-harness.ps1` is the pattern: a
  DISPOSABLE KRaft broker with a per-run `CLUSTER_ID` and auto topic creation OFF, a disposable Redis,
  its own network, label and ports, and a spec that refuses to run unless the broker reports that
  cluster id. It makes the downstream send fail for real (the destination topic is absent), asserts the
  offset is uncommitted and the dedup key unwritten, creates the topic, and asserts the redelivered
  record is published with the SAME `event_id`, the key written and the offset committed; then that a
  same-key record is skipped, and that with Redis stopped nothing is published or committed until it
  returns. It removes only its own labelled resources, on success and failure.
- **A consumer's structural refusal is proved against a REAL broker too.** `scripts/test-validate-structural-harness.ps1` follows the same disposable pattern and proves validate's raw-ingress header verification: it produces the defects as the broker really encodes them (a genuinely NULL header value is produced with Kafka's console producer, because KafkaJS's producer cannot encode one), asserts each is DLQ'd with its closed reason and never validated, and places a valid sentinel behind every poison record. With the DLQ topic ABSENT it asserts a malformed-JSON record is NOT committed, IS redelivered, blocks its sentinel and leaves no DLQ record; once the DLQ exists it asserts the record reaches it and only then do the offset and the sentinel move. The DLQ in that harness is the CANONICAL `orqentra.dlq.pipeline` (on the disposable broker), and every DLQ record is checked against `contracts/pipeline-dlq-record.schema.json` — coordinate key, canonical headers, the organization header only when verified, the offset as a string, no raw event. `scripts/test-resolve-structural-harness.ps1` proves the same for `orqentra-resolve` (its own disposable broker, Redis, label and ports), and additionally that a TRANSIENT failure is never DLQ'd: with the disposable Redis STOPPED, and with the resolved topic DELETED, a valid record is neither DLQ'd nor committed and is resolved once the dependency returns; and that an organization-mismatch record touched no tenant-scoped Redis key. Classify and enrich consumer header validation and DLQ alignment are not yet delivered, and the requirement above still applies to each of them.
- **Warm the consumer up before asserting on offsets.** A consumer subscribed with
  `fromBeginning: false` never sees a record produced before its group join completes; produce a
  harmless record until the group commits past it, then assert relative to that baseline.
- **A sink stage (Kafka -> database) is proved against a real broker AND the real database.**
  `scripts/test-store-delivery-harness.ps1` adds a disposable ClickHouse (per-run database and
  credentials) to the disposable broker, and its spec refuses to run unless the cluster id matches, its
  per-run database exists, and no `orqentra` database exists on that server. Its scenarios are the
  shape to copy:
  - a genuinely failing write (the table absent) is retained, and a later record cannot commit past it;
  - a record still in a join window holds the commit, and a restart replays it;
  - a rebalance forced by a second group member makes the old epoch's completion commit nothing. The
    member takes the partition deterministically because its client id sorts first under the
    round-robin assigner;
  - an orphan is skipped after its window, so its partition keeps moving;
  - an injected Kafka commit failure after a successful write keeps DONE state, and a restart replays.
- **Prove a restart replay against a LIVE consumer.** "Record X was not redelivered" is vacuous if the
  restarted consumer is dead. Produce a fresh record and require the new instance to receive it.
- **Unit tests for a dedup stage use a STATEFUL stand-in**, so a "redelivery" is a real second call
  against whatever the first left behind — not a scripted return value — and they assert the exact
  order `exists` → publish → mark, the failure of each step, and the bounded concurrent duplicate
  explicitly rather than implying exactly-once.

---

## Tenant Isolation Testing (Required for Every Service)

Every service with tenant-scoped data must have a test that proves isolation:

```typescript
it('should not return data from a different organization', async () => {
  const orgA = await createTestOrg();
  const orgB = await createTestOrg();

  await createEvent(orgA.id, { ... });

  const result = await getEvents(orgB.id);
  expect(result).toHaveLength(0);
});
```

---

## Privilege-Sensitive SQL Must Be Proven Against Real PostgreSQL

**Any security-sensitive PostgreSQL behaviour MUST have a real PostgreSQL integration test executed under the ACTUAL least-privilege runtime role.** Mocked or unit tests may supplement that proof; they can never replace it.

This applies whenever behaviour depends on the database or its driver rather than on application logic alone:

| Trigger | What must be proven against real PostgreSQL |
|---------|---------------------------------------------|
| `RETURNING` | That the runtime role holds the privileges the clause needs. `RETURNING` requires `SELECT` on every column it names — an `INSERT`-only role is refused. |
| `ON CONFLICT` | That the conflict path succeeds under the runtime role. `ON CONFLICT` requires `SELECT` on the conflict target. |
| Affected-row interpretation | The driver's ACTUAL return shape for the statement type, not the shape its API name implies. |
| `SELECT … FOR UPDATE` | That the lock is acquired under RLS and serialises concurrent callers as intended. |
| Concurrency | That two simultaneous requests produce exactly the intended number of winners. |
| RLS / tenant context | That policies apply to the runtime role, and that a missing context fails closed. |
| `SECURITY DEFINER` functions | The definer's reachable privileges, the pinned `search_path`, and the exact return type. |
| Triggers | That the trigger's own writes succeed under the invoking role's privileges. |
| Column-level grants | That granted columns are writable and non-granted columns are refused. |

### Why this rule exists

Two defects reached the codebase and survived review, typechecking and a full green test suite. Both were invisible to mocks by construction, and both were found only by running real SQL as the real restricted role:

1. **`UPDATE … RETURNING` affected-row check.** TypeORM's PostgreSQL driver returns rows for a `SELECT` or `INSERT`, but `[rows, rowCount]` for an `UPDATE` or `DELETE` — a two-element tuple **whether or not anything matched**. The guard `Array.isArray(result) && result.length > 0` was therefore always true, silently disabling a TOTP replay counter and recovery-code single-use. A mock returned whatever the author expected; only two concurrent logins against real PostgreSQL exposed it.

2. **Audit writes under an `INSERT`-only role.** An ORM `save()` emitted `INSERT … RETURNING "id","created_at"` to hydrate the returned entity. `RETURNING` requires `SELECT`, which the runtime role deliberately does not hold, so every audit write failed — and the failure was swallowed. Audit logging was dead for an entire batch before a database inspection revealed it.

The common shape: **the application code read correctly, and the database disagreed.** A mock cannot model a privilege boundary or a driver's return shape, so a passing mocked test is not evidence about either.

### What the test must do

- Run against a **disposable** database — never development, staging or production.
- Connect as the **actual runtime role** (non-superuser, non-`BYPASSRLS`), not as the schema owner. A test that passes as the owner proves nothing about the runtime.
- **Exercise the real committed grant script, not a restatement of it.** `scripts/test-ingest-rls-harness.ps1` (Item 12, S2) reads `infra/docker/postgres/operator/orqentra_ingest_grants.sql` and runs it, substituting only the GRANTEE identifier so the cluster-wide runtime role is never created or dropped. A harness that re-issued equivalent `GRANT` statements in PowerShell would pass while the operator script was broken.
- **Prove the refusals, not only the happy path.** A privilege guard that has only ever seen a correctly created role is untested. The S2 harness creates a disposable role per defect — `SUPERUSER`, `BYPASSRLS`, `REPLICATION`, `CREATEDB`, `CREATEROLE`, `INHERIT`, `NOLOGIN`, and membership in a disposable parent role — runs the real script against each, and requires both a refusal **and** that the defective role holds no `SELECT` afterwards, which is what proves the guard fires *before* privileges land. One case needs care: a `SUPERUSER` is reported as holding every privilege by definition, so for that defect the ACL is inspected directly instead of `has_table_privilege`.
- **Never use a live runtime role as a test fixture.** PostgreSQL roles are cluster-wide, not per-database, so creating or dropping `orqentra_api`, `orqentra_iam` or `orqentra_ingest` in a harness reaches outside the disposable database. Every harness role is uniquely named and dropped in a `finally` block. *(Before the S5 cutover the S2 harness asserted before and after that the real `orqentra_ingest` role did not exist; since S6 it applies the phase-aware rule in "Phase-aware real-development fences (Item 12, S6)" — no `orqentra_ingest*` role or exactly the verified literal one, an identical full role snapshot before and after, and its own `orqentra_ingest_rls_*` namespace fenced empty.)*
  **The one exception is a throwaway CLUSTER, not a throwaway database.** Where the proof must be a direct login of the literal runtime role — `session_user = orqentra_ingest`, which a renamed grantee cannot show — the harness starts its own PostgreSQL container on its own Docker network, where that role reaches nothing else. `scripts/test-ingest-binding-rls-harness.ps1` (Item 12, S3b) does exactly that: per-run random passwords passed only by environment name or on stdin, a label so it only ever removes its own container, a check that the cluster's `system_identifier` differs from real development's, the real Flyway chain, the committed grant script **unmodified**, and read-only before/after checks of real development's role state — before the S5 cutover, that it still had no such role; since S6, the phase-aware rule (Item 12, S6) above.
- **Assert the positive read before the isolation claim.** A cross-tenant test where the role simply has no `SELECT` looks identical to RLS working. The same role, under a valid tenant context, must first read its *own* row.
- **Prove idempotent replay** where the operator script is declared idempotent: run it twice and require the effective privilege set to be identical.
- **Keep semantic probes separate from catalog and structural guards.** Disabling `FORCE ROW LEVEL SECURITY` changes nothing observable for a non-owner, non-superuser, non-`BYPASSRLS` role, so it is a *catalog* invariant, not a behavioural probe; `DISABLE ROW LEVEL SECURITY` in a disposable database is the behavioural mutation. Likewise, a guard whose absence only changes an error message — a role-existence check whose statements would fail anyway — is a *structural* script contract, not a semantic probe. Do not count a source-text difference as a behaviour difference.
- Assert the **real behaviour and the real privileges**: the row actually landed, the update actually applied to zero or one row, the denial actually occurred.
- Where the generated SQL matters, **capture and assert the SQL** rather than trusting an API name. `insert()` is not guaranteed to omit `RETURNING` merely because it is called `insert()`.
- Where privilege posture is the point, assert both halves: the permitted operation **succeeds** and the withheld operation **is refused**.

### Proving a column-scoped runtime role (runtime event-type enforcement, E1)

`scripts/test-validate-contract-rls-harness.ps1` proves `orqentra_validate` in a throwaway cluster. It is paired
with the structural `ValidateGrantScriptGuardTests`. What it adds to the rules above:

- **Loopback is not a password login.** The `postgres` image trusts `127.0.0.1` and applies `scram-sha-256` only
  to other host addresses. A "direct login" over loopback proves the identity but not the credential. Connect to
  the container's network address, and assert that a wrong password is refused.
- **Column grants are proved by execution, one column at a time.**
  - The approved columns are read.
  - Every other column is refused individually, as is `SELECT *` and a whole-row reference.
  - Every other relation is swept.
  - Catalog views confirm the result; they do not replace it.
- **Normalization is proved by planting drift.** Grant table SELECT, UPDATE, forbidden columns, column
  INSERT/REFERENCES, other tables, CREATE and a sequence. Re-run the script and require the exact approved
  snapshot. This is also the executed proof that a table-level `REVOKE ALL` removes column grants.
- **A single-transaction script can prove "nothing landed".** Widen PUBLIC so that only the post-grant
  verification can catch it. Require the refusal, and zero ACL entries afterwards, including grants the script
  had already issued.
- **Probe the harness itself.** `-Probe` injects one defect into the disposable cluster, or into the harness's
  own lookup pattern, and the run must FAIL. The probes are: `disable-rls`, `no-force-rls` (a catalog assertion
  only — see above), `permissive-policy`, `bypassrls-after-grant`, `session-context` and `no-tenant-context`.
- **Be precise, not permissive, about definer functions.** PUBLIC holds EXECUTE on the V033 SECURITY DEFINER
  trigger function, but PostgreSQL refuses to call it outside a trigger. The check therefore covers *callable*
  definer functions, and executes both the refused resolver and the uncallable trigger.
- **Windows PowerShell pitfalls in harnesses:**
  - Variable names are case-insensitive: `$missing` overwrote `$Missing`.
  - Native stderr captured with `2>&1` becomes ErrorRecords whose rendering truncates the text a check matches.
    Stringify each item with `ForEach-Object { "$_" }`.
  - Embedded double quotes in native arguments are stripped. Use `{{json …}}` templates instead of `index`.

### Proving a prerequisite owner role (runtime event-type H1c-F2a)

`scripts/test-event-type-fence-role-harness.ps1` proves the fence-owner bootstrap in a throwaway cluster (V001→V041,
no V042), paired with the static `EventTypeFenceRoleBootstrapGuardTests`:

- **Refuse, then prove nothing changed.** Every dangerous drift (each attribute, a password, membership in either
  direction, a table / column / schema grant, unrelated table or function ownership) is planted, the script must
  fail, and the role's catalog posture must be unchanged afterwards — a single transaction makes "refused" mean
  "nothing landed".
- **Normalize only what removes privilege.** INHERIT is the one drift repaired; the harness proves the rerun ends
  NOINHERIT and that a second run is a no-op.
- **Prove the contract on its own.** The delimited posture contract V042 will embed is executed in isolation against
  an absent role and an INHERIT role, and must refuse both.
- **Prove the neighbours.** Stand-in runtime roles' grants and memberships are captured before and compared after.
- **Do not seed through forbidden paths.** The fixture gate forbids `INSERT INTO connectors` in scripts; the harness
  needs no connector rows.

### Proving a boundary check that must not leak (runtime event-type H1c-F4)

- **Read duplicates where they survive.** Node's normalized `req.headers` joins repeated unknown headers into
  `"a, b"`; `req.rawHeaders` keeps each line. Send raw HTTP on a socket (fetch would join them first) and pin
  same-case, differently-cased and comma-joined duplicates.
- **Pin precedence as a matrix.** Every combination of an auth / binding defect with a good and a bad fence must keep
  the EXISTING answer; foreign-with-real-generation must equal missing byte-for-byte.
- **Prove "nothing was published", not "an error was returned".** Every 409 asserts zero Kafka calls; that is what makes
  the caller's DefinitelyNotSent truthful.
- **Exactness above 2^53.** Use a value `Number` would round onto its neighbour (9007199254740993 vs …992) — equality
  must still fail — and round-trip the header through the client library's own record encoder.
- **Barrier the race twice** — in-process, and against real PostgreSQL with a second session committing the narrowing
  through the real trigger.
- **A disposable harness need not read real development to prove it is disposable**: a fresh cluster (no `orqentra`
  database, no runtime roles), its own label and a non-development port are enough.

### Proving a generation-bound decision and a backlog barrier (runtime event-type H1c-F5)

- **Race deterministically, at the real boundary.** Let the production consumer TAKE the record, hold its lookup on a
  one-shot gate, commit the narrowing through V042's real trigger from an owner session, then release — and assert the
  single lookup carried the event's generation, not the current one (`event-type-enforcement.integration.spec.ts` F2).
- **Pin both directions of "no rescue".** A type the OLD generation declared validates after it is removed; a type
  only the NEW generation declares is refused for an old-generation event.
- **Malformed raw headers are structural, and before dedup.** Prove a duplicate idempotency key with a missing,
  malformed or repeated fence is refused, not skipped; prove the repeated case with the client library's own record
  codec AND a real broker.
- **Barrier offsets above 2^53.** The comparison must refuse committed 9007199254740992 against barrier
  9007199254740993 — a Number compare passes it.
- **Prove commit semantics with a real consumer group**, not only `setOffsets`: the barrier is DRAINED only after a
  KafkaJS consumer has processed and committed every record.
- **Every activation refusal path asserts what did NOT happen**: no compose up, no credential load, no verify-role
  call, no secret in the barrier CLI's environment.

### Proving a guarded, audited declaration replacement (runtime event-type H1c)

- **Transactions and triggers are proved on real PostgreSQL only**, in a disposable cluster as the literal
  `orqentra_api` role under its unmodified grant script (`scripts/test-declaration-replacement-harness.ps1`); an
  in-memory double cannot show a lock, a CAS, a trigger or a rollback. The in-memory
  `InMemoryConnectorDeclarationReplacement` exists only so pre-H1c suites can keep editing declarations.
- **Force the audit to fail** with a scoped `BEFORE INSERT` trigger and assert the declaration, generation, history,
  other fields and `updated_at` are all unchanged afterwards.
- **Make races deterministic**: freeze one writer's observation (a replaying ownership reader), commit another
  writer, then run the stale one; hold the row lock from a second session to prove a writer waits and then
  conflicts; include the ABA case (same text, newer generation).
- **Prove the absence of false conflicts** with a positive control (the health write really moved `updated_at`).
- **Read back as the admin identity** what was committed (history, audit) — the API role cannot read either — and
  assert the audit JSON carries no metadata canary.
- **Seed a fresh connector id per test**, catalog-valid, through the fixture gate.

### Closing a multi-slice program (runtime event-type H1 closeout)

- **A closeout is a fresh, sequential gate from a clean baseline**: every committed harness, every service suite, the
  focused suites per slice, and the full API aggregate TWICE from a clean bin/obj rebuild — nothing else running.
  Any assertion failure blocks the closeout; it is never rerun alone and called green. The H1 closeout's first
  attempt was blocked exactly this way and closed only after a separate tests-only remediation and a full rerun.
- **Account for every skip** by naming the dedicated harness that exercised it.
- **Generated gate drivers are code too**: a driver line that never launched its harness (e.g. a path mangled into
  an escape sequence) is NOT a result — rerun that harness from a verified command and record both facts.

### Operational preflights and order rehearsals (E6-P1)

- **Prove the deployed version from the artifact, not a timestamp.** The local images carry no commit label; E6-P1
  identified pre-F4 ingest and pre-E3 validate by immutable image ID plus the presence / absence of the slice's
  compiled code inside the image (read-only `docker exec`).
- **Rehearse with the DEPLOYED legacy images.** The disposable E6 order rehearsal ran the real-development ingest and
  validate images by image ID (read-only use) beside HEAD builds under throwaway tags — never retagging `:local` — so
  the "old validate drains fenced records" and "legacy ingest ignores the fence header" facts were proved on the
  exact binaries P2 will drain with.
- **A no-mutation proof must be non-vacuous.** A before/after fingerprint that came back empty on both sides proves
  nothing (E6-P1's first wrapper did exactly that); record it as such and take a working fingerprint instead.
- **Read the exit code before filtering the output.** In PowerShell, `$LASTEXITCODE` read after a pipeline ending in
  `Select-Object -First N` is unreliable; capture the native output into a variable, read the code, then filter. The
  E6-P1 rehearsal's first run reported three false failures this way (the printed verdicts were correct) and passed
  only after the wrapper was fixed and the WHOLE rehearsal was rerun.

### Live database gates (E6-P2A)

- **A backup is a file until a restore proves it.** The pre-V042 dump was restored into a disposable container (no
  published port) and the SAME safe fingerprint query run on both sides; only the role / grant components (not
  restored by `--no-owner --no-privileges`) were excluded, and that exclusion was stated.
- **Fingerprint application data, not secrets.** The P2A fingerprint covers non-secret connector control columns
  (including `updated_at`), the declaration's digest and entry count, discovery / audit / sync counts and Flyway ≤ the
  previous head — never configuration content — and was compared before and after the migration; the expected V042
  additions are verified separately by catalog queries.
- **Never exercise a trigger on live data to prove it.** V042's triggers were verified from the catalog and the
  disposable rehearsal; the live declaration was not touched.
- **Dry-check helper scripts before the live call.** Two helper defects (a single-element `switch` splatted as
  characters, `ErrorActionPreference = 'Stop'` on a native command) surfaced on a harmless `info` call and were fixed
  before any migrating call.

### Live activation gates (E6-P2B)

- **Prove the running binary, not just the health endpoint.** F4: the fence module inside the running image; F3: the
  `X-Orqentra-Event-Type-Fence` literal searched as UTF-16 bytes at BOTH alignments in the freshly built DLL (an
  even-offset-only decode missed it on the first check).
- **Ordering is proven from timestamps of readiness**, not from command order: F4 ready 09:01:46Z < IAM healthy
  09:08:45Z < API healthy 09:13:12Z.
- **A "failed" orchestrator is not a failed service.** `start-local-dev.ps1` reported IAM as failed after its 150 s
  port wait while IAM was still building; IAM's own log proved it started. Read the service's log and probe it before
  re-running anything that mints credentials.
- **No-activity is proven with the same fingerprint as the database gate** (identical 19 components after API start),
  plus unchanged raw / DLQ offsets and the same consumer-group member id.

### SI-1 — scheduler database authority: what was proven and how (2026-10-03)

- **Database authority is proven with the literal role over a real login**, column by column and table by table from
  the catalog (30 other connector columns, 29 other tables — each a real `permission denied`), never from grant metadata
  alone; and the other runtime roles' views are captured BEFORE the migration and compared AFTER it.
- **A prerequisite-first migration is refusal-tested by running its exact bytes** inside a rolled-back transaction for
  each bad role, and once end to end through Flyway; a non-owner identity is refused too.
- **Operator scripts prove both halves of drift handling:** what they REFUSE (dangerous role drift, foreign policies)
  and what they NORMALIZE (grant drift), each restored and re-verified.
- **A new migration that needs an operator prerequisite moves every "migrate to latest" harness:** disposable ones pin
  the previous head (`-target=042`, including `flyway validate`); shared-cluster ones refuse until the live bootstrap —
  and the repository pins that asserted "no V043" were re-aimed explicitly, not deleted.
- **A new harness that seeds connectors joins the declaration-fixture gate** with catalog-valid per-adapter
  declarations (the gate caught the first version).
- **PowerShell probe runners:** `$ErrorActionPreference = 'Continue'` around native commands, and ASCII anchors — Windows
  PowerShell 5.1 reads a BOM-less script as ANSI, so non-ASCII anchors silently fail to match.

### SI-2 — scheduler credential + launcher: what was proven and how (2026-10-03)

- **A credential tool is proven against the committed bytes on a disposable cluster, never against real development:**
  the store directory, container and database are ordinary parameters (`-StoreDir`, `-PostgresContainer`, `-Database`,
  `-AllowNonDevDatabase`), and the operator's profile store is asserted absent before and after.
- **Every failure window is forced, not argued:** a store path that cannot be written (database untouched), a docker
  stand-in (`-DockerCommand` → a `.ps1` that fails when the SQL on stdin matches a pattern) for a failed `ALTER` (stored
  file removed, role still without password) and a failed post-provision proof (tool fails loudly), and a store held
  open during rotation promotion (pending file reported by status, converged by re-running).
- **"Only the password changed" is a byte comparison** of the role's attributes, memberships, column / table grants,
  policies and RLS flags before and after provisioning, every drift case and the whole run.
- **A launcher's child environment is observed through a fake `dotnet`** (`-DotnetCommand` → a `.cmd` that runs a
  script writing presence, user and SHA-256 of each connection string — never the value); the calling session's
  environment is read back after the launcher returns.
- **Polling-off safety is proven with hostile inputs:** an unreachable scheduler database and a corrupt store still
  start the API without a scheduler connection; a spy tool proves the credential tool is never invoked.
- **A denial probe must name an object that exists on every cluster:** `SET ROLE orqentra_api` fails with "does not
  exist" on a cluster without that role and proves nothing; the tool probes the built-in `pg_read_all_data`.
- **Shared-5433 suites:** unchanged from SI-1 — the five harnesses that build databases on the shared local cluster
  still refuse at V043 until the live bootstrap (SI-5); no SI-2 suite uses that cluster.

### SI-3 — scheduler runtime + D-SI-1: what was proven and how (2026-10-04)

- **A gated real-PostgreSQL suite with its own disposable builder.** `Tenancy/SchedulerRuntimeRlsTests` runs only when
  `ORQENTRA_SCHEDULER_TEST_CONNSTRING` (the literal `orqentra_scheduler`, an `rls_test` database) and both RLS connection
  strings are set; `scripts/test-scheduler-runtime-harness.ps1` builds that database in the approved order (F2a → V042 →
  scheduler bootstrap → V043 → committed grants → the SI-2 tool's `provision-credential` into a temporary store) and is
  the only place it runs. In the ordinary aggregate the suite is an environment-gated skip.
- **Leadership is proven with two real authorities on one database:** concurrent acquisition yields exactly one leader;
  `pg_locks` shows the lock held during every candidate and gone afterwards; a non-leader tick enumerates and starts
  nothing; exception and cancellation release it; terminating the leader's backend stops the tick before the next
  candidate.
- **Races are made deterministic by wrapping the REAL leadership,** not by sleeping: the wrapper runs an action (disable
  through the ordinary tenant-scoped `ConnectorService`, or a delete) immediately before candidate N starts, and snapshots
  the source-side counters before candidate N+1, so "zero Vault / source / dispatch for the refused one" is exact.
- **Polling-off no-touch is observed from the database:** with the REAL scheduler connection string configured but polling
  off, `pg_stat_activity` shows no `orqentra_scheduler` session and `pg_locks` no leader lock.
- **D-SI-1 behaviour runs over the real chain** (eligibility service, orchestrator, executors) with counting doubles;
  structural guards pin the single `enabled` read and its position inside the emitting branch.

### SI-4 — scheduler disposable end-to-end: what was proven and how (2026-10-04)

- **One harness, the real configuration path.** `scripts/test-scheduler-e2e-harness.ps1` builds a disposable cluster in the
  approved order (F2a → V042 → SI-1 bootstrap → V043 once → committed API and scheduler grants → SI-2 provision / verify-role
  / verify-login / status into a temporary store), then runs the UNMODIFIED launcher `scripts/run-api-local.ps1` with
  synthetic fixtures; the launcher's `-DotnetCommand` child is the gated suite `Tenancy/SchedulerEndToEndRehearsalTests`
  (`SchedulerEndToEndPollingOffTests` 1, `SchedulerEndToEndPollingOnTests` 12). The suite skips unless it is that child
  (run marker, loopback non-5432/5433 target, the polling mode the launcher exported); in the ordinary aggregate it is an
  environment-gated skip. The harness requires `Skipped: 0` in both phases.
- **Production composition, external seams only.** `WebApplicationFactory<Program>` over the launcher's environment, the
  registered `OdooSchedulerService` kept; only `ISecretStore`, `IOdooApiClientFactory`, `IIngestServiceTokenProvider`,
  `IHttpClientFactory` (ingest + readiness probes) and the event store are replaced, and the Kafka warm-up hosted service is
  removed. The H1b ownership read is wrapped by a pass-through recorder (delegates every call), which also hosts the race
  hooks (disable / delete immediately before A1's admission).
- **Deterministic ticks.** The registered instance's own `StopAsync` ends its timer loop before its first tick; its public
  `InitializeAsync` / `TickAsync` then drive it. Leadership races use a gate inside the leader's first source fetch, never a
  sleep.
- **Observation from outside.** The owner connection snapshots `pg_stat_activity` / `pg_locks` at every Vault, source and
  dispatch contact (one idle scheduler session holding the lock, last statement = the leadership check). The harness turns
  on `log_statement = all` after provisioning and attributes every statement to its identity.
- **Non-vacuity.** `-MutationProbes`: nine production mutations, each caught and restored byte-identically (SHA-256).
- **Fixture rule.** The fixture is the whole fleet: every connector already in the disposable database (including the V018
  seed connector) is removed strictly before each scenario, only after the run-marker check.

### SI-5A — real-development cutover preflight: what counts as evidence (2026-10-04)

- **Read only, enforced by PostgreSQL:** every live query ran with `default_transaction_read_only=on`; the fleet gate is the
  committed `fleet-coverage` tool built from the clean HEAD, inside its own `REPEATABLE READ READ ONLY` transaction.
- **No-mutation proof is a before/after fingerprint** (non-secret connector digest — configuration is hashed, never
  printed — plus run, snapshot, audit and Flyway counts), identical across the scan and again at the R1 revalidation.
- **Stopped processes are a state, not a failure:** API / IAM stopped and the durable Vault sealed were accepted as the
  pre-cutover baseline (SI-5A-R1). A preflight never starts, restores or rebuilds a runtime to make itself green.
- **SI-5B evidence is defined in docs/06 "SI-5A"** (catalog checks after V043, credential proof, Stage-1 / Stage-2
  readiness and capability, first-tick leader / enumeration / scheduled-run observation, duplicate detection).

### SI-5B — live cutover: what was proven and how (2026-10-04)

- **Backup proven before the forward-only step:** custom-format dump restored into a disposable container; head 042 and
  every data component of the safe fingerprint identical to live.
- **Every database step checked from the catalog immediately after it ran** (role posture, Flyway history, policy, grants,
  RLS, tenant policy), and the fingerprint compared after the database cutover (only expected catalog changes).
- **The first live tick was observed from outside:** a read-only sampler of `pg_stat_activity` / `pg_locks` every ~0.4 s
  captured the scheduler session holding the leader lock for the whole run; the scheduler log and the run row
  (`trigger = scheduled`) confirmed enumeration, hand-off and outcome. No manual tick, no debug endpoint, no source edit.
- **Authenticated checks were operator-run and read only** (hidden password prompt; only status codes, ids and capability
  names written), before and after Polling: capability `polling` absent → present; foreign 404; anonymous 401.
- **Negative paths were not replayed live** (no disable, delete, leadership loss or credential corruption): SI-4 proved
  them deterministically.

### D-SI-1 — disabled connector admission: required proofs (decision 2026-10-03; implemented in SI-3)

Each with Vault, source client, run-row writer, dispatcher and health writer spies asserting ZERO calls on refusal:
- **Manual:** Odoo sync, Odoo backfill (rebuild, force-republish, dry run) and Business Central sync of a disabled
  connector → 409 `CONNECTOR_DISABLED` on the generic and legacy routes; no run row; health untouched.
- **Scheduled race (real PostgreSQL):** enumerate while enabled → disable → `SyncNowAsync` with `Scheduled` → refused
  from the ownership read → outcome `SKIPPED_BY_ADMISSION` / `connector_disabled`; never `SOURCE_FAILED` /
  `INFRASTRUCTURE_FAILED`.
- **Tenancy:** another tenant's disabled connector is 404, identical to a missing one.
- **Precedence:** disabled + pending mutation / unverified / unconfigured → the existing state refusal; disabled +
  under-declared → `CONNECTOR_DISABLED`, not coverage.
- **Non-emitting:** test-connection, discovery and `reset_sync_state` of a disabled connector behave exactly as when
  enabled; enable / disable / PUT remain usable.
- **Re-enable:** disabled → enabled → the next admission succeeds normally; the enable-race tick does not run it.
- **Backfill audit:** `backfill_started` is written before the refusal and nothing after it.
- **Active run:** no `enabled` read after admission (structural guard: one ownership read per run).
- **Ingest:** F4's disabled-binding refusal still present and still 403 (existing ingest tests stay).
- **One read:** `enabled` comes from `GetOwnershipRowAsync`; no other execution-path query selects it.

### Connector Scheduler Identity — required proofs (design, 2026-10-03; to be implemented in SI-1 … SI-4)

- **Authority on real PostgreSQL**, two tenants: `orqentra_api` (with and without context) never sees another
  tenant's connector; `orqentra_scheduler` sees exactly the four allowed columns of every tenant and is denied every
  other column (`configuration`, `credential_ref`, `event_type_definitions`, `event_type_fence_generation`), `SELECT *`,
  the declaration history, every other table, every write and `SET ROLE`; the policy is `FOR SELECT TO
  orqentra_scheduler` only.
- **Routing and execution:** each candidate re-enters the gate under its own organization; H1b refusal → Vault 0 /
  source 0 / no run row; `trigger = 'scheduled'` persisted; no HTTP path can mint `Scheduled`; disappearance →
  `DISAPPEARED`; the D-SI-1 enabled rule; Vault never before H1b.
- **Multi-replica:** two scheduler instances on one database → exactly one ticks; the lock is released at tick end and
  on connection loss.
- **Fail-closed:** an enumeration failure is a failed tick, never an empty fleet; a missing / drifted scheduler
  credential refuses the scheduler while the API stays ready; Polling is reported only when enabled + verified.
- **Mutation probes** (each must be caught): fence reopened for `orqentra_api`; policy widened to PUBLIC; table-level
  or secret-column SELECT for the scheduler; a scheduler write; tenant routing bypassed; H1b skipped for `Scheduled`;
  `Scheduled` forgeable; disabled connectors enumerated; leader lock removed; Polling advertised while refused;
  enumeration error reported as empty; Vault reached before H1b.

### End-to-end live smoke (E6-P2C / R1)

- **A green sync is not an event proof.** The first controlled sync returned `succeeded` with 0 published (52 / 52
  already dispatched) and was recorded as INCONCLUSIVE, not passed. Require `events_published > 0` AND matching deltas
  on every hop (raw, validated, classified, resolved, normalized, store commit) before calling a chain proven.
- **Prepare source data by reading the dedup key, not by guessing.** The Odoo key includes `writeDate`; one benign,
  operator-made edit (a product's Internal Notes) was enough, and its effect (template + variant) was explained from
  source before it was observed.
- **Prove a runtime lookup from the database's own statistics when logs are deliberately silent:** the history
  table's `last_idx_scan` landed ~40 ms after the dispatch.
- **Inspect Kafka without becoming a consumer:** assign mode, auto-commit off, header names only, and confirm the
  consumer-group list is unchanged afterwards.
- **Single-use operator wrappers:** a marker written just before the one request makes a second run refuse; a failure
  before the request (e.g. login) leaves the allowance unused.

### Real timers, real brokers: determinism rules (H1 test-determinism remediation)

- **A test whose outcome is a real wall-clock race belongs in the non-parallel `WallClockTiming` collection**
  (`Connectors/WallClockTimingCollection.cs`). Membership is derived, not listed: any test class that constructs a
  production Business Central or Odoo HTTP client (real `CancelAfter` deadlines against a scripted handler) or waits
  through `TestStageWaits.ReachAsync` must carry `[Collection(WallClockTimingCollection.Name)]` —
  `WallClockTimingCollectionGuardTests` fails otherwise. Under the parallel aggregate a starved scheduler can delay a
  200 ms timer by seconds; serializing the race keeps every deadline and assertion exactly as written. Never widen
  a deadline, add a retry or skip on slow machines instead, and never disable parallelism assembly-wide.
- **A spec against a freshly started Kafka broker waits for the resource it is about to measure**: before any
  refusal test, wait — through the spec's own admin client, on a real signal (an OffsetFetch for every group the
  test uses succeeds) — for the group coordinator. Never a sleep; never relax the production client's retry budget;
  never accept "either error or refusal". `barrier.fixture-readiness.spec.ts` pins this for the barrier spec.
- **Prove a determinism fix the way it failed**: genuinely cold starts (a new broker per run, consecutive, none
  retried), a stress loop of the affected classes under parallel load reporting every iteration, and full
  aggregates from clean binaries — never an assertion failure rerun alone and called green.

### Proving a fleet coverage preflight (runtime event-type H1d)

- **A fleet gate's exit code is only meaningful when the test owns the whole fleet.** The real-PostgreSQL suite
  (`FleetCoveragePreflightRlsTests`) runs only in a database ending in `fleet_coverage_rls_test`
  (`scripts/test-fleet-coverage-preflight-harness.ps1`) and resets the fleet itself; it never runs in the shared
  `orqentra_rls_test`.
- **Prove snapshot coherence with an interleaved commit**: commit a plan-changing discovery from another session
  after the scan has read the declarations and before it reads the plan input; the scan must not see it, and a new
  scan must (positive control).
- **Prove code evolution without touching the catalog**: substitute the Odoo plan source's adapter registry (an
  adapter that gains an emittable type; a discovered model that becomes adapter-backed) and show the SAME stored
  declaration now fails.
- **Seed snapshots through the production repository**, so the projection reads the real serialized shape, and
  plant model and field canaries that must never reach the output.
- **Run the built binary too**: covered fleet → 0, under-covered → 1, the historical `fleet` gate unchanged on the
  same fleet, restricted identity / missing variable → 2, nothing written (fingerprint).
- **A real-data operational gate is an observation, not a test run**: build the tool from the clean, commit-pinned
  tree; prove the environment from safe metadata (container, database, Flyway head, absence of unapplied
  migrations' objects) through read-only sessions; take a safe aggregate fingerprint (counts and a composite md5 —
  never stored values) before and after; run the mode exactly once with the session also defaulted to read only;
  never run write probes against real data (the disposable harness proves refusal). Recorded example: the H1d
  real-data scan of 2026-10-02 (docs/06 → "Runtime Event-Type H1d" → 9).

### Proving a frozen protocol value (runtime event-type H1c-F3)

- **Freeze with a barrier, never a race.** The mid-run declaration change is committed INSIDE the first dispatch
  (the recording dispatcher's `AfterDispatch` hook advances the stub row's generation), so "the rest of the run still
  carries 1" is deterministic; the stub's `OwnershipReads` counter proves the one read.
- **Prove the required parameter by reflection AND by inventory.** The compiler makes a missing fence an error; the
  reflection pins keep the parameter required and non-nullable, and the dispatch-site inventory makes a new emitting
  path a deliberate edit.
- **A new closed outcome breaks old theories on purpose.** 409 moved out of three "every non-202 is conservative"
  theories into its own contract test; an 18-status theory pins that nothing else moved.
- **Canary the caller boundary end-to-end.** Forge the header and fence-like body fields on the public route and assert
  only the database value reaches the internal header, and no value leaks anywhere.
- **A stub row must state its fence.** Fail-closed means a test double that omits the generation now fails the run —
  the shared doubles default to the epoch value 1, and a test hanging on such a refusal is a double out of date.

### Proving trigger-maintained persistence (runtime event-type H1c-F2, V042)

`scripts/test-event-type-fence-persistence-harness.ps1` (disposable cluster, no published port) and the static
`EventTypeFencePersistenceGuardTests` prove V042:

- **Refusal before creation.** Missing / unsafe prerequisite and a non-superuser migrator are refused, and the
  catalog afterwards holds no fence column, table, function or trigger — a refused migration must leave nothing.
- **Prove who the code runs as, by behaviour.** Revoking the FENCE OWNER's INSERT (inside a rolled-back transaction)
  must break a connector write: that proves the trigger runs as the owner, not as the migration identity.
- **One vector table, two parsers.** `EventTypeFenceParityVectors.json` (ASCII only — non-ASCII as `\u` escapes) is
  read by the SQL harness and by the C# theory, so SQL and H1a cannot silently disagree on usability or membership.
  Non-ASCII fixtures in harness SQL are built with `chr()`; a tool, console or PowerShell 5.1 pipe can otherwise
  re-encode them and make a "parity" check vacuous or wrong.
- **Adversarial tenancy.** Cross-tenant writes must be indistinguishable from a missing id; shadow schemas and
  `pg_temp` tables must not capture a definer's writes.
- **Structural guards are judged without the hash pin.** A frozen-file SHA pin catches every byte change, so mutation
  probes evaluate the remaining guards with the pin excluded — otherwise every probe is "caught" vacuously.
- **A new child of `connectors` breaks every test cleanup that deletes connectors.** Run the DB-backed suites against a
  disposable database at the new head (never the real-development cluster: roles are cluster-wide) and delete
  children first.

### Proving a component that must NOT be mounted yet (runtime event-type enforcement, E2)

E2 built validate's contract lookup and pure decision core without changing what validate does. That claim needs
its own proof, separate from the components' correctness:

- **Guard the import graph, not a file list.** `services/orqentra-validate/src/contract/contract-not-mounted.spec.ts`
  walks every import reachable from `src/main.ts` and fails if any `src/contract/` file or the `pg` package is
  reachable, if a runtime file names an E2 component, if a component becomes a Nest provider / builds a pool /
  reads `process.env` / logs, if `ValidationService` stops using the placeholder, or if the `AppModule` list
  changes. It first asserts the graph really reaches `validation.service.ts` and the placeholder, so it cannot pass
  vacuously. E3 inverts it deliberately.
- **Unchanged expectations are the behavioural proof.** The pre-existing validate suites (and the structural and
  delivery harnesses) run with their expectations untouched; a test edited to accommodate enforcement would be a
  regression in disguise.
- **Infrastructure failure must be provably outside the decision.** Assert a thrown fixed error for connect,
  BEGIN, statement, row-shape and ROLLBACK failures — and, against real PostgreSQL, for permission denied, a
  statement timeout, a malformed tenant context, a wrong password and an unreachable server. Then feed the caught
  error to the decision core and assert it THROWS, never refuses.
- **Provoke real server errors inside the production transaction.** `connector-contract-lookup.integration.spec.ts`
  wraps the pool so one statement is rewritten (a forbidden column, `SELECT *`, a `pg_sleep`, a bad context)
  while the production lookup keeps its own BEGIN / ROLLBACK / release discipline.
- **Same physical connection, observed.** The context-lifetime test uses a one-connection pool and asserts the
  next borrower receives the very client the lookup released, with no context and zero visible rows; a control
  proves a session-level context would leak.
- **Precedence is a permanent cross product.** The decision spec enumerates every contract state × carrier state ×
  source match (48 cases) against an independently written expectation, so reordering branches fails tests.
- **A host-mapped port is a password login.** `scripts/test-validate-contract-lookup-harness.ps1` publishes
  `127.0.0.1:55435` for Jest on the host; inside the container that connection arrives from the Docker gateway,
  not loopback, so `scram-sha-256` applies — proved by the spec's wrong-password refusal.
- **Mutation probes must fail behaviourally.** A mutation that only breaks compilation proves nothing about the
  tests; rewrite it until it compiles (casts are fine) and confirm the failing tests are the intended ones.
- **Tooling pitfall:** the editor tool that writes files decoded `\uXXXX` escapes in source text into literal
  characters (U+2028 broke a regex literal). Keep non-ASCII test data as explicit escapes and re-check with a byte
  scan after writing.

### Proving a mounted enforcement path end to end (runtime event-type enforcement, E3)

`scripts/test-validate-enforcement-harness.ps1` + `event-type-enforcement.integration.spec.ts`. What E3 adds:

- **Compose the production startup, not a copy.** The spec calls the same `prepareValidateRuntime(process.env)` as
  `main.ts`, then `AppModule.forRoot(runtime)`; only pass-through recorders are attached (they run the real lookup,
  publish and mark, and note order and outcome).
- **"Not committed" is observed at the broker.** Read the group's committed offset; a transient fault must hold it
  still for a window (seconds, printed per test with `--verbose`), then the SAME record must be processed after the
  fault is removed. A fault test that passes in milliseconds proves nothing.
- **Inject faults the runtime role cannot cause, as the disposable owner:** narrow the column grant (42501), hold
  `ACCESS EXCLUSIVE` past the 3 s `statement_timeout`, add a canary-raising RESTRICTIVE policy (puts attacker-chosen
  text into a server error), stop the PostgreSQL container, delete the DLQ topic. Restore each in `finally`, and have
  the harness assert afterwards that the privilege matrix is the approved four columns and no probe policy remains.
- **Drifted postures are executed, not just unit-tested:** each widening (column, table-level, write, other table,
  BYPASSRLS, INHERIT, membership, CREATE, RLS not forced) must refuse the real startup, naming the property.
- **Plant canaries in every sensitive source** (event type, payload, `source_raw`, `credential_ref`, configuration,
  declaration JSON, server error text) and scan every DLQ record, log line and thrown error of the whole run.
- **Prove defence in depth with a control.** The harness `-Probe permissive-policy` defeats RLS; the committed code
  must still pass, and the predicate-dropping mutation must fail under it.
- **A guard must not read an ignored file.** `.env.*` is git-ignored, so a test that reads `.env.example` passes
  locally and throws on a fresh clone; E3's mounted guard checks tracked runtime sources instead.
- **When the development stack is up, isolate the API suite from it — without changing what the tests assert.**
  `OrqentraApi.Tests` runs the Development configuration, and some suites make real calls through it (for example
  `IamTokenContractTests` → `GET /v1/platform/health` probes the stage URLs, ClickHouse and Kafka). Isolate at the
  dependency, preserving each value's KIND:
  - Kafka (`PlatformHealth__KafkaBootstrapServers`) → a disposable, labelled broker on loopback;
  - `CLICKHOUSE_URL`, `Vault__Address`, `Odoo__IngestUrl` and `PlatformHealth__Stages__N__BaseUrl` → the same scheme
    and port on an unresolvable `.invalid` host NAME (RFC 6761), e.g. `http://vault.e3-closeout.invalid:8200`;
  - never set `ORQENTRA_RLS_TEST_*` against a real database: those suites skip.

  **Do NOT substitute an IP literal** (`http://127.0.0.1:1`). `OdooProtectedDestinations` stores IP-literal hosts in
  its address set and names in its host set; `OdooOutboundCompositionTests` asserts each configured host by NAME
  (`Contains(host, [])`). An IP override therefore fails those tests by construction — this caused the E3 report's 2
  "failures", resolved in the E3 verification closeout (control 12 / 12, aggregate 0 failed).
- **Retiring an authority (E4) means inverting its guards, not deleting them.** A contract script that REQUIRED the
  placeholder must now REFUSE it, with fresh non-vacuity cases (restored lookup, permissive check, retired code in
  production or vocabulary, a declarations read). Tests that stubbed the retired checker are rewritten as positive
  proofs of the new architecture (an undeclared type is classified, never refused) and as proofs that the legitimate
  input (the carrier) still drives the real rule engine — not simply removed.
- **Shell-escaping pitfall when editing sources.** Through this environment's shell, `\b` in an inline script became a
  literal backspace byte and an escaped apostrophe lost its backslash — both produced source that type-checked
  differently or not at all. Write edit scripts to files, avoid regex escapes where a character class works, and scan
  edited files for control characters.
- **Operator tooling that holds a secret (E5) is tested in three layers.** Hermetic tool tests with stub `docker`
  executables that RECORD argument lists, stdin hashes and inherited-environment hashes (so "no secret in argv",
  "grant script byte-identical" and "only this child got the password" are asserted, not assumed) and model traps
  faithfully (the psql stub accepts ANY password over loopback, as the postgres image does); a disposable end-to-end
  harness that drives the REAL tools against its own compose project (unmistakable container/image names, unused
  loopback ports, per-run passwords, temporary DPAPI stores, identifiers refused if they could collide with real
  development) including a genuine pre-change image built from a temporary worktree so rollback is real; and
  mutation probes restored byte-identically. Assert the operator's real credential store is unchanged before/after.
- **`docker compose config --images <service>` lists the service's DEPENDENCIES' images too, in no stable order.**
  Resolve a service's image from the resolved model (`config --format json` → `services.<name>.image`), parsed in
  memory and never printed (it carries interpolated `.env` values).
- **Coverage invariants must be proved from behaviour AND source (Runtime Event-Type H1 — Discovery / Declaration Coverage Guard, design).** A per-adapter
  `EmittableEventTypes` set is tested both ways against real `MapRecord` behaviour, plus a source scan that every
  catalog entry an adapter references is in its own set — a behaviour table alone misses a branch it never exercises.
  Execution guards are proved with stub Vault / vendor clients that record ZERO calls on refusal, for every entry path
  (generic, legacy, scheduler, backfill with explicit entities). Never compare against the whole catalog: a probe
  that does so must fail. *(H1a delivered this: `OdooEmittableEventTypesTests` — per-adapter behavioural equality,
  3,000 generated records per adapter, and a per-class source scan; `EventTypeCoverageNotWiredTests` — symbol
  allowlist over the API and tools.)*
- **An earlier admission gate changes what fixtures must truthfully declare (H1b).** Fixtures that never declared the
  event types their plan emits are reconciled to the SMALLEST TRUTHFUL set derived from the production calculation
  (`CoverageTestSupport`), never a broad default. A test whose purpose is a later failure (Vault, cancellation, state,
  run finalization) is made COVERED and keeps its original assertion; if its injection point moved before the run row,
  the injection moves (it is not rewritten into a coverage assertion).
- **Never wait unboundedly for a run to reach a stage.** `TestStageWaits.ReachAsync` (10 s, fails with the run's own
  exception if it ends first). An unbounded `await entered.Task` hung the whole test host when H1b refused the run
  before the source; `TestStageWaitsTests` pins the bound.
- **A concurrency claim needs a fence that survives every failure, not just a lock (H1c).** Before building narrowing,
  the audit asked whether an executor could still emit after the guard committed: an in-process lock, a claim lease, a
  run-row query or a session advisory lock each leaves a path (another instance, an expired lease, a dropped connection).
  The fencing design is proved by deterministic barriers across verification / commit / publish and by the
  already-accepted-event case, not by timing.
- **A probe that leaves the suite green is a finding, not noise.** H1a's first probe pass MISSED case-folded
  declaration membership (case variants collapsed silently); the fix was a new test, then a re-run of every probe.
- **`.gitignore` is case-insensitive on Windows.** The repository's `coverage/` entry ignores a source folder named
  `Coverage/`; check `git status -uall` / `git check-ignore -v` for every new folder before committing.
- **Accounting for a sharded run.** Shards must partition the suite (complementary filters; a `root` shard for
  everything outside the named namespaces). Read vstest's own totals per shard; a shard counts only when its run
  completes (`Test Run Successful` / `Failed`). A host crash is retried — the WHOLE shard — only when Windows Error
  Reporting (Application log, event 1000) shows the documented signature `librdkafka.DLL @ 0x4bfd1, 0xC0000005`
  (or the console shows the AccessViolation in `rd_kafka_metadata` via `KafkaTelemetryWarmup`); any other crash
  stops the run. The console often carries no stack for this native-thread fault, so the WER record is the evidence.
  Assertion failures are never retried.

### Tenant context on a pooled connection (Item 12, S3b)

`connector-binding.integration.spec.ts` drives the production binder and lookup as the direct
`orqentra_ingest` login. What it adds to the rules above:

- **"Zero database use" is measured on a real pool, not a mock.** A refusal that must precede the
  database (organization mismatch, malformed connector id) is asserted with a recording pool AND a
  fresh `pg.Pool` whose `totalCount` stays 0 — no physical connection was ever opened.
- **Reuse is proved on the SAME physical connection.** Leak tests use a pool of one and assert the
  second checkout returns the very `Client` object the binding used, then read
  `current_setting('app.current_organization_id', true)`, `transaction_read_only` and a bare
  `count(*)` there. A leak test on a pool that hands out a different connection proves nothing.
- **Rollback cleanup needs a fault AFTER the context reached the server.** The fault is injected by
  proxying the real client so the connector SELECT fails after `BEGIN` and `set_config` have really
  executed; everything else is production code. The same test requires the connection to be
  RETURNED (same `Client`), which is what makes an omitted ROLLBACK visible — a lookup that
  destroyed every failed connection would hide it.
- **Foreign equals missing, byte for byte.** Prove the foreign row exists (its own organization binds
  it) before asserting the other organization's result is identical to a never-existing id's.
- **Belt and braces need separate probes.** The lookup keeps an explicit `organization_id`
  predicate under RLS. Removing only the predicate, or only RLS (`DISABLE ROW LEVEL SECURITY` on the
  disposable cluster), is invisible to a cross-tenant behavioural test by design; the predicate is
  therefore pinned structurally (`CONNECTOR_BINDING_SQL`), RLS by the catalog and the no-context
  read, and only BOTH removed together must surface a foreign connector.

### Ownership fencing: prove every guard is load-bearing

Compare-and-set versions, claim tokens, leases and single-transaction resets fail silently: remove one and an ordinary suite stays green, because a single well-behaved caller never needs the guard. Such a guard is only proven by a test that **fails when the guard is removed**.

- **Race the real statement.** Under the runtime role, against a disposable database, run the competing callers concurrently (two first writers, two readers of the same version, two reclaimers of the same stale claim, a reset against an advance) and assert **exactly one** winner and a zero-row outcome for every loser.
- **Stale actors, not just concurrent ones.** Prove a caller holding an old version or an old token cannot write after someone else moved on.
- **Seed time, never sleep.** Lease expiry is compared on the database clock; seed `claimed_at` as `NOW() - interval` through the owner connection instead of waiting.
- **Non-vacuity probes.** Temporarily remove each guard — the predicate, the grant, the transaction boundary — rebuild, and confirm at least one test fails. Restore the file byte-identically and verify it by hash before continuing. A probe that no test detects is a missing test.
- **Atomicity needs an injected failure.** A multi-statement write that must be all-or-nothing is proven by failing it between its last statement and its commit and asserting that nothing it wrote survived.
- **Drive the production writer end to end.** Proven primitives do not prove the path that composes them. In O1a every model-state primitive passed under the runtime role while every real `SaveModelRunsAsync` call was refused one statement earlier, on a missing `SELECT` its `ON CONFLICT` needed. Run the composed method itself as the runtime role, through each branch — including the upsert's conflict branch.

Worked example — Item 11, O1a (V039): `OdooStateOwnershipRlsTests` (real PostgreSQL, `orqentra_api`), `OdooStateOwnershipTests` (claim, cancellation and run-finalization behaviour), `V039MigrationFreezeTests` (frozen migration and the operator grant shape). Probes removed the expected-version predicate, the `claim_token` predicate on the marks, the lease, the reset's single transaction, the `DELETE` revocation on `odoo_model_sync_state` and the `SELECT` grant on `odoo_sync_run_models`; each was detected and restored.

### Paged extraction: the fake source must honour the query

A pagination test is only as honest as the source double behind it. A fake that returns "all the rows" whatever the
domain, order or limit makes every paging assertion pass for a scanner that does not page at all.

- **Honour the query.** The source double evaluates the domain (every term, combined as the real source combines them),
  the requested order and the limit, and refuses a term or order it does not understand instead of ignoring it.
- **Model the real precision.** When the source orders by a hidden finer value than it displays (Odoo's microseconds
  behind a second-precision `write_date`), the double must too, so boundary-second handling is actually exercised.
- **Log every request and allow mutation between calls**, so tests can assert the page and cohort transitions and prove
  behaviour when rows change mid-scan.
- **Validate in production as well.** The scanner checks each response against the bounds, order and limit it asked for,
  so a real or fake source that ignores them fails loudly.
- **Probe the paging guards** the same way as ownership guards: remove the page loop, the explicit order, the cutoff, the
  keyset, the terminal-prefix rule, the ceiling status — each must fail a test.

### An outbound destination guard is proven by what never left the process

A destination control is not proven by an exception type. It is proven by a recorder sitting BENEATH the real
guard receiving ZERO requests, because that is the only evidence that the credential in the body or the
`Authorization` header never reached the forbidden host. The same shape covers redirects: the redirect target
must record no request at all.

- **Fake the resolver, not the policy.** DNS is a seam so a test can answer public, private, loopback, mixed,
  IPv4-mapped, empty or failing — deterministically, with no Internet and no machine state.
- **Rebinding needs a resolver that changes its mind.** Answer public first and private afterwards, then assert
  the connection still uses the first, validated address.
- **Documentation ranges stand in for the public Internet** (203.0.113.0/24, 198.51.100.0/24): routable-looking,
  never actually routed.
- **Pin the registration too.** A handler setting is only true if the composition root sets it, so assert the
  composed pipeline — redirects, cookies, proxy, connect callback, guard presence — not a copy of it.
- **Probe every control**: redirects enabled, cookies enabled, proxy enabled, pinning removed, validation
  bypassed, one forbidden DNS answer ignored, private accepted without the operator, loopback demoted, plain
  HTTP allowed, userinfo accepted. Each must fail a named test.

Worked example — Item 11, O2a: `OdooOutboundGuardTests` and `OdooOutboundCompositionTests`.

Worked example — Item 11, O2b: `OdooTransportBoundsTests` and `OdooOperationBudgetTests`. A bound is proven by
behaviour under a MILLISECOND version of the real value, driven through the real transport, and never by reading
a constant back. Three rules this slice adds:

- **A timing test must fail rather than hang.** Every exchange is awaited inside a safety window; if the bound
  regresses, the window ends the test with a message instead of stalling the suite until the runner gives up.
- **Measure the bound where it is applied.** The deadline matrix records, inside the fake handler, how long the
  exchange's own token let it wait — so each call reports the deadline it was given, rather than the total of
  however many round trips a client method happens to make.
- **A budget test asserts the classification, not only the timing.** A caller's cancellation, our own deadline
  and an enclosing budget end the same call in the same place; the tests separate them by outcome — propagated,
  fixed-message failure, or partial-with-what-was-read.

Probes: 44, one per guarantee — the linked deadline, the body under that deadline, the declared-length refusal,
the cap + 1 detector, buffer clearing on three release paths, caller-versus-deadline classification, the unread
success body, the bounded rejection body, the prohibited doctype and its fixed text, the sync budget as a token,
the budget-clamped dispatch, the budgeted status, the probe under budget, the discovery
budget and its per-call clamp, omitted models, the caller-cancel path, both ingest-client registrations, the
literal-name ban, the backfill equivalents, the three dispatch-claim transitions (ambiguous stays owned,
impossible is marked failed, never-sent is never held) and the six that guard the narrowness of the proof
itself (broad `ConnectionError`, a nested socket error accepted as direct, and `ConnectionReset`,
`HostUnreachable`, `SecureConnectionError` or `ProxyTunnelError` restored as proofs) and the four that guard the
acknowledgement rule in sync (`IsSuccessStatusCode` restored, a non-202 marking the claim failed again, and a
generic 4xx or 5xx special case reintroduced) and three more for backfill (`IsSuccess` restored on the
republish, an unacknowledged answer recording one anyway, and the success fixture set back to 200).

A sixth rule: **prove the deadline, do not time the machine.** A timing test asserts WHAT ended the exchange —
the fixed-message exception that only the transport's own catch produces, the bytes the body had already
served, the token that was cancelled — never that it finished within N seconds on this host. Elapsed-time
thresholds measure the scheduler; when the suite is loaded they fail while the code is correct, and they pass
while the code is wrong on a fast machine. The watchdog stays, because a missing deadline means the read never
ends at all, but it is the escape hatch, never the reason a test passes. Serializing tests to make a timing
threshold hold is the same mistake one level up: the assertion, not the scheduler, is what needs fixing.

A seventh rule: **a double must answer what the real service answers.** Several ingest doubles returned 200 while
`orqentra-ingest` returns 202, and the mismatch was invisible until the connector stopped treating any 2xx as an
acknowledgement. A fake whose contract is looser than production hides exactly the defect it is there to catch,
so the doubles were corrected to 202 rather than the rule being widened to them.

A fifth rule: **name a test after what it persists.** "Releases the claim" and "marks it failed" are the same
fenced write here — `status = 'failed'`, `claim_token = NULL`, reclaimable without waiting for a lease — and the
alternative is not a different write but NO write at all. Tests that blur those two teach the wrong model of the
table, so they are named for the row state they assert.

A fourth rule this slice adds: **when a classification rests on what a platform reports, test it against the
platform.** The claim matrix drives the orchestrator with the exact exception shapes .NET constructs, and three
further tests remove the fake handler entirely — a real `SocketsHttpHandler` against a loopback port nothing
listens on, and against a peer that reads the whole request before resetting or closing it. A runtime that
starts reporting those differently fails a test instead of quietly widening what Orqentra calls proof. Each was detected by its named test and restored byte-identically,
verified by SHA-256.

Worked example — Item 11, O1b: `StatefulOdooSource` and `OdooFakeSearch` (tests/Connectors/OdooFakeSource.cs),
`OdooPagedSyncTests`, `OdooPagedBackfillTests`, `OdooPagedExtractionTests` and, against real PostgreSQL,
`OdooPagedSyncRlsTests`.

### Manual smoke databases are operator-reserved

**A database reserved for manual, operator-driven browser testing MUST NOT be a target for a mutation-capable automated integration suite.** Automated integration database != manual smoke database.

Integration suites reset fixture state and overwrite fixture passwords in `beforeEach`. That is correct against a disposable database of their own and destructive to a hand-driven session: an operator mid-way through a manual proof meets an unexplained login failure, and the environment has to be rebuilt.

Enforce it structurally rather than by convention. Ask PostgreSQL `current_database()` and refuse when the name matches the manual-smoke naming convention — see `test/support/manual-smoke-guard.ts`. **Fail hard, never skip:** a skipped suite reports green and tells the operator nothing, while pointing an automated suite at a manual database is a configuration mistake that should stop the run. The failure message carries the database NAME only, never a connection string or credential.

### Interpreting affected rows

Never infer that a conditional write applied from the truthiness or length of a raw driver result. Route every mutating statement whose outcome is checked through a single shared helper that normalises the driver's shapes, and cover that helper with tests for each shape the driver actually produces.

---

## Load Testing (Build Step 27)

Load testing is required before Enterprise Release 1.0.

| Target | Tool | Acceptance Criteria |
|--------|------|-------------------|
| Normalization pipeline | k6 or Gatling | P95 source-to-dashboard latency < 400ms at 1,000 events/sec |
| RCA generation | k6 | P95 < 5 seconds at 50 concurrent RCA triggers |
| API read endpoints | k6 | P95 < 100ms for cached endpoints, < 500ms for uncached |
| WebSocket connections | k6 | 10,000 concurrent connections without message loss |

---

## Test Environment Rules

- CI runs against Docker Compose — no mocks for infrastructure
- Secrets in CI use environment variables — never committed to repo
- Tests are deterministic — no random data without seeded randomness
- Test databases are isolated per test run — no shared state between test suites
- All test data created in tests is cleaned up after the test (or uses transactions that are rolled back)

## Connector error-surface privacy tests

Added by Item 11, O2c, which proved the Odoo connector leaks nothing through its failure paths.

- **Deterministic sentinels, never real values.** Each class of sensitive datum gets one absurd, unique string
  — API key, URL, host, database, username, PII, vendor fault (shaped like a real Python traceback), internal
  ingest destination, credential-reference prefix — injected through a realistic failure path. One substring
  match anywhere in a sink is conclusive. No real credential, URL, tenant or record is ever used.
- **A log assertion that reads only the rendered message is insufficient.** The capture must inspect the
  message template, the rendered text, every structured property VALUE, every scope value AND the exception
  object, including `ToString()` and each inner exception. `LogError(exception, "safe template")` emits all of
  that regardless of how clean the template is, so a test that checks the formatter's output alone would pass
  while the worst leak in the file reached the log store.
- **Prove non-collection structurally where it can be proven.** A response body that must never be read is
  best asserted with a body that THROWS when read, so any decode fails the test loudly instead of leaking
  quietly. A type that must not carry free-form text is best asserted by reflection over its constructors,
  properties and factories, so the guarantee survives a future edit rather than a future reviewer.
- **Assert the meaning survived, not only that the words went.** A model probe must still distinguish "no such
  model" from "no permission"; a test connection must still distinguish eight actionable outcomes. Collapsing
  every failure into one sentence passes a privacy test and fails the operator.
- **Scan the catalog and the templates as text.** Every fixed sentence, gathered by reflection so a new
  constant is covered the moment it exists, is checked for URLs, vendor markers and internal service names;
  every log template in the connector is checked for a forbidden property name. Blunt, and that is the point.
- **Never widen production to make an assertion convenient.** If the thing under test is internal, reach it by
  reflection or drive the public operation that uses it — do not make it public, do not add an
  `InternalsVisibleTo`, do not add a test hook, a wrapper or a conditional-compilation exposure. Reflection over
  the real constant is also the more honest assertion: a copy pasted into the test would keep passing while
  production drifted. Pair it with a permanent test that fails if the accessibility is widened later.
- **Non-vacuity probes.** Each guarantee has a mutation that reintroduces the defect the way a real regression
  would, must be DETECTED by a NAMED test, and is restored byte-identically with a SHA-256 comparison. A
  harness must report "no test matches the given testcase filter" as a BROKEN PROBE — a filter that matches
  nothing exits 0 and would otherwise read as a detection. That protection is scratch tooling and is not
  committed.

### Proving a shared dispatch boundary

Added by Item 11, O3a, which hardened the generic connector → ingest dispatcher so a claim-owning connector
could converge onto it later.

- **Prove a shared rule with a GENERIC test, not the first connector's.** A rule asserted only through the
  connector that happened to need it is a rule the second connector can violate. O3a's certainty, cancellation,
  timer, privacy and serialization rules are all asserted against the generic dispatcher, so they hold for the
  fifth connector as well as the first.
- **A behavioural test proves the code; a COMPOSITION test proves the application.** A hardened handler that
  production never registers protects nothing, and the failure is silent — an unregistered or mis-registered
  named client simply yields `HttpClient`'s permissive defaults with no error anywhere. Every transport posture
  (no client timeout, redirects/cookies/proxy/decompression off, no delegating handler) is therefore asserted
  against the real container built from the real registration, not against a hand-built pipeline.
- **Make cancellation ordering deterministic, never timed.** "Cancelled after the send began" is proven by
  having the fake handler cancel the caller's token from INSIDE its send, not by racing a short delay against a
  dispatch. A wall-clock assertion about ordering is a flake waiting for a loaded CI machine; an injectable
  deadline plus a semantic trigger is neither slow nor brittle.
- **Pin identity-bearing bytes as BYTES.** Where a serialized value participates in a downstream identity —
  `event_time` feeds orqentra-ingest's idempotency preimage verbatim — the test compares the exact string in
  the request JSON, not a parsed timestamp. Parsed equality would pass while the identity changed underneath
  every event. The same test states the risk directly: one instant, three spellings, three identities.
- **A scope fence deserves a test, not only prose.** A slice that deliberately does NOT converge a consumer
  should assert that the consumer is still on its old path. Otherwise "we did not touch Odoo" is a claim in a
  commit message rather than a property of the build.
- **An inert mutation is a BROKEN PROBE, exactly like a zero-match filter.** A probe harness must verify by
  SHA-256 that the mutation actually changed the file before it runs anything: a pattern that silently fails to
  match leaves production intact, the named test passes, and the probe would otherwise be recorded as
  UNDETECTED — or, worse, a passing suite would be read as a detection. A probe whose mutation does not COMPILE
  is also not a detection: it proves the text is load-bearing, not that a named test enforces the rule, and it
  must be rewritten into a compiling mutation before the guarantee counts as proven. This harness, like O2c's,
  is scratch tooling and is not committed.

- **A test whose verdict depends on the host is not a guard.** The O3a pre-commit review found an
  `event_time` validator that enforced UTC only through the PARSED OFFSET, which a timezone-less string
  inherits from the machine. The first regression test asserted merely "it throws" — and passed on a UTC+03
  developer machine with the fix deleted, because a different rule caught it by accident. It would have
  passed on a UTC runner too, with the hole wide open. Where two rules can produce the same outcome for
  different reasons, assert WHICH rule fired; otherwise the probe that is supposed to prove the guard proves
  only that some guard exists. Environment-sensitive invariants (time zone, locale, culture, path
  separators) deserve this treatment by default.

### Converging an existing consumer onto a shared boundary

Added by Item 11, O3b, which moved Odoo Backfill onto the generic raw-event dispatcher.

- **Characterize against the PRE-CUTOVER ALGORITHM, not against a hand-written literal.** Where a
  connector already emits events, the question is never "is this document correct" but "is it the SAME
  document". O3b's parity tests re-run the real production adapter and serialize its envelope exactly as
  the executor did before cutover, then compare ordinally to what actually reached ingest. That expresses
  the old algorithm once, in a test, instead of keeping a second production serializer alive to diff
  against — and it fails on a reordered property, a dropped null or a reformatted number, all of which a
  semantic "are these objects equal" assertion waves through.
- **Where bytes are identity, assert BYTES.** `JSON.stringify(payload)` of the parsed object feeds
  ingest's idempotency key, so property order and explicit nulls are load-bearing. Compare `GetRawText()`,
  and assert the null-valued property NAMES separately so a failure says which one vanished.
- **Harden the consumer against the public TYPE, not just against the factories.** Production factories
  never produce `Accepted + DefinitelyNotSent`, but the public record struct permits it and
  `default(...)` produces `Accepted` outright. A converged consumer that writes terminal state therefore
  needs a scripted dispatcher that CAN return those pairs, because the factories alone cannot prove the
  consumer would refuse them.
- **Let the absence of a dependency be the test.** Some invariants cannot be mutated into existence
  without first re-adding a dependency: a Backfill executor holding no HTTP client cannot read a response
  body, and one holding no health writer cannot move source health. Pin the exact constructor dependency
  set and the reachable source text instead, and record that those probes are unconstructible BY
  CONSTRUCTION rather than reporting them as untested.
- **Drive an existing suite's own semantics rather than inventing a test hook.** Proving "acknowledged,
  then ownership lost" needed a claim to change hands mid-operation. Adding a `RefuseMarks` flag to the
  in-memory repository would have tested the flag; expiring the lease and letting a competing writer
  reclaim the row tests the fence the production code actually relies on.

### Converging a CLAIM-OWNING consumer

Added by Item 11, O3c, which moved Odoo Sync onto the generic dispatcher. Sync is claim-first, so a
dispatch verdict decides among three fates for a row the consumer already owns — close it, release it,
or retain it — and two of those are unsafe in opposite directions.

- **Where two constants coincide, pin the SYMBOL, not the value.** `OdooClaimLease.AssumedIngestTimeout`
  had to stop referencing Odoo's ingest deadline and start referencing the generic dispatcher's. Both are
  15 seconds, so `Should().Be(ConnectorRawEventDispatcher.DispatchDeadline)` passes whichever one the
  property is written against — and the probe that repointed it back was **NOT DETECTED** until a test
  asserted the reference in SOURCE. A numeric assertion over two coinciding constants proves nothing
  about which one the code depends on. This is the same shape as O3a's timezone lesson: when two
  different causes produce the same observation, assert WHICH one fired.
- **Assert the whole matrix, including pairs production cannot build.** A claim-owning consumer's release
  predicate must be driven with every combination the public type permits, not only the ones the
  factories produce. `Accepted + DefinitelyNotSent` is the sharpest: a release predicate reading certainty
  alone treats it as proof of non-delivery, and a success predicate reading outcome alone treats it as a
  delivery. Both must be proven to do neither, and `default(...)` must be constructed literally rather
  than hand-assembled, with an anti-vacuity assertion that its outcome IS the enum's zero value.
- **Where a guarantee cannot be mutated into existence, probe the DEPENDENCY that makes it impossible.**
  An orchestrator holding no `IHttpClientFactory` cannot read a response body, and one holding no health
  writer cannot contaminate source health; neither defect can be written without first re-admitting the
  dependency. Rather than record those probes as unconstructible, re-admit the dependency as an OPTIONAL
  TRAILING parameter — which compiles against every existing construction site — and confirm the
  constructor-inventory test fails. That turns "the absence is the control" into a tested claim.
- **Scope a structural scan to the files the slice actually converged, and prove the scope is real.**
  At O3c, asserting repository-wide that Odoo contained no `SendIngestAsync` would have been false: an
  O4-owned dead legacy method still held it. The scan therefore names the two modern files, and a COMPANION
  test proves the scope is narrow rather than vacuous — at O3c by asserting the legacy file still contained
  the forbidden vocabulary, and, since **O4 retired that path**, by anchoring on the source-side Odoo
  transport that legitimately survives (see "Retiring dead code…" below). Without some such anchor the scoped
  scan would pass merely because the words had vanished everywhere, which is the vacuity it exists to avoid.
- **Invert a scope-fence test; do not delete it.** `TheSyncDispatch_ResolvesOdoosOwnIngestClient` proved
  the pre-cutover posture. Deleting it would have left "Sync no longer uses `odoo-ingest`" as a sentence
  in a commit message; reversing it makes the new posture a property of the build. The same test also
  had to START SEEDING A RECORD, because the converged orchestrator resolves its ingest client lazily
  inside the dispatch instead of eagerly at the top of the run — a strictly better posture that the old
  assertion would have silently mis-measured.
- **Composition claims belong against the REAL graph.** The web-application fixture deliberately removes
  `OdooModelSyncOrchestrator` and substitutes in-memory doubles, so resolving it there proves nothing
  about production. The "every reachable dispatch path takes the generic boundary" assertion is made
  against `AddOrqentraApiServices` itself, and pairs resolution with a constructor-dependency assertion:
  an executor holding the dispatcher and no HTTP client cannot dispatch anywhere else.
- **A false-positive forbidden-substring is a broken assertion, not a leak.** The privacy scan initially
  forbade the certainty name `Acknowledged`, which is a substring of the APPROVED fixed kind
  `IngestNotAcknowledged` that the log line must keep carrying. Forbid only unambiguous tokens, assert
  the approved classification POSITIVELY, and read its name by reflection from the production assembly
  rather than pasting a literal that would keep passing while production renamed it.
- **Ban the CAPABILITY, not the vocabulary — and not the consequence.** O3c's first structural scan listed
  the ingest vocabulary (`SendIngestAsync`, `IHttpClientFactory`, `/v1/events`, …). A probe that
  constructed its OWN `HttpClient` on a reachable branch, read the response with
  `Content.ReadAsStringAsync` and then DISCARDED the result survived all 993 tests: it logged nothing, so
  no privacy rule fired; it changed no state, so no behavioural assertion fired; and it named none of the
  listed identifiers. Its sibling that LOGGED the body was caught only *because* of the logging — which
  proved the body-read prohibition was never being enforced, only its most visible symptom. **A guard
  that fires solely on the observable consequence is not a guard on the behaviour.** The rule became the
  capability to obtain and to read an HTTP response, whatever is done with the body, and all three
  variants are now detected.
- **A forbidden-token scan needs word boundaries and a positive control.** `.Content` as a substring also
  matches `SkipReason.Contention`, which is legitimate domain vocabulary in the very file being scanned —
  so the match is token-aware, and a companion test pins BOTH halves (a real `response.Content` is caught,
  `.Contention` is not), otherwise a future false positive would be "fixed" by weakening the rule. Each
  scanned file also asserts a symbol it MUST contain: without that, a scan of an empty, renamed or wrong
  file reports every forbidden name absent and passes while proving nothing. And scope the ban to the
  files the slice actually converged, with a companion test proving the scope is real — at O3c that was a
  still-legacy file that DID contain the vocabulary; after O4 retired that file's island, the anchor is the
  source-side transport that survives. A repository-wide ban would be both false and unprovable.

### Retiring dead code without retiring the guarantees it happened to carry

Added by Item 11, O4, which deleted Odoo's dead private ingest machinery.

- **A test that reflects into a private helper is anchored to an IMPLEMENTATION, not to the invariant.**
  `TenantIsolationTests` proved the `odoo_synced_records` key is organization-scoped by reflecting into
  `OdooConnectorService.ComputeIdempotencyKey`. That copy belonged to a dead island; deleting it would have
  silently removed a tenant-isolation guard while every other test stayed green. The invariant lived on in
  the two reachable producers, so the guard moved to **both**, checked INDEPENDENTLY — comparing the two
  against each other would only prove they agree, including agreeing on being wrong. **Before deleting a
  private helper, search for REFLECTIVE references: no symbol search finds a method reached by string.**
- **Enumerate test-side CONSTRUCTIONS of a type, not just references to the member you are removing.**
  Removing `OdooHttpDeadlines.Ingest` broke a rig that constructed the whole record — a file the scope audit
  had never listed, because the audit searched production ownership and known pins. A record's constructor
  is a reference too.
- **A vestigial carrier is test-only baggage, and it should not survive the thing it carried.** That rig had
  been borrowing an Odoo deadline record to hold the GENERIC dispatcher's deadline. The fix was a plain
  `TimeSpan`, not keeping a production member alive so a fixture could keep borrowing it.
- **An absence proof needs an instrument that can express absence.** The existing `BuildPipeline` helper
  asserts the named client IS registered, so it could not be used to prove one is gone; the registration
  options had to be queried directly. A helper with a built-in guard is the wrong tool for the inverse
  claim, and reusing it produces a confusing failure rather than a proof.
- **When a scoped scan's anti-vacuity anchor is what you are deleting, move the anchor.** O3c proved its
  modern-Sync HTTP prohibition was narrow by asserting the legacy file still CONTAINED the forbidden
  vocabulary. O4 deleted that file's island, so the anchor moved to the capability that legitimately
  survives — Odoo's source-side transport — and a probe that breaks that positive control is detected.

### Changing behaviour that other tests have deliberately pinned

Added by Item 11, O5, which normalised three Odoo RLS policies.

- **Read the guarantee out of the catalog when behaviour cannot show it.** `FORCE ROW LEVEL SECURITY`
  binds only the TABLE OWNER. With a runtime role that is neither owner nor SUPERUSER nor BYPASSRLS, a
  probe that removed FORCE failed the catalog assertion and **no** cross-tenant test at all. **A guarantee
  whose violation is invisible to every test you have is not covered, however many tests you have.**
- **Match a policy expression semantically, not textually.** `pg_get_expr` normalises casts, quoting and
  whitespace, so asserting the literal string is fragile rather than strict. Assert that the expression
  names the canonical setting key and uses `NULLIF`, and that `with_check` is non-null and equals `qual`.
- **When a slice intentionally changes behaviour, find every test that pinned the OLD behaviour BEFORE
  implementing — and search by category of breakage, not by category of change.** O5's audit swept the RLS
  suite for tests pinning the pre-migration behaviour and found one. It missed a second in a fenced file,
  and a third that broke for an entirely different reason: `V039MigrationFreezeTests` asserted V039 was the
  newest migration file, so merely CREATING V040 broke it. Two tests pinned *behaviour*; one pinned the
  *directory listing*. Sweep for "what could a new file break?" as well as "what could new behaviour
  break?".
- **A filtered gate cannot see a test outside its filter.** All three filtered gates were green while the
  full suite was red: the failing test's fully-qualified name contained none of `Odoo`, `BusinessCentral`
  or `Tenancy`. **The full-suite run is not a formality after the focused gates — it is the only thing that
  covers what the filters exclude.**
- **Re-aim a stale guard; do not delete it and do not weaken it to existence.** `V039_IsTheNewestMigration`
  became false when its approved successor arrived. It was renamed to
  `V039_IsFollowedOnlyByTheFrozenV040Migration` and now pins the successor sequence EXACTLY — one file,
  that file, nothing beyond it. Relaxing it to "V040 exists" would have permitted precisely the number
  reservation the original guard forbade. Its non-vacuity was proven by adding a throwaway `V041` file and
  watching it fail.
- **A sequence check is not a freeze; the hash is.** Once V040 was applied to real development and a
  database had recorded its checksum, the same guard gained a SHA-256 pin — because the sequence assertion
  alone would still pass if someone edited V040's text in place. Both halves were proven non-vacuous
  separately: a throwaway `V041` file fails the sequence half, and a **one-byte comment change** to V040
  fails the hash half. The mutation was made from a copy of the original bytes, restored exactly, and
  Flyway was never run against the mutated file.
- **A test that deliberately uses ONE input cannot prove that input varies.**
  `TheSameOrganizationsOtherConnector_IsIsolated` passes a SINGLE idempotency key to both connectors on
  purpose, to isolate the predicate — so it would stay green if `connectorId` were dropped from the
  preimage entirely. The variance guard had to go where the key is COMPUTED, not where it is used.
- **Assert the shipped-state distinction in prose as well as in tests.** A migration that exists in source,
  has been rehearsed on a disposable database, and has NOT been applied to real development is three
  different states. Documentation that collapses them into "done" is how a migration gets called frozen
  before it is.

### Pinning a vocabulary that production declares only once

Some identifier sets — event types, status codes, stream names — exist in production in exactly ONE place,
with no second declaration to check them against. They are still contracts: downstream systems store and
query them, so renaming one silently re-identifies data already written under the old spelling.

- **A test-owned approved list is the right guard, and a second production declaration is not.** When there
  is one canonical production source, copying the list into production a second time creates precisely the
  drift it was meant to prevent — now two places can disagree. Owning the expected list in TEST code guards
  the identifiers, costs production nothing, and keeps a single runtime truth source.
- **Exercise real production behaviour. Do not parse source text.** Regexing literals out of a file proves
  what is written, not what runs, and it breaks on ordinary refactoring while missing a value that is
  computed. Resolve the real implementations through their real registry, call the real mapping entry point,
  and collect what actually comes out.
- **Compare ordered and ordinally.** Sorting both sides with an ordinal comparer and asserting an exact
  element-by-element sequence fails on addition, removal, rename AND case change. A case-insensitive or
  set-flavoured comparison quietly accepts an identifier the emitted data never uses.
- **Prove the test still covers everything it claims to.** A vocabulary test that stops exercising one
  implementation keeps passing with a SMALLER observed set. Assert the production registry's size and assert
  that the case table's keys equal the registry's keys IN BOTH DIRECTIONS, so an added implementation fails
  the count and a dropped one fails the key comparison.
- **Set equality alone cannot detect a branch swap between two already-approved identifiers.** If a
  conditional implementation routes branch A to branch B's identifier and vice versa, the emitted SET is
  unchanged and the vocabulary assertion passes while every record of both kinds is mislabelled. Conditional
  routing therefore needs its own per-branch behavioural assertions, one case per branch, covering every
  branch rather than a representative subset. Prove that second test is load-bearing with a transposition
  probe: the set assertion must PASS and only the branch assertion fail.

### Guarded operator repairs and data-only migrations (event-type declaration repair)

- **Prove a one-row operator write against real PostgreSQL as the real restricted role.**
  `EventTypeDeclarationRepairRlsTests` runs `tools/OrqentraEventTypeDeclarationRepair` as `orqentra_api`
  on `orqentra_rls_test`: a dry run writes nothing; a repair changes exactly one column of exactly one row
  (every other column compared before/after); another tenant's connector is indistinguishable from an
  absent one; the owner identity and a SET ROLE from it are refused.
- **Prove an expected-state fence by moving the state after the dry run**, not by feeding a wrong value
  alone: a discovery snapshot inserted after the dry run must refuse the repair.
- **Prove audit atomicity with both failure shapes.** A temporary `BEFORE INSERT` trigger on `audit_log`
  that RAISES, and one that RETURNS NULL (zero rows, no exception), must each leave the declaration
  unchanged. The second is the only thing that exercises the row-count check.
- **A data-only migration is tested by running its own file.** `V041MigrationTests` executes the V041
  text inside a transaction that is always rolled back, for every owned and non-owned state (untouched,
  configured, re-homed, re-sourced, already repaired, absent, look-alike rows), plus the fresh V001 -> head
  chain proof in `scripts/test-connector-config-migration.ps1`. Its SQL literal is pinned against the
  production catalog, and its bytes by SHA-256.
- **Adding a migration re-aims every head pin deliberately.** V041 re-aimed the V039 successor-sequence
  guard to `[V040, V041]` (V040's frozen hash kept), and the disposable-cluster head pins of the ingest
  RLS, binding and activation harnesses to `041`, with the binding harness's "nothing beyond the head"
  check moved to V042.
- **A write predicate that cannot fail under the row lock is an equivalent mutation.** Removing the
  declaration compare-and-set predicate from the repair's UPDATE survives every test, because the row is
  read `FOR UPDATE`; the operator-facing fence (the expected declaration hash) is the tested control, and
  the predicate stays as defense in depth, as in `LegacySnapshotCleaner`.

### Add Connector workflow — permanent test matrix + non-vacuity plan (design 2026-10-04; to be implemented with AC-0 / AF-1 … AF-5)

**AC-0 (backend):** the catalog lists exactly the registered adapters; every entry's `registration_defaults` +
`initial_event_type_definitions` registers successfully through the real `POST /v1/connectors`; no secret, tenant data or
configuration appears; unregistered adapters never appear; Odoo's truthful auth / transport sets reject other values.

**Frontend (Vitest + Testing Library, mocked API):**
- *Control:* admin sees an enabled Add Connector; manager / executive / analyst / employee see none; only catalog adapters
  are offered; an empty catalog offers nothing.
- *Registration:* the exact Odoo and BC POST bodies (no `credential_ref`, no `organization_id`, catalog values only);
  server 400 / 422 rendered inline; Create disabled in flight (one request on double click); an ambiguous failure reloads
  the list before another Create.
- *Secrets:* a typed secret is absent from `localStorage`, `sessionStorage`, `location`, console output and error text;
  sent only in the configuration PUT; dropped on close; a 503 does not echo it.
- *Lifecycle:* register → configure → test success; test failure keeps the connector and offers retry; cancel before
  Create persists nothing; cancel after Create shows the persisted connector (no rollback claim); a configuration failure
  after Create keeps the connector id for retry.
- *Discovery / declarations:* `missing_event_types` offers only those catalog types; nothing is declared without an
  explicit action; a 409 coverage / conflict is rendered and reloads.
- *Multi-instance:* two Odoo (and two BC) connectors keep distinct ids, keys, dialogs and in-flight state.
- *Capabilities:* actions follow `GET …/capabilities`; BC shows no Backfill and no Polling; Odoo Polling only with the
  `polling` capability; transport is never read as a capability.
- *Tenancy / permissions:* no organization input exists; 403 handled; Test / Discovery require `canOperate`.
- *Accessibility:* focus trapped and returned, labels and `aria-describedby` errors, Esc cancels, keyboard-only flow.

**Mutation probes (each must fail a named test):** Add Connector left permanently disabled; `canManage` check removed;
an unregistered adapter offered; `source_system` used as an import path; `source_system` used as the React / state key;
a secret written to `localStorage`; a secret put in the URL; a secret logged; BC Backfill shown; BC Polling shown; a
free-text event type accepted; a server validation error ignored; a double click sending two POSTs; an organization
field becoming user-controlled; a partial creation shown as rolled back.

### AC-0 — what was proven and how (2026-10-04)

- **Compatibility snapshot first:** `ConnectorRegistrationCompatibilityTests` (16) captured `POST /v1/connectors` outcomes on
  the unchanged code and passes identically afterwards — the rule for any future catalog / descriptor change: a registration
  outcome changes only under its own authorization.
- **Round trip:** every catalog entry, turned into a request from catalog values only, registers through the real POST.
- **No side effects:** tripwire `ISecretStore`, `IOdooApiClientFactory` and `IHttpClientFactory` plus the repository count
  prove the GET touches nothing.
- **Production composition:** the catalog resolved from the real `AddOrqentraApiServices` graph equals the registered identities.
- **Mutation probes (19, all caught, all restored):** test / unregistered adapter added; credential_ref / configuration /
  secret / organization field added; order reversed; Odoo auth or transport list widened; BC Backfill or Polling advertised;
  a required BC type dropped; the Odoo initial declaration trimmed; an event-type literal in the controller; the Odoo
  descriptor auth set populated (POST tightened — caught by the snapshot); normalization; `Type.GetType` on a source system;
  GET registering a connector; GET calling Vault.

### AF-1 — what was proven and how (2026-10-04)

- The dialog is tested against a deliberately non-production catalog (other names, other order) so a hard-coded adapter list
  or a re-sort fails; an unknown type must render; the AC-0 wire shape is pinned from the backend side by
  `ConnectorTypeFrontendContractTests`.
- Scope is guarded both behaviorally (no textbox / password / checkbox / combobox, no storage writes, no forward action) and
  structurally (the AF-1 source contains no registration, configuration, dynamic import, storage or adapter literal).
- Mutation probes (16, all caught, all restored): button left disabled; `canManage` gate removed; manage roles widened to
  manager; hard-coded catalog; client skipping the GET; an entry dropped; unknown type throwing; dynamic import of
  `source_system`; two dialogs; failure showing fake choices; a POST; a configuration PUT; a password input; localStorage;
  an organization-style selector; the table row key switched to `source_system`.
- **Fluent dialogs in jsdom (finding, 2026-10-04):** Fluent's focus manager (Tabster) moves focus into a modal
  asynchronously and keeps the surface `aria-hidden` until it does; under a loaded full-suite run that can take seconds or
  not happen at all in jsdom. AF-1's dialog tests therefore locate the dialog by DOM role (`{ hidden: true }`), assert its
  accessible structure directly (`aria-modal`, title via `aria-labelledby`, description via `aria-describedby`, the Tabster
  modalizer `isTrapped`), make every "dialog is gone" check DOM-level, assert focus RETURN (reliable), and use
  condition-based waits only (`asyncUtilTimeout` 5 s, test timeout 20 s for that file; no fixed delays). Real-browser focus
  ENTRY is part of the AF-5 browser / accessibility closeout. Verified stable: 8 consecutive full frontend runs, 635 / 635.
- **Known pre-existing issue:** `src/__tests__/components/GlobalSearch.test.tsx` never completes (reproduced at clean HEAD
  with AF-1 stashed); the full web-dashboard run is therefore reported per file until it is fixed separately.

### AF-2 — what was proven and how (2026-10-04)

- Request bodies are asserted EXACTLY against production-shaped Odoo / Business Central entries AND a foreign entry whose
  every value differs (auth, transports, interval, policies, version, event names), so any frontend constant fails; event
  definitions are asserted to be the catalog's own objects (`toBe`). The backend pins the TS request type against
  `RegisterConnectorRequest`.
- One activation = one POST is tested with double click and Enter + click while pending; the UNKNOWN outcome with a settle
  wait and a POST count of one; partial creation via save failure, cancel and remount; multi-instance via two same-source
  creations, asserting every configuration read / write targets the returned id.
- jsdom note: the focus manager (Tabster) never activates a modal in this jsdom setup (user-event's patched `focus()`
  defeats its programmatic-focus detection), and ~100 ms after any focus inside the editor it pulls focus to the page's first
  focusable element. Configuration text is therefore entered with change events in the AF-2 tests; real-browser focus is the
  AF-5 closeout. AF-1 radio queries now all use `{ hidden: true }` (a load-dependent aria-hidden flake was seen once in a full
  run; its zero-count checks are also stronger this way).
- Mutation probes (31, all caught, all restored): organization_id / credential_ref in the body; hard-coded defaults /
  interval / Odoo event names; initial type removable; required type unlocked; free-text event accepted; every declarable type
  pre-selected; first auth auto-selected; double submit; retry after UNKNOWN (dialog) and after network failure (client); 5xx
  reported as refused; UNKNOWN claiming "not created"; no refresh after 201; source_system as created identity; first id
  reused for a second connector; secret in localStorage; secret logged; secret retained after a controlled close; automatic
  DELETE; rollback copy; Test Connection / Discovery / Sync / Backfill calls; organization / credential inputs; wizard state in
  sessionStorage; editor opened while the Add dialog is still open.
- **Still pre-existing:** `GlobalSearch.test.tsx` hangs (re-confirmed with a 150 s timeout); the full web-dashboard run is
  reported excluding it — 44 files / 695 tests, 3 consecutive green runs.

### AF-3 — what was proven and how (2026-10-04)

- The server's `configuration_verified` is the only verification authority: a `succeeded` test whose re-read state is not
  verified must not unlock Discovery; a configuration edit after verification must bring back an unverified VERIFY.
- Additivity is asserted with object identity (`toBe`): every current declaration object is sent back first, in order, and the
  added ones are the catalog's own objects; unknown identifiers (including case / whitespace variants) fail closed.
- One-request rules are asserted with double click / Enter while pending, and unknown outcomes with a settle wait and a
  request count of one; every test file asserts in `afterEach` that Sync and Backfill were never called.
- Mutation probes (24 / 24, all restored): auto Test after configuration (dialog and save handler); double Test; Test with a
  configuration body; failed Test treated as verified; Discovery before verification; Discovery auto-run; double Discovery;
  auto-declare; dropped declaration; all declarable types added; fabricated unknown type; unknown type silently ignored;
  re-built definition object; stale wizard declaration instead of a server read; source_system as target; wrong same-source
  target; declaration PUT retry; Discovery re-run after repair; Sync / Backfill calls; scheduled-polling control; fence field in
  the PUT; stale verified state kept across a configuration edit.
- **Still pre-existing:** `GlobalSearch.test.tsx` hangs and is excluded from the aggregate (reported unexecuted).

### AF-4 — what was proven and how (2026-10-05)

- Every generic-row expectation is derived from a MOCKED per-connector capabilities response keyed by connector_id; the
  Business Central cases use the real `source_system` and registration flags that would suggest backfill / polling, to
  prove that nothing but the capability answer decides. Matrix: each single capability, combinations, empty, unknown
  future identifier, backfill / polling / webhook / grpc_streaming with `transport_mode: polling` (no control, no text).
- Fail-closed: loading, 500 (explicit Retry, no automatic retry), network, 403, 404 (list reload), 409, malformed payload
  (client test) and an answer carrying another connector's id all render no operation; Configure stays for admin.
- Roles: admin / executive / manager get the capability-backed controls; analyst / employee / null / case or unknown
  variants render nothing and make NO capabilities request. Page-level BC role matrix pins Configure as admin-only.
- Operations: exact call arguments `[[connector_id]]` (no body), double click / Enter while pending = one request,
  failures (HTTP 400/401/403/409/500, network, `failed` status) are shown once and never retried, Discovery never calls
  the declaration client, Sync never calls Backfill, focus stays on the activated button.
- Multi-instance: two same-source BC rows — independent capability answers, busy state, results and targets, on the
  component and on the page; Odoo beside BC keeps its row and never calls the capabilities route.
- Permanent source guards: no source-system names / `source_system` / `transport_mode` / registration flags / `switch` in
  the generic row; no Backfill / Polling / scheduler; no dynamic import / eval / lazy on the action path; no declaration,
  configuration, credential, fence or organization access; one call site per operation; rows keyed by connector_id; AF-3
  dialogs do not use the generic row, capabilities or Sync. Backend `ConnectorCapabilitiesFrontendContractTests` pins the
  TS type to `ConnectorCapabilitiesResponse`, the identifiers to the enum vocabulary, the route, and BC's effective set
  (no Backfill / Polling for either polling verdict).
- Mutation probes (17 / 17, restored byte-identically): generic fallback removed; BC hard-coded branch; capability fetch
  replaced by source_system inference; failure shows all actions; transport polling creates a Polling control; BC
  Backfill rendered; BC Polling rendered; Odoo routed to the generic row; connector_id replaced by source_system; shared
  busy state across rows; fence removed (double Test / Discovery / Sync); Test with configuration body; Discovery with
  secret body; Sync auto-retry; Discovery auto-declares; Backfill invoked from Sync; AF-3 dialog gains Sync.
- **Still pre-existing:** `GlobalSearch.test.tsx` hangs and is excluded from the aggregate (reported unexecuted).

### AF-5-H1 — real-browser harness (2026-10-05)

- **Runner:** Playwright `@playwright/test` 1.63.0 (web-dashboard devDependency only), Chromium build 1243 provisioned
  machine-locally (`npx playwright install chromium`), never committed. Run with `pnpm --filter @orqentra/web-dashboard
  test:browser`. Vitest remains the unit / component runner; Playwright files use `*.pw.ts` under `browser/` so Vitest never
  collects them (aggregate still 49 files).
- **Isolation rules (permanent):** own Vite server on `127.0.0.1:5199` (never 5174); API / IAM base URLs set to the
  unresolvable `api.orqentra.test` / `iam.orqentra.test`; every request routed by `browser/harness.ts` — frontend origin
  continued, mock origins fulfilled only by registered mocks, everything else aborted, recorded, and failed in fixture
  teardown (WebSockets other than Vite HMR on the frontend host also fail). A browser test may never be pointed at real
  development, Vault, a source system or Kafka.
- **Session:** `api.signInAs(role)` answers IAM `POST /v1/auth/refresh` with an unsigned synthetic JWT (`sub` / `org` /
  `role`) and mocks `GET /v1/organizations/me`. No password, token or production test-mode switch exists or may be added.
- **Secret hygiene:** traces OFF (they record request bodies); screenshots only on failure into git-ignored
  `browser/.artifacts/`; recorded calls (method, path, query, body text, headers) live in memory only. Secrets in browser
  tests must be synthetic sentinels.
- **Smoke (not AF-5):** 5 tests x desktop 1440x900 / tablet 1024x768 = 10 / 10 — Add Connector opens exactly one dialog
  in Chromium with the mocked catalog (one GET), focus enters the modal and returns to Add Connector on Close and Esc,
  Tab / Enter / Space select a type and enable Next, request bodies / storage / console are inspectable, an external
  request is blocked and recorded, observed origins are only the frontend and the two mock origins.
- **Harness mutation probes (6 / 6 caught, restored byte-identically):** catalog route not mocked; mocked catalog option
  absent; unexpected request continued instead of aborted; Add Connector trigger not opening the dialog; focus kept out of
  the modal; focus not returned to Add Connector.
- **Still pre-existing:** `GlobalSearch.test.tsx` hangs and is excluded from the Vitest aggregate (reported unexecuted).

### AF-5 — real-browser closeout (2026-10-05)

- **Suites:** `browser/add-connector-workflow.pw.ts` (AF-1 entry, keyboard-only representative flow, failed Test, partial
  recovery, catalog failure) and `browser/connector-rows.pw.ts` (Business Central generic row + operations, 403, Odoo row,
  same-source isolation, capability failure), plus the H1 smoke — 16 tests x 2 viewports = 32 / 32, three consecutive green
  runs. Backend: `browser/connectorWorld.ts`, a stateful synthetic emulation of the pinned contracts only.
- **Continuous modal evidence:** `browser/modalProbe.ts` injects (test-side) a requestAnimationFrame sampler: max dialogs
  ever present (must be <= 1, closing ones included) and any focus outside the non-exiting modal or on BODY for > 250 ms
  (must be none), asserted after every test. A dialog playing Fluent's exit motion (own animation fading opacity to 0) is
  not the active modal. Focus targets are asserted SETTLED (held for 600 ms), which defeats delayed-drift defects.
- **Dev-server note:** Vite dev runs React StrictMode, which mounts effects twice; browser assertions on capability reads
  therefore accept 1–2 reads per load, all for the same id and stable afterwards. Exact one-read behaviour is pinned in
  Vitest.
- **Privacy:** a per-test `af5-synthetic-sentinel-<uuid>` secret is asserted to appear only in the one configuration PUT;
  every other recorded request (body, query, headers), the URL, localStorage / sessionStorage, console, page errors and
  the serialized DOM plus live input values after save are scanned. Traces stay off.
- **Findings fixed (frontend only):** Verify pending `disabled` → `disabledFocusable` + Finish focus handoff; connector
  table minimum width + scroll region; generic-row MessageBars multiline. The Vitest pending assertion now checks
  `aria-disabled` (focus itself is proven in Chromium; a jsdom `toHaveFocus` there was load-flaky and was not kept).
- **Browser mutation probes (20 / 20 caught, restored byte-identically and SHA-verified):** focus not entering the Add
  dialog; focus drifting 300 ms after Close; Add / configuration overlap; configuration / Verify overlap; Verify auto-Test;
  Discovery auto-run; auto-declare; secret in localStorage; secret in the Test request; BC Backfill; BC Polling; Odoo
  routed to the generic row; capability failure guessing actions; same-source wrong target; keyboard Next broken;
  keyboard Create broken; tablet table fix reverted; Verify focus fix reverted; Declare→Finish handoff reverted; generic
  multiline reverted.
- **Still pre-existing:** `GlobalSearch.test.tsx` hangs and is excluded from the Vitest aggregate (reported unexecuted);
  the app typecheck keeps its 9 pre-existing errors (none in AF-5 files).

---

### Step 13 entity registry — permanent test matrix + non-vacuity plan (design 2026-10-05; implemented by S13-1 … S13-8 — S13-8 cross-service proof 2026-10-10, see "S13-8 — what was proven and how")

Design: `docs/03_BACKEND_RULES.md` → "Build Order Step 13". Nothing below exists yet. Every PostgreSQL authority, RLS or
concurrency proof runs on a **disposable** cluster (its own labelled container, loopback-only ephemeral port, 5432 / 5433
refused). The disposable harnesses still pin their Flyway target below V043 or bootstrap the scheduler first, as today.

| Area | Required future tests |
|---|---|
| Database / RLS (S13-2) | the V044 empty-table guard refuses a non-empty table; as `orqentra_resolve` and as `orqentra_api`: own-org rows visible, foreign-org rows invisible on all three tables, unset context returns zero rows; a cross-org alias / proposal / merge pointer is refused by the composite FKs even as the owner; the alias UNIQUE key refuses a duplicate; the same `source_id` under another connector or another organization is accepted; the pending-pair partial unique refuses A↔B after B↔A; terminal pairs do not block; status ↔ review-field CHECKs; the id-format CHECK refuses `ent_proposed_*`; the `orqentra_resolve` posture is exact (no BYPASSRLS / SUPERUSER / CREATE / UPDATE / DELETE / TRUNCATE / other table); the grant script is idempotent and refuses an unsafe role |
| Resolver exact (S13-3/4) | well-formed Redis hit returns exact with no PostgreSQL call; corrupt cache value → miss → PostgreSQL → overwrite; miss → PostgreSQL exact → cache written only after commit; merged canonical → follows `merged_into_id` |
| Resolver fuzzy | exact miss → bounded candidate query (same org, same type, active, `LIMIT 50`, explicit similarity threshold); Jaro-Winkler vectors (MARTHA/MARHTA, DWAYNE/DUANE, DIXON/DICKSONX); the shared company-name normalization vectors pass in resolve |
| Threshold edges | injected scorer at exactly **0.92 → proposal**, 0.9200001 → auto-link, exactly **0.75 → proposal**, 0.7499999 → new; constants not configurable |
| Auto-link safety | two candidates > 0.92 → proposal against the deterministic top; a same-connector candidate > 0.92 → proposal, never a link; a cross-type candidate never considered; ranking is `score DESC, id ASC` regardless of SQL row order (shuffled fixtures) |
| Concurrency | two workers, same identity, simultaneous miss → exactly one canonical, one alias, ≤ one proposal; the loser retries once; a second `23505` throws |
| Redelivery | committed transaction + failed publish → replay → same `canonical_id`, no second canonical or proposal; an ambiguous publish is replayed idempotently |
| Failure | PostgreSQL down / `set_config` failure / query error / transaction error → throw, offset uncommitted, **no canonical created, no DLQ**; Redis read error → PostgreSQL path; Redis write error after commit → event still published |
| Cache | key has no raw identifier or name; positive entries only; TTL applied; never written before commit |
| Pending staleness / attribution *(correction 2026-10-06)* | pending old evidence → changed same-pair proposal → old `superseded (evidence_changed)` + exactly one replacement; pending old evidence → different candidate → old superseded + one replacement for the new candidate; pending old evidence → auto-link band → old superseded, no new proposal, alias canonical unchanged; pending old evidence → new band → old superseded, no new proposal; alias X's update leaves alias Y's proposal untouched; one alias cannot hold two pending (U3); one pair cannot hold two pending (U2); resolver can only supersede (`evidence_changed`) and cannot approve, reject, set review columns or use `entity_merged`; API cannot mutate superseded, approved or rejected history; approve-vs-supersede race → exactly one terminal result (loser approve → 409); two resolver workers → exactly one replacement and one digest write; redelivery → no change; `subject_alias_id` with another tenant's alias → refused by the composite FK; supersede never writes review columns |
| Proposal *(corrected 2026-10-05)* | created only at the two evaluation points (birth; evidence-change re-evaluation), inside the decision transaction; `ON CONFLICT DO NOTHING` against U1 / U2; **same pair + same rejected evidence → no new proposal**; **same pair + materially changed evidence + proposal-band result → exactly one new pending**, with the rejected row byte-identical afterwards (status, reviewer, review time); **changed evidence + auto-link-band result → no proposal and no alias re-point**; **changed evidence + < 0.75 → no proposal**; an existing pending proposal suppresses a newer-evidence insert (U2); an approved / merged pair is never evaluated; the V044 guard trigger refuses any update of a terminal row |
| Evidence fingerprint | golden vectors for the length-prefixed SHA-256 construction (fingerprint and subject digest); **A→B and B→A give the same fingerprint**; a different organization, pair, type, normalized name or policy version each gives a different fingerprint; **an increment of `MATCHING_POLICY_VERSION` gives a deterministic new evidence version**; identical evidence across a different `event_id`, offset, timestamp, `source_raw` or unrelated payload field gives the **same** fingerprint and digest; a case- or whitespace-only rename gives the same digest; the stored value matches `^v[1-9][0-9]*:[0-9a-f]{64}$` |
| Evidence concurrency / redelivery | two workers with the same changed evidence → exactly one pending proposal and one converged marker; redelivery with unchanged evidence → no evaluation (no candidate query issued); redelivery after a committed re-evaluation → no duplicate; a re-evaluation transaction rollback leaves both the marker and the proposal unchanged |
| PII surfaces | the persisted fingerprint / digest columns and every log, API, Kafka, DLQ and audit output contain no raw or normalized name, `source_id`, `source_raw` or payload; no fingerprint or digest in any log line |
| pg_trgm / Jaro-Winkler | candidate retrieval returns ≤ 50 rows, organization / type / active filtered, ordered `similarity DESC, id ASC`; the decision uses the Jaro-Winkler score (a fixture where trigram and Jaro-Winkler disagree across 0.75 / 0.92 decides by Jaro-Winkler); `confidence_score` equals the Jaro-Winkler score |
| Output contract | no-entity path: `entities: []`, status and header absent; classify and enrich accept an absent status and an empty array (tolerance tests in both); `canonical_id` matches `^ent_<uuid>$`; no `unknown` type |
| API (S13-6) — **implemented and proved 2026-10-08, see "S13-6 — what was proven and how"** | 401 unauthenticated; 403 for employee / manager / executive on reads and for analyst on approve / reject (for every id, real or invented); 404 cross-tenant byte-identical to unknown; malformed / `ent_proposed_*` id → 404; query validation (type / status enums, limit range, invalid cursor); pagination stable; approve moves aliases, retires the loser, re-points prior merges, supersedes sibling proposals; reject persists; two concurrent approvals → one 200 + one 409; approve of a stale / type-mismatched pair → 409; audit row in the same transaction (audit insert failure rolls the merge back); no name / source id in errors or audit |
| UI (S13-7) — **implemented and proved 2026-10-09, see "S13-7 — what was proven and how"** | list / detail / proposal queue render from fixtures; evidence shows score + band; Approve / Reject only for admin; double-submit sends one request; 409 → refresh message; keyboard open / close / focus return; responsive stacking; no organization id rendered or sent |
| Browser | the existing Playwright / Chromium harness (AF-5-H1) with a synthetic entity world and the fail-closed network guard |
| Multi-tenant | two organizations with identical source ids and names: no cross-org link, proposal, cache hit or API visibility |

**Non-vacuity plan.** Each future test must fail under its mutation. The mutations are not run now.

| Mutation | Catching test |
|---|---|
| RLS bypass (role given BYPASSRLS / policy dropped) | foreign-org invisibility as `orqentra_resolve` and `orqentra_api`; grant-script posture refusal |
| foreign-org alias match (organization predicate removed from exact lookup) | the two-organization identical-source-id resolver test |
| DB error treated as miss | PostgreSQL-down test asserts throw + zero new canonicals |
| fuzzy threshold widened (`>` → `>=`, or 0.92 → 0.90) | the exact-0.92 boundary test |
| candidate type check removed | the cross-type candidate test |
| nondeterministic ordering (`id ASC` tie-break removed) | the shuffled-fixture ranking test |
| duplicate canonical creation (unique key dropped / retry removed) | the concurrent-workers test |
| duplicate proposal creation | the redelivery + pair-uniqueness tests |
| A/B pair normalization removed | the B↔A-after-A↔B refusal test |
| offset committed before durable handoff (return before await) | the publish-failure redelivery test |
| Redis treated as authority (cache written before commit, or negative caching) | the cache-after-commit test and the rollback-leaves-no-cache test |
| approval double-submit | the concurrent-approve 200 + 409 test and the UI single-request test |
| rejection not persisted | the reject-then-re-read test and the same-evidence suppression test |
| permanent suppression (any rejected row blocks the pair) | the changed-evidence-reopens-once test |
| reopen on every event (suppression keyed without evidence, or marker never updated) | the redelivery-no-evaluation and same-evidence suppression tests |
| `event_id` included in the fingerprint / digest | the identical-evidence-different-event_id vector |
| timestamp included in the fingerprint / digest | the identical-evidence-different-timestamp vector |
| raw name persisted as a fingerprint field (or normalized name stored on alias / proposal) | the persisted-surface PII test and the column-shape assertion |
| pair normalization removed from the fingerprint or U1 / U2 | the A→B / B→A fingerprint vector and the B↔A-after-A↔B refusal test |
| pg_trgm similarity substituted for Jaro-Winkler | the trigram-vs-Jaro-Winkler disagreement fixture and the `confidence_score` equality test |
| changed evidence creates duplicate pending proposals (U2 dropped) | the two-workers changed-evidence test and the pending-blocks-newer-evidence test |
| re-evaluation auto-links or re-points an alias | the changed-evidence auto-link-band test asserts the alias is unchanged |
| terminal proposal mutated back to pending | the guard-trigger test and the rejected-row byte-identity assertion |
| pending proposal left actionable after changed evidence | the pending-old-evidence tests assert `superseded (evidence_changed)` and that approve → 409 |
| old pending deleted instead of superseded | the superseded-row-retained assertion (row count and history) |
| replacement inserted before the old pending is terminal | the U3 refusal test, plus statement-order capture in the evidence-change transaction test |
| wrong alias's proposal superseded / pair-only lookup supersedes an unrelated proposal | the alias-isolation test: alias Y's pending on the same pair stays pending and byte-identical |
| `subject_alias_id` removed | the column-shape / NOT NULL / composite-FK tests and the different-candidate test |
| U3 removed | the same-alias-two-pending refusal test |
| resolver permitted to approve / reject | the guard tests as `orqentra_resolve` (approve, reject and `entity_merged` all refused) |
| terminal guard removed | the update-terminal-row-refused tests as both runtime roles |
| superseded reason lost | the consistency-CHECK tests (superseded without reason or time refused) and the reason assertions |
| two replacement pendings created | the two-workers test and the U2 / U3 refusal tests |
| alias digest updated before the transaction's decision completes | the rollback-after-supersede test (the digest stays old) and statement-order capture |
| merge removes / loses aliases | the approve test counts aliases before and after, and checks `founding_canonical_id` unchanged |
| raw PII logged | the log-capture test asserts no name / source id / `source_raw` across the resolver paths |
| API approval loses the tenant check | the cross-tenant proposal-id approve test → 404 and no mutation |

### S13-1 — what was proven and how (2026-10-06)

`tests/OrqentraApi.Tests/Connectors/OdooEntitySubjectContractTests.cs` has 38 cases, all on mocked Odoo data (no real
source, ingest, database or broker):

- **Catalog:** the registry's subjects are exactly `{res.partner: (party, name), product.template: (product, name)}`
  across all 19 models. `product.product` has none. Odoo emits only `party` / `product`. Each eligible name field is
  already a mapper `RequiredFields` entry. The vocabulary is exactly the seven D-S13-2 literals, and the descriptor refuses
  `customer`, `vendor`, `company`, `contact`, `inventory_item`, `sku`, `unknown`, `Party`, ` party`, empty, and a blank
  name field.
- **`res.partner`:** carries `party` + the exact name for all three event types (customer / vendor / partner snapshot),
  with event type, `_source_record_id`, `source_system` and the envelope identity unchanged. There is no organization or
  connector id inside the payload. Every pre-existing envelope and payload property is byte-identical and in order, with
  exactly the two carriers appended (the baseline is the model's own `MapRecordCore`).
- **`product.template`:** carries `product`, with the same preservation proofs.
- **Negatives:** `product.product` and **every** ineligible model from the shared mapping case table are byte-identical
  to their mapper output and carry no subject.
- **Spoofing:**
  - vendor record keys `_source_entity_type` / `_source_entity_name` cannot change an eligible model's carriers, and
    cannot create a subject on any ineligible model (fleet-wide);
  - a probe mapper that leaks reserved keys is overwritten by the catalog;
  - a leaked key with an unusable name yields neither carrier.
- **Missing name:** missing, null, Odoo `False`, empty, whitespace or numeric → no carriers, and the event keeps its prior
  bytes. A usable name is transported verbatim (not trimmed or normalized, never `source_raw`).
- **Catalog-driven:** a probe model with an arbitrary descriptor (`location`, `label`) is stamped from the descriptor, and
  without a descriptor it is not stamped. A source guard checks that the adapter file has no carrier-key or vocabulary
  literal, exactly two subject declarations, 19 `MapRecordCore` overrides and no `MapRecord` override.
- **Business Central:** no `_source_entity` / `EntitySubject` anywhere in its source.
- **Real execution paths:** the real `OdooModelSyncOrchestrator` (incremental sync) and the real `OdooBackfillExecutor`
  (ForceRepublish), each over the real `ConnectorRawEventDispatcher`, deliver the carriers to the ingest body for
  `res.partner` / `product.template` only, and none for `product.product` / `sale.order`.

**Pipeline tolerance:** the production ingest `ValidationPipe` (`configureIngestApp`) preserved nested carriers byte for
byte, proved by a temporary probe spec that was run and deleted, not committed. The existing ingest / validate / resolve
/ classify / enrich jest suites pass unchanged.

**Aggregates:** API 4843 total / 4365 passed / **0 failed** / 478 infrastructure-gated skips. Odoo filter 1114 / 1062 / 0
/ 52. Business Central filter 770 / 744 / 0 / 26. Event-type / connector-type / capabilities filter 519 / 498 / 0 / 21.

**Mutation probes (19 / 19 CAUGHT).** Each mutated one production file, rebuilt, and ran the S13-1, connector-type,
adapter-display and Business Central suites; each file was restored byte-identically (SHA-256 verified):

| mutation | catching test(s) | result |
|---|---|---|
| res.partner mapping removed | Catalog_DeclaresExactlyTheApprovedSubjects, Partner_* (10 failures) | CAUGHT |
| product.template mapping removed | Catalog_*, ProductTemplate_*, AdapterSource_* (6) | CAUGHT |
| res.partner → person | Partner_*, VendorRecordKeys_CannotSpoof* (8) | CAUGHT |
| product.template → equipment | Catalog_*, ProductTemplate_* (5) | CAUGHT |
| product.product mapped to product | Catalog_*, ProductVariant_*, AdapterSource_* (6) | CAUGHT |
| every model with a `name` field becomes a subject | Catalog_*, ProductVariant_IsNotAnEntitySubject (5) | CAUGHT |
| stamping hard-codes the entity type | Stamping_FollowsTheDescriptor_ForAnyModel, AMapperThatLeaks…Overwritten (5) | CAUGHT |
| vendor `_source_entity_type` overrides the catalog | VendorRecordKeys_CannotSpoofAnEligibleModelsCarriers (1) | CAUGHT |
| vendor `_source_entity_name` bypasses the name source | VendorRecordKeys_CannotSpoofAnEligibleModelsCarriers (1) | CAUGHT |
| ineligible vendor record injects carriers | VendorRecordKeys_CannotCreateASubjectOnAnyIneligibleModel (1) | CAUGHT |
| half-carrier allowed (type without name) | EligibleRecordWithoutAUsableName_*, AMapperThatLeaks…WithoutAUsableName (7) | CAUGHT |
| subject name falls back to `source_raw` | EligibleRecordWithoutAUsableName_*, AMapperThatLeaks…WithoutAUsableName (7) | CAUGHT |
| `_source_record_id` semantics changed | Partner_*, ProductTemplate_*, real sync / backfill path tests (6) | CAUGHT |
| event type encodes the entity type | Partner_CarriesParty_ForEveryEventTypeItEmits (4) | CAUGHT |
| Business Central gains entity carriers | BusinessCentral_HasNoEntitySubjectMapping + an existing BC raw-event shape test (2) | CAUGHT |
| AC-0 connector-type contract widened | existing ConnectorType_MatchesConnectorTypeResponse (1) | CAUGHT |
| subject name normalized (Trim) | UsableName_IsTransportedVerbatim_NotNormalizedAndNotSourceRaw (1) | CAUGHT |
| Odoo `False` read as a name through `GetStr` | EligibleRecordWithoutAUsableName_* (odoo False), AMapperThatLeaks… (4) | CAUGHT |
| stamping step bypassed in `MapRecord` | Partner_*, ProductTemplate_*, probe, path tests (11) | CAUGHT |

### S13-2 — what was proven and how (2026-10-06)

**`scripts/test-entity-registry-authority-harness.ps1`** (new; disposable `postgres:16-alpine` 16.14, labelled, own
network, **no published port, no init mount**, per-run passwords never printed). Final run: **ALL 195 CHECKS PASSED**.
It proves:

- **Migration chain:** F2a + scheduler bootstraps → Flyway V001…V043 → template copies at V043 / V044. Flyway applies
  exactly V044 (head 044, one successful row, zero failed rows, `validate` clean, a second `migrate` applies nothing).
  pg_trgm is created by V044 itself in the clean cluster, and the pre-existing pg_trgm path (the container-init path)
  applies with no duplicate.
- **Empty-table refusal:** a row in each table separately, and in all three, makes V044 refuse **with the guard's own
  message**. Nothing changes (columns, extension, function, the old V009 key), and Flyway records no V044 row. A
  non-migration identity (`orqentra_api`) is refused.
- **Exact catalog pin:** every column (type, nullability, default), constraint, index, trigger, guard metadata
  (`definer=false`, `search_path=pg_catalog`, no PUBLIC EXECUTE), RLS + FORCE, the three `tenant_isolation` policies and
  pg_trgm in `public`.
- **Authority:**
  - the resolver bootstrap and grants: exact posture, no password, owns nothing, the exact 50-column surface, no
    table-level privilege, CONNECT + USAGE without CREATE, no DELETE / TRUNCATE / REFERENCES / TRIGGER, idempotent
    re-runs, grants refused before V044 (with and without the role);
  - the API entity section: nothing before V044, the exact 47-column surface after, no digest columns, every other API /
    ingest / validate / scheduler grant unchanged, idempotent.
- **Behaviour, as the literal `orqentra_resolve` and `orqentra_api` logins (scram over the container network):**
  - vocabulary, id format and canonical lifecycle;
  - cross-org refusal for alias canonical, founding canonical, connector, proposal source, target and subject alias;
  - exact identity: a duplicate is refused; another connector, model or organization is accepted;
  - U1 (both directions and across statuses), U2, U3, and new evidence after rejection accepted;
  - the lifecycle CHECKs;
  - the transition role matrix: resolver `evidence_changed` passes; resolver `entity_merged`, approve and reject are
    refused, by privilege and by the guard even with a temporary column grant; API approve, reject and `entity_merged`
    pass; API `evidence_changed` is refused; the owner is refused; every terminal status is immutable for both roles; an
    immutable or attribution change is refused by the guard even with a temporary column grant;
  - RLS: no context sees nothing; org A sees only A; B sees no A row; WITH CHECK refuses another organization.
- **Resolver DML path:** canonical + alias + proposal (`ON CONFLICT DO NOTHING`), alias and proposal row locks, the digest
  update. Eleven denials: DELETE, TRUNCATE, an unlisted column, `SELECT *`, rename, alias move, `reviewed_by`, connectors,
  `audit_log`, CREATE TABLE, SET ROLE.
- **pg_trgm:** the bounded candidate query runs as the resolver, index-backed with `LIMIT 50`, tenant- and type-bounded.
  The trigram predicate is served by `entity_canonical_name_key_trgm_idx`. No Jaro-Winkler function exists in the
  database.
- **Drift:** six privilege drifts are each refused by the bootstrap and normalized by the grant script. BYPASSRLS,
  SUPERUSER, CREATEROLE, membership and table ownership are each refused by both scripts. INHERIT is normalized.
- **Mutation matrix, on fresh template copies:** three **controls** (the committed V044, the committed grant scripts,
  and the committed bootstrap with a fresh role) produce **no finding**. Then **26 / 26 mutations caught**, with
  attributable reasons:

| mutation | catching test |
|---|---|
| empty-table guard removed | the guard-specific refusal on a non-empty copy |
| party / product omitted | shape pin + `type party/product accepted` (+ fixtures) |
| unapproved type accepted | shape pin + `type customer refused` |
| exact key falls back to source_system | shape pin + `other connector same id accepted` |
| connector_id removed from identity | shape pin + `other connector same id accepted` |
| cross-tenant alias canonical FK weakened | shape pin + `cross-org alias canonical refused` |
| subject_alias_id FK removed | shape pin + `cross-org subject alias refused` |
| U1 removed | shape pin + both U1 probes |
| pair normalization removed | shape pin + `U2 second pending same pair refused` |
| U2 removed | shape pin + `U2 …` |
| U3 removed | shape pin + `U3 …` |
| pg_trgm index removed | shape pin + `trigram GIN index present` |
| candidate support index removed | shape pin + `candidate support index present` |
| terminal rows mutable | the six terminal-mutation probes |
| resolver can approve | `resolver approve refused (guard, with column privilege)` |
| resolver can reject | `resolver reject refused (guard, with column privilege)` |
| resolver can use entity_merged | `resolver supersede(entity_merged) refused` |
| API can use evidence_changed | `api supersede(evidence_changed) refused` |
| INVOKER → DEFINER | grant-script precondition + shape pin + the role matrix |
| FORCE RLS removed | grant-script precondition + shape pin + `FORCE RLS on all three` |
| resolver table-level UPDATE (grant script) | the script's own verification + surface check |
| resolver DELETE (grant script) | the script's own verification + surface check |
| resolver BYPASSRLS (bootstrap) | the bootstrap's posture assertion |
| role gains membership (bootstrap) | the bootstrap's posture assertion |
| role owns a table (grant script) | the script's own verification + surface check |
| API receives evidence_fingerprint | the API script's own check + API surface check |

  Every mutated file is restored (the harness never edits committed files), the real role and grants are re-verified
  after each script mutation, and the final head is still exactly V044.

**`EntityRegistryDatabaseAuthorityGuardTests`** (10 static guards):

- V044 frozen at its SHA and the highest migration;
- no role / grant / password / definer / BYPASSRLS / policy / NO FORCE / DML / ownership / SET ROLE / fence / scheduler
  token, with exactly one REVOKE (the guard's PUBLIC revoke), one function (INVOKER, fixed `search_path`), one trigger and
  one `CREATE EXTENSION IF NOT EXISTS pg_trgm`;
- the empty refusal precedes every change;
- the guard's exact per-role conditions, immutable columns and no dynamic SQL;
- the resolver matrix byte-identical in both scripts (50 rows, exactly four UPDATE columns, no review column);
- the grant statements equal the matrix, column grants only;
- the bootstrap's single exact CREATE ROLE;
- the API entity section's six exact grants, with no digest, INSERT or DELETE, conditional on V044;
- no other operator script grants entity authority;
- no runtime use: no `pg` dependency in resolve, no `orqentra_resolve` in runtime code, no credential tool or overlay.

Two further C# mutation probes (a GRANT and a CREATE ROLE appended to V044) were each caught by
`V044_CreatesNoRoleGrantPolicyOrDefinerFunction_AndNeverWeakensRls`, and V044 was restored to its exact SHA.

**Regression:**

- API aggregate 4853 total / 4375 passed / **0 failed** / 478 infrastructure-gated skips. The migration-head pins moved
  to V044 deliberately (scheduler, fence-wiring, fence-bootstrap and V039 sequence guards; the fence-persistence tail
  pin), and the new harness is registered in the event-type fixture gate (three valid seeded declarations).
- `test-scheduler-authority-harness.ps1`: **200 / 200** (now `-target=043`, with the changed API grant script).
- `test-scheduler-e2e-harness.ps1`: **82 / 82** (`-target=043`).
- `test-scheduler-credential-harness.ps1` and `test-scheduler-runtime-harness.ps1` **did not execute**. Their pre-flight
  refuses, by design, because the operator's live scheduler credential exists in the profile (provisioned by the SI-5
  cutover on 2026-10-04). This is a pre-existing environmental gate; their only S13-2 change is the `-target=043` pin.

### S13-3 — what was proven and how (2026-10-07; resolver core NOT MOUNTED)

**Rule for the slice:** the core is proved by direct calls only — unit specs, a scripted-client spec, and real PostgreSQL
through the disposable harness. No Kafka, no Redis, no real development, no runtime mount.

| Suite (`services/orqentra-resolve/src/entity-registry/`) | Proves |
|---|---|
| `subject-carrier.spec.ts` | the exact four-carrier identity + trusted binding; verbatim values; `no_entity_subject` vs `entity_subject_invalid` (half pair, `customer` / `vendor` / `company` / `inventory_item` / `unknown` / case variants, blank / non-string / oversized names, missing / numeric / oversized model and id, U+0000, lone surrogates, non-canonical connector); no `source_raw` / event-id fallback; inherited carriers ignored; caller defects throw |
| `name-key.spec.ts` | every shared `company-name-normalization.vectors.json` vector; byte parity of the whitespace set and step sequence with IAM's `normalizeCompanyName`; punctuation, suffixes, digits and diacritics preserved; İ and final-sigma folds; no locale-sensitive call |
| `jaro-winkler.spec.ts` | MARTHA / MARHTA 0.9611…, DWAYNE / DUANE 0.84, DIXON / DICKSONX 0.8133…; prefix cap 4; no boost threshold; code points (astral symbols); exact symmetry over 20 000 seeded pairs; determinism |
| `matching-policy.spec.ts` | constants (policy v1, 0.92, 0.75, 50, 0.3); exactly 0.92 → proposal; 0.9200000000000001 → auto-link; exactly 0.75 → proposal; 0.7499999999999999 → new; same-connector → proposal; two above 0.92 → proposal on the top-ranked; exact ties → lowest id under every permutation; the JW order beats retrieval order |
| `evidence-digest.spec.ts` | independently computed pinned vectors for the subject digest and the pair fingerprint; length-prefix bytes; unordered pair; position-bound names; tenant / type / pair / name / policy binding; event id, offsets, timestamps, `source_raw`, `source_system`, payload and score excluded |
| `canonical-id.spec.ts` | `ent_<lowercase uuidv4>`; V044's id CHECK read from the frozen file; never `ent_proposed_`; no repeats in 10 000 |
| `entity-cache.spec.ts` | the privacy-safe key; codec round-trip; nine corrupt shapes → miss; positive hit with current digest → no DB; changed digest → DB; read failure → DB; write strictly after the DB outcome; write failure keeps the decision; DB failure caches nothing; TTL validation |
| `pg-entity-registry.spec.ts` (scripted client) | the frozen SQL text (identity, candidate filters / order / `LIMIT 50`, transaction-local `set_config`, the only two UPDATEs); exact statement sequences and bound values for birth, proposal, auto-link, exact hit, merged follow, type drift; the D-S13-17.7 order with the digest update LAST; keep-identical; zero-row supersede / digest update throw; 23505 → one retry → winner, second loss → `alias_conflict_unresolved` after exactly two transactions, other 23505 → no retry; connect / BEGIN / tenant / lookup / candidate / proposal-FK-RLS / ROLLBACK / COMMIT failures throw with client destruction where the state is unknown; no driver text in the failure |
| `pg-entity-registry.integration.spec.ts` (real PostgreSQL, **32 tests**) | posture of the literal role; RLS with no context / org B; transaction-local context on a single pooled connection; two-tenant isolation; cross-tenant connector refused (23503) with nothing persisted; birth rows and digest; retrieved-but-below-0.75 → new; trigram-best loses to JW-best; proposal birth row (attribution, origin, proposer, evidence type, fingerprint, score); cross-connector auto-link; same-connector proposal; tie → lowest id; no cross-type match; exact hit without cache; identity across connector / model / instance; merged follow; bad credentials and a failing lookup throw and create nothing; **> 50 candidates → exactly the reference top 50**, tenant / type / active filtered, exclusion; **two concurrent workers → one alias, one canonical, one answer**; redelivery; evidence change: different candidate, same pair pending, rejected reopen, U1 suppression, U2 conservative limit, auto-link band without re-point, new band, same-evidence no-op, merged ancestor never proposed, alias-lock serialization, U2 race between aliases, terminal history byte-identical |
| `entity-registry-not-mounted.spec.ts` | the `main.ts` import closure contains no core file and no `pg`; no non-test file imports the core; no barrel; `AppModule`'s provider graph holds the placeholder pipeline and no core class; `EntityModule`, `ResolutionService` and `KafkaConsumerService` constructor dependencies unchanged; the live `ent_proposed_` / `source_raw` placeholder path unchanged |
| `entity-registry-contract.spec.ts` | V043 and V044 SHA-256; V044 is the head (no V045); the TS vocabulary equals V044's CHECK; the core has no environment read, logger, Redis / Kafka / Nest import, `source_raw`, locale call or interpolated SQL |

**Harness:** `scripts/test-resolve-registry-core-harness.ps1` — postgres:16-alpine on its own network, loopback-only port
55444, no init mount; pre-flight pins V043 / V044 and refuses V045; fence + scheduler bootstraps; Flyway V001 → V044;
the committed resolver bootstrap and grants unmodified (50-entry column matrix asserted); a per-run password; the
integration spec as a DIRECT LOGIN of `orqentra_resolve` (must run, nothing skipped); the whole resolver suite; cleanup
and SHA checks of every core file and the operator scripts. **Result: 128 / 128 checks.**

**Mutation matrix** (`-MutationMatrix`, every mutation applied to source, the entity-registry suites run against the same
disposable cluster, each file restored and SHA-verified): **36 / 36 caught**, control green afterwards.

| Mutation | Caught by | Result |
|---|---|---|
| `source_system` replaces `connector_id` in exact identity | `pg-entity-registry.spec.ts` (SQL pin), integration identity tests | caught |
| organization omitted from exact identity | `pg-entity-registry.spec.ts` (SQL pin) | caught |
| `source_model` omitted from exact identity | SQL pin; integration "identity is (org, connector, model, source id)" | caught |
| unsupported entity type (`customer`) accepted | `subject-carrier.spec.ts`, `entity-registry-contract.spec.ts` (V044 CHECK parity) | caught |
| subject name falls back to `source_raw` | `subject-carrier.spec.ts` | caught |
| normalization strips punctuation | `name-key.spec.ts` (vectors + IAM byte parity) | caught |
| exactly 0.92 becomes auto-link | `matching-policy.spec.ts` | caught |
| exactly 0.75 becomes new | `matching-policy.spec.ts` | caught |
| cross-type fuzzy matching allowed | SQL pin; integration "never fuzzy-matches across entity types" | caught |
| candidate `LIMIT 50` removed (unbounded) | SQL pin; integration "> 50 candidates → exactly 50" | caught |
| pg_trgm order used as the final score | integration "trigram-best loses to the Jaro-Winkler-best" | caught |
| deterministic id tie-break removed | `matching-policy.spec.ts` (permutations), scripted tie test | caught |
| active-only candidate filter removed | SQL pin; integration candidate bound (merged rows) | caught |
| same-connector auto-link rule removed | `matching-policy.spec.ts`; integration same-connector proposal | caught |
| merged canonical not followed to its survivor | scripted + integration merged follow | caught |
| tenant context made session-level | SQL pin; integration transaction-local context | caught |
| DB exception on exact lookup treated as a miss | scripted "exact-lookup query error THROWS" | caught |
| duplicate canonical under concurrency (23505 swallowed) | scripted 23505 tests; integration two-worker race (one canonical) | caught |
| alias uniqueness conflict retried indefinitely | scripted "second loss THROWS — never a loop" (the mutant never settles; the harness kills it at its wall-clock bound) | caught |
| U1 suppression bypassed (fresh fingerprint per insert) | scripted bound values; integration U1 / redelivery | caught |
| U2 bypassed (pair-based pending lookup) | SQL pin; integration U2 conservative limit (Y untouched) | caught |
| U3 ignored (own pending never found) | integration different candidate / same pair supersede | caught |
| rejected same evidence reopened (timestamp in fingerprint) | `evidence-digest.spec.ts` vectors; integration U1 | caught |
| changed evidence permanently suppressed (names dropped) | vectors; integration rejected reopen | caught |
| stale pending proposal remains actionable | scripted order; integration supersede tests | caught |
| evidence-change auto-link re-points the alias | scripted (unexpected SQL); integration (the role cannot UPDATE `canonical_id`) | caught |
| digest updated before the proposal decision | scripted D-S13-17.7 order | caught |
| raw subject name logged | `entity-registry-contract.spec.ts` (no logging in the core) | caught |
| Redis treated as authority (stale digest still a hit) | `entity-cache.spec.ts` | caught |
| Redis read failure treated as an error | `entity-cache.spec.ts` | caught |
| new core mounted into AppModule (import) | `entity-registry-not-mounted.spec.ts` (static closure) | caught |
| new core provided by EntityModule | not-mounted spec (closure + provider graph) | caught |
| ResolutionService calls the new core | not-mounted spec | caught |
| current EntityRegistryService replaced | not-mounted spec (EntityModule providers) | caught |
| Kafka consumer reaches the new core | not-mounted spec (consumer imports pinned) | caught |
| V044 modified | `entity-registry-contract.spec.ts` (SHA) | caught |

*Run note:* on the first matrix run the endless-retry mutant never settled (its promise loop starves the event loop, so
Jest's own timeouts cannot fire) and was killed by hand; the harness now bounds every mutant run by wall clock (5 min,
process tree killed, counted as a failure). *(Corrected 2026-10-07, S13-4: "The recorded result is the second, fully
unattended run" is WITHDRAWN.)* That second run was **not valid evidence**: the wall-clock helper read `ExitCode` from a
`Start-Process -PassThru` process without taking its `Handle`, so Windows PowerShell returned `$null` and `$null -ne 0`
counted every mutant as caught. The first run (plain `& npx`, real exit codes) was valid apart from the hand-killed
mutant. The harness was fixed in S13-4 (handle taken at start; an unknown exit code is `-999` and never counts as caught)
and the matrix was re-run unattended on 2026-10-07: **ALL 127 CHECKS PASSED, 36 / 36 caught with real exit codes**
(the endless-retry mutant killed at the wall-clock bound), integration 32 / 32, control green. Its mount-boundary
mutations are now caught by `src/entity-mount/mount-boundary.spec.ts`, which replaced the S13-3 not-mounted spec.

**C# guard advanced (test only):** `EntityRegistryDatabaseAuthorityGuardTests.NoRuntimeCode_UsesTheResolverIdentity_AndNoCredentialExists`
pinned "no `pg` in resolve" for S13-2 and said so ("S13-3 / S13-4 add the PostgreSQL driver"). It now requires the driver
dependency and the `src/entity-registry` directory, and forbids `orqentra_resolve` and any `pg` import in every mounted
resolver file (outside that directory and outside tests). The credential-tool, overlay and compose assertions are
unchanged. Filtered run of the class: 10 / 10; together with the fixture gate (`EventTypeDeclarationPreflightTests`) 64 / 64. Two probes — a `pg` import in `redis.service.ts` and the role name in `resolution.service.ts` — were each caught; a control (the role name inside the core) passed; every file restored byte-identically.

**Regression:** orqentra-resolve 464 passed / 8 skipped (the pre-existing `structural-verification.integration.spec.ts`, gated on `scripts/test-resolve-structural-harness.ps1`, not run in this slice); the 32 integration tests ran live; `tsc --noEmit` and `npm run build` clean. orqentra-validate 693 passed / 155 infrastructure-gated skips (shared toolchain check). The full API aggregate was not re-run: the only C# change is one method of `EntityRegistryDatabaseAuthorityGuardTests`, whose class and the fixture gate were run.

### S13-4 — what was proven and how (2026-10-07; resolver mounted in source, activation checked in OFF)

**Rule for the slice:** the mounted behaviour is proved through the PRODUCTION startup path (`prepareResolveRuntime` →
`AppModule.forRoot`) against real disposable Kafka, Redis and PostgreSQL at the frozen V044, as the literal
`orqentra_resolve` login. No mocks for PostgreSQL authority / RLS or for the Kafka handoff in that gate.

| Suite (`services/orqentra-resolve/src/`) | Proves |
|---|---|
| `config/resolve-env.spec.ts` | disabled needs nothing; enabled requires every `POSTGRES_*` (user exactly `orqentra_resolve`) and a positive TTL; refusals name variables, never values |
| `bootstrap.spec.ts` | disabled → no pool; enabled + verified → runtime; failed posture (e.g. V043) → refusal AND pool closed; missing config → refusal before any pool |
| `entity-mount/registry-database.spec.ts` | `RESOLVER_COLUMN_MATRIX` equals the committed grant-script block; the V044 artifacts the check requires are what frozen V044 creates; the posture SQL reads catalogs only (no flyway table, no DML / DDL); every posture / contract property refuses on its own; driver text never surfaces |
| `entity-mount/persistent-entity-resolver.spec.ts` | a cache hit is CONFIRMED by PostgreSQL; a merged cached canonical → survivor emitted, cache refreshed, retired id absent; PostgreSQL failure on a hit → throw, nothing written; read failure → miss; write failure → decision stands; corrupt → miss + overwrite; readiness recovers |
| `entity-mount/redis-entity-cache-store.spec.ts` | delegation to the existing `RedisService`; a never-settling command rejects within the bound |
| `entity-mount/mount-boundary.spec.ts` (replaces S13-3's not-mounted spec) | gate default / parsing; no tracked runtime config enables it; disabled → no pool, `null` resolver in the Nest graph; enabled → one shared resolver, no DB touched at composition; legacy `EntityModule` unchanged; consumer path unchanged; only the gate path imports the mount; only the mount + ResolutionService reach the core; `CachedEntityRegistry` mounted nowhere; `pg` loaded only by `registry-database.ts`; `main.ts` prepares the runtime before Nest |
| `resolution/resolution.service.persistent.spec.ts` | eligible → persistent with verified org + connector; proposal birth emits the subject canonical; auto-link similarity only; four failure kinds throw with no legacy lookup and no publish; ineligible Odoo / BC / no-carrier / half-pair → legacy; disabled → exact legacy; logs carry no name / source id; the output satisfies the UES entities / status sub-schemas |
| `health/health.controller.spec.ts` (+3) | disabled readiness byte-identical; enabled adds booleans only; a failed registry operation → not ready |
| `entity-mount/mounted-resolver.e2e.spec.ts` (**34 tests**, real stack) | MODE A (disabled): eligible event → `ent_proposed_*` / `unknown`, no session, no row. Startup refusals: missing config, V043 database, owner role, unreachable, wrong password, SUPERUSER and BYPASSRLS drift. MODE B (enabled, session / current user proved, NOSUPERUSER, NOBYPASSRLS): new → replay same id; cache-assisted hit; **merged cached canonical → survivor emitted, cache converges (hard gate)**; merged follow; auto-link; proposal birth emits the subject; below threshold; same-connector; tie; evidence unchanged / same candidate / different candidate / auto-link band (no re-point) / rejected suppression / rejected reopen / U2 limit; tenant isolation; two connector instances; ineligible Odoo / BC / no carriers → legacy, no row; Redis outage (entity commits; publication waits for routing; same id after); PostgreSQL outage (no fallback, no output, offset held, readiness false → recovery → persistent id, one output); RLS policy removed (nothing created or published → repaired → resolved); resolved topic deleted after the DB commit (redelivery → same canonical, one alias, one proposal, one publish); no PII in any log line |

**Harness:** `scripts/test-resolve-mount-harness.ps1` — labelled postgres:16-alpine (55445), cp-kafka 7.6.1 KRaft
(59095, per-run cluster id, auto-create off) and redis:7-alpine (56382) on their own network, 127.0.0.1 only; Flyway
V001 → V044 (main) and V001 → V043 (refusal database); the committed resolver bootstrap + grants; per-run password;
the mounted E2E must run with nothing skipped; then the whole resolver suite. **Result: 74 / 74 checks** (E2E 34 / 34;
suite 546 passed / 40 skipped = the S13-3 integration and structural specs, each gated on its own harness).

**Exit-code integrity (harness defect found and fixed in this slice).** Windows PowerShell reports `ExitCode` as `$null`
for a `Start-Process -PassThru` process unless its `Handle` is taken at start. Both resolver harnesses now take it, treat an
unknown exit code as `-999`, and count a mutation as caught only on a REAL non-zero exit. See the S13-3 correction below.

**Mutation matrix** (`-MutationMatrix`; unit suites first, the mounted E2E when they do not catch it, and ALWAYS for
`E2E:` mutations, which must then fail the E2E on its own): **21 / 21 caught (4 E2E-required mutations additionally failed the mounted E2E on its own)**, every file restored byte-identically, control
(unit + mounted E2E) green afterwards.

| Mutation | Caught by | Result |
|---|---|---|
| persistent activation default changed to true | `mount-boundary.spec.ts` | caught |
| disabled mode opens a DB pool | `mount-boundary.spec.ts`, `bootstrap.spec.ts` | caught |
| eligible DB failure falls back to legacy *(E2E-required)* | `resolution.service.persistent.spec.ts`; mounted E2E PostgreSQL outage | caught by both |
| RLS / statement failure treated as a miss | `persistent-entity-resolver.spec.ts` | caught |
| ineligible event writes registry rows *(E2E-required)* | `resolution.service.persistent.spec.ts`; mounted E2E ineligible cases | caught by both |
| connector_id replaced by source_system (exact identity) | `pg-entity-registry.spec.ts` (mounted E2E two-instance case also covers it) | caught |
| persistent result emits the proposal candidate | `pg-entity-registry.spec.ts` | caught |
| **MANDATORY: cache hit emitted without PostgreSQL survivor validation** *(E2E-required)* | `persistent-entity-resolver.spec.ts`; **mounted E2E merged-cache survivor test** | caught by both |
| cache confirmation keeps a stale id in the cache | `persistent-entity-resolver.spec.ts` | caught |
| Redis error fails a healthy PostgreSQL resolution | `persistent-entity-resolver.spec.ts` | caught |
| Redis wait unbounded | `redis-entity-cache-store.spec.ts` | caught |
| publish failure swallowed (offset commits, no redelivery) *(E2E-required)* | legacy `resolution.service.spec.ts`; mounted E2E publish-failure test | caught by both |
| replay skips the exact path (birth again) | S13-3 scripted + core specs | caught |
| evidence-change auto-link re-points the alias | S13-3 scripted spec | caught |
| subject digest updated before the durable decision | S13-3 scripted spec | caught |
| startup posture skipped (V043 / SUPERUSER accepted) | `bootstrap.spec.ts` | caught |
| real-development connection default (`POSTGRES_HOST ?? 'localhost'`) | `resolve-env.spec.ts` (absent-variable cases) | caught |
| subject name logged | `resolution.service.persistent.spec.ts` | caught |
| Kafka consumer reaches the mount directly | `mount-boundary.spec.ts` | caught |
| V044 modified | `entity-registry-contract.spec.ts` | caught |
| V045 created | `entity-registry-contract.spec.ts` | caught |

*Run history (honest record):* run 1 found two TEST gaps, both fixed before the recorded run. (a) The publish-failure E2E
recreated the topic within KafkaJS's producer retry window, so the publish never truly failed; it now holds the topic
absent 60 s and asserts the source offset stays uncommitted. (b) The config spec tested an empty `POSTGRES_HOST` but not an
ABSENT one; every variable now has an absent case. The recorded result is run 3, fully unattended: **74 / 74 checks**.

**C# guard advanced (test only):** `NoRuntimeCode_UsesTheResolverIdentity_AndNoCredentialExists` now allows the quoted role
literal only in `config/resolve-env.ts` and the driver only in `entity-mount/registry-database.ts`, requires the
absent-means-disabled code default, and forbids the gate / role in `infra/docker/docker-compose.yml` and
`infra/docker/.env.example`. 64 / 64 with the fixture gate; probes (role literal elsewhere, `pg` elsewhere, gate in
compose, code default flipped) 4 / 4 caught, control passed, all restored.

**Downstream:** classify / enrich unchanged and not re-run as part of the mount (their interfaces type entity fields as free
strings and the persistent output keeps every field present); the UES sub-schema check runs in the resolver suite.
For confirmation the unchanged suites were run: orqentra-classify 333 passed / 10 infrastructure-gated skips, orqentra-enrich 439 passed / 10 skipped.

### S13-5 — what was proven and how (2026-10-07; resolver credential + runtime tooling, nothing live)

**Rule for the slice:** the REAL committed tools run only against a disposable compose project and a temporary DPAPI
root; the operator profile is fingerprinted (read-only) and must be unchanged; no real resolver store may exist before
or after; every child process runs through `scripts/lib/bounded-process.ps1` (real exit codes, wall-clock bound,
whole-tree kill; an unknown exit code is never success).

| Gate | Proves |
|---|---|
| `scripts/test-bounded-process.ps1` (8) | exit 0 / 7 reported exactly; stdout / stderr captured; environment reaches the child only; a hung parent + grandchild is killed as a TREE within the bound and reported as failure (124); an unknown exit code is never success |
| `scripts/test-resolve-tooling-guard.ps1` (49, permanent, hermetic) | V044 bytes, no V045, no tool runs Flyway; the overlay digest pinned in the runtime tool, its literal role, exact gate value, `:?` interpolations only, resolver-only; base compose / tracked `.env.example` never enable or name the persistent registry; credential tool: role not a parameter, store under the profile (never the repository), DPAPI SecureString, atomic writes, no CREATE ROLE / GRANT / posture ALTER, never composes or calls the runtime tool, no password in argv or output, status read-only, committed-script verification; runtime tool: no role / grant / Flyway, two `up` calls only (activate with overlay + child environment, deactivate with neither), no secret argument, no file write, status / preflight start nothing; the harness passes an isolated `-StoreDir` to every tool call and uses the bounded helper; the bounded-process self-test passes |
| `scripts/test-resolve-credential-runtime-harness.ps1` (**89 / 89 suite checks (run 2); the matrix run 214 / 214 checks**) | disposable postgres:16 (V044 + a V043 refusal database), Kafka (KRaft, auto-create off), Redis and the real S13-4 resolver image; **credential**: status absent / ready; V043 refusal; SUPERUSER / BYPASSRLS / grant-widening refusals with the drift left intact; provision (48-char, DPAPI, no plaintext in the file; independent scram login with session / current user, NOSUPERUSER, NOBYPASSRLS; wrong password refused; loopback trust control); second provision refused; status consistent and read-only (password hash and container unchanged); verify-role; rotate (new works, old refused, no pending artifact); stale out-of-band password → verify fails, status MISMATCH, rotate recovers; corrupt / missing / foreign-role store fail closed; **runtime**: status starts nothing; DISABLED launch (no gate, no `POSTGRES_*`, readiness without the persistent field, eligible event legacy, no registry row, no session); 13 activation refusals before anything is recreated (missing / corrupt / wrong-password store, V043, SUPERUSER, BYPASSRLS, grant widening, `POSTGRES_USER` / invalid gate / password in the caller, `.env` defining the gate, missing host, modified overlay); preflight read-only; unreachable target fails at readiness; ACTIVATE (role / gate / password recorded, readiness persistent + database healthy, no credential in readiness); eligible event → persistent `ent_<uuid>`, replay → same id (exact), ineligible → legacy; one canonical + one alias; status ENABLED; clean shutdown (exit 0, no registry session left); deactivate → legacy, role and store untouched; **secrets**: no password in any tool output, container / PostgreSQL log, container command line, project file or the temporary root |

**Run history (honest record):** run 1 (89 checks) failed at one point: the first `activate` after the deliberate
unreachable-target case got a non-zero `docker compose up` while the tool still withheld compose's error text, and every
later enabled-mode check cascaded (80 / 89). The runtime tool now shows compose's own error lines (the injected password
scrubbed). Run 2 passed 89 / 89. Because an intermittent failure could falsely "catch" a mutant, every dynamically
attributed mutation records the exact suite checks it failed (its evidence), reviewed below.

**Mutation matrix** (`-MutationMatrix`; the static guard first, the disposable suite when it does not catch; control green
before and after): **28 / 28 caught (21 by the static guard, 7 by the disposable suite with recorded evidence)**, every file restored byte-identically.

| Mutation | Caught by | Evidence (dynamic catches) |
|---|---|---|
| role becomes user-selectable | static guard | — |
| password printed | static guard | — |
| password passed in argv | static guard | — |
| password written to the tracked env | static guard | — |
| credential stored plaintext | static guard | — |
| credential store path points to the repository | static guard (static only by design) | — |
| credential presence auto-enables persistent mode | static guard | — |
| tracked compose enables persistent mode | static guard | — |
| launcher injects orqentra_dev instead of orqentra_resolve | static guard | — |
| SCRAM verification removed | disposable suite | stale out-of-band password no longer fails verify-role; wrong stored password no longer refuses activation |
| role-posture verification removed | disposable suite | BYPASSRLS drift no longer refuses provisioning (SUPERUSER drift is still refused by the column-matrix check: a superuser holds every column privilege) |
| grant verification removed | disposable suite — **SUPERSEDED / NOT AUTHORITATIVE** (indirect; see "S13-5 verification closeout" below: now caught DIRECTLY) | the widened-grant provision was still stopped, by the scram denial probe ("UPDATE a canonical" no longer denied); the recorded failure is the follow-on check (a credential had been stored, so the next provision was refused). The refusal check's pattern also matched the tool's success line — an attribution weakness recorded here |
| V044 / schema gate removed (V043 accepted) | disposable suite | the V043-only database is no longer refused for the V044 reason |
| wrong password accepted | disposable suite | provision / verify / rotate fail on the tool's own wrong-password probe |
| corrupt store accepted (read as absent) | disposable suite | corrupt store, status, and foreign-role store checks |
| status mutates the password | static guard | — |
| status starts the resolver | static guard | — |
| disabled launch injects the DB secret | static guard | — |
| enabled launch omits the activation flag | static guard | — |
| child receives the secret through the command line | static guard | — |
| unknown / null exit code counted as success | static guard (bounded-process self-test) | — |
| timeout does not kill the child tree | static guard (bounded-process self-test, orphan check) | — |
| test touches the real operator credential path | static guard (static only by design: never run dynamically) | — |
| runtime tool applies Flyway | static guard | — |
| activation skips the verify-role preflight | disposable suite | every drift / wrong-store / V043 activation recreated the container instead of refusing first |
| activation does not wait for readiness | static guard | — |
| V044 modified | static guard | — |
| V045 created | static guard | — |

*Matrix run history:* the first matrix attempt was STOPPED by hand. It exposed a defect in the static guard: three of its
regex checks had been corrupted when written (`\b` became a backspace character, `\n` a real newline), so they could
never fail. They were rewritten, each proven against a deliberate mutant, the whole session's files were scanned for
control characters (none elsewhere), and the matrix was re-run unattended: the record above.

**C# (test only):** `EntityRegistryDatabaseAuthorityGuardTests` now asserts the tool / overlay exist with the authority
split (no CREATE ROLE / GRANT in the credential tool, literal role, gate only in the overlay, password interpolated, no owner
role); the event-type fixture gate registers the harness's one seeded connector. 64 / 64.

**Regression (executed):** the S13-4 resolver suite was not re-run (no resolver source changed in this slice); the tooling
guard, bounded-process self-test, C# guard + fixture gate and the disposable harness above were run. **Not executed:** the
API aggregate (one test file changed; its class and the fixture gate were run), the validate / scheduler credential
harnesses (no shared code changed).

### S13-5 verification closeout — grant-verification non-vacuity, DIRECTLY PROVED (2026-10-08)

**Why.** The implementation record's grant-verification mutant was "caught indirectly": the refusal check matched
`'column matrix'`, which the tool's SUCCESS line also prints, and the recorded failure came from a follow-on check (the
direct-login probe, then the next provision). That is not evidence that the least-privilege grant gate itself works. The
same prose-matching weakness affected the posture (`'posture'`) and V043 (`'Flyway V044'`) refusal checks.

**Audit (pinned from the code).** Verifier: `Get-StateFailures` in `scripts/resolve-db-credential.ps1`, the comparison of
the effective column privileges (one read-only owner query, `has_column_privilege` over the three entity tables ×
SELECT / INSERT / UPDATE) with `Get-ExpectedMatrix`, which parses the `RESOLVER COLUMN MATRIX` block of the committed
`orqentra_resolve_grants.sql` (blob == HEAD). Drift = any difference; plus CONNECT / USAGE / no CREATE, no table-level,
other-relation or sequence privilege. Every action that verifies (`provision-password`, `rotate-password`, `verify-role`)
stops through `Assert-Verified` with exit 1 BEFORE any change; `status -IncludeDatabase` reports (exit 0, read-only);
`scripts/resolve-runtime.ps1` preflight / activate run `verify-role` as a child and refuse on its non-zero exit.

**Change (minimal, no behaviour change).** Each verification failure carries one closed, secret-free class and the
refusal ends with `[refusal: CLASS,...]`: `ROLE_ABSENT`, `ROLE_DRIFT`, `GRANT_DRIFT`, `V044_CONTRACT`, `PASSWORD_STATE`.
Exit codes, gate logic and the runtime tool are unchanged. The harness accepts a gate refusal ONLY as a KNOWN non-zero
exit AND the expected class token (`Test-Refusal`; `-OnlyClass` = no other class); prose never counts. Every assertion
records an observation (`refused` / `not-refused` / `unknown`); a gate-removal mutant counts as caught only when its
targeted assertion observes `not-refused` with a known exit, and an unknown child exit is never evidence of any catch.

**The fixture.** One unauthorized privilege outside the committed matrix: `GRANT UPDATE (status) ON
public.entity_canonical TO orqentra_resolve` — a column grant (attacl, so the table-level check is unaffected) that no
direct-login denial probe exercises. Only the column-matrix comparison can see it.

| Gate | Result |
|---|---|
| G (unmutated, 12 checks) | success output never satisfies the matcher (verify-role passes, no token); clean grants → activation preflight PASSED, nothing started; fixture in place with a valid credential (independent scram login) and exact posture; `status` reports exactly `[refusal: GRANT_DRIFT]`, NOT READY, exit 0; **verify-role, rotate-password and the activation preflight each exit non-zero with exactly `[refusal: GRANT_DRIFT]`**; no resolver started; store byte-identical, database password unchanged, no pending file; the drift NOT repaired; committed grant script restores → verify-role and preflight pass again |
| Direct mutation (`$S.Matrix -ne (Get-ExpectedMatrix)` → `$false`; nothing else) | same fixture: verify-role **known exit 0, no class** → targeted assertion "GATE DRIFT WAS NOT REJECTED" → **caught DIRECTLY**; rotate and preflight also passed the drift (the mutant rotated the credential and later activated under drift) — recorded as evidence only, never as the reason |
| Focused run (`-MutationMatrix -MutationFilter 'grant verification removed'`) | **186 / 186**: control suite green, the mutant caught directly, restored byte-identically, static guard and suite green after |
| Full matrix (`-MutationMatrix`) | **240 / 240 checks; 28 / 28 caught** — 21 static guard, 7 disposable suite; of those, three DIRECT: grant verification removed (exit 0, no class), role-posture verification removed (BYPASSRLS: exit 1 from the later scram probe, no `ROLE_DRIFT` — the posture gate did not refuse), V044 / schema gate removed (V043 database refused only as `GRANT_DRIFT`, never `V044_CONTRACT`); the other four (SCRAM removed, wrong password accepted, corrupt store accepted, activation skips verify-role) caught by the suite as before; unknown child exits: 0 in every dynamic run; controls green before and after; every file restored byte-identically (also re-verified by SHA-256 outside the harness) |
| Suite size | 80 checks per suite run (was 67: + 12 G, + 1 "nothing stored" after the grant-drift provision refusal); a plain run is 102 |
| `scripts/test-resolve-tooling-guard.ps1` | **57 / 57** (was 49): closed class set; `Format-Refusal` is the only token producer and is used by `Assert-Verified` and status; the success line carries no token; the harness matches gate refusals by class (never `'column matrix'` / `'posture'` / `'Flyway V044'` / `'did not verify'`), requires a known non-zero exit AND the class, requires exactly `GRANT_DRIFT` for grant drift, and attributes the grant mutant directly. It deliberately does NOT pin the gate comparisons, so their removal must be caught dynamically |
| `scripts/test-bounded-process.ps1` | 8 / 8 (unchanged; the S13-3 null-exit defect does not recur) |

The R-section refusals now also match by class (V043 → `V044_CONTRACT`, SUPERUSER / BYPASSRLS → `ROLE_DRIFT`, grant
drift → exactly `GRANT_DRIFT`); the wrong-stored-password activation refusal matches the child's failure-only line
`Direct login as orqentra_resolve did not prove out` instead of the generic `did not verify`.

**Isolation (re-proved).** Temporary `-StoreDir` only; the operator profile's `.orqentra*` files byte-identical before /
after (fingerprinted by the harness and independently); no `%USERPROFILE%\.orqentra-pg-resolve.xml`; real development
not contacted; live container start times unchanged; V043 / V044 bytes unchanged, no V045.

**Superseded:** the implementation record's grant-verification row ("caught indirectly") is NOT AUTHORITATIVE. **Retained:**
S13-3 corrected evidence 127 / 127 checks, 36 / 36 genuine mutations caught.
### S13-6 — what was proven and how (2026-10-08; entity / proposal API, NOT deployed)

**Rule for the slice:** the API is proved through the real host (routing, JWT validation, policies, controller, validation,
the production repository) against disposable PostgreSQL at the frozen V044 as the literal restricted `orqentra_api`; the
owner identity only seeds fixtures and reads back what was committed (including the columns the API is not granted); the
race against the resolver uses the literal `orqentra_resolve` login. Real development is never contacted.

| Gate | Proves |
|---|---|
| `tests/OrqentraApi.Tests/Entities/EntityEndpointTests.cs` (no database; a recording repository as the tripwire) | 401 on every route; 403 for employee / manager / executive and case-variant roles on every route, real or invented ids, with no lookup; `platform_role=super_admin` and a missing role claim fail closed; analyst reads but cannot decide; the reviewer is the token `sub` and the tenant the token `org` (query parameters ignored); a non-UUID `sub` is 401; `/v1/entities/proposals` is the proposal list; ten impossible entity ids and four impossible proposal ids give the unknown 404 byte-for-byte with no lookup; no PATCH / DELETE / create / merge / graph route; a decision body is 400 with no lookup; 409 mapping; every invalid query (enum, range, format, blank `q`, over-long `q`, cursor of the other list, a cursor smuggling an extra field) refused with the contract code and no lookup; normalized `q` and defaults reach the repository; the exact wire key sets; the PRODUCTION repository with an unreachable database is a fixed 500 on all five routes, never empty / 404 / database text |
| `.../Entities/EntityRegistryCursorTests.cs` | exact round trip for both kinds; URL-safe, no tenant; 14 malformed / foreign / tampered cursors refused; proposal cursors require a canonical lowercase UUID |
| `.../Entities/EntityApiGuardTests.cs` (permanent) | the policy names and exact role sets, registered in the host with the shared requirement; exactly the five routes with their policies (no `:guid`, nothing anonymous); no API source names `evidence_changed`, the alias evidence digest, the fingerprint or the resolver role; the repository's UPDATE statements are exactly the granted columns and it never inserts, deletes or alters; `subject_alias_id` appears once (the lock-order read) and nowhere in DTOs / controller; no cache, Kafka, Redis, graph or HTTP dependency; no connection string or credential in the module |
| `.../Tenancy/EntityRegistryApiRlsTests.cs` (35 real-PostgreSQL cases, fixture `EntityRegistryRlsFixture.cs`) | the restricted role sees nothing without context; list tenant scoping (no query parameter widens it); type / status / normalized-substring filters with `%` and `_` literal; exact item fields; keyset pages complete, duplicate-free and ordered across `created_at` ties (ordinal ids); a cursor from another tenant's row selects only the caller's tenant; proposal pages; detail unknown vs foreign byte-identical 404 with no foreign text; detail fields with no digest / founding / alias id; merged entity as history plus late aliases under the survivor; the 200-alias cap with truncation; proposal summaries, the stale flag and no fingerprint / attribution values; status history and foreign invisibility; the whole merge (target survives, source retired, one-hop re-pointing with `merged_at` kept, aliases moved with founding identity and digest unchanged, both sibling directions superseded `entity_merged` without review metadata, unrelated and terminal rows byte-identical, org B untouched, exactly one ids-only audit row); a body refused with nothing changed and the reviewer from the token; retired and type-mismatched pairs 409 and still rejectable; rejection touching nothing but the review; six terminal × action combinations 409 with the whole org state byte-identical; unknown vs foreign decisions byte-identical 404; approve + approve, approve + reject and reject + reject released together from a held lock (exactly one 200, one 409, one audit, aliases and retirement once); the resolver's evidence-change supersede winning the race (approval 409, nothing merged) and losing it (resolver finds nothing pending; a direct update hits the V044 guard, 23514); an injected audit failure rolls back approve and reject completely as a safe 500; a wrong database password is a safe 500 on every route; the API role's 12 forbidden operations (digest / fingerprint reads, digest / founding / fingerprint writes, `evidence_changed`, DELETE ×3, TRUNCATE, INSERT, CREATE) each refused with 42501 |
| `scripts/test-entity-api-harness.ps1` | the disposable cluster (fresh, loopback-only, per-run passwords), committed bootstraps, Flyway to V044, `orqentra_api` + the committed grant script unmodified (entity section applied), the resolver bootstrap + grants; suites run through `scripts/lib/bounded-process.ps1` (connection strings in the child environment only; an unknown exit is never success or a catch); role surfaces byte-identical before / after; V044 bytes; no V045 |

**Results (2026-10-08):** control 119 / 119 (74 no-database + 35 real-PostgreSQL + 10 S13-2 guard), **0 skipped**.
**Mutation matrix: 36 / 36 caught DIRECTLY**; a catch requires a known non-zero exit AND the mutation's named target test
among the failures, so a compile failure or an unrelated failure never counts. Harness 107 / 107 checks; controls 119 / 119
before and after; no unknown exit; every file restored byte-identically; the four environment mutations (`BYPASSRLS`)
reverted with both role surfaces byte-identical.

| Mutation | Caught directly by |
|---|---|
| EntityRead authorization removed | `ARoleOutsideEntityRead_Is403_OnEveryRoute_ForRealAndInventedIds_WithNoLookup` |
| EntityManage authorization removed | `Analyst_ReadsEverything_ButCannotDecide` |
| cross-tenant entity detail visible (BYPASSRLS + predicate removed) | `EntityDetail_UnknownAndForeign_AreTheSameFixed404` |
| cross-tenant proposal visible (BYPASSRLS + predicate removed) | `ProposalList_StatusFilter_ShowsHistory_AndForeignProposalsAreInvisible` |
| tenant context not established | `EntityList_IsTenantScoped_AndNoQueryParameterWidensIt` |
| unknown vs malformed entity 404 differs | `AnImpossibleEntityId_IsTheUnknown404_WithoutALookup` |
| unknown vs malformed proposal 404 differs | `AnImpossibleProposalId_IsTheUnknown404_WithoutALookup` |
| subject_alias_id leaked | `ProposalList_CarriesSummariesAndTheStaleFlag_AndNeverTheFingerprintOrAttribution` |
| evidence_fingerprint leaked | same (the column is not granted: the read fails) |
| subject_evidence_digest leaked | `EntityDetail_ReturnsOnlyTheContractFields_AndNoEvidenceDigestOrFoundingIdentity` |
| entity route accepts arbitrary text id | `AnImpossibleEntityId_IsTheUnknown404_WithoutALookup` |
| proposals route captured by the dynamic route | `Proposals_IsTheProposalList_NeverAnEntityId` |
| cursor page bound removed | `InvalidQueries_AreRefusedWithTheContractCodes_WithoutALookup` |
| cursor tenant value trusted (smuggled fields accepted) | `ACursorFromTheOtherList_OrCarryingAnyExtraField_IsRefused` |
| proposal terminal check removed (approve) | `ATerminalProposal_IsImmutable_Every409LeavesItByteIdentical` |
| FOR UPDATE proposal lock removed | `TwoConcurrentDecisions_ExactlyOneWins_TheOtherIs409` |
| target-survives rule reversed | `Approve_RunsTheWholeMergeTransaction_TargetSurvives_AndTouchesNothingElse` |
| source aliases not moved | same |
| founding_canonical_id changed during merge | same |
| source canonical not retired | same |
| merged_into_id wrong | same |
| one-hop predecessor not re-pointed | same |
| sibling obsolete proposal remains pending | same |
| API uses evidence_changed | same |
| rejected row later mutated (reject terminal check removed) | `ATerminalProposal_IsImmutable_Every409LeavesItByteIdentical` |
| superseded row approved (both API checks removed; V044 guard final) | same |
| reviewed_by accepted from the request (body accepted) | `ADecisionBody_Is400_AndNeverReachesTheRepository` |
| audit removed | `Approve_RunsTheWholeMergeTransaction_TargetSurvives_AndTouchesNothingElse` |
| audit failure still commits | `AnAuditFailure_RollsTheWholeDecisionBack_AndIsASafe500` |
| approve / reject race permits two successes | `TwoConcurrentDecisions_ExactlyOneWins_TheOtherIs409` |
| DB failure becomes 404 | `TheRealRepository_WithAnUnreachableDatabase_IsASafe500_NeverEmptyOr404` |
| DB failure becomes an empty list | same |
| raw PostgreSQL error returned | same |
| V044 modified | `V044_IsFrozen_AndIsTheHighestMigration` |
| V045 created | same |
| live connection / config added | `TheEntityModule_CarriesNoConnectionStringOrCredential_AndConnectsOnlyThroughConfiguration` |

**Regression (executed):** `-FullTenancy`: every real-PostgreSQL Tenancy suite on the same V044 database, 427 passed / 0
failed / 38 skipped (Vault-gated). The first run failed one precondition only: `DeclarationReplacementRlsTests` pinned the
database head to V042 / V043; it now also accepts V044 (which, like V043, grants the API nothing on the history table), and
every privilege assertion is unchanged. The API aggregate (`dotnet test`, no database) 4449 passed / 0 failed / 503
infrastructure-gated skips; its first run failed only the connector fixture gate, which now registers
`EntityRegistryRlsFixture.cs` (one valid Odoo declaration). **Not executed:** the resolver suites (no resolver file
changed), the frontend and browser suites (no frontend change), the IAM suites (no IAM change).

**Retained evidence (unchanged):** S13-3 127 / 127 checks, 36 / 36 genuine mutations; S13-5 240 / 240 checks, 28 / 28
mutations with the direct `GRANT_DRIFT` catch.

### S13-7 — what was proven and how (2026-10-09; Entities / Merge Review UI, frontend only, NOT deployed)

**Rule for the slice:** frontend proof only. Vitest (jsdom) drives the page against a mocked entity client; Playwright
drives real Chromium against the existing fail-closed mocked network (`browser/harness.ts`) with a synthetic, stateful
`browser/entityWorld.ts` behind the five S13-6 routes. No API, IAM, PostgreSQL, resolver, Kafka, Redis or Vault is
started or contacted; the real cross-service proof is S13-8's. Mocked responses deliberately carry sentinel values for
`evidence_fingerprint`, `subject_evidence_digest`, `subject_alias_id` and a connector secret, and the tests prove none of
them reaches the DOM, the console or browser storage.

| Gate | Proves |
|---|---|
| `src/__tests__/pages/EntitiesPage.test.tsx` (44) | roles: manager / executive / employee / unknown get a no-access state and no request; analyst reads list + queue with no actions; admin gets both actions. List: default `status=active`, safe columns, frozen type vocabulary, server-side `q` (debounced), Clear filters, verbatim opaque cursor, de-duplicated append, no total, filter change discards pages + cursor, late answers dropped, separate empty states, safe list / load-more errors. Detail: aliases, no sentinel, truncation copy, merged history + explicit survivor + Back, neutral 404, Retry. Queue: pending default, direction / survivor / score + band / origin, read-only approved / rejected / superseded (reason copy), terminal row in the pending list stays read-only, stale → Reject only, empty states, safe error. Approve / reject: direction copy, Cancel sends nothing and precedes confirm, one request under triple click, not optimistic, success re-reads (approve also re-reads entities; reject does not), 409 / 404 re-read with their messages, 5xx / network / 403 keep the dialog and the proposal |
| `src/__tests__/services/entitiesApi.test.ts` (12) | paths and parameters (no organization id, cursor verbatim), envelope unwrapping without a total, error = status + stable code only (never server text), bodiless POST with no `Content-Type`, 409 typed, network failure propagates |
| `src/__tests__/auth/entityPermissions.test.ts` (16) | EntityRead = admin, analyst; EntityManage = admin; whole V028 vocabulary; fail closed on case / whitespace / unknown / `super_admin` |
| `src/__tests__/layouts/EntitiesNavigation.test.tsx` (10) | sidebar + global-search shortcut offered only to admin / analyst; a platform operator who is an organization employee is not |
| `src/__tests__/entities/entityContractGuard.test.ts` (11, permanent) | no internal field name in any entity source; the public types carry exactly the S13-6 fields; the client has exactly the five routes, GET + bodiless POST, five exported methods; no other module calls `/v1/entities`; no cursor decoding; no storage / console / cookie / beacon; no matching algorithm or entity-edit method; no graph file, component or library and an unchanged dependency list; the S13-6 controller and DTO file hashes pinned; V043 / V044 hashes pinned and V044 the highest migration |
| `browser/entities.pw.ts` (23 x desktop 1440x900 + tablet 1024x768 = 46) | admin / analyst nav + functional page; manager / executive / employee: no nav, no-access page, zero entity requests; mouse and keyboard-only (Tab, Enter, Space, Escape) detail with settled focus return; merged history → survivor → Back; Load more + no total + filter reset; `q` search; analyst read-only across all statuses; admin direction-safe actions and read-only history; approve dialog title / survivor copy, initial focus on Cancel, focus trap, Escape and Cancel focus return, no POST; approve success under a held response (one bodiless POST despite click + forced click + Enter, still pending in flight, removed after the re-read, focus on the next proposal, entity list re-read, approved history read-only); 409 / 5xx / network / 404; reject cancel focus, double-click one POST, history; reject 409; stale Reject-only; side-by-side on desktop vs stacked on tablet with hittable actions and no horizontal overflow; sentinel absence; the harness refuses and records an invented graph route and an outside host; `expectCleanModalHistory` (never two dialogs, focus never outside an open modal or on BODY) after every test; zero unexpected requests (fixture teardown) |
| `scripts/test-entity-ui-mutation-harness.ps1` | controls before / after, then each mutation applied (find text exactly once), ONE runner, CAUGHT only with a known non-zero exit AND the named target test failed; byte-identical restore verified by SHA-256; created files removed and verified |

**Harness change:** `browser/harness.ts` gained `MockReply.abort` — an explicit, recorded network failure for a request the
test registered (the network-failure proofs). Unregistered requests are still aborted, recorded and fail the test.

**Results (2026-10-09):** S13-7 Vitest 93 / 93 (5 files); S13-7 Playwright 46 / 46. **Mutation matrix:** **32 / 32 caught DIRECTLY** (a catch requires a known non-zero exit AND the named target test among the failures; harness 73 / 73 checks; controls 93 Vitest + 46 Playwright green before and after; no unknown or timed-out child exit; every file restored byte-identically, created files removed and verified)

| Mutation | Caught directly by |
|---|---|
| Entities nav visible to an unauthorized role | `EntitiesNavigation` › manager does not see Entities in the sidebar |
| Entities global-search shortcut offered to an unauthorized role | `EntitiesNavigation` › global search … to manager: false |
| unauthorized role gets the functional page | `EntitiesPage` › manager gets no functional entity surface and no request |
| analyst receives approve button | `EntitiesPage` › analyst reads the list and the queue, with no approve / reject controls |
| admin approve button removed | `EntitiesPage` › admin gets Approve and Reject on every pending proposal |
| stale proposal offers Approve | `EntitiesPage` › a stale pending proposal offers Reject only |
| terminal proposal receives action controls | `EntitiesPage` › approved history is read-only |
| source / target swapped (alphabetical UI sort) | `EntitiesPage` › defaults to pending and shows direction, survivor, … |
| target-survives copy removed | `EntitiesPage` › approve states the direction and the survivor explicitly |
| approve optimistic before response | `EntitiesPage` › approve one request only, nothing final until the server answers |
| reject optimistic before response | `EntitiesPage` › reject one request, not optimistic, then a re-read |
| double click sends two POSTs (guard + busy removed) | `EntitiesPage` › approve one request only, … |
| approve sends a request body | `entitiesApi` › decisions approve is one bodiless POST to its route |
| 409 treated as successful merge | `EntitiesPage` › approve 409 refreshes … and is not a success |
| 409 leaves stale actions active (no re-read) | `EntitiesPage` › 409 with a still-stale client row: … stale actions are gone |
| 5xx removes proposal | `EntitiesPage` › approve 5xx keeps the dialog and the proposal unchanged |
| network failure marks proposal terminal | `EntitiesPage` › approve network keeps the dialog and the proposal unchanged |
| proposal history hidden entirely | `EntitiesPage` › approved history is read-only |
| internal fingerprint rendered (dynamic key, evades the static guard) | `EntitiesPage` › defaults to pending … (sentinel absent) |
| subject_alias_id added to the public type | `entityContractGuard` › the public types carry exactly the S13-6 fields |
| subject_evidence_digest rendered (dynamic key) | `EntitiesPage` › detail opens from the row, renders aliases and never an internal field |
| entity cursor decoded / trusted | `EntitiesPage` › Load more sends the opaque cursor verbatim … |
| page count shown as total | `EntitiesPage` › Load more … shows no total |
| filter change keeps stale cursor pages | `EntitiesPage` › a filter change discards loaded pages and the old cursor |
| detail drawer close loses focus | Playwright › entity list → detail (mouse) → aliases → close returns focus to the row |
| confirmation cancel loses focus | Playwright › approve dialog: … Escape and Cancel return focus, no request |
| tablet hides proposal actions | Playwright [tablet] › layout: … actions and rows stay reachable |
| browser mock silently answers unexpected network | Playwright › harness: an unregistered request … is refused and recorded |
| graph UI added | `entityContractGuard` › no graph UI |
| backend / API production changed | `entityContractGuard` › the S13-6 backend contract the UI consumes is unchanged |
| V044 modified | `entityContractGuard` › V043 and V044 are frozen and V045 does not exist |
| V045 created | same |

**Harness defects found and fixed during the proof (recorded, not hidden):** the first full run reported 30 / 32. Two
focus mutations replaced a whole `if` line and orphaned its `else` (a syntax error, so every test failed; the harness
correctly refused to count it); the tablet target was matched with PowerShell `-like`, which reads `[chromium-tablet]` as
a wildcard class; and the Playwright JSON was read as ANSI, mangling `→` in a test name. After the fixes (valid mutation
text, literal `.Contains`, UTF-8 report decoding) the authoritative full rerun is the 32 / 32 above.

**Regression (executed):** Vitest aggregate (known-hanging `GlobalSearch.test.tsx` excluded, per the standing convention)
**914 / 914 in 54 files**; the clean baseline at `7e1f792` is 821 / 821 in 49 files, so S13-7 adds exactly 93 tests and
changes no existing outcome. `GlobalSearch.test.tsx` still hangs, identically at the baseline and with S13-7 (both killed
at the 150 s bound; S13-7 touched `useGlobalSearch.ts`, whose new role filter is covered by `EntitiesNavigation.test.tsx`).
Full Playwright suite (all `*.pw.ts`, both projects) **78 / 78**. `tsc --noEmit`: the same 9 pre-existing errors as the
baseline (`TopCommandBar.test.tsx` x6, `GlobalSearchBox.tsx`, `OdooActionRow.tsx`, `EventsPage.tsx`), none in S13-7 code;
`pnpm build` (`tsc && vite build`) therefore fails at the baseline and now for the same reasons; `vite build` alone
succeeds. **Not executed:** the S13-6 PostgreSQL harness and any backend / resolver suite — no backend, resolver,
connector, migration or grant file changed (the contract guard pins the consumed controller and DTO files).

**Retained evidence (unchanged):** S13-6 API aggregate 4449 / 0 failed / 503 infrastructure-gated skips; V044 Tenancy 427 /
0 / 38 Vault-gated skips; mutation 36 / 36, harness 107 / 107, controls 119 / 119 before and after. S13-3 127 / 127 checks,
36 / 36 mutations; S13-5 240 / 240 checks, 28 / 28 mutations with the direct `GRANT_DRIFT` catch.

### S13-8 — what was proven and how (2026-10-10; disposable cross-service E2E, nothing live)

**Rule for the slice:** a verification slice. It proves the Step 13 path across its REAL boundaries on disposable
infrastructure and changes NO production code: the static cross-slice guard (`scripts/test-entity-registry-e2e-guard.ps1`)
pins every S13-1 … S13-7 contract file plus V043 / V044, and fails if any tracked or untracked production file differs
from HEAD. Real development is never contacted; the live containers and the operator's credential stores are only
fingerprinted (read-only) before and after.

**What is real (`scripts/test-entity-registry-e2e-harness.ps1`, stack operations in `scripts/test-support/entity-e2e-stack.ps1`):**

- **PostgreSQL 16:** the committed fence + scheduler bootstraps; Flyway V001 → the frozen V044 (and a V001 → V043 database
  for the refusal); `orqentra_api` created exactly as the operator step + the committed `orqentra_api_grants.sql`; the
  committed `orqentra_resolve` bootstrap + grants. Both roles NOSUPERUSER NOBYPASSRLS; FORCE RLS on the three entity
  tables (checked).
- **Kafka (KRaft cp-kafka 7.6.1, auto-create off) and Redis 7 (per-run password):** one per-run compose project in a
  temporary directory; every port bound to 127.0.0.1 on a non-development port (PostgreSQL 55447, Kafka 59197, Redis 56387,
  resolver health 3398, API 55482, Vite 5197).
- **Resolver:** the REAL `orqentra-resolve` image (built per run as `orqentra-resolve-s138test:local`), provisioned with the
  real `scripts/resolve-db-credential.ps1` into a TEMPORARY DPAPI store and activated ONLY by the real
  `scripts/resolve-runtime.ps1 -Action activate`. Proved: credential presence alone leaves it legacy (no gate, no database
  user, no session); activation preflight against a V043-only database refuses with `[refusal: V044_CONTRACT]`; after
  activation the container records `POSTGRES_USER=orqentra_resolve` and the gate, and `/health/ready` reports
  `entity_registry_persistent` and `entity_registry_database_healthy`.
- **API:** the REAL `OrqentraApi` build as a child process, `ASPNETCORE_ENVIRONMENT=Production`, connection string as the
  literal `orqentra_api`, JWT validation against a PER-RUN RSA public key (the private half signs the test principals:
  RS256, issuer, `aud` [orqentra-api, orqentra-iam], `token_use=user`, `sub` / `org` / `role`). Every dependency the entity
  routes do not use points at an address that reaches nothing. No authentication bypass exists or was added.
- **Browser:** `apps/web-dashboard/e2e` (Playwright / Chromium, its own Vite, desktop 1440x900 + tablet 1024x768). The
  dashboard's API base URL is the real disposable API; the fail-closed gate (`e2e/support/network.ts`) FORWARDS every
  allowed request unchanged to it (method, path, query, Authorization, body) and returns the real status and body, adding
  only CORS headers (the API's CORS policy is Development-only for the operator's 5174 port; S13-8 changes no production
  configuration). IAM's refresh is answered with a properly signed per-run token. The five entity routes are never mocked;
  any other request is aborted, recorded and fails the test.
- **S13-1 subject contract:** the validated payloads come from `apps/web-dashboard/e2e/fixtures/odoo-entity-subjects.json`,
  which `EntityRegistryE2eFixtureTests` (OrqentraApi.Tests) requires to be byte-identical to what the REGISTERED Odoo
  adapters produce for the fixture records (`MapRecord`), with the pre-S13-1 bytes (`MapRecordCore`) alongside. A carrier
  rename, a catalog change or a hand edit fails it. No production hook. Events enter at `orqentra.pipeline.validated` with
  the five-header envelope and ingest's own `generateIdempotencyKey`.

**The scenarios (`apps/web-dashboard/e2e/entity-registry.e2e.pw.ts`, one serial suite; the registry is reset per invocation):**

| Group | Proves |
|---|---|
| G0 | the gate refuses and records an invented API path, a real-development port and an outside host |
| G1 | `res.partner` → one persistent `party` canonical + one exact alias (`created`, founding = canonical), emitted on the REAL resolved topic (`proposed` / `new`); the real API lists it; the real browser renders list, detail and alias provenance (Odoo, `res.partner`, source id, Created, short connector id) with no internal value in DOM, storage, console or forwarded responses; the SAME event replayed → the same canonical, `exact` / `resolved`, counts unchanged (at-least-once, not exactly-once); `product.template` → a `product` canonical (API + browser type filter); `product.product` (no carriers) → legacy `ent_proposed_*`, type `unknown`, no registry row, nothing in the API; the S13-1 cutover rehearsal (below) |
| G2 | same source system / model / id on two connectors → two distinct canonicals and alias rows; "Acme Trading GmbH" (connector A2) auto-links to "Acme Trading" (A1): one canonical, two aliases (`auto_linked`), no proposal, `fuzzy` / `resolved`, `similarity` = the pinned Jaro-Winkler 0.9411764705882353 while `pg_trgm` scores the pair 0.7222 — the decision is the application scorer's |
| G3 | proposal band: "Green Harbor Foods" (S) vs "Blue Harbor Foods" (T), Jaro-Winkler 0.7718643012760661 → the event carries S (`proposed` / `unresolved`), one pending S → T (`canonical_birth`); U "Green Harbour Foods" and V "Green Harbor Food" (same connector, 0.989 to S) → pending U → S and V → S; the analyst (real API + browser) reads list, detail, queue and history with NO action control, and a direct analyst approve is 403; a manager gets no navigation, a no-access page, zero entity requests and 403 (no token: 401); V → S approved through the real API (another actor), then the admin approves S → T IN THE BROWSER: SOURCE / TARGET labels and "Target · survives", score with band, origin, exact dialog copy; the POST is held at the gate and the UI shows no success while PostgreSQL still says pending; one bodiless POST (200); then: proposal approved, T active, S merged into T, V re-pointed to T (one hop), aliases 1300 / 1301 / 1303 all on T with founding T / S / V unchanged, U → S superseded (`entity_merged`), one `entity.merge_proposal.approved` audit row (actor, survivor / retired ids; no name, source id or digest); the browser shows approved and superseded history read-only and S as merged history → T; replaying S's event with NO cache → T through PostgreSQL (S never emitted, nothing new, no pair proposal); replaying V's event with V still CACHED → T, and the cache converges to T |
| G4 | Kestral Paper Mill → Kestrel Paper (0.8929) pending; rejected IN THE BROWSER (one bodiless POST 200): rejected, both active, alias rows identical, one `entity.merge_proposal.rejected` audit row; the same evidence replayed → the same canonical, no new proposal; the renamed source record ("Kestral Paper Mills", still 0.8859) → exactly one new pending (`evidence_change`), the rejected row byte-identical; the browser labels it "Re-proposed after a source-name change" |
| G5 | a REAL 409: the admin opens Approve on L → O (Orion, 0.9060); the resolver, given the renamed record "Orion Fright Lines Co" (0.8853), supersedes it (`evidence_changed`) and creates the replacement; the browser's confirm gets the real 409 `ENTITY_MERGE_CONFLICT`: "This proposal is no longer pending. The list has been refreshed.", no success copy, the stale card gone, the replacement shown, focus not on BODY, never retried, nothing merged; the superseded row is read-only history |
| G6 | org B: the same Odoo record (B1 / 1001) is a different canonical; B's own proposal; the real API: A and B each see only themselves (entities and proposals); a foreign entity id and a foreign proposal id return the SAME error body as an unknown id (404); a cursor minted in B's list selects only A's rows for A; a decision body naming B is refused (400); the browser: B's admin sees exactly B's three rows and one proposal; A's admin sees no B row, name or id |
| G7 | PostgreSQL stopped after admission: the resolver reports `entity_registry_database_healthy: false`, publishes nothing, does NOT fall back to the legacy resolver, holds the offset; after the restart exactly one persistent canonical / alias and one output; the real API answers each stale pooled connection with a safe 500 once, then recovers on its own; Redis stopped: the entity decision still commits through PostgreSQL, routing (the existing Redis dependency) holds publication, after recovery the same canonical; the resolved topic deleted for 60 s (longer than KafkaJS's retry budget): the decision commits, the publish GENUINELY fails, the offset is held, redelivery after re-creation → the same canonical, one alias, one publish |
| G8 | the exact final state (full run only) |
| tablet | a real pending proposal stacks SOURCE above TARGET with "will be merged into" and "Target · survives"; Approve / Reject hittable; no horizontal overflow |

**Final state (asserted; matches the designed fixtures):** org A — 16 canonicals (14 active, 2 merged), 17 aliases,
proposals 2 pending / 2 approved / 1 rejected / 2 superseded, 3 entity audit rows; org B — 3 canonicals (3 active),
3 aliases, 1 pending, 0 audit rows.

**Name vectors** (the resolver's own `jaroWinkler` over `entityNameKey`; every cross-family pair is below 0.70):
acme trading / acme trading gmbh 0.9412 (auto-link); blue harbor foods / green harbor foods 0.7719, / green harbour foods
0.7582; green harbor foods / green harbour foods 0.9895, / green harbor food 0.9889; kestrel paper / kestral paper mill
0.8929, / kestral paper mills 0.8859; orion freight / orion fright lines 0.9060, / orion fright lines co 0.8853;
juniper textiles / jupiter textiles 0.8867.

**S13-1 cutover rehearsal (G1.6, nothing live):** for the same synthetic Odoo record, ingest's own `generateIdempotencyKey`
over the pre-S13-1 payload and over the payload with the two carriers gives DIFFERENT keys (`partner_northwind`
58457e17… → da7523ea…, `template_bracket` ec395e28… → b00eb368…); the only payload difference is the two carriers; an
ineligible record (`product.product`) keeps its key. This quantifies the known S13-9 effect (the first post-cutover
delivery of an already-ingested eligible record carries a new idempotency key); the algorithm is unchanged and the S13-9
cutover gate stays.

**Observation recorded (no change made):** when `GET /v1/organizations/me` fails at page load, the dashboard's data hooks
(the app-wide pattern S13-7 followed) wait for the organization and the Entities page stays in its loading state instead
of showing an error. Seen once after the PostgreSQL restart (a stale pooled connection's single 500). A frontend
resilience gap, not a Step 13 contract defect; left for a separately authorized UI change.

**Harness non-vacuity:** **28 / 28 counted mutants caught DIRECTLY** (a catch = a known outcome AND the named target failing; a rebuild that does not apply is never a catch), across two Docker-healthy runs on fresh disposable stacks: run A (2026-10-10) 25 of the 28 — the other three did not APPLY there and were not counted (see the defects below); run B (2026-10-11, the three repaired mutants only) 3 / 3. CONTROL 29 / 29 Playwright before and after the matrix in both runs; every file restored byte-identically; no unknown or timed-out child exit counted.

| Mutation | Caught directly by |
|---|---|
| replay creates a second canonical (resolver: exact path skipped) | G1.3 |
| multi-connector identity collapses (resolver: connector predicate dropped) | G2.1 |
| auto-link produces a proposal (matching policy) | G2.2 |
| proposal band emits the target candidate instead of the subject canonical | G3.1 |
| stale cache emits the retired source (no PostgreSQL survivor validation) | G3.7 |
| analyst can POST approve (EntityManage removed) | G3.2 |
| approval does not move aliases | G3.4 |
| approval changes founding_canonical_id | G3.4 |
| rejection changes entity state (reject runs the merge) | G4.2 |
| tenant A sees tenant B (orqentra_api BYPASSRLS + list predicate removed) | G6.2 |
| browser proposal direction swapped (alphabetical UI sort) | G3.4 |
| 409 treated as success in the real-browser E2E | G5.2 |
| real browser entity routes mocked instead of hitting the disposable API | G1.2 |
| unexpected external network permitted by the gate | G0.1 |
| validated fixture hand-authored with the wrong carrier name | `EntityRegistryE2eFixtureTests` (parity) |
| S13-1 party carrier drifts (C# carrier name) | same |
| S13-1 product carrier drifts (product.template no longer product) | same |
| V044 modified | static guard: V044 frozen bytes |
| V045 created | static guard: V044 is the highest migration |
| production source modified by S13-8 | static guard: production source unchanged against HEAD |
| graph UI added | static guard: S13-7 no DependencyGraph |
| resolver persistent activation omitted | RESOLVER IDENTITY |
| resolver application runs as the owner (overlay owner substitution) | RESOLVER IDENTITY (the reviewed-overlay refusal leaves it unactivated) |
| API application runs as the owner | API IDENTITY |
| V043 accepted as registry-ready (the S13-5 V044 gate removed) | V043 REFUSAL |
| unknown / null process exit counted as success | RUNNER CONTRACT |
| cleanup leaves a labelled network | CLEANUP SELF-TEST |
| real operator credential path used (static only; never executed) | CREDENTIAL ISOLATION (static) |

**Equivalent, excluded (documented, not counted):** "the resolver follows no merged → survivor hop" (`activeCanonical`
returns the merged canonical). Applied in the 2026-10-10 run: the whole G3 group still passed (exit 0). The S13-6 approval
moves every source alias and re-points predecessors onto the survivor, and the cache confirmation re-reads by source
identity, so after a REAL merge that hop is unreachable. "The resolver emits the retired source" is reachable only through
the stale cache (G3.7) or an approval that leaves aliases behind (G3.4); both are counted. The hop itself stays proved by
the S13-4 mounted E2E with seeded state.

**Harness defects found and fixed while proving (recorded, not hidden):** the mutation writer detected a byte-order mark
with a culture-sensitive `String.StartsWith`, which matches U+FEFF on EVERY string — it dropped each file's first
character and wrote a BOM, so every resolver mutant failed to build (the harness correctly counted none of them); fixed
with an ordinal check. The first "multi-connector" mutant read `entity_aliases.source_system`, on which `orqentra_resolve`
has no SELECT (S13-2 column grants) — it failed closed at startup and could never be a catch; redefined as dropping the
connector predicate. The first stale-cache mutant did not compile (its early return narrowed the cache hint to `never`);
made non-narrowing. A gate teardown race (a boot request still being forwarded when a short test ended was reported
against the next test) was fixed with `page.unrouteAll({ behavior: 'ignoreErrors' })` in the fixture teardown. Every
non-application was reported as NOT a catch; none was counted.

**Process / isolation (every run):** every child through `scripts/lib/bounded-process.ps1` (an unknown exit or a timeout is
never success; a timeout kills the tree — both proved by the RUNNER CONTRACT self-check); cleanup in `finally` (proved by
a labelled container / network CLEANUP SELF-TEST); checked after every run: no labelled container, network or image, no listener
on the six harness ports, the temporary root (DPAPI store, JWT keys, API build, compose project) removed, the operator
stores byte-identical (see the operator-activity note below), no `$HOME/.orqentra-pg-resolve.xml`, the live containers' ids / start times / restart counts
unchanged, and the static guard green. A `-Hold` debugging option keeps the stack up, its coordinates only in the
temporary root.

**Frontend baseline (unchanged, retained honestly):** Vitest 914 / 914 with the known-hanging `GlobalSearch.test.tsx`
excluded (it still hangs, unchanged); default Playwright suite 78 / 78; `vite build` passes; `tsc` shows the same 9
pre-existing baseline errors and none in S13-8 files; `pnpm build` fails at the baseline for those same 9.

**Later runs and environment (2026-10-11, recorded honestly):** three further full attempts each passed CONTROL 29 / 29
with the FINAL suite (including the G3.1 cache-precondition wait and the gate teardown fix), and every mutant they evaluated
on a proven baseline was caught (replay, multi-connector, auto-link, proposal band) — but none completed. The 16 GB host
starved Docker's VM (the engine returned 500s; WSL hung), and after a build-cache prune the Docker daemon could not reach
Docker Hub through Docker Desktop's proxy (TLS handshake timeouts) to fetch the Dockerfile syntax frontend that every
resolver rebuild needs. The harness was hardened from them: bounded rebuild retries; a Docker-responsiveness gate before
every mutant; a proven-unmutated-baseline requirement before every mutant and before the after-matrix CONTROL, with dirty
tracking (a component built from mutated source is never treated as the baseline until a clean rebuild succeeds — added
last: parse- and anchor-checked, not yet exercised by a complete run); disposable cleanup removing anonymous volumes
(`rm -f -v`); Playwright error text in failure output. With the operator's approval the live development containers were
stopped for those attempts and restarted afterwards (the same 12, no data removed), Docker's build cache (17.6 GB) and
unused anonymous volumes (143.6 GB, mostly leftovers of disposable test containers; every live-stack volume verified
intact) were pruned, and WSL / Docker Desktop were restarted. The operator chose to accept the run A + run B evidence.
**Operating note:** on a 16 GB host, run this harness with the live development stack stopped.

**Operator activity during runs (recorded):** the strict "operator credential stores byte-identical" check failed in two
runs: `.orqentra-vault-mfa-state.xml` / `.orqentra-vault-api-state.xml` were rewritten at 2026-10-10 19:26–19:28 and
2026-10-11 02:36, exactly when the operator's own `scripts/start-local-dev.ps1` (state files 19:27–19:28) and
`scripts/run-iam-local.ps1` (process started 02:30:52) ran — their Vault bootstrap writes those files. No S13-8 file
references that tooling (static grep: harness, guard, stack library, matrix, driver, the S13-5 tools); runs without
concurrent operator activity pass the check. The check stays strict and now names the changed store.

**Incident recorded:** the S13-7 baseline comparison removed a temporary git worktree whose `node_modules` was a symlink;
`git worktree remove --force` followed it and emptied the dashboard's packages in the shared pnpm virtual store (no tracked
file changed). Found by S13-8's first browser run; repaired with `pnpm install --frozen-lockfile --offline
--ignore-scripts` (relinked from the local store; lockfile unchanged). Separately, Docker Desktop restarted on its own at
2026-10-10 17:03 local (before any S13-8 stack existed), restarting the live development containers; every S13-8 run's
before / after snapshot of them was identical.

**Retained evidence (unchanged):** S13-7 Vitest 93 / 93, Playwright 46 / 46, mutation 32 / 32; S13-6 API aggregate
4449 / 0 / 503 skips, V044 Tenancy 427 / 0 / 38, mutation 36 / 36, harness 107 / 107, controls 119 / 119; S13-3 127 / 127,
36 / 36; S13-5 240 / 240, 28 / 28.

### S13-9A — real-development cutover preflight evidence (2026-10-11; read only, no test code)

A go / no-go gate, not a test slice: no test, harness or production file changed. Evidence (full record in
`docs/03_BACKEND_RULES.md` → "S13-9A"):

- **Database preconditions:** head 043 / 0 failed / no 044 row; Flyway `validate` (pending ignored) 45 validated; entity
  tables 0 / 0 / 0; FORCE RLS on all three; pg_trgm 1.6 already in `public`; migration identity SUPERUSER + BYPASSRLS.
- **Backup / restore rehearsal:** `pg_dump -Fc` 608,765 bytes (SHA-256 `8c830b2f…6185`) restored into a disposable
  `--network none` `postgres:16-alpine`; fingerprint identical to live (head, 30 tables, 2,665 rows, row-count digest
  `f3297d9f…`, 26 FORCE-RLS tables, 27 policies, pg_trgm). **Procedure amendment proven by the first attempt's failure:**
  after V043 the disposable cluster needs `CREATE ROLE orqentra_scheduler NOLOGIN` before `pg_restore` (V043's policy
  names it). A fresh backup and restore proof are still REQUIRED in S13-9B; this rehearsal dump was deleted.
- **Artifact proof builds (non-live outputs):** resolver image from HEAD exit 0 (160 s; persistent-registry code present;
  proof tag removed); API `dotnet build -c Release` from HEAD exit 0 / 0 errors / 2 pre-existing warnings into a scratch
  directory. Frontend not rebuilt; no production source changed since `6625c4f`.
- **Resource observation (a gate for S13-9B):** after the proof image was built, Docker Desktop's `docker-scout` held
  3.8 GB, host free memory fell to 1.6 GB and the API build took 95 minutes; free memory returned to 5.7 GB when it exited.
  Build one artifact at a time, with ≥ 4 GB free and no `docker-scout` running; no disposable stack beside the cutover.
- **Stability:** the 12 live containers kept identical start times and restart counts from the first to the last check;
  the operator stores were byte-identical before, during and after.

**S13-8 evidence qualification retained (not rewritten):** 28 / 28 counted mutations caught directly across the
operator-accepted run A + run B; CONTROL 29 / 29 before and after both runs; static guards 43 / 43. There was no single
final complete harness invocation with exit 0, and the final dirty-state guard was parse / anchor checked, not exercised by
a complete run. S13-9A did not rerun S13-8 (that would need the live stack stopped).

**Frontend baseline debt retained:** Vitest 914 / 914, Playwright 78 / 78, `vite build` PASS, 9 pre-existing `tsc` errors
(so `pnpm build` fails at the baseline), `GlobalSearch.test.tsx` hang by the established convention. S13-9 does not depend
on repository TypeScript being clean.

### S13-9B1 — live cutover verification evidence (2026-10-11; operational, no test code)

No test, harness or production file changed. Every gate was a direct live check (record: `docs/03_BACKEND_RULES.md` →
"S13-9B1"): restore proof of the fresh pre-V044 backup (one network-less PostgreSQL, the amended placeholder-role
procedure, fingerprint identical); Flyway pre / post `validate` (45); a catalog proof of every V044 authority object; the
committed resolver bootstrap / grant results read back from the catalog; the API grant diff (non-entity identical, entity
columns exactly S13-2); the S13-5 tools' own proofs (`provision-password`, `verify-role`, `status -IncludeDatabase`,
`resolve-runtime.ps1 -Action preflight` / `activate`), each exit 0; `/health/ready` with both registry fields true; a
2-minute stability window (restart count 0, one consumer member on 3 partitions, lag 0, other containers unchanged).
**Resource discipline held:** one build, one restore container, no parallel heavy work; the post-build `docker-scout` spike
(1.9 GB free) was waited out (bounded) before the backup. No live entity smoke ran (that is S13-9B2); entity tables 0 / 0 / 0.

### S13-9B2A — live application activation evidence (2026-10-12; operational, no test code)

No test, harness or production file changed, and no heavy suite ran (no Vitest / Playwright aggregate, no `pnpm build`,
no disposable stack). Evidence (record: `docs/03_BACKEND_RULES.md` → "S13-9B2A"): the overnight-sleep stop attributed from
the Windows System log (event 42 at 00:58:58 local) and container finish times; the approved `docker start` restart with
the resolver's persistent configuration read back; Vault, DB, Kafka and barrier re-verified; IAM / API health and
readiness; the API's HEAD ProductVersion and entity types; anonymous 401s (with the default-deny caveat); Polling-off
proofs (no scheduler probe, no scheduler session or advisory lock, run counts 147 / 0 unchanged); the frontend served
module set and runtime URLs; a 5-minute two-snapshot stability diff with zero differences. Memory gates were enforced at
every heavy step (Chrome closed by the operator before the builds; a bounded wait before the frontend).

### S13-9B2B — live business-flow smoke evidence (2026-10-12; operational, no test code)

No test, harness or production file changed; no build and no heavy suite ran. Evidence (record: `docs/03_BACKEND_RULES.md`
→ "S13-9B2B"): two operator edits of one existing `res.partner` (id 9) and two manual syncs, each dispatching exactly that
record; the resolved events read field-by-field without payload (`new` / `proposed` → `ent_818a2d02-…03cc`, then
`resolved` / `exact` → the same id; differing source idempotency keys); catalog proof of the registry after each step
(1 / 1 / 0); operator-observed admin / analyst / manager UI; the analyst's direct 403; the Polling relaunch's readiness
(`scheduler_database_verified`) and two successful scheduled ticks; a 6-minute two-snapshot stability diff with zero
differences; DLQ, lag and barrier unchanged throughout. The live smoke proves the canonical-stability success gate frozen
in S13-9A. **Graph work (S13-G) remains unimplemented and blocked on Step 12.**

### S12-G0 — graph-engine audit evidence and the future test obligations (2026-10-12; design only)

**Evidence (read only; no test code, build, pull, engine or heavy suite):** repository inventory (graph / correlate /
provision / anomaly / vector README-only; enrich placeholder; resolver routing placeholder; no Neo4j or AGE code); live
PostgreSQL catalog queries in read-only transactions (version, extensions, available extensions, schemas, roles,
`shared_preload_libraries`, plans and org plans); a read-only listing of the server image's extension directory; container,
process, image and environment-name checks for any graph engine (none); Kafka topic and ClickHouse schema sources.
Live state was unchanged (Flyway 044, registry 1 / 1 / 0, Polling ticking normally).

**Obligations frozen for the graph slices** (each must be proven before it may be called done):

- isolation: two orgs' graphs on one engine — no read, traversal or edge across them; the graph name never comes from
  input; a mutant that derives it from input is caught;
- privilege: the runtime identities are NOSUPERUSER / NOBYPASSRLS and own nothing; loading AGE works without privilege
  (or the slice reports a blocker);
- bounds: > 5 hops refused or truncated, the result cap and timeout enforced, injection-shaped parameters stay data;
- idempotency: replaying the same node / edge / evidence window leaves identical state (evidence is set, not
  incremented);
- merges: a retired canonical never surfaces as an independent result; reconciliation rewires to the survivor;
- failure: engine down / timeout / write failure → retry without an offset commit, never an empty result as success;
- backup: a `pg_dump` containing AGE graphs restores (into an AGE-capable image) with the graph intact;
- resources: disposable proofs run one engine at a time, never beside the live stack on the 16 GB host.

### S12-G1 — AGE foundation test evidence (2026-10-12)

`scripts/test-graph-age-harness.ps1 [-MutationMatrix] [-MutationFilter <regex>] [-MinFreeMb 4500]` — requires the image
`orqentra-postgres-age:16.14-age1.6.0` (build it first; the harness never builds, so heavy steps stay sequential) and
refuses to start below the free-RAM floor. One disposable cluster on `127.0.0.1:55446`; container, network **and data
volume** removed; source bytes verified unchanged. Real development is touched only by two read-only catalog queries
(locale and extension baseline).

- **Unit + static** (`pnpm --filter @orqentra/shared-graph test`, 43 tests): run anywhere; the integration suite skips
  without the harness variables.
- **Integration** (`test/age.integration.spec.ts`, 16 tests) under NON-superuser proof roles, fresh random org UUIDs per
  run; the harness requires 0 skipped and a parsed Jest JSON report.
- **Mutation matrix:** 23 mutants; a mutant counts as caught only if **its named assertion** is among the failed
  assertions in Jest's JSON report, the exit code is a real non-zero code from the process handle (never `$null`, -999 or
  the 124 wall-clock kill), and no suite failed to run (a compile failure is a FALSE catch and fails the matrix). Result:
  23 / 23 caught directly, 0 false catches; files restored byte-identically; unmutated control green.
- **Harness lessons recorded (Windows PowerShell 5.1):** the comma operator binds tighter than `+` inside `@(…)` (a
  concatenated `sh -c` script became separate arguments and made a "no toolchain" check vacuous — now fed on STDIN with a
  completion sentinel); piped native STDIN may start with a byte-order mark (first line sacrificial); `Out-String` emits
  CRLF (strip `` before `(?m)…$`); `ConvertFrom-Json` emits a JSON array as one object (assign before iterating);
  inner double quotes in Go templates are stripped (use `{{json …}}`); two identical SQL error texts once compared equal
  in the locale check (the comparison now requires a well-formed value first).
- **Characterization tests** pin two AGE 1.6.0 behaviours on purpose (`AGE-CAVEAT-WITHCHECK`, `AGE-CAVEAT-READER-WRITES`):
  if an AGE upgrade changes them, the failure is the signal to revisit the S12-G1 / S12-G2 security design.

### S12-G2 — AGE runtime security test evidence (2026-10-12)

`scripts/test-graph-age-harness.ps1 [-MutationMatrix]` now migrates a TEMPLATE database (V001 → V044, no AGE); every run
of `test/age.integration.spec.ts` creates a fresh database from it and applies `CREATE EXTENSION age` and the three graph
SQL files from the working tree (so SQL mutants are what is tested), drops and recreates the cluster-wide graph roles
(disposable cluster only) and drops its database afterwards. `scripts/test-graph-db-credential.ps1` proves the credential
tool in a separate disposable database with TEMPORARY stores. Unit + static 55, integration 24, credential 19; harness
**ALL 124 CHECKS PASSED**; mutation matrix **26 / 26 caught directly, 0 false catches** — runners: Jest named
assertion (JSON report), `CREDCHECK` id, and `LINGER-EVIDENCE` (the timeout test must print its linger line, so deleting
the linger assertion is itself caught). Drift-style mutants are appended AFTER a script's own verification (a later
excess grant / attribute), so the runtime tests — not only the script's self-check — must catch them.

Lessons: AGE's `agtype → text` cast yields string scalars unquoted (a JSON decode on top fails); a regprocedure string
that names `ag_catalog.agtype` needs ag_catalog USAGE (look functions up by OID instead); a timeout budget that includes
connection acquisition can end on the client deadline under memory pressure (the server-side proof uses 150 ms against a
~800 ms hop and asserts SQLSTATE 57014 every round).

### S12-G3 — graph routing authority test evidence (2026-10-13)

`scripts/test-graph-routing-harness.ps1 [-MutationMatrix]` — one disposable plain `postgres:16-alpine` cluster (no AGE):
fresh V001 → V045, upgrade (V044 template with synthetic Starter / Growth / Enterprise / soft-deleted organizations →
V045), corrupt-plan refusal, the committed resolver grants, named SQL probes (constraints, guard, creation invariant,
plan change, RLS both ways, cross-org mutation, resolver least privilege, V045 posture), the production resolver routing
path (`src/routing/graph-routing.integration.spec.ts`, RS-* ids) and the shared-graph selector spec.
**Result (2026-10-13): ALL 208 CHECKS PASSED; 81 SQL probes; resolver routing specs 175; selector spec 43; mutation
matrix 28 / 28 caught directly, 0 false catches** — runners: `sql` (a fresh V044 copy migrated with the mutated sources;
the named probe must fail and the migration must succeed), `resolve` / `resolve-int` / `graph` (Jest JSON report, named
test, no broken suite) and `static` (`docs/02_BUILD_ORDER.md` equal to HEAD). V045 frozen: SHA-256 `f7ea0c7f…`,
Flyway checksum `108178196` (computed with Flyway's CRC32 line algorithm; the same method yields V044's recorded live
`865528881`). Permanent guards updated for V045: resolver `entity-registry-contract`, `registry-database`, `bootstrap`,
`resolve-env`, `mount-boundary`; shared-graph `static-boundary`; dashboard `entityContractGuard`; C#
`GraphRoutingAuthorityGuardTests` (new), `EntityRegistryDatabaseAuthorityGuardTests`, `SchedulerDatabaseAuthorityGuardTests`,
`EventTypeFence*GuardTests`, `V039MigrationFreezeTests`.

Lessons: in PostgreSQL `boolean || text` renders `true` / `false` (not `t` / `f`); Windows PowerShell 5.1 reads a
BOM-less script as cp1252, so a UTF-8 arrow or box character in a string literal becomes a quote token — harness scripts
stay ASCII; SQL mutants that would trip a migration's own self-check also neutralize it, so the RUNTIME probe is what
catches them.

### S12-G4 — Neo4j adapter test evidence (2026-10-13)

`scripts/test-graph-neo4j-harness.ps1 [-MutationMatrix]` — ONE disposable digest-pinned Neo4j 5.26.31 Enterprise
(Evaluation Agreement, operator-approved) over TLS with an ephemeral CA; resource gate 5000 MB; no other graph engine
container may run. `test/neo4j.integration.spec.ts` (27 named proofs: version, TLS ×4, authority ×2, principal
separation, provisioning / rebind / binding uniqueness, idempotency, traversal, cycles, reader / writer denials,
wrong-tenant refusal, engine selection, credential root, health / readiness ×5, failures, server-side timeout,
no-linger) resets the instance in `beforeAll` (`CREATE OR REPLACE DATABASE neo4j`, principals dropped, PUBLIC
defaults restored) so it replays; `test/neo4j-adapter.spec.ts` covers the server-free contract.
**Result (2026-10-13): ALL 127 CHECKS PASSED; integration 27 / 27; shared-graph 182; mutation matrix 28 / 28 caught
directly, 0 false catches** — runners: `unit` (neo4j-adapter / static-boundary / graph-routing specs), `int` (the
integration spec against the instance) and `static` (`docs/02_BUILD_ORDER.md` equal to HEAD); Jest JSON report, named
test, no broken suite, strict exit codes. A first matrix run exposed two harness defects (a mutant-only open driver
connection kept Jest alive; CRLF line endings written by an editing script made three find-strings miss); both were
fixed and the counted run is the clean second run.

Lessons: a JavaScript number is a Bolt FLOAT (`LIMIT` needs `neo4j.int`); Neo4j enforces transaction timeouts only at
`db.transaction.monitor.check.interval` (2 s default) — prove server cancellation by finishing far below the client
deadline; `DROP INDEX … IF EXISTS` on a missing index is not a privilege test; big `DETACH DELETE` clean-ups exhaust a
small heap — recreate the disposable database instead; the driver mutates its config object (pass a copy); Neo4j logs
announce usage reporting unless it is disabled — assert its absence.

### S12-G5A — preflight evidence rules (2026-10-13)

The live inventory was read only after explicit operator approval (PostgreSQL started alone, `BEGIN READ ONLY`, stopped
again). A capacity gate must use MEASURED figures for the live stack; S12-G5A had none and therefore could not prove
capacity — S12-G5P must add an operator-authorized measurement procedure. A preflight is never GO while any executable
step (launcher, credential tool, route transition) exists only as a disposable harness.

### S12-G5M — capacity measurement method (2026-10-13)

Capacity gates use measured figures: `docker stats` per container, process working sets, `Win32_OperatingSystem`
available / commit and `vmmem`, sampled every 30 s for ≥ 10 minutes after the stack is healthy, with no generated
workload; record T0 / T+2 / T+5 / T+10, the lowest host available and the highest `vmmem`; measure `vmmem` again after
stopping (retention). Projections add separately measured engine footprints; a reserve below 3 GB is NO-GO; an
unmeasured mitigation (e.g. WSL reclaim) cannot carry a GO. Lesson: the ClickHouse healthcheck (`localhost` → `::1`)
reports unhealthy while ClickHouse serves on IPv4 — verify with `127.0.0.1` before treating it as down.
