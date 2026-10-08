using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Microsoft.AspNetCore.Authorization;
using OrqentraApi.Auth;
using OrqentraApi.Common;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Framework.Persistence;
using OrqentraApi.Connectors.Framework.Reads;
using OrqentraApi.Health;
using OrqentraApi.Health.Platform;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Outbound;
using OrqentraApi.Connectors.Scheduling;
using OrqentraApi.Events;
using OrqentraApi.Filters;
using OrqentraApi.Middleware;
using OrqentraApi.Invitations;
using OrqentraApi.Memberships;
using OrqentraApi.Organizations;
using OrqentraApi.Secrets;
using OrqentraApi.Users;

namespace OrqentraApi;

/// <summary>
/// THE registration pipeline for orqentra-api. There is exactly one, and both the running host and
/// the composition-validation test call it.
///
/// WHY THIS IS A METHOD AND NOT A BLOCK INSIDE Program.cs
///
/// D3C-C shipped a captive dependency: IConnectorSecretCoordinationStore was a SINGLETON whose
/// factory resolved a SCOPED ISecretStore. Every test host masked it by replacing both
/// registrations with doubles, so the defect first appeared as a 409 on the first real recovery
/// request. The lesson is not "write a test that builds a service collection" - a test that
/// assembles its OWN registrations validates a parallel graph and proves nothing about this one.
/// It is that the graph under test must BE the production graph, which is only possible if there
/// is a single callable definition of it.
///
/// NOTHING ABOUT RUNTIME BEHAVIOUR CHANGES BY MOVING THESE LINES. The order of registration, the
/// lifetimes, the options binding, the startup guards and the authorization policies are exactly as
/// they were; only their location moved. The middleware PIPELINE stays in Program.cs, because a
/// pipeline is not a service registration and building one needs a WebApplication.
/// </summary>
public static class OrqentraApiServiceRegistration
{
    /// <summary>
    /// THIS service's identity as a token recipient. A protocol constant, not configuration.
    ///
    /// Deliberately not an environment variable: an audience is a resource identity that both sides of
    /// the contract must agree on exactly, not a per-deployment address. Making it operator-settable
    /// would let a deployment widen or re-aim what this API accepts, which is the opposite of what the
    /// claim is for. The matching value is minted by orqentra-iam.
    /// </summary>
    private const string ApiResourceAudience = "orqentra-api";

    /// <summary>The raw claim name; raw because MapInboundClaims is false. Never a mapped URI type.</summary>
    private const string TokenUseClaimType = "token_use";

    /// <summary>The only principal class this resource server accepts. Machine tokens carry 'service'.</summary>
    private const string HumanTokenUse = "user";

    /// <summary>
    /// The single, fixed failure reason for a resource or token-class rejection.
    ///
    /// JwtBearerHandler logs authentication failure messages, so this must never carry the offending
    /// audience, the token_use value, the organization, the subject or any token material.
    /// </summary>
    private const string ResourceTokenRejected = "Token is not valid for this resource.";

