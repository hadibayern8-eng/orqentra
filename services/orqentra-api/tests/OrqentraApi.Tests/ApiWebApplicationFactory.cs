using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Events;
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
    // Exposed so event endpoint tests can seed data before making HTTP calls.
    public InMemoryEventRepository EventRepository { get; } = new();

    // Exposed so connector metrics tests can seed sync run history.
    public InMemoryOdooSyncHistoryRepository SyncHistoryRepository { get; } = new();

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

            // Swap out OdooBackfillService with the in-memory test double.
            services.RemoveAll<IOdooBackfillService>();
            services.AddSingleton<IOdooBackfillService>(BackfillService);

            // Swap out OdooDiscoveryService with the in-memory test double.
            services.RemoveAll<IOdooDiscoveryRepository>();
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

            // Replace secret store and encryptor with in-memory test doubles.
            services.RemoveAll<ISecretStore>();
            services.AddSingleton<ISecretStore, InMemorySecretStore>();
            services.RemoveAll<ISecretEncryptor>();
            services.AddSingleton<ISecretEncryptor, NoOpSecretEncryptor>();
        });

        return base.CreateHost(builder);
    }
}

// Passthrough encryptor for integration tests — no real encryption needed.
file sealed class NoOpSecretEncryptor : ISecretEncryptor
{
    public string Encrypt(string plainText) => $"noop:{plainText}";
    public string Decrypt(string cipherText) =>
        cipherText.StartsWith("noop:", StringComparison.Ordinal)
            ? cipherText["noop:".Length..]
            : cipherText;
}

// Stub API client factory — never called in integration tests.
file sealed class NoOpOdooApiClientFactory : IOdooApiClientFactory
{
    public IOdooApiClient Create(string baseUrl, string apiMode)
        => throw new InvalidOperationException(
            "NoOpOdooApiClientFactory must not be called in integration tests.");
}

[ApiController]
[Route("test-exceptions")]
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
