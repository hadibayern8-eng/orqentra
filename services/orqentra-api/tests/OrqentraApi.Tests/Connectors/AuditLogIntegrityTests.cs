using OrqentraApi.Connectors.Framework;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Events;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Events;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Verifies that a failed backfill audit-log write is propagated as a typed exception and
/// cannot be silently converted into a successful or degraded backfill result.
/// </summary>
public sealed class AuditLogIntegrityTests
{
    // ── Type contract: the exception cannot be intercepted as a client/degraded result ──
    // The Odoo connector controller catches KeyNotFoundException / ArgumentException /
    // InvalidOperationException and turns them into NOT_FOUND / INVALID_MODE / BACKFILL_FAILED
    // responses. AuditLogWriteException must be none of these so the failure surfaces as a
    // true server error rather than a "completed" backfill.
    [Fact]
    public void AuditLogWriteException_IsNotConvertibleToAClientOrDegradedResult()
    {
        typeof(AuditLogWriteException).Should().BeDerivedFrom<Exception>();
        typeof(AuditLogWriteException).Should().NotBeAssignableTo<KeyNotFoundException>();
        typeof(AuditLogWriteException).Should().NotBeAssignableTo<ArgumentException>();
        typeof(AuditLogWriteException).Should().NotBeAssignableTo<InvalidOperationException>();
    }

    // ── Behavior: unconfigured audit connection aborts the backfill immediately ──
    [Fact]
    public async Task RunBackfill_WhenAuditConnectionUnconfigured_ThrowsAndDoesNotComplete()
    {
        const string org = "00000000-0000-0000-0000-000000000001";

        var connectors = await BuildSingleOdooConnectorRepo(org);

        // No PostgreSQL connection string at all — audit write must reject, not silently skip.
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>())
            .Build();

        var service = BuildService(connectors, config);
        // Legacy sole-instance resolution, exactly as the id-less backfill route performs it.
        var connectorId = (await OdooConnectorInstance.ResolveSoleAsync(connectors, org)).ConnectorId;

        Func<Task> act = () => service.RunBackfillAsync(
            ConnectorExecutionContext.ForOrganization(org, connectorId),
            BackfillRequestWithExplicitModels());