    /// <summary>
    /// Registers every orqentra-api service, and applies the STARTUP GUARDS that must fail closed:
    /// the PostgreSQL runtime-identity checks and the JWT public-key/issuer checks. Those guards
    /// belong here rather than in Program.cs precisely so the validation test exercises them too - a
    /// gate that skipped them would let a configuration the runtime refuses pass validation.
    /// </summary>
    public static IServiceCollection AddOrqentraApiServices(
        this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // ── Controllers ──────────────────────────────────────────────────────────────
        services.AddControllers(options =>
        {
            options.Filters.Add<GlobalExceptionFilter>();
        });

        // Return validation failures in the standard ApiResponse envelope (not ProblemDetails).
        services.Configure<ApiBehaviorOptions>(opts =>
        {
            opts.InvalidModelStateResponseFactory = ctx =>
            {
                var requestId = ctx.HttpContext.Items[RequestIdMiddlewareKeys.RequestId] as string
                                ?? Guid.NewGuid().ToString();
                var orgId = ctx.HttpContext.Items[OrganizationContextKeys.OrganizationId] as string;

                var errors = ctx.ModelState
                    .Where(kv => kv.Value?.Errors.Count > 0)
                    .SelectMany(kv => kv.Value!.Errors.Select(e =>
                        new ApiError("VALIDATION_ERROR", e.ErrorMessage, kv.Key)))
                    .ToList();

                var envelope = new ApiResponse<object>(
                    Data: null,
                    Meta: new ApiMeta(requestId, DateTimeOffset.UtcNow, "1", orgId),
                    Pagination: null,
                    Errors: errors);

                return new UnprocessableEntityObjectResult(envelope);
            };
        });

        // ── PostgreSQL runtime identity ───────────────────────────────────────────────
        // The API must connect as the least-privilege runtime role (orqentra_api): non-superuser,
        // non-BYPASSRLS, and therefore fully subject to Row-Level Security.
        //
        // There is no committed connection string to fall back to. appsettings previously shipped a
        // WORKING privileged Development credential, so a developer who started the API without
        // scripts/run-api-local.ps1 silently connected as a SUPERUSER + BYPASSRLS role and every tenant
        // boundary in the database quietly stopped applying. Deleting that value is the primary fix; this
        // check is what turns the resulting absence into an immediate, explicable failure instead of an
        // opaque Npgsql error on the first query.
        var postgresConnectionString = configuration.GetConnectionString("Postgres");

        if (string.IsNullOrWhiteSpace(postgresConnectionString))
            throw new InvalidOperationException(
                "ConnectionStrings:Postgres is not configured. The API connects as the least-privilege " +
                "role 'orqentra_api', whose password is supplied out-of-band and is deliberately absent " +
                "from source and appsettings. Supply it via the ConnectionStrings__Postgres environment " +
                "variable — scripts/run-api-local.ps1 assembles it from the local operator credential " +
                "store. There is no development fallback.");

        // Belt and braces. The absence of a committed credential is the real control, but a developer
        // can still paste one into their own environment, and connecting as the schema owner would
        // silently disable RLS for the whole process. Naming the role explicitly makes that mistake loud.
        if (postgresConnectionString.Contains("orqentra_dev", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "ConnectionStrings:Postgres names the privileged role 'orqentra_dev'. That role is the " +
                "schema owner and migration identity: it is SUPERUSER and BYPASSRLS, so running the API " +
                "as it would disable Row-Level Security for every tenant query. Use 'orqentra_api'.");

        // ── Services ──────────────────────────────────────────────────────────────────
        // Organization repository — scoped (one DB connection per request).
        // Tests override with InMemoryOrganizationRepository via WebApplicationFactory.
        services.AddScoped<IOrganizationRepository, PostgresOrganizationRepository>();

        // Entity registry read / merge-review repository (Build Order Step 13, S13-6) — scoped, PostgreSQL authority as
        // orqentra_api under RLS; no cache, Kafka or Redis dependency.
        services.AddScoped<OrqentraApi.Entities.IEntityRegistryRepository, OrqentraApi.Entities.PostgresEntityRegistryRepository>();

        // User repository — read-only for Step 6B (list users per org, no auth endpoints yet).
        // Tests override with InMemoryUserRepository via WebApplicationFactory.
        services.AddScoped<IUserRepository, PostgresUserRepository>();

        // Invitation repository — read-only for Step 6D (list invitations per org, no POST/accept yet).
        // Tests override with InMemoryInvitationRepository via WebApplicationFactory.
        services.AddScoped<IInvitationRepository, PostgresInvitationRepository>();

        // Membership repository — read-only for Step 6E2 (list/get memberships per org).
        // Tests override with InMemoryMembershipRepository via WebApplicationFactory.
        services.AddScoped<IMembershipRepository, PostgresMembershipRepository>();

        // IConnectorRepository is scoped (one DB connection per request).
        // In production this is PostgresConnectorRepository.
        // Tests override this binding with InMemoryConnectorRepository via WebApplicationFactory.
        //
        // PostgresConnectorRepository implements THREE interfaces, so it is registered as a concrete
        // scoped service FIRST and all three then resolve to that same instance. Registering them
        // independently would build separate repositories per request — each with its own connection and
        // its own RLS context — which is not what "scoped" is supposed to mean here.
        //
        // IConnectorHealthWriter is a SEPARATE CONTRACT over the same implementation, not a convenience
        // split. Connector execution receives only the writer, so the four narrow health statements are
        // all it can reach — it cannot fall back to the whole-row UpdateAsync that used to erase runtime
        // hints and revert concurrent Manage edits. Sharing the implementation is what keeps one
        // connection and one RLS context per request; keeping the CONTRACTS apart is what keeps the
        // capability narrow.
        services.AddScoped<PostgresConnectorRepository>();
        services.AddScoped<IConnectorRepository>(
            sp => sp.GetRequiredService<PostgresConnectorRepository>());
        services.AddScoped<IConnectorConfigurationRepository>(
            sp => sp.GetRequiredService<PostgresConnectorRepository>());
        services.AddScoped<IConnectorHealthWriter>(
            sp => sp.GetRequiredService<PostgresConnectorRepository>());
        services.AddScoped<IConnectorService, ConnectorService>();

        // ── Runtime Event-Type H1c: the declaration replacement guard ─────────
        // The transactional declaration write is a fourth SEPARATE contract over the same repository (one locked row,
        // one transaction, the audit insert on the same connection). Each source contributes its own current-plan
        // source; the generic replacement service resolves it by the persisted identity and names no source.
        services.AddScoped<IConnectorDeclarationStore>(
            sp => sp.GetRequiredService<PostgresConnectorRepository>());
        services.AddScoped<IConnectorCurrentPlanCoverageSource, OrqentraApi.Connectors.Odoo.OdooCurrentPlanCoverageSource>();
        services.AddScoped<IConnectorCurrentPlanCoverageSource,
            OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralCurrentPlanCoverageSource>();
        services.AddScoped<IConnectorCurrentPlanCoverageSourceResolver, ConnectorCurrentPlanCoverageSourceResolver>();
        services.AddScoped<IConnectorDeclarationReplacement, ConnectorDeclarationReplacementService>();

        // ── Generic (source-neutral) execution persistence, V038 ──────────────
        //
        // THE DISCOVERY STORE IS LIVE (Business Central S4): BusinessCentralDiscoveryExecutor appends to
        // it and BusinessCentralDiscoveryReadProvider reads from it. THE EXECUTION STORE IS STILL DORMANT:
        // nothing resolves IConnectorSyncStateRepository until S5 Sync. Odoo keeps its own odoo_* stores
        // untouched.
        //
        // Scoped, matching every other repository here: one connection and one RLS context per
        // request. Two separate implementations rather than one class behind two interfaces, because
        // they share no state and no statement — the discovery store is append-only and the execution
        // store is the compare-and-set surface, and keeping them apart is what keeps the append-only
        // one unable to grow an update path.
        services.AddScoped<IConnectorSyncStateRepository, PostgresConnectorSyncStateRepository>();
        services.AddScoped<IConnectorDiscoverySnapshotRepository, PostgresConnectorDiscoverySnapshotRepository>();


        // Generic secret routing. INTERNAL: no controller resolves it, and the generic configuration HTTP
        // surface does not exist yet. Registered so the coordination semantics are wired and testable
        // before anything can reach them from outside.
        services.AddScoped<ConnectorSecretRoutingService>();

        // Operator secret recovery. Reachable since D3C-C, through ConnectorSecretRecoveryController and
        // nothing else.
        //
        // The recovery store is registered SEPARATELY from PostgresConnectorRepository rather than folded
        // into it: a recovery lease owns its connection and transaction across a Vault round-trip, which is
        // a different lifetime from the repository's open-per-method methods, and keeping them apart means
        // no ordinary CRUD path can acquire a long-held row lock by accident.
        services.AddScoped<IConnectorSecretRecoveryStore, PostgresConnectorSecretRecoveryStore>();
        services.AddScoped<IConnectorSecretRecoveryAudit, ConnectorSecretRecoveryAuditWriter>();
        services.AddScoped<ConnectorSecretRecoveryService>();

        // Generic connector configuration (Phase D4). THE first source-agnostic way to configure a
        // connector: describe, read, replace. Reachable through ConnectorConfigurationController and
        // nothing else.
        //
        // Scoped, like every request-path service here, and specifically like the secret store and
        // coordination store it composes - a longer lifetime would capture a per-request PostgreSQL
        // connection and a per-request Vault client, which is the defect class the
        // production-composition gate exists to catch.
        //
        // The audit writer is registered SEPARATELY from the service so the ordering it enforces
        // (request record before ANY credential-store contact) can be driven without a database.
        services.AddScoped<IConnectorConfigurationAudit, ConnectorConfigurationAuditWriter>();
        services.AddScoped<ConnectorConfigurationService>();

        // D5 ownership. All SCOPED: the resolver and the adoption service both take the scoped
        // configuration repository and the scoped secret store, so a singleton here would be the
        // captive-dependency defect D3C-C shipped and the composition gate now catches.
        services.AddScoped<IOdooExecutionConfigurationResolver, OdooExecutionConfigurationResolver>();
        services.AddScoped<IOdooLegacyAdoptionService, OdooLegacyAdoptionService>();

        // GENERIC EXECUTION-ELIGIBILITY FOUNDATION — registered, but NOT YET CONSUMED.
        //
        // The Odoo execution services above still resolve through IOdooExecutionConfigurationResolver,
        // so this slice changes no runtime behaviour and no HTTP response. These registrations exist
        // so composition, lifetimes and ValidateScopes are proven now rather than at the moment a
        // consumer is switched.
        //
        // SCOPED, both: the eligibility service depends on the scoped configuration repository, and
        // the builder is registered Scoped alongside it so a contributor who later gives a builder a
        // scoped dependency does not have to notice a lifetime rule first. A singleton here would be
        // the captive-dependency defect D3C-C shipped.
        //
        // A CLOSED GENERIC PAIR PER SOURCE, NOT A REGISTRY. The eligibility service COMPOSES the
        // builder rather than accepting it as a call argument, which is what makes the gate
        // unbypassable at the consumer boundary: a source execution service injects only
        // IConnectorExecutionEligibilityService<TConfiguration> and therefore never holds a builder
        // it could call Build() on directly. A second connector adds its own two lines here; nothing
        // resolves builders by source system at runtime, so no registry is needed.
        services.AddScoped<
            IConnectorRuntimeConfigurationBuilder<OdooRuntimeConfiguration>,
            OdooRuntimeConfigurationBuilder>();
        services.AddScoped<
            IConnectorExecutionEligibilityService<OdooRuntimeConfiguration>,
            ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>>();

        // BUSINESS CENTRAL (connector #2, S1): the same closed generic pair, the same generic gate.
        // No source-specific eligibility exists — the generic service enforces the fence, the latch,
        // revision equality, schema matching and credential validity for Business Central exactly as
        // it does for Odoo. Registered with ZERO consumers: S1 implements no operation, so nothing
        // resolves this gate yet; registering it now proves composition, lifetimes and ValidateScopes.
        services.AddScoped<
            IConnectorRuntimeConfigurationBuilder<BusinessCentralRuntimeConfiguration>,
            BusinessCentralRuntimeConfigurationBuilder>();
        services.AddScoped<
            IConnectorExecutionEligibilityService<BusinessCentralRuntimeConfiguration>,
            ConnectorExecutionEligibilityService<BusinessCentralRuntimeConfiguration>>();

        // ── BUSINESS CENTRAL S2: OAuth + Test Connection ──────────────────────────────
        //
        // TWO NAMED CLIENTS, NOT ONE. Their destination policies differ in host, method and timeout,
        // and a single client would make "which policy applies" a question rather than a fact. Each
        // gets its own guard handler, which re-checks EVERY outgoing request — a base address checked
        // once at startup says nothing about the request actually being sent.
        //
        // AllowAutoRedirect = false on both primary handlers: a redirect is the one mechanism that
        // can move a request off an approved host after the code built the URL. Any 3xx is surfaced as
        // a source failure and its Location is never dereferenced.
        //
        // NO proxy override. Disabling the platform proxy would break deployments that require one,
        // and the invariant that matters holds by construction: the Business Central configuration
        // schema has no url, host or proxy field, so tenant configuration cannot influence the
        // destination at all. Certificate validation and protocol negotiation stay at platform
        // defaults — no custom validator, no pinning, no downgrade.
        services.AddTransient<BusinessCentralTokenGuardHandler>();
        services.AddTransient<BusinessCentralApiGuardHandler>();

        // THE PER-OPERATION DEADLINE IS THE SINGLE TIMER, AND IT IS NOT HttpClient.Timeout.
        //
        // Both clients stream with ResponseHeadersRead, under which HttpClient's timeout stops once the
        // HEADERS arrive — a server that answers promptly and then stalls the body would be unbounded.
        // Each client therefore links a CancellationTokenSource to the caller's token and cancels it
        // after its own deadline, covering send, headers and every byte of the body. HttpClient.Timeout
        // is set INFINITE so there is exactly one timer: two would race to classify the same stall.
        //
        // MaxResponseContentBufferSize is deliberately NOT set. It bounds only the buffering HttpClient
        // does under ResponseContentRead, so on this streamed path it would never see a byte — setting
        // it would imply a protection that does not apply. The size authority is the Content-Length
        // precheck plus the explicit limit+1 streaming read in BusinessCentralResponseReader.
        services.AddSingleton(BusinessCentralHttpDeadlines.Default);

        // S5 sync bounds and the narrow source-retry policy. Singletons of immutable records: they are
        // configuration-shaped constants, and injecting them is what lets a test prove real behaviour
        // with small values instead of simulating it.
        services.AddSingleton(BusinessCentralSyncLimits.Default);
        services.AddSingleton(BusinessCentralSourceRetryPolicy.Default);
        services.AddSingleton<IBusinessCentralDelay, BusinessCentralDelay>();

        services.AddHttpClient(BusinessCentralEndpointPolicy.TokenClientName, client =>
            {
                client.BaseAddress = new Uri(BusinessCentralEndpointPolicy.TokenOrigin);
                client.Timeout = Timeout.InfiniteTimeSpan;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<BusinessCentralTokenGuardHandler>();

        services.AddHttpClient(BusinessCentralEndpointPolicy.ApiClientName, client =>
            {
                client.BaseAddress = new Uri(BusinessCentralEndpointPolicy.ApiOrigin);
                client.Timeout = Timeout.InfiniteTimeSpan;
            })
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<BusinessCentralApiGuardHandler>();

        // Scoped and stateless, like every other connector service: nothing here holds a secret, a
        // token, a tenant or a company beyond the operation that supplied them.
        services.AddScoped<BusinessCentralTokenClient>();
        services.AddScoped<BusinessCentralApiClient>();

        // The tester is registered CONCRETE and then exposed under the generic contract, so the
        // orchestrator composes the same instance the container resolved — the same shape Odoo uses.
        services.AddScoped<BusinessCentralConnectionTester>();
        services.AddScoped<IConnectorConnectionTester<BusinessCentralRuntimeConfiguration>>(
            sp => sp.GetRequiredService<BusinessCentralConnectionTester>());

        // LIVE: BusinessCentralConnectorAdapter.TestConnectionCoreAsync resolves this, so the generic
        // connector-id test-connection route runs through the shared orchestrator — which owns the
        // captured verification candidate, the one compare-and-set and the mandatory audit pair.
        services.AddScoped<
            IConnectorTestConnectionOrchestrator<BusinessCentralRuntimeConfiguration>,
            ConnectorTestConnectionOrchestrator<BusinessCentralRuntimeConfiguration>>();

        // GENERIC TEST-CONNECTION VERIFICATION — SLICE A. REGISTERED, STILL NOT CONSUMED.
        //
        // The orchestrator is the ONLY place ordinary runtime verification is written, and nothing in
        // production resolves it yet: OdooConnectorAdapter still routes test-connection through
        // IOdooConnectorService, so the verification CAS remains unreachable from any HTTP path and
        // wire behaviour is unchanged. Registering it now proves composition, lifetimes and
        // ValidateScopes before the live cutover rather than during it.
        //
        // OdooConnectionTester is registered CONCRETE and then exposed under the generic contract as
        // the SAME scoped instance — the live Odoo service injects the concrete type for its
        // Odoo-typed RunAsync, and two instances per request would mean two health writers. Same
        // shape as VaultSecretStore below.
        services.AddScoped<IOdooRuntimeHintStore, OdooRuntimeHintStore>();
        services.AddScoped<OdooConnectionTester>();
        services.AddScoped<IConnectorConnectionTester<OdooRuntimeConfiguration>>(
            sp => sp.GetRequiredService<OdooConnectionTester>());
        services.AddScoped<
            IConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration>,
            ConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration>>();

        // The mandatory Test Connection audit pair. Source-neutral and NOT generic in the
        // configuration type: nothing in its payload depends on it, so one writer serves every
        // connector. It is constructor-owned by the orchestrator, so a source adapter can neither
        // supply its own nor forget to write one.
        services.AddScoped<IConnectorTestConnectionAudit, ConnectorTestConnectionAuditWriter>();

        // GENERIC OPERATIONAL EXECUTION FOUNDATION. REGISTERED, WITH ZERO LIVE CONSUMERS.
        //
        // The reusable admission boundary for discovery, sync and backfill. It is NOT consumed by
        // anything in production: OdooDiscoveryService, OdooConnectorService and OdooBackfillService
        // still gate themselves through IOdooExecutionConfigurationResolver.ResolveOperationalAsync,
        // and OdooSchedulerService still reaches sync through that same shared method. No operation
        // executor is registered here, so no closed generic of this type can even be constructed
        // yet. Wire behaviour is unchanged.
        //
        // ONE OPEN GENERIC, NOT ONE ORCHESTRATOR PER OPERATION AND NOT A REGISTRY. A source adds one
        // executor registration per operation and nothing else; the orchestrator is closed over that
        // executor's three type parameters by the container. Because .NET's container resolves an
        // open generic only when a closed form is requested, an unconsumed registration is inert:
        // ValidateOnBuild has no closed form to check and the composition sweep skips generic type
        // definitions, which is why the closed-generic resolution is proven by a dedicated test that
        // supplies a test-local executor rather than by registering a production one prematurely.
        //
        // SCOPED, to match IConnectorExecutionEligibilityService<> and the scoped configuration
        // repository beneath it. A singleton here would be the captive-dependency defect D3C-C
        // shipped and the composition gate now catches.
        services.AddScoped(
            typeof(IConnectorOperationOrchestrator<,,>),
            typeof(ConnectorOperationOrchestrator<,,>));

        // RUNTIME EVENT-TYPE H1b — the run-admission coverage decision the orchestrator consults ONCE per
        // emitting run, after plan freeze and before the executor. Scoped with the orchestrator; it holds only
        // the generic health writer (configuration fault, D-H1-5) and a logger.
        services.AddScoped<IConnectorEventTypeCoverageAdmission, ConnectorEventTypeCoverageAdmission>();

        // THE PRODUCTION OPERATION EXECUTORS. Discovery, sync AND backfill are live on the generic
        // operational orchestrator. There is no unmigrated ordinary operation left, and
        // ResolveOperationalAsync has been removed from the old resolver entirely.
        //
        // Registering a concrete type here NAMES it; it does not consume it. Only
        // ConnectorOperationOrchestrator<,,> may invoke an executor, and a structural guard keeps
        // that inventory closed — a source service, adapter, controller or the scheduler holding one
        // could build a configuration itself and execute an unadmitted connector.
        services.AddScoped<
            IConnectorOperationExecutor<
                OdooRuntimeConfiguration, OdooDiscoveryRequest, OdooDiscoverySnapshot>,
            OdooDiscoveryExecutor>();

        // SCOPED, like every other executor, even though its overlap lock is static. The lock must
        // span every request and every scheduler tick in this process, which only a static can do; the
        // executor itself must stay scoped because it holds a scoped secret store, history repository
        // and health writer. A singleton executor would capture all three for the application's
        // lifetime — the captive-dependency defect the composition gate exists to catch.
        services.AddScoped<
            IConnectorOperationExecutor<
                OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult>,
            OdooSyncExecutor>();

        // EXECUTOR #3, AND THE LAST ORDINARY OPERATION. With backfill migrated, no production path
        // resolves its own operational eligibility: IOdooExecutionConfigurationResolver no longer even
        // declares ResolveOperationalAsync. Scoped like the others — it composes a scoped secret store
        // and history repository.
        services.AddScoped<
            IConnectorOperationExecutor<
                OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult>,
            OdooBackfillExecutor>();

        // EXECUTOR #4, THE FIRST FOR A SECOND CONNECTOR: Business Central discovery (S4). The adapter
        // injects the operational orchestrator closed over these three types, so this registration is
        // what makes the generic discovery route reach Business Central — through the operational gate.
        // Scoped like the others: it composes a scoped secret store, the scoped Business Central clients
        // and the scoped discovery snapshot store.
        services.AddScoped<
            IConnectorOperationExecutor<
                BusinessCentralRuntimeConfiguration, BusinessCentralDiscoveryRequest, ConnectorDiscoveryOutcome>,
            BusinessCentralDiscoveryExecutor>();

        // EXECUTOR #5: Business Central manual incremental sync (S5). Closed over the GENERIC sync
        // request and outcome, so the adapter needs no source-specific projection. Scoped like the
        // others: it composes a scoped secret store, the scoped Business Central clients, the scoped
        // generic sync store, the scoped raw-event dispatcher and the scoped health writer.
        services.AddScoped<
            IConnectorOperationExecutor<
                BusinessCentralRuntimeConfiguration, ConnectorSyncRequest, ConnectorSyncOutcome>,
            BusinessCentralSyncExecutor>();

        // The coordination surface used by secret routing and recovery. Same VaultSecretStore instance as
        // ISecretStore, exposed under a second interface so the reserved __orqentra_ namespace is reachable
        // only from code that is supposed to touch it.
        //
        // SCOPED, AND IT MUST MATCH ISecretStore'S LIFETIME EXACTLY. This was registered as a singleton
        // until D3C-C, which was a captive dependency: a singleton factory resolving a SCOPED ISecretStore
        // runs against the ROOT provider and throws "Cannot resolve scoped service ... from root provider".
        // Nothing noticed, because until this phase no HTTP route reached the coordination store at all —
        // the routing and recovery services were registered but unreachable. The first request to the
        // operator recovery surface failed on it. A lifetime mismatch here is not a style question: the two
        // registrations must resolve the SAME per-request VaultSecretStore, or the reserved-namespace
        // surface and the ordinary secret surface would diverge.
        services.AddScoped<IConnectorSecretCoordinationStore>(
            sp => (VaultSecretStore)sp.GetRequiredService<ISecretStore>());

        // Phase D retired the legacy PostgreSQL/AES connector-secret path entirely. The API no longer
        // binds, reads, validates or requires ANY AES key form (Secrets:EncryptionKey,
        // ORQENTRA__SECRETS__ENCRYPTIONKEY, or the flat ORQENTRA_SECRET_ENCRYPTION_KEY), and
        // PostgresSecretStore no longer exists. The AES crypto now lives ONLY inside the standalone
        // operator migration tool (tools/OrqentraConnectorSecretMigration/Legacy), which is never part
        // of this DI graph. Vault is the sole runtime source of connector credentials.

        // ── Vault-backed secret store (THE runtime ISecretStore) ──
        // AuthMode selects the token source: EnvironmentToken (local dev, ORQENTRA_VAULT_APP_TOKEN) or
        // AgentSinkFile (production preparation — a Vault Agent sidecar manages auth/token rotation;
        // the API only ever reads the current token from the sink file, never performs its own login).
        //
        // There is deliberately NO fallback to any legacy store: a Vault failure must fail
        // the affected connector operation closed rather than silently reading a legacy secret.
        services.Configure<VaultClientOptions>(configuration.GetSection("Vault"));
        services.AddSingleton<IVaultTokenProvider>(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<VaultClientOptions>>().Value;
            return opts.AuthMode switch
            {
                VaultAuthMode.AgentSinkFile => new SinkFileVaultTokenProvider(opts.AgentSinkFilePath),
                _ => new EnvironmentVariableVaultTokenProvider(opts.EnvironmentTokenVariable),
            };
        });
        services.AddSingleton<IVaultClient, VaultSharpClient>();
        services.AddScoped<VaultSecretStore>();
        services.AddScoped<ISecretStore, VaultSecretStore>();

        // Named HTTP client used by VaultSharpClient. The explicit timeout is the only bound on an
        // in-flight Vault request — VaultSharp 1.17.x has no cancellation-aware KV v2 overloads, so a
        // caller's CancellationToken cannot abort a request already sent. Without this an unreachable or
        // sealed Vault would hold the caller for HttpClient's 100-second default.
        // ResolveRequestTimeout() validates the configured value and fails fast on a bad setting.
        services.AddHttpClient("vault", (sp, client) =>
        {
            var vaultOptions = sp.GetRequiredService<IOptions<VaultClientOptions>>().Value;
            client.Timeout = vaultOptions.ResolveRequestTimeout();
        });

        // ── The Odoo outbound boundary (Item 11, O2a) ────────────────────────────────
        //
        // Odoo is the connector whose destination is TENANT configuration, so its transport is composed behind a
        // destination guard rather than left to the default factory. The composition lives with that guard, in
        // OdooOutboundRegistration: Business Central's structure tests make whole-file claims about THIS file's
        // transport, and those claims are about Business Central.
        services.AddOdooOutbound(configuration);

        // Odoo connector — API client factory (singleton; stateless) + scoped services.
        services.AddSingleton<IOdooApiClientFactory, OdooApiClientFactory>();
        services.AddScoped<IOdooSyncHistoryRepository, PostgresOdooSyncHistoryRepository>();
        services.AddScoped<OdooModelSyncOrchestrator>();
        services.AddScoped<IOdooConnectorService, OdooConnectorService>();
        services.AddScoped<IOdooDiscoveryRepository, PostgresOdooDiscoveryRepository>();
        services.AddScoped<IOdooDiscoveryService, OdooDiscoveryService>();

        services.AddScoped<IOdooBackfillService, OdooBackfillService>();

        // ── Generic connector framework (Phase A — execution contracts) ──
        // Adapters are SCOPED because they delegate to the scoped Odoo services above; a singleton would
        // capture one request's database connection. The resolver is scoped for the same reason — it holds
        // adapters, never tenant data, so sharing it per-request is safe.
        // Registering a second IConnectorAdapter for a source system already claimed makes
        // ConnectorAdapterResolver's constructor throw, rather than letting DI ordering decide dispatch.
        services.AddScoped<IConnectorAdapter, OdooConnectorAdapter>();
        // Business Central (connector #2). Declares TestConnection (S2) and Discovery (S4); sync and
        // backfill are refused through ConnectorAdapterBase. Its only dependencies are the two generic
        // orchestrators — it reaches nothing itself.
        services.AddScoped<IConnectorAdapter, BusinessCentralConnectorAdapter>();
        services.AddScoped<IConnectorAdapterResolver, ConnectorAdapterResolver>();
        // AC-0: the registration catalog, derived from the same registry registration validates against.
        services.AddScoped<ConnectorTypeCatalog>();

        // ── Generic connector read providers (Phase C+1) ──
        // SCOPED, like the adapter resolver above and UNLIKE the configuration provider resolver
        // below: a history/discovery-read provider performs a per-request, tenant-scoped database
        // read, so a singleton here would capture a scoped provider's scoped dependencies exactly as
        // a singleton adapter resolver would. C+1-C1 added the Odoo history provider; C+1-C2 adds
        // the Odoo discovery-read provider.
        services.AddScoped<IConnectorHistoryProvider, OdooConnectorHistoryProvider>();
        // Business Central S5: registered in the SAME slice that declares the Sync capability, so the
        // generic sync-history GET can never answer 422 for a connector whose POST sync works.
        services.AddScoped<IConnectorHistoryProvider, BusinessCentralConnectorHistoryProvider>();
        services.AddScoped<IConnectorHistoryProviderResolver, ConnectorHistoryProviderResolver>();
        services.AddScoped<IConnectorDiscoveryReadProvider, OdooDiscoveryReadProvider>();
        // Business Central S4: registered in the SAME slice that declares the Discovery capability, because
        // the generic GET's only support signal is provider registration.
        services.AddScoped<IConnectorDiscoveryReadProvider, BusinessCentralDiscoveryReadProvider>();
        services.AddScoped<IConnectorDiscoveryReadProviderResolver, ConnectorDiscoveryReadProviderResolver>();

        // ── Connector configuration definitions (Phase D1 — describe/validate only) ──
        // SINGLETON, unlike the adapters above: a configuration definition is immutable global metadata
        // about a connector TYPE — no tenant, no connector instance, no credentials — so one instance is
        // shared safely across every request. Providers are optional; an adapter with no user-configurable
        // fields simply has none registered, which is why there is no Configure capability flag.
        // Nothing here reads or writes configuration yet: persistence is D2, Vault routing D3.
        services.AddSingleton<IConnectorConfigurationProvider, OdooConfigurationProvider>();
        // Business Central (connector #2, S1): schema v1. Singleton for the same reason as Odoo's —
        // immutable metadata about a connector TYPE, identical for every tenant and instance.
        services.AddSingleton<IConnectorConfigurationProvider, BusinessCentralConfigurationProvider>();
        services.AddSingleton<IConnectorConfigurationProviderResolver, ConnectorConfigurationProviderResolver>();

        // ── Odoo background scheduler (Connector Scheduler Identity, SI-3) ──────────────────
        // Disabled by default (Odoo:PollingEnabled = false). The scheduler's DEDICATED orqentra_scheduler data source is
        // deliberately NOT registered: OdooSchedulerService builds it from ConnectionStrings:Scheduler only when polling
        // is on, and owns it — so no controller, request service or repository can resolve the cross-tenant read. The
        // container holds only SchedulerRuntimeStatus (a verdict, no connection), which readiness and the capability
        // endpoint read.
        services.Configure<OdooPollingOptions>(configuration.GetSection("Odoo"));
        services.AddSingleton<SchedulerRuntimeStatus>();
        services.AddHostedService(sp => new OdooSchedulerService(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<IOptions<OdooPollingOptions>>(),
            configuration,
            sp.GetRequiredService<SchedulerRuntimeStatus>(),
            sp.GetRequiredService<ILogger<OdooSchedulerService>>()));

        // ── ClickHouse event store ────────────────────────────────────────────────────
        // Reads CLICKHOUSE_* env vars (flat names) for compatibility with the Docker Compose
        // pipeline stack. Falls back to local-dev defaults when env vars are absent.
        // Tests override IEventRepository with InMemoryEventRepository via WebApplicationFactory.
        services.AddHttpClient();
        services.Configure<ClickHouseOptions>(opts =>
        {
            opts.Url          = configuration["CLICKHOUSE_URL"]          ?? "http://localhost:8123";
            opts.Username     = configuration["CLICKHOUSE_USERNAME"]     ?? "default";
            opts.Password     = configuration["CLICKHOUSE_PASSWORD"]     ?? "";
            opts.Database     = configuration["CLICKHOUSE_DATABASE"]     ?? "orqentra";
            opts.EventsTable  = configuration["CLICKHOUSE_EVENTS_TABLE"] ?? "events";
        });
        services.AddScoped<IEventRepository, ClickHouseEventRepository>();
        services.AddScoped<IEventService, EventService>();

        // ── Health: liveness, readiness, platform health ──────────────────────────────
        // Readiness covers ONLY what this API itself needs: PostgreSQL, Vault, ClickHouse.
        // Kafka and Redis are deliberately absent - orqentra-api has no client for either
        // (it dispatches events to orqentra-ingest over HTTP), so their outage must not make
        // the API "not ready". Kafka appears in PLATFORM health only.
        services.Configure<HealthOptions>(configuration.GetSection("Health"));
        services.AddScoped<IReadinessProbe, PostgresReadinessProbe>();
        services.AddScoped<IReadinessProbe, VaultReadinessProbe>();
        services.AddScoped<IReadinessProbe, ClickHouseReadinessProbe>();
        // SI-3: with polling ON the scheduler identity is part of readiness (a Polling=true API must not claim ready
        // while scheduling cannot safely execute). With polling OFF the probe is not registered at all.
        if (configuration.GetValue<bool>("Odoo:PollingEnabled"))
            services.AddScoped<IReadinessProbe, SchedulerReadinessProbe>();
        services.AddScoped<ReadinessService>();

        services.Configure<PlatformHealthOptions>(opts =>
        {
            configuration.GetSection("PlatformHealth").Bind(opts);
            if (opts.Stages.Count == 0) opts.Stages = PlatformHealthOptions.DefaultStages();
        });
        // Singleton: the Kafka admin/watermark clients are expensive to build and are reused.
        services.AddSingleton<IKafkaTelemetry, KafkaAdminTelemetry>();
        // Pays the one-off AdminClient construction + first metadata fetch in the background at
        // startup, so it never lands on a request thread and starves the parallel HTTP probes.
        services.AddHostedService<KafkaTelemetryWarmup>();
        services.AddScoped<IPipelineServiceProbe, PipelineServiceProbe>();
        services.AddScoped<IPlatformHealthService, PlatformHealthService>();

        // Short-timeout clients so a hung dependency can never hold a health request open for
        // HttpClient's 100-second default.
        // ── The connector → orqentra-ingest client (S5) ──────────────────────
        //
        // AN INTERNAL DESTINATION, A DIFFERENT TRUST BOUNDARY. No outbound vendor policy applies and no
        // connector configuration can influence it: the address comes from application configuration
        // only.
        //
        // ITEM 11, O3a MOVED THIS COMPOSITION OUT OF THE ROOT, for the same reason O2a moved Odoo's.
        // Business Central's structure tests make whole-FILE claims about THIS file — exactly two
        // redirect-disabled primary handlers, exactly two infinite client timeouts, and no proxy override
        // at all. Those claims are true, they are about Business Central's transport, and hardening the
        // generic ingest client here would blunt somebody else's invariant rather than adding one. The
        // dispatch boundary therefore composes itself, next to the dispatcher that enforces it.
        services.AddConnectorRawEventDispatch(configuration);

        services.AddHttpClient("health-vault",      c => c.Timeout = TimeSpan.FromSeconds(5));
        services.AddHttpClient("health-clickhouse", c => c.Timeout = TimeSpan.FromSeconds(5));
        services.AddHttpClient("health-pipeline",   c => c.Timeout = TimeSpan.FromSeconds(5));

        // ── JWT Authentication (RS256) ────────────────────────────────────────────────
        // Tokens are issued exclusively by orqentra-iam and validated here with the matching PUBLIC key.
        // This service never holds private signing material and never mints tokens.
        //
        // There is no signature bypass. The previous Auth:BypassSignatureValidation escape hatch —
        // which accepted any well-formed token, alg:none included — has been removed entirely rather
        // than merely defaulted off, so no configuration value can resurrect it.
        var jwtConfig = configuration.GetSection("Jwt");
        var publicKeyPem = jwtConfig["PublicKey"];
        var jwtIssuer = jwtConfig["Issuer"];

        // Fail closed at STARTUP, not on the first request: an API that boots without usable
        // authentication configuration is worse than one that refuses to boot, because it looks healthy
        // while rejecting (or worse, mis-accepting) every caller.
        if (string.IsNullOrWhiteSpace(publicKeyPem))
            throw new InvalidOperationException(
                "Jwt:PublicKey is not configured. The API validates RS256 tokens issued by orqentra-iam " +
                "and cannot start without its PUBLIC key. Supply it via the Jwt__PublicKey environment " +
                "variable (scripts/run-api-local.ps1 loads it from the local operator key store). " +
                "There is no signature-bypass fallback.");

        if (string.IsNullOrWhiteSpace(jwtIssuer))
            throw new InvalidOperationException(
                "Jwt:Issuer is not configured. It must exactly match orqentra-iam's JWT_ISSUER, or every " +
                "token IAM mints will be rejected.");

        // Parse the key at startup so a malformed PEM is a boot failure with a clear message rather than
        // an opaque 401 on every request.
        var signingKey = System.Security.Cryptography.RSA.Create();
        try
        {
            signingKey.ImportFromPem(publicKeyPem);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Jwt:PublicKey is not a valid PEM public key. Note the API requires the PUBLIC half only; " +
                "private signing material must never be given to this service.", ex);
        }

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.MapInboundClaims = false; // preserve raw claim names, including 'org'

                // The challenge must carry NO exception-derived detail. Left at its default of true,
                // JwtBearerHandler renders the validation exception into WWW-Authenticate's
                // error_description, which for a wrong audience meant echoing the caller's own aud
                // value straight back to an unauthenticated client. A 401 says only that the token
                // was not accepted; WHY is not the client's to learn from the challenge.
                options.IncludeErrorDetails = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new RsaSecurityKey(signingKey),
                    // Pinned: accepting a second algorithm would permit downgrade, and 'none' would make
                    // signatures optional.
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    ValidateIssuer = true,
                    ValidIssuer = jwtIssuer,
                    // THIS service's own identity, and only it. A human token names both orqentra-api and
                    // orqentra-iam and satisfies this by membership: the audiences are matched as a
                    // COLLECTION and the token is rejected only when none of them is this resource. A
                    // token addressed solely to orqentra-iam or to orqentra-ingest therefore does not
                    // match and is rejected here, during authentication.
                    //
                    // Never widen this to ValidAudiences listing a second resource: the whole point is that
                    // a token minted for another service cannot be replayed against this one.
                    ValidateAudience = true,
                    ValidAudience = ApiResourceAudience,

                    // EXACT means exact. The library's default audience matching treats a single trailing
                    // slash as insignificant, so 'orqentra-api/' would otherwise satisfy 'orqentra-api'.
                    // Our resource identity is a protocol constant, not a URL, and has no such spelling.
                    // AudienceValidator below is authoritative; this is declarative defence in depth.
                    IgnoreTrailingSlashWhenValidatingAudience = false,

                    // WHY AUDIENCE MATCHING IS DONE HERE RATHER THAN BY THE LIBRARY DEFAULT.
                    //
                    // The default validator builds its rejection out of the CALLER'S OWN aud value
                    // (IDX10214: "Audience validation failed. Audiences: '<whatever the caller sent>'").
                    // JwtBearerHandler then logs that exception, so an unauthenticated caller could write
                    // arbitrary text of their choosing into this service's authentication log, and - with
                    // the framework default for error details - have it returned to them in
                    // WWW-Authenticate. Neither is acceptable for a value we do not control.
                    //
                    // This validator THROWS its own exception rather than returning false. Returning false
                    // would hand control back to the library, which then raises IDX10231 carrying the
                    // serialised audience list - the same leak by a different code path.
                    //
                    // The accepted value is read from ValidAudience so there is exactly one place this
                    // service's identity is written down, and InvalidAudience is deliberately left unset:
                    // populating it would put the caller's value back into the exception.
                    AudienceValidator = static (audiences, _, parameters) =>
                        audiences is not null
                        && audiences.Any(audience =>
                               string.Equals(audience, parameters.ValidAudience, StringComparison.Ordinal))
                            ? true
                            : throw new SecurityTokenInvalidAudienceException(ResourceTokenRejected),
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.Zero,
                };

                // PRINCIPAL CLASS, checked during AUTHENTICATION rather than authorization.
                //
                // The audience says which service a token is for; token_use says which KIND of caller
                // minted it. They are independent controls and neither is allowed to be the only thing
                // separating a human session from a machine credential. Doing this here - and not in an
                // authorization policy - is what makes a wrong-class token a 401 that never becomes an
                // authenticated principal, so it cannot reach the fallback policy, the organization
                // context middleware or any handler.
                //
                // No JwtBearerEvents existed on this options object before this assignment, so nothing is
                // being replaced. If one is ever added elsewhere, COMPOSE with it rather than overwriting.
                options.Events = new JwtBearerEvents
                {
                    OnTokenValidated = context =>
                    {
                        // FindAll, not FindFirst. A JSON array claim materialises as one Claim per
                        // element, so a token carrying token_use: ["user","service"] would arrive as two
                        // claims and FindFirst would silently accept the first. Exactly one is required.
                        var tokenUse = context.Principal?.FindAll(TokenUseClaimType).ToArray() ?? [];

                        if (tokenUse.Length != 1 ||
                            !string.Equals(tokenUse[0].Value, HumanTokenUse, StringComparison.Ordinal))
                        {
                            // Ordinal and case-sensitive: 'User', 'USER' and 'user ' are different values
                            // and must not authenticate.
                            //
                            // The reason string is a FIXED CONSTANT. JwtBearerHandler logs authentication
                            // failure messages, so interpolating the offending value, the audience, the
                            // organization or any token material here would write it to a durable log.
                            context.Fail(ResourceTokenRejected);
                        }

                        return Task.CompletedTask;
                    },
                };
            });

        // PlatformAdmin gates /v1/platform/* on the platform_role claim issued by orqentra-iam.
        // It is NOT an organization role: an organization admin without platform_role gets 403.
        services.AddSingleton<IAuthorizationHandler, PlatformAdminHandler>();

        // OrganizationAdmin gates the operator secret-recovery surface on the organization `role` claim.
        // It is the FIRST tenant RBAC policy in this service and is deliberately applied to that surface
        // only — the wider connector-surface hardening is Phase D3D.
        services.AddSingleton<IAuthorizationHandler, OrganizationAdminHandler>();

        // The three connector-surface policies share ONE handler; the allowed-role set travels on the
        // requirement. A handler per policy - or per endpoint - would multiply the places a role set can be
        // got wrong.
        services.AddSingleton<IAuthorizationHandler, OrganizationRoleHandler>();

        services.AddSingleton<TenantOrganizationResolver>();

        services.AddAuthorization(options =>
        {
            options.AddPolicy(PlatformAuthorization.PolicyName, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.AddRequirements(new PlatformAdminRequirement());
            });

            // Organization-admin-only tenant actions. Requires BOTH an authenticated user and the exact
            // organization role claim — platform_role does not satisfy it under any circumstance.
            options.AddPolicy(OrganizationAuthorization.AdminPolicyName, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.AddRequirements(new OrganizationAdminRequirement());
            });

            // ── Connector surface (Phase D3D) ────────────────────────────────────────
            //
            // THE ROLE SETS ARE STATED HERE, ONCE, AND NOWHERE ELSE. Controllers name a policy; they never
            // spell a role. That is what makes the effective authorization of the whole connector surface
            // readable in one place instead of reconstructed from twenty-seven attributes.
            //
            // There is deliberately no rank arithmetic. Nothing computes that admin outranks manager: each
            // policy carries an explicit set, so a role added to the vocabulary later inherits nothing by
            // accident.
            options.AddPolicy(ConnectorAuthorization.ReadPolicyName, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.AddRequirements(new OrganizationRoleRequirement(ConnectorAuthorization.ReadRoles));
            });

            options.AddPolicy(ConnectorAuthorization.OperatePolicyName, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.AddRequirements(new OrganizationRoleRequirement(ConnectorAuthorization.OperateRoles));
            });

            options.AddPolicy(ConnectorAuthorization.ManagePolicyName, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.AddRequirements(new OrganizationRoleRequirement(ConnectorAuthorization.ManageRoles));
            });

            // ── Entity registry surface (Build Order Step 13, S13-6) ───────────────────
            // The same shared requirement and explicit role sets; no rank arithmetic, no platform-role bypass.
            options.AddPolicy(EntityAuthorization.ReadPolicyName, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.AddRequirements(new OrganizationRoleRequirement(EntityAuthorization.ReadRoles));
            });

            options.AddPolicy(EntityAuthorization.ManagePolicyName, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.AddRequirements(new OrganizationRoleRequirement(EntityAuthorization.ManageRoles));
            });

            // Every endpoint requires an authenticated user unless it opts out with [AllowAnonymous].
            //
            // This replaces the transitional TenantResourceAccess policy, whose only reason to exist was
            // to permit anonymous tenant access in Development. With that gone the requirement is plain
            // authentication, so the standard ASP.NET model expresses it — a custom policy and handler
            // here would be dead complexity that obscures what is actually enforced.
            //
            // As a fallback it also covers endpoints carrying no authorization attribute at all, which is
            // precisely how several tenant endpoints once became anonymous by omission.
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();

            // Same requirement, applied explicitly where an action needs to override a controller-level
            // attribute. Kept as a named policy purely so controllers read consistently.
            options.DefaultPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();
        });

        // ── OpenAPI / Swagger ─────────────────────────────────────────────────────────
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(c =>
        {
            c.SwaggerDoc("v1", new OpenApiInfo
            {
                Title = "Orqentra API",
                Version = "v1",
                Description = "Orqentra Organizational Intelligence Platform — REST API",
            });

            c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Name = "Authorization",
                Type = SecuritySchemeType.Http,
                Scheme = "bearer",
                BearerFormat = "JWT",
                In = ParameterLocation.Header,
                Description = "JWT RS256 access token (15-minute expiry). Format: Bearer {token}",
            });

            c.AddSecurityRequirement(new OpenApiSecurityRequirement
            {
                {
                    new OpenApiSecurityScheme
                    {
                        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
                    },
                    []
                }
            });
        });

        // ── CORS (Development only — allows local dashboard origin) ───────────────────
        services.AddCors(options =>
            options.AddPolicy("LocalDashboard", policy =>
                policy.WithOrigins("http://localhost:5174")
                      .AllowAnyMethod()
                      .AllowAnyHeader()));

        return services;
    }
}
