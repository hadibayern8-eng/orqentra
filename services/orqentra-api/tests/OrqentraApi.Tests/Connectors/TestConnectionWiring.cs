using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Wiring for the LIVE generic Test Connection path, so adapter tests exercise what production
/// actually runs.
///
/// After the live cutover <c>OdooConnectorAdapter</c> no longer calls
/// <c>IOdooConnectorService.TestConnectionAsync</c>; it calls
/// <c>IConnectorTestConnectionOrchestrator&lt;OdooRuntimeConfiguration&gt;</c>. A recording Odoo
/// service therefore proves nothing about test-connection any more, and tests that asserted such a
/// delegation were updated deliberately rather than patched to keep passing.
///
/// The orchestrator here is the REAL one over the REAL eligibility service and the REAL runtime
/// builder — only the network tester and the audit sink are doubles. Stubbing the orchestrator was
/// not an option and that is a feature: <c>ConnectorTestConnectionOutcome</c>'s factories are
/// internal to the framework, so no test double can fabricate a "Verified" outcome, exactly as no
/// source adapter can.
/// </summary>
internal static class TestConnectionWiring
{
    /// <summary>A tester that answers without a network, so adapter mapping can be exercised.</summary>
    internal sealed class FakeTester : IConnectorConnectionTester<OdooRuntimeConfiguration>
    {
        public int Invocations { get; private set; }
        public List<Guid?> Connectors { get; } = [];
        public List<string> Organizations { get; } = [];

        public bool Succeeds { get; init; } = true;
        public string? Message { get; init; } = "Connection successful";
        public string? SourceVersion { get; init; } = "17.0";
        public string SourceSystem { get; init; } = OdooConnectorAdapter.OdooSourceSystem;

        /// <summary>Holds the tester inside its call so a test can move the row underneath it.</summary>
        public bool Gated { get; init; }

        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Completes once the tester is INSIDE the call — the deterministic race window.</summary>
        public TaskCompletionSource Entered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _release.TrySetResult();

