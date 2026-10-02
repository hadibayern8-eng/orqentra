using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Events;
using OrqentraApi.Health.Platform;
using OrqentraApi.Invitations;
using OrqentraApi.Memberships;
using OrqentraApi.Organizations;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Connectors;
using OrqentraApi.Tests.Events;
using OrqentraApi.Tests.Invitations;
using OrqentraApi.Tests.Memberships;
using OrqentraApi.Tests.Organizations;
using OrqentraApi.Tests.Users;
using OrqentraApi.Users;

namespace OrqentraApi.Tests;

public sealed class ApiWebApplicationFactory : WebApplicationFactory<Program>
{
    /// <summary>
    /// The issuer both halves of the test contract agree on. Must match what
    /// <see cref="MintToken"/> stamps, or every token is rejected — which is the point: issuer
    /// validation is enforced here exactly as it is in a real deployment.
    /// </summary>
    public const string TestIssuer = "orqentra-iam-test";

    /// <summary>Default organization for tests that only need "some tenant".</summary>
    public const string DefaultOrgId = "00000000-0000-0000-0000-000000000001";

    /// <summary>The API's own resource identity. A token must name it to authenticate here.</summary>
    public const string ApiAudience = "orqentra-api";

    /// <summary>IAM's resource identity. A human token names it too; the API must NOT accept it alone.</summary>
    public const string IamAudience = "orqentra-iam";

    /// <summary>The ingest boundary's identity, carried by service tokens and never accepted here.</summary>
    public const string IngestAudience = "orqentra-ingest";

    /// <summary>Principal classes. The API accepts only <see cref="HumanTokenUse"/>.</summary>
    public const string HumanTokenUse = "user";
    public const string ServiceTokenUse = "service";

    /// <summary>
    /// Exactly what orqentra-iam mints for a human session: both human resource servers, in order.
    /// A token carrying this satisfies the API's single-audience check by MEMBERSHIP.
    /// </summary>
    public static readonly string[] DefaultHumanAudiences = [ApiAudience, IamAudience];

    /// <summary>
    /// A syntactically valid ingest base URL that resolves to nothing. Startup validation must pass;
    /// dispatch must never actually travel here.
    /// </summary>
    public const string UnusedTestIngestBaseUrl = "http://ingest.invalid:1";

    /// <summary>
    /// A REAL RSA key pair, generated once per test run and held as PEM.
    ///
    /// <para>
    /// Since Batch C2 the API has no signature bypass — there is no configuration under which it
    /// accepts an unsigned or unverified token — so tests must sign properly, and in doing so they
    /// exercise the same validation path production uses instead of a test-only shortcut.
    /// </para>
    ///
    /// <para>
    /// xUnit runs test classes in parallel and <see cref="RSA"/> instance members are not
    /// thread-safe, so <see cref="MintToken"/> serialises use of this key through
    /// <see cref="SignLock"/>. Signing concurrently on one instance produces intermittently
    /// corrupt signatures that surface as flaky 401s and look like authorization bugs.
    /// </para>
    ///
    /// <para>
    /// Never disposed: Microsoft.IdentityModel caches signature providers globally by key, so a
    /// disposed key comes back later as <c>ObjectDisposedException</c> from the cache. It lives
    /// for the test run, which is exactly as long as it is needed.
    /// </para>
    /// </summary>
    private static readonly RSA TestSigningRsa = RSA.Create(2048);

    private static readonly object SignLock = new();

    /// <summary>The public half, which is all the API host is ever given.</summary>
    public static readonly string TestPublicKeyPem = TestSigningRsa.ExportSubjectPublicKeyInfoPem();

    /// <summary>
    /// A syntactically valid connection string that is never dialled.
    ///
    /// <para>
    /// The host refuses to start without <c>ConnectionStrings:Postgres</c>, so integration tests
    /// must supply one even though every repository is replaced by an in-memory fake below. It
    /// deliberately names <c>orqentra_api</c> rather than the privileged schema owner, both
    /// because the startup guard rejects the latter and because a fixture should never model a
    /// configuration the runtime forbids.
    /// </para>
    /// </summary>
    public const string UnusedTestConnectionString =
        "Host=127.0.0.1;Port=1;Database=orqentra_test_never_dialled;Username=orqentra_api;Password=not-used;";

