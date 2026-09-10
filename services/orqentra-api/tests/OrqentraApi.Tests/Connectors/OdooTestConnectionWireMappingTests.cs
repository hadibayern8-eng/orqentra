using FluentAssertions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// WHAT A CALLER ACTUALLY SEES after the live cutover.
///
/// The central rule these tests hold: <c>succeeded</c> means the SOURCE ANSWERED and never means
/// "the configuration is verified". Two different outcomes map to it — a certified epoch and a
/// source-managed fallback that can never be certified — and a third case, the Odoo unconfigured
/// mock, reaches it without contacting anything at all. A client that inferred verification from
/// this status would be wrong in two of those three.
///
/// The three verification-REJECTED outcomes map to <c>partially_succeeded</c>: the connection is
/// genuinely healthy, so <c>failed</c> would be a lie that sends an operator to fix a working
/// connector, while <c>succeeded</c> alone would imply a certification that did not happen.
/// </summary>
public sealed class OdooTestConnectionWireMappingTests
{
    private const string OrgA = "0e400000-0000-4000-8000-00000000000a";
    private static readonly Guid ConnectorId = Guid.Parse("0e400000-0000-4000-8000-000000000001");
    private static int Schema => OdooConfigurationProvider.CurrentSchemaVersion;

    private static OdooConnectorAdapter Adapter(
        IConnectorTestConnectionOrchestrator<OdooRuntimeConfiguration> orchestrator)
        => new(new RecordingOdooConnectorService(), new RecordingOdooDiscoveryService(),
               new RecordingOdooBackfillService(), orchestrator);

    private static ConnectorExecutionContext Context() =>
        ConnectorExecutionContext.ForOrganization(OrgA, ConnectorId);

    // ── succeeded ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task AVerifiedEpoch_IsSucceeded_WithNoVerificationClaimOnTheWire()
    {
        var rig = TestConnectionWiring.Build(OrgA, ConnectorId, revision: 5L, verified: null);

        var outcome = await Adapter(rig.Orchestrator).TestConnectionAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        outcome.SourceVersion.Should().Be("17.0");
        outcome.Warnings.Should().BeEmpty();

        // The wire carries no verification flag. The configuration endpoint owns that fact, and a
        // second source of truth for it is exactly what this contract avoids.
        outcome.Should().BeOfType<ConnectorTestOutcome>()
            .Which.GetType().GetProperties().Select(p => p.Name)
            .Should().NotContain(n => n.Contains("Verif", StringComparison.OrdinalIgnoreCase));

        // ...but the latch really did move.
        (await rig.Columns.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().Be(5L);
    }

    [Fact]
    public async Task ASourceManagedFallback_IsAlsoSucceeded_ButCertifiesNothing()
    {
        var rig = TestConnectionWiring.Build(OrgA, ConnectorId, revision: 0L, verified: null);
        rig.Connectors.FindAsync(ConnectorId, OrgA).GetAwaiter().GetResult()!
            .UesMapping["_odoo_config"] = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["url"] = "https://legacy.example.com",
                ["database"] = "legacy_db",
                ["username"] = "legacy_user",
                ["api_mode"] = "auto",
            };

        var outcome = await Adapter(rig.Orchestrator).TestConnectionAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        rig.Tester.Invocations.Should().Be(1, "a legacy-owned connector is still genuinely tested");

        (await rig.Columns.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().BeNull(
                "ordinary Test Connection must never become a second adoption route");
    }

    // ── the Odoo compatibility case ───────────────────────────────────────────

    [Fact]
    public async Task AnUnconfiguredConnector_KeepsTheOdooMockSuccess_AndSaysSoInAWarning()
    {
        var rig = TestConnectionWiring.Build(OrgA, ConnectorId, revision: 0L, verified: null);

        var outcome = await Adapter(rig.Orchestrator).TestConnectionAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded, "wire behaviour is unchanged");
        outcome.Message.Should().Contain("LOCAL DEV MOCK");
        outcome.Warnings.Should().ContainSingle().Which.Should().Contain("mock mode");
        outcome.SourceVersion.Should().BeNull();

        rig.Tester.Invocations.Should().Be(0, "nothing was contacted, which is what mock means");
    }