        public async Task<ConnectorConnectionTestResult> TestAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration,
            CancellationToken ct = default)
        {
            Invocations++;
            Connectors.Add(context.ConnectorId);
            Organizations.Add(context.OrganizationId);
            Entered.TrySetResult();
            if (Gated) await _release.Task;

            return Succeeds
                ? ConnectorConnectionTestResult.Success(Message, SourceVersion)
                : ConnectorConnectionTestResult.Failure(Message ?? "Authentication failed");
        }
    }

    /// <summary>Records the mandatory audit pair without a database.</summary>
    internal sealed class RecordingAudit : IConnectorTestConnectionAudit
    {
        public int RequestedCalls { get; private set; }
        public int CompletedCalls { get; private set; }
        public List<ConnectorTestConnectionAuditFacts> CompletedFacts { get; } = [];
        public List<ConnectorRequestProvenance> RequestedProvenance { get; } = [];
        public List<CancellationToken> CompletedTokens { get; } = [];

        /// <summary>Simulates a fail-closed audit outage.</summary>
        public bool FailRequested { get; init; }

        /// <summary>Simulates a best-effort completion outage. Must never surface to the caller.</summary>
        public bool FailCompleted { get; init; }

        public Task WriteRequestedAsync(ConnectorExecutionContext context, CancellationToken ct)
        {
            RequestedCalls++;
            RequestedProvenance.Add(context.Provenance);

            if (FailRequested)
                throw new AuditLogWriteException(
                    "Injected audit outage.", new InvalidOperationException("injected"));

            return Task.CompletedTask;
        }

        public Task WriteCompletedBestEffortAsync(
            ConnectorExecutionContext context, ConnectorTestConnectionAuditFacts facts,
            CancellationToken ct)
        {
            CompletedCalls++;
            CompletedFacts.Add(facts);
            CompletedTokens.Add(ct);

            // The real writer swallows its own failures; a double that threw would be modelling a
            // contract the interface forbids.
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// A tester that must never run. Passed to adapter tests about OTHER operations, so an
    /// accidental test-connection call in those tests fails loudly instead of passing quietly.
    /// </summary>
    internal sealed class UnusedTester : IConnectorConnectionTester<OdooRuntimeConfiguration>
    {
        public string SourceSystem => OdooConnectorAdapter.OdooSourceSystem;

        public Task<ConnectorConnectionTestResult> TestAsync(
            ConnectorExecutionContext context, OdooRuntimeConfiguration configuration,
            CancellationToken ct = default)
            => throw new InvalidOperationException(
                "This test was not supposed to reach the source connection tester.");
    }

    internal sealed record Rig(
        IConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration> Orchestrator,
        FakeTester Tester,
        RecordingAudit Audit,
        LegacyBackedConfigurationRepository Columns,
        InMemoryConnectorRepository Connectors);

    /// <summary>
    /// A live orchestrator over one seeded, generically-configured connector at
    /// <paramref name="revision"/>, verified at <paramref name="verified"/>.
    /// </summary>
    internal static Rig Build(
        string organizationId,
        Guid connectorId,
        long revision = 5L,
        long? verified = 5L,
        FakeTester? tester = null,
        RecordingAudit? audit = null,
        InMemoryConnectorRepository? repository = null)
    {
        var repo = repository ?? new InMemoryConnectorRepository();
        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();

        if (repo.FindAsync(connectorId, organizationId).GetAwaiter().GetResult() is null)
        {
            repo.CreateAsync(new OrqentraApi.Connectors.Models.ConnectorRecord
            {
                ConnectorId = connectorId,
                OrganizationId = organizationId,
                ConnectorType = "erp",
                SourceSystem = OdooConnectorAdapter.OdooSourceSystem,
                AuthMethod = "api_key",
                TransportMode = "polling",
                PollingIntervalSec = 300,
                CredentialRef =
                    $"vault:secret/orqentra/development/organizations/{organizationId}/connectors/{connectorId}",
                Version = "17.0",
                Enabled = true,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            }).GetAwaiter().GetResult();
        }

        var (_, columns) = D5TestWiring.BuildResolver(repo, cfg);
        columns.SetColumns(
            connectorId, revision,
            schemaVersion: revision > 0 ? OdooConfigurationProvider.CurrentSchemaVersion : null,
            verifiedRevision: verified,
            document: revision > 0 ? GenericDocument() : null);

        var t = tester ?? new FakeTester();
        var a = audit ?? new RecordingAudit();

        var eligibility = new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
            columns, D5TestWiring.Providers, cfg, new OdooRuntimeConfigurationBuilder());

        return new Rig(
            new ConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration>(eligibility, t, columns, a),
            t, a, columns, repo);
    }

    /// <summary>
    /// An orchestrator for adapter tests that exercise operations OTHER than test-connection. Its
    /// tester throws, so a stray call is a loud failure rather than a silent pass.
    /// </summary>
    internal static IConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration> Unused()
    {
        var repo = new InMemoryConnectorRepository();
        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var (_, columns) = D5TestWiring.BuildResolver(repo, cfg);

        var eligibility = new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
            columns, D5TestWiring.Providers, cfg, new OdooRuntimeConfigurationBuilder());

        return new ConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration>(
            eligibility, new UnusedTester(), columns, new RecordingAudit());
    }

    /// <summary>
    /// The orchestrator the API TEST HOST uses. Real eligibility, real candidate capture and the
    /// real compare-and-set over the host's in-memory connector repository; only the two edges that
    /// need PostgreSQL — the configuration store and the audit sink — are in-memory doubles.
    ///
    /// Route tests therefore still prove the live wiring: the controller resolves the adapter, the
    /// adapter delegates to the generic orchestrator, and an unconfigured Odoo connector still comes
    /// back with the mock-success compatibility response the route has always returned.
    /// </summary>
    internal static IConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration> ForHost(
        InMemoryConnectorRepository connectors)
    {
        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
        var columns = new LegacyBackedConfigurationRepository(connectors);

        var eligibility = new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
            columns, D5TestWiring.Providers, cfg, new OdooRuntimeConfigurationBuilder());

        return new ConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration>(
            eligibility, new FakeTester(), columns, new RecordingAudit());
    }

    internal static ConnectorConfigurationDocument GenericDocument()
        => ConnectorConfigurationDocument.Create(
        [
            new(OdooConfigurationProvider.Keys.Url,
                ConnectorConfigurationValue.FromString("https://generic.example.com")),
            new(OdooConfigurationProvider.Keys.Database,
                ConnectorConfigurationValue.FromString("generic_db")),
            new(OdooConfigurationProvider.Keys.Username,
                ConnectorConfigurationValue.FromString("generic_user")),
            new(OdooConfigurationProvider.Keys.ApiMode,
                ConnectorConfigurationValue.FromString(OdooApiMode.Auto)),
        ]);
}