    // Exposed so event endpoint tests can seed data before making HTTP calls.
    public InMemoryEventRepository EventRepository { get; } = new();

    // Exposed so connector metrics tests can seed sync run history.
    public InMemoryOdooSyncHistoryRepository SyncHistoryRepository { get; } = new();

    // Exposed so C+1-C2 discovery-read tests can seed persisted discovery snapshots.
    public InMemoryOdooDiscoveryRepository DiscoveryRepository { get; } = new();

    // Exposed so backfill tests can inspect calls and configure results.
    public InMemoryOdooBackfillService BackfillService { get; } = new();

    // Exposed so organization endpoint tests can seed additional orgs.
    public InMemoryOrganizationRepository OrganizationRepository { get; } = new();

    // Exposed so user endpoint tests can seed users per-org.
    public InMemoryUserRepository UserRepository { get; } = new();

    // Exposed so invitation endpoint tests can seed invitations per-org.
    public InMemoryInvitationRepository InvitationRepository { get; } = new();

    // Exposed so membership endpoint tests can seed memberships per-org.
    public InMemoryMembershipRepository MembershipRepository { get; } = new();

    /// <summary>
    /// Supplies the PUBLIC half of the test key and the agreed issuer.
    ///
    /// <para>
    /// Without these the API refuses to boot at all — deliberately, so that a deployment can
    /// never come up in an unauthenticated state. Applied here rather than in each test class so
    /// no test can accidentally run against a differently-configured host, and so a later
    /// <c>WithWebHostBuilder</c> can still override it to prove a negative.
    /// </para>
    /// </summary>
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Jwt:PublicKey", TestPublicKeyPem);
        builder.UseSetting("Jwt:Issuer", TestIssuer);
        builder.UseSetting("ConnectionStrings:Postgres", UnusedTestConnectionString);

        // The ingest destination is REQUIRED configuration with no repository default, so the test host
        // supplies its own. It is deliberately unroutable: every suite that exercises dispatch replaces
        // the dispatcher itself, so a test that accidentally reached the network would fail loudly
        // rather than posting somewhere real.
        builder.UseSetting("Connectors:IngestBaseUrl", UnusedTestIngestBaseUrl);