    // ── partially_succeeded ───────────────────────────────────────────────────

    [Fact]
    public async Task AStaleVerification_IsPartiallySucceeded_WithASafeWarning()
    {
        var rig = TestConnectionWiring.Build(
            OrgA, ConnectorId, revision: 7L, verified: null,
            tester: new TestConnectionWiring.FakeTester { Gated = true });

        // Move the row underneath the test WHILE it runs: the orchestrator captured 7 before the
        // network call, and the compare-and-set will find 8.
        var adapter = Adapter(rig.Orchestrator);
        var run = adapter.TestConnectionAsync(Context());
        await rig.Tester.Entered.Task;
        rig.Columns.SetColumns(ConnectorId, 8L, Schema, verifiedRevision: null);
        rig.Tester.Release();
        var outcome = await run;

        outcome.Status.Should().Be(ConnectorOperationStatus.PartiallySucceeded);
        outcome.Message.Should().Be("Connection successful",
            "the source really did answer, and the message says what happened");
        outcome.SourceVersion.Should().Be("17.0");
        outcome.Warnings.Should().ContainSingle()
            .Which.Should().Contain("does not certify the current configuration");

        (await rig.Columns.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().BeNull("revision 8 was never tested");
    }

    [Fact]
    public async Task ASecretMutationDuringTheTest_IsPartiallySucceeded_WithADistinctWarning()
    {
        var rig = TestConnectionWiring.Build(OrgA, ConnectorId, revision: 5L, verified: null,
            tester: new TestConnectionWiring.FakeTester { Gated = true });

        var adapter = Adapter(rig.Orchestrator);
        var run = adapter.TestConnectionAsync(Context());
        await rig.Tester.Entered.Task;
        rig.Columns.SetColumns(ConnectorId, 5L, Schema, verifiedRevision: null, pending: Guid.NewGuid());
        rig.Tester.Release();
        var outcome = await run;

        outcome.Status.Should().Be(ConnectorOperationStatus.PartiallySucceeded);
        outcome.Warnings.Should().ContainSingle()
            .Which.Should().Contain("credential change is in progress");

        // Nothing internal leaks: no operation id, no Vault path or version, no credential ref.
        var text = string.Join(" ", outcome.Warnings) + outcome.Message;
        foreach (var forbidden in new[] { "vault:", "secret/", "mutation", "operation_id", "token" })
            text.Should().NotContainEquivalentOf(forbidden);
    }

    // ── failed ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AFailedSourceTest_IsFailed_AndCertifiesNothing()
    {
        var rig = TestConnectionWiring.Build(
            OrgA, ConnectorId, revision: 6L, verified: 5L,
            tester: new TestConnectionWiring.FakeTester
            {
                Succeeds = false, Message = "Authentication failed",
            });

        var outcome = await Adapter(rig.Orchestrator).TestConnectionAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        outcome.Message.Should().Be("Authentication failed");

        // A transient network failure must never destroy an older verification.
        (await rig.Columns.GetOwnershipRowAsync(OrgA, ConnectorId))!
            .VerifiedConfigurationRevision.Should().Be(5L);
    }

    [Fact]
    public async Task ARecoveryBlockedConnector_IsFailed_AndNeverContactsTheSource()
    {
        var rig = TestConnectionWiring.Build(OrgA, ConnectorId, revision: 5L, verified: 5L);
        rig.Columns.SetColumns(ConnectorId, 5L, Schema, verifiedRevision: 5L, pending: Guid.NewGuid());

        var outcome = await Adapter(rig.Orchestrator).TestConnectionAsync(Context());

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        rig.Tester.Invocations.Should().Be(0);
    }
}