        await act.Should().ThrowAsync<AuditLogWriteException>(
            "a missing audit connection must abort the backfill, never silently succeed or degrade");
    }

    // ── Behavior: unreachable audit endpoint aborts the backfill ──
    [Fact]
    public async Task RunBackfill_WhenAuditWriteFails_ThrowsAndDoesNotComplete()
    {
        const string org = "00000000-0000-0000-0000-000000000001";

        var connectors = await BuildSingleOdooConnectorRepo(org);

        // A configured but unreachable PostgreSQL endpoint forces the audit insert to fail.
        // Port 1 yields an immediate connection refusal; short timeouts bound any delay.
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] =
                    "Host=127.0.0.1;Port=1;Database=unreachable;Username=x;Password=x;" +
                    "Timeout=2;Command Timeout=2",
            })
            .Build();

        var service = BuildService(connectors, config);
        // Legacy sole-instance resolution, exactly as the id-less backfill route performs it.
        var connectorId = (await OdooConnectorInstance.ResolveSoleAsync(connectors, org)).ConnectorId;

        Func<Task> act = () => service.RunBackfillAsync(
            ConnectorExecutionContext.ForOrganization(org, connectorId),
            BackfillRequestWithExplicitModels());

        await act.Should().ThrowAsync<AuditLogWriteException>();
    }

    // ── Shared helpers ────────────────────────────────────────────────────────

    private static async Task<InMemoryConnectorRepository> BuildSingleOdooConnectorRepo(string org)
    {
        var repo = new InMemoryConnectorRepository();
        await repo.CreateAsync(new ConnectorRecord
        {
            ConnectorId        = Guid.NewGuid(),
            OrganizationId     = org,
            ConnectorType      = "erp",
            SourceSystem       = "odoo",
            CredentialRef      = "",
            AuthMethod         = "api_key",
            TransportMode      = "polling",
            PollingIntervalSec = 300,
            Version            = "17.0",
            Enabled            = true,
            CreatedAt          = DateTimeOffset.UtcNow,
            UpdatedAt          = DateTimeOffset.UtcNow,
        });
        return repo;
    }

    /// <summary>
    /// The service over the REAL generic chain, with every seam PAST the audit a THROWING double.
    ///
    /// That combination is the assertion: the audit is written BEFORE eligibility, so if the audit
    /// aborts correctly nothing below it runs — and "nothing below it runs" is proven by every seam it
    /// would then touch (secret store, source client factory, ingest factory) throwing on contact.
    ///
    /// DISCOVERY IS DELIBERATELY A BENIGN, EMPTY DOUBLE, AND THAT IS THE BACKFILL CUTOVER, NOT A
    /// WEAKENING. The target-model plan is now frozen ONCE, before the audit, so the audit and the
    /// executed plan can never come from two different snapshots. The discovery read is therefore a
    /// legitimate PRE-audit step; a throwing double there would abort the request before reaching the
    /// audit and prove nothing about audit integrity.
    /// </summary>
    private static OdooBackfillService BuildService(
        InMemoryConnectorRepository connectors, IConfiguration config) =>
        D5TestWiring.BuildBackfillService(
            connectors,
            new ThrowingSecretStore(),
            new ThrowingApiClientFactory(),
            new EmptyDiscoveryRepository(),
            new InMemoryOdooSyncHistoryRepository(),
            new InMemoryEventRepository(),
            new ThrowingHttpClientFactory(),
            config,
            D5TestWiring.BuildResolver(connectors, config).Configuration);

    /// <summary>
    /// A typed request, as both HTTP routes now deliver one. Dry-run with an explicit model, so even a
    /// run that somehow got past the audit could mutate nothing.
    /// </summary>
    private static ConnectorBackfillRequest BackfillRequestWithExplicitModels() => new()
    {
        Mode     = ConnectorBackfillMode.RebuildMissing,
        DryRun   = true,
        Entities = new List<string> { "sale.order" },
    };

    // ── Minimal stubs for dependencies not exercised before the audit write ──
    private sealed class ThrowingSecretStore : ISecretStore
    {
        public Task StoreSecretAsync(CredentialReference reference, string secretName, string secretValue, CancellationToken ct = default)
            => throw new NotSupportedException("not used before audit write");
        public Task<string?> GetSecretAsync(CredentialReference reference, string secretName, CancellationToken ct = default)
            => throw new NotSupportedException("not used before audit write");
        public Task ApplySecretChangesAsync(CredentialReference reference, IReadOnlyList<SecretFieldChange> changes, CancellationToken ct = default)
            => throw new NotSupportedException("not used before audit write");
        public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(CredentialReference reference, CancellationToken ct = default)
            => throw new NotSupportedException("not used before audit write");
        public Task<bool> HasSecretAsync(CredentialReference reference, string secretName, CancellationToken ct = default)
            => throw new NotSupportedException("not used before audit write");
    }

    private sealed class ThrowingApiClientFactory : IOdooApiClientFactory
    {
        public IOdooApiClient Create(string baseUrl, string apiMode)
            => throw new NotSupportedException("not used before audit write");
    }

    /// <summary>
    /// No snapshot exists — the ordinary answer for a connector never discovered. Saving is not a
    /// backfill operation at all, so it still throws: backfill must never write a snapshot.
    /// </summary>
    private sealed class EmptyDiscoveryRepository : IOdooDiscoveryRepository
    {
        public Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot snapshot, CancellationToken ct = default)
            => throw new NotSupportedException("backfill never writes a discovery snapshot");
        public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(string organizationId, Guid connectorId, CancellationToken ct = default)
            => Task.FromResult<OdooDiscoverySnapshot?>(null);
    }

    private sealed class ThrowingHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
            => throw new NotSupportedException("not used before audit write");
    }
}