        // ITEM 12, S5a — the IAM service-token edge is REQUIRED configuration with no repository default.
        // TEST values only: a loopback port nothing listens on, and a client id and secret that are plainly
        // fixtures. No suite reaches IAM through the host — dispatch suites replace the dispatcher — so a test
        // that accidentally tried would fail at once rather than touch a real principal.
        UseTestIamServiceToken(builder);
    }

    /// <summary>
    /// ITEM 12, S5a — the REQUIRED IAM service-token configuration, as TEST values, for every host this
    /// suite builds (including the standalone hosts of the live-RLS and readiness suites). One definition,
    /// so no host can drift to a different — or a real — value.
    /// </summary>
    public static void UseTestIamServiceToken(IWebHostBuilder builder)
    {
        builder.UseSetting("IamServiceToken:BaseUrl", UnusedTestIamBaseUrl);
        builder.UseSetting("IamServiceToken:ClientId", TestServicePrincipalClientId);
        builder.UseSetting("IamServiceToken:ClientSecret", TestServicePrincipalClientSecret);
    }

    /// <summary>ITEM 12, S5a — an IAM address that passes the destination rule and reaches nothing.</summary>
    public const string UnusedTestIamBaseUrl = "http://127.0.0.1:1";

    /// <summary>ITEM 12, S5a — fixture service-principal identity. Never a real credential.</summary>
    public const string TestServicePrincipalClientId = "test-fixture-service-principal";

    /// <summary>ITEM 12, S5a — fixture secret, IAM's minimum length. Never a real credential.</summary>
    public const string TestServicePrincipalClientSecret = "test-fixture-secret-not-a-credential-0000";

    /// <summary>
    /// Mints a token matching orqentra-iam's issuance contract: RS256, the agreed issuer, and the
    /// sub/org/role/jti (+ optional platform_role) claim set, PLUS the resource audience and the
    /// principal class the API now enforces.
    /// </summary>
    /// <remarks>
    /// THE DEFAULT IS A VALID POST-S1a HUMAN TOKEN. That is deliberate: roughly forty call sites
    /// across the suite want "a legitimate caller", and making each one restate the audience and
    /// token_use would be noise that drifts. The negatives opt OUT through the flags below, which
    /// exist so a test can present a genuinely ABSENT claim rather than an empty one — only a
    /// missing claim proves there is no default-admitting path.
    /// </remarks>
    /// <param name="key">
    /// Signing key. Defaults to a fresh instance of the trusted test key; pass a different one to
    /// prove that a valid signature from the wrong key is still rejected.
    /// </param>
    public static string MintToken(
        string org = DefaultOrgId,
        string role = "admin",
        string? platformRole = null,
        string issuer = TestIssuer,
        RSA? key = null,
        DateTime? expires = null,
        bool includeOrg = true,
        // A token with NO role claim at all, as distinct from one carrying an empty value. Both
        // must fail closed, and only a genuinely absent claim proves there is no fallback path.
        bool includeRole = true,
        string? userId = null,
        // ── S1b: resource audience and principal class ──────────────────────────────────────────
        // false emits NO aud claim at all, which is the shape of every token minted before S1a.
        bool includeAudience = true,
        // Overrides the audience set; null means DefaultHumanAudiences. An empty array with
        // includeAudience still true emits no aud claim, same as omitting it.
        IReadOnlyCollection<string>? audiences = null,
        // false emits NO token_use claim — the legacy shape, and the case D negative.
        bool includeTokenUse = true,
        // A single token_use value other than "user", for the wrong-class and case-variant cases.
        string tokenUse = HumanTokenUse,
        // SEVERAL token_use claims, for the duplicate-claim invariant. A JSON array claim
        // materialises as one Claim per element, so this is how a duplicate genuinely arrives.
        IReadOnlyCollection<string>? tokenUseValues = null)
    {
        var claims = new List<Claim>
        {
            new("sub", userId ?? "00000000-0000-0000-0000-0000000000u1"),
            new("jti", Guid.NewGuid().ToString()),
        };
        if (includeRole) claims.Add(new Claim("role", role));
        if (includeOrg) claims.Add(new Claim("org", org));
        if (platformRole is not null) claims.Add(new Claim("platform_role", platformRole));

        // aud is written as CLAIMS rather than through the JwtSecurityToken audience parameter, so a
        // token can carry zero, one or several audiences. Several same-named claims serialise as a
        // JSON array, which is exactly what orqentra-iam emits.
        if (includeAudience)
        {
            foreach (var audience in audiences ?? DefaultHumanAudiences)
            {
                claims.Add(new Claim("aud", audience));
            }
        }

        if (includeTokenUse)
        {
            foreach (var value in tokenUseValues ?? [tokenUse])
            {
                claims.Add(new Claim("token_use", value));
            }
        }

        // notBefore must precede expires, including on deliberately-expired fixtures.
        var exp = expires ?? DateTime.UtcNow.AddMinutes(15);
        var nbf = exp.AddMinutes(-16);

        string Write(RSA signingRsa)
        {
            var token = new JwtSecurityToken(
                issuer: issuer,
                claims: claims,
                notBefore: nbf,
                expires: exp,
                signingCredentials: new SigningCredentials(
                    new RsaSecurityKey(signingRsa), SecurityAlgorithms.RsaSha256));

            return new JwtSecurityTokenHandler().WriteToken(token);
        }

        // Caller-supplied keys are per-test and used from one thread; the shared key is not, so
        // only that path needs serialising. See TestSigningRsa.
        if (key is not null) return Write(key);
        lock (SignLock) return Write(TestSigningRsa);
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            // Register the test-only exception-throwing controller
            services.AddControllers()
                .AddApplicationPart(typeof(TestExceptionsController).Assembly);

            // Swap out PostgresConnectorRepository with the thread-safe in-memory fake.
            // Registered as singleton so data persists across multiple HTTP requests
            // within a single test (mimics the original ConcurrentDictionary behavior).
            services.RemoveAll<IConnectorRepository>();
            services.AddSingleton<IConnectorRepository, InMemoryConnectorRepository>();

            // ConnectorService stays scoped — it can inject the singleton repository.
            services.RemoveAll<IConnectorService>();
            services.AddScoped<IConnectorService, ConnectorService>();

            // Runtime Event-Type H1c: the declaration replacement reaches PostgreSQL in production (row lock, CAS,
            // audit). This host has none, so ordinary HTTP tests apply declarations to the in-memory store; the guard
            // itself is proved by its own unit tests and on real PostgreSQL.
            services.RemoveAll<OrqentraApi.Connectors.Framework.EventTypeCoverage.IConnectorDeclarationReplacement>();
            services.AddScoped<OrqentraApi.Connectors.Framework.EventTypeCoverage.IConnectorDeclarationReplacement>(sp =>
                new OrqentraApi.Tests.Connectors.EventTypeCoverage.InMemoryConnectorDeclarationReplacement(
                    sp.GetRequiredService<IConnectorRepository>()));

            // Swap out ClickHouseEventRepository with InMemoryEventRepository.
            // Singleton so seeded data is visible across requests within a test.
            services.RemoveAll<IEventRepository>();
            services.AddSingleton<IEventRepository>(EventRepository);

            services.RemoveAll<IEventService>();
            services.AddScoped<IEventService, EventService>();

            // Swap out OdooConnectorService with the in-memory test double.
            // Also remove the orchestrator (needs DB repos) — not used in integration tests.
            // Re-register IOdooSyncHistoryRepository as the singleton in-memory fake so
            // ConnectorsController.List() can query today's sync totals without hitting Postgres.
            services.RemoveAll<IOdooSyncHistoryRepository>();
            services.AddSingleton<IOdooSyncHistoryRepository>(SyncHistoryRepository);
            services.RemoveAll<OdooModelSyncOrchestrator>();
            services.RemoveAll<IOdooConnectorService>();
            services.AddScoped<IOdooConnectorService, InMemoryOdooConnectorService>();

            // AND THE SYNC EXECUTOR THAT NEEDS IT. After the sync cutover the production
            // OdooSyncExecutor takes OdooModelSyncOrchestrator, so removing the orchestrator above
            // while leaving the executor registered makes ValidateOnBuild fail for EVERY request in
            // this host — which is exactly how this was caught: unrelated membership, invitation and
            // auth endpoint tests all failed at host construction, not at anything they assert.
            //
            // Removing it is correct rather than a workaround: this factory replaces
            // IOdooConnectorService with an in-memory double, so nothing in this host reaches the
            // generic sync chain at all. Tests that DO exercise the real chain build their own host —
            // see SyncCutoverLiveRlsTests — precisely because a shared factory that fakes the service
            // could never prove the executor.
            services.RemoveAll<IConnectorOperationExecutor<
                OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult>>();

            // Swap out OdooBackfillService with the in-memory test double.
            services.RemoveAll<IOdooBackfillService>();
            services.AddSingleton<IOdooBackfillService>(BackfillService);

            // Swap out OdooDiscoveryService with the in-memory test double. IOdooDiscoveryRepository
            // now ALSO needs a fake (C+1-C2): OdooDiscoveryReadProvider and
            // OdooDiscoveryDetailController depend on it directly, not on IOdooDiscoveryService, so
            // leaving it unregistered would fail DI resolution for ConnectorReadController and
            // OdooDiscoveryDetailController on every request, not just discovery-specific ones —
            // both list a resolver/repository requiring it as a constructor parameter.
            services.RemoveAll<IOdooDiscoveryRepository>();
            services.AddSingleton<IOdooDiscoveryRepository>(DiscoveryRepository);
            services.RemoveAll<IOdooDiscoveryService>();
            services.AddScoped<IOdooDiscoveryService, InMemoryOdooDiscoveryService>();

            // Swap out PostgresOrganizationRepository with the in-memory fake.
            services.RemoveAll<IOrganizationRepository>();
            services.AddSingleton<IOrganizationRepository>(OrganizationRepository);

            // Swap out PostgresUserRepository with the in-memory fake.
            services.RemoveAll<IUserRepository>();
            services.AddSingleton<IUserRepository>(UserRepository);

            // Swap out PostgresInvitationRepository with the in-memory fake.
            services.RemoveAll<IInvitationRepository>();
            services.AddSingleton<IInvitationRepository>(InvitationRepository);

            // Swap out PostgresMembershipRepository with the in-memory fake.
            services.RemoveAll<IMembershipRepository>();
            services.AddSingleton<IMembershipRepository>(MembershipRepository);

            // Replace Odoo API client factory with a no-op stub —
            // it will never be called because InMemoryOdooConnectorService handles everything.
            services.RemoveAll<IOdooApiClientFactory>();
            services.AddSingleton<IOdooApiClientFactory, NoOpOdooApiClientFactory>();

            // ── GENERIC TEST-CONNECTION: in-memory equivalents for the LIVE path ──────
            //
            // Ordinary test-connection now runs through the generic orchestrator, which resolves
            // eligibility from the configuration repository and writes a mandatory audit pair. Both
            // reach PostgreSQL in production, and this host has none — so without doubles every
            // test-connection route test would 500 on infrastructure rather than on behaviour.
            //
            // The ORCHESTRATOR ITSELF IS NOT REPLACED, and that is the point: these tests exercise
            // the real eligibility gate, the real candidate capture and the real compare-and-set
            // over in-memory storage. Only the two edges that need a database are swapped.
            // ONLY the test-connection orchestrator is swapped — the configuration surface is left
            // exactly as production registers it, because other endpoint tests customise it
            // themselves and a global replacement here would fight them.
            services.RemoveAll<IConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration>>();
            services.AddScoped<IConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration>>(sp =>
                TestConnectionWiring.ForHost(
                    (InMemoryConnectorRepository)sp.GetRequiredService<IConnectorRepository>()));

            // Replace the secret store with an in-memory test double. There is no encryptor
            // to replace: Phase D removed the AES path from the API entirely.
            services.RemoveAll<ISecretStore>();
            services.AddSingleton<ISecretStore, InMemorySecretStore>();

            // ── Kafka telemetry warm-up: removed from the TEST host only ──────────────
            //
            // KafkaTelemetryWarmup is a fire-and-forget startup optimisation. In production it pays
            // the one-off AdminClient construction and first metadata fetch in the background so
            // neither lands on a request thread. Nothing asserts it, and the platform-health tests
            // drive IKafkaTelemetry directly through their own doubles.
            //
            // In the TEST host it is actively harmful. Every WebApplicationFactory starts another
            // one, each builds a native librdkafka handle, and past roughly a hundred hosts in one
            // run the process dies with
            //
            //     System.AccessViolationException at Confluent.Kafka.Impl.NativeMethods
            //         .rd_kafka_metadata(...)
            //
            // which ABORTS the whole test run mid-suite. The failure is in native memory, so it
            // reports as a crashed test host rather than as a failing test, and the summary line
            // printed just before it says "Passed!" - which is how a truncated run can look green.
            //
            // Removing it changes no behaviour under test: IKafkaTelemetry stays registered, and a
            // request that needs Kafka telemetry still constructs it on demand.
            //
            // Only these two implementations are removed. RemoveAll<IHostedService>() would ALSO
            // remove GenericWebHostService - the hosted service that starts the web host and builds
            // the request pipeline - leaving a factory with no server behind it.
            foreach (var descriptor in services
                         .Where(d => d.ServiceType == typeof(IHostedService)
                                  && d.ImplementationType is not null
                                  && (d.ImplementationType == typeof(KafkaTelemetryWarmup)
                                   || d.ImplementationType == typeof(OdooSchedulerService)))
                         .ToList())
            {
                services.Remove(descriptor);
            }

            // LAST, so it wins over every swap above.
            TestOverrides?.Invoke(services);
        });

        return base.CreateHost(builder);
    }

    /// <summary>
    /// Service replacements applied AFTER every swap this factory makes in <see cref="CreateHost"/>.
    ///
    /// WHY THIS EXISTS. <c>WithWebHostBuilder(b =&gt; b.ConfigureTestServices(...))</c> cannot replace
    /// a service this factory also swaps: <see cref="CreateHost"/> registers its swaps AFTER those
    /// callbacks run, so they silently win and the test's replacement never takes effect. A test
    /// that must stand in for one of them — a tripwire that proves a route calls NOTHING, say —
    /// sets this on a fresh factory instead. Found when exactly such a tripwire turned out to be
    /// inert, which made its "zero calls" assertion vacuous until its own anti-vacuity check caught it.
    /// </summary>
    public Action<IServiceCollection>? TestOverrides { get; init; }
}

/// <summary>
/// Client helpers shared by every endpoint test.
///
/// <para>
/// Written as extensions on <see cref="WebApplicationFactory{T}"/> rather than as members of
/// <see cref="ApiWebApplicationFactory"/> so they also work on the derived factory that
/// <c>WithWebHostBuilder</c> returns, which is where the negative-path tests live.
/// </para>
/// </summary>
public static class ApiTestClientExtensions
{
    /// <summary>
    /// A client authenticated as a member of <paramref name="org"/>.
    ///
    /// <para>
    /// This is the only way to reach a tenant-scoped endpoint. The organization travels in the
    /// token and nowhere else — there is no <c>?organization_id=</c> parameter to pass — so a
    /// test that wants a different tenant must present a different token, exactly as a real
    /// client would.
    /// </para>
    /// </summary>
    public static HttpClient CreateClientForOrg(
        this WebApplicationFactory<Program> factory,
        string org = ApiWebApplicationFactory.DefaultOrgId,
        string role = "admin",
        string? platformRole = null)
        => factory.CreateClientWithToken(
            ApiWebApplicationFactory.MintToken(org, role, platformRole));

    /// <summary>A client presenting an arbitrary bearer token, valid or not.</summary>
    public static HttpClient CreateClientWithToken(
        this WebApplicationFactory<Program> factory,
        string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}

// Stub API client factory — never called in integration tests.
file sealed class NoOpOdooApiClientFactory : IOdooApiClientFactory
{
    public IOdooApiClient Create(string baseUrl, string apiMode)
        => throw new InvalidOperationException(
            "NoOpOdooApiClientFactory must not be called in integration tests.");
}

// Test-only fixture for the global exception filter. Explicitly anonymous: it serves no tenant
// data, and without this it is caught by the API's fallback authorization policy (which requires
// an authenticated user for any endpoint carrying no authorization attribute).
[ApiController]
[Route("test-exceptions")]
[AllowAnonymous]
public sealed class TestExceptionsController : ControllerBase
{
    [HttpGet("validation")]
    public IActionResult ThrowValidation()
        => throw new ValidationException("email is invalid");

    [HttpGet("argument")]
    public IActionResult ThrowArgument()
        => throw new ArgumentException("bad argument value");

    [HttpGet("unauthorized")]
    public IActionResult ThrowUnauthorized()
        => throw new UnauthorizedAccessException();

    [HttpGet("not-found")]
    public IActionResult ThrowNotFound()
        => throw new KeyNotFoundException("resource not found");

    [HttpGet("conflict")]
    public IActionResult ThrowConflict()
        => throw new InvalidOperationException("duplicate key");

    [HttpGet("not-implemented")]
    public IActionResult ThrowNotImplemented()
        => throw new NotImplementedException();

    [HttpGet("unhandled")]
    public IActionResult ThrowUnhandled()
        => throw new Exception("unexpected failure");
}
