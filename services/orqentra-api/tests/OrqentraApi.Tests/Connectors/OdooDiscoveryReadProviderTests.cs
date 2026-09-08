using FluentAssertions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Reads;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C+1-C2 — <see cref="OdooDiscoveryReadProvider"/>'s persisted-snapshot projection
/// exercised against a fake <see cref="IOdooDiscoveryRepository"/> that returns canned rows.
///
/// This deliberately fakes only the DATA SOURCE, never the snapshot result itself — the mapping
/// under test (Odoo domain/model tree -> generic ConnectorDiscoverySnapshot/ConnectorDiscoveredEntity)
/// runs for real here. Real-SQL correctness (ordering, tenant isolation, the actual persisted
/// column shapes) is proven separately against real PostgreSQL (see RealRlsHarnessCoverageTests).
/// </summary>
public sealed class OdooDiscoveryReadProviderTests
{
    private static readonly Guid ConnectorId = new("11111111-0000-4000-8000-000000000001");
    private const string OrganizationId = "00000000-0000-0000-0000-000000000001";
    private static readonly DateTimeOffset DiscoveredAt = DateTimeOffset.Parse("2026-01-01T00:00:00Z");

    private static (OdooDiscoveryReadProvider Provider, InMemoryOdooDiscoveryRepository Repo) Build()
    {
        var repo = new InMemoryOdooDiscoveryRepository();
        return (new OdooDiscoveryReadProvider(repo), repo);
    }

    private static ConnectorExecutionContext Context(Guid? connectorId = null)
        => ConnectorExecutionContext.ForOrganization(OrganizationId, connectorId: connectorId ?? ConnectorId);

    private static OdooDiscoverySnapshot RichSnapshot(
        Guid connectorId, string status = "success", string? error = null) => new()
    {
        SnapshotId = Guid.NewGuid(),
        OrganizationId = OrganizationId,
        ConnectorId = connectorId.ToString(),
        OdooVersion = "17.0",
        ApiMode = "xmlrpc",
        Timezone = "UTC",
        DateFormat = "%Y-%m-%d",
        Modules = ["sale", "crm"],
        Status = status,
        Error = error,
        DiscoveredAt = DiscoveredAt,
        SyncPlan = new OdooSyncPlanResponse
        {
            OrganizationId = OrganizationId,
            ConnectorId = connectorId.ToString(),
            Domains =
            [
                new OdooDiscoveryDomain
                {
                    Domain = "sales",
                    Status = "available",
                    Priority = ModelPriority.Core,
                    Models =
                    [
                        new OdooDiscoveryModelResult
                        {
                            Model = "sale.order",
                            Available = true,
                            Accessible = true,
                            SyncEnabledRecommended = true,
                            Priority = ModelPriority.Core,
                            AvailableFields = ["id", "name", "state"],
                            MissingFields = [],
                            Warnings = ["field 'x_custom' not mapped"],
                            AccessError = null,
                        },
                        new OdooDiscoveryModelResult
                        {
                            Model = "res.partner",
                            Available = true,
                            Accessible = false,
                            SyncEnabledRecommended = false,
                            Priority = ModelPriority.Optional,
                            AvailableFields = ["id"],
                            MissingFields = ["email"],
                            Warnings = [],
                            AccessError = "insufficient Odoo group permissions",
                        },
                    ],
                },
                new OdooDiscoveryDomain
                {
                    Domain = "finance",
                    Status = "available",
                    Priority = ModelPriority.Optional,
                    Models =
                    [
                        new OdooDiscoveryModelResult
                        {
                            Model = "account.move",
                            Available = true,
                            Accessible = true,
                            SyncEnabledRecommended = false,
                            AvailableFields = ["id", "name"],
                            MissingFields = [],
                            Warnings = [],
                            AccessError = null,
                        },
                    ],
                },
            ],
        },
    };

    // ── SourceSystem identity ──────────────────────────────────────────────────

    [Fact]
    public void SourceSystem_IsExactlyTheOdooCanonicalIdentity()
    {
        var (provider, _) = Build();
        provider.SourceSystem.Should().Be(OdooConnectorAdapter.OdooSourceSystem);
        provider.SourceSystem.Should().Be("odoo");
    }

    // ── No snapshot ────────────────────────────────────────────────────────────

    [Fact]
    public async Task NoPersistedSnapshot_ReturnsNull()
    {
        var (provider, _) = Build();

        var result = await provider.GetLatestSnapshotAsync(Context());

        result.Should().BeNull();
    }

    // ── Field mapping ──────────────────────────────────────────────────────────

    [Fact]
    public async Task SnapshotFields_MapExactlyAsDocumented()
    {
        var (provider, repo) = Build();
        var seeded = RichSnapshot(ConnectorId);
        repo.SeedSnapshot(seeded);

        var result = await provider.GetLatestSnapshotAsync(Context());

        result.Should().NotBeNull();
        result!.ConnectorId.Should().Be(ConnectorId);
        result.OrganizationId.Should().Be(OrganizationId);
        result.Status.Should().Be(ConnectorDiscoverySnapshotStatus.Success);
        result.Error.Should().BeNull();
        result.DiscoveredAt.Should().Be(DiscoveredAt);
    }

    [Fact]
    public async Task Entities_FlattenDomainModelTree_WithDocumentedFieldMapping()
    {
        var (provider, repo) = Build();
        repo.SeedSnapshot(RichSnapshot(ConnectorId));

        var result = await provider.GetLatestSnapshotAsync(Context());

        result!.Entities.Should().HaveCount(3, "two models in 'sales' + one in 'finance'");

        var saleOrder = result.Entities.Should().ContainSingle(e => e.Name == "sale.order").Subject;
        saleOrder.Group.Should().Be("sales");
        saleOrder.Available.Should().BeTrue();
        saleOrder.Accessible.Should().BeTrue();
        saleOrder.RecommendedForSync.Should().BeTrue();
        saleOrder.FieldCount.Should().Be(3, "AvailableFields has 3 entries: id, name, state");
        saleOrder.Warnings.Should().Equal("field 'x_custom' not mapped");
        saleOrder.AccessError.Should().BeNull();

        var resPartner = result.Entities.Should().ContainSingle(e => e.Name == "res.partner").Subject;
        resPartner.Group.Should().Be("sales");
        resPartner.Accessible.Should().BeFalse();
        resPartner.RecommendedForSync.Should().BeFalse();
        resPartner.FieldCount.Should().Be(1);
        resPartner.Warnings.Should().BeEmpty();
        resPartner.AccessError.Should().Be("insufficient Odoo group permissions");

        var accountMove = result.Entities.Should().ContainSingle(e => e.Name == "account.move").Subject;
        accountMove.Group.Should().Be("finance");
    }

    [Fact]
    public async Task Error_PassesThroughPersistedValue()
    {
        var (provider, repo) = Build();
        repo.SeedSnapshot(RichSnapshot(ConnectorId, error: null));

        var result = await provider.GetLatestSnapshotAsync(Context());

        result!.Error.Should().BeNull();
    }

    // ── Unsupported persisted status — never silently accepted ──────────────────

    [Theory]
    [InlineData("pending")]
    [InlineData("partial")]
    [InlineData("failed")]
    [InlineData("some-unexpected-future-value")]
    public async Task UnsupportedPersistedStatus_ThrowsRatherThanSilentlyAcceptingIt(string status)
    {
        var (provider, repo) = Build();
        repo.SeedSnapshot(RichSnapshot(ConnectorId, status: status));

        var act = async () => await provider.GetLatestSnapshotAsync(Context());

        var exception = await act.Should().ThrowAsync<ConnectorPersistedReadInvariantException>(
            "an unexpected persisted status is a server-side data-integrity fault, not a " +
            "client-correctable condition and not a business conflict");
        exception.Which.Message.Should().Contain(status,
            "the diagnostic message should name the unexpected status for the server-side log");

        // The type must stay OUTSIDE the families GlobalExceptionFilter maps, or the fault would be
        // reported as a client-facing status and its message — which names the invalid persisted
        // value — would be echoed to the caller.
        exception.Which.Should().NotBeOfType<InvalidOperationException>();
        exception.Which.Should().NotBeAssignableTo<InvalidOperationException>(
            "InvalidOperationException maps to 409 CONFLICT and returns exception.Message verbatim");
        exception.Which.Should().NotBeAssignableTo<ArgumentException>();
        exception.Which.Should().NotBeAssignableTo<KeyNotFoundException>();
    }

    [Fact]
    public async Task UnsupportedPersistedStatus_IsNeverSilentlyMappedToSuccess()
    {
        var (provider, repo) = Build();
        repo.SeedSnapshot(RichSnapshot(ConnectorId, status: "partial"));

        var act = async () => await provider.GetLatestSnapshotAsync(Context());

        // Guards against a regression that would swallow the exception and return a snapshot
        // claiming "success" for data that was never proven to be.
        await act.Should().ThrowAsync<ConnectorPersistedReadInvariantException>();
    }

    // ── Multi-instance isolation at the provider level ────────────────────────

    [Fact]
    public async Task DifferentConnectorId_InTheSameOrganization_NeverSeesAnotherInstancesSnapshot()
    {
        var repo = new InMemoryOdooDiscoveryRepository();
        var connector1 = ConnectorId;
        var connector2 = new Guid("22222222-0000-4000-8000-000000000002");

        repo.SeedSnapshot(RichSnapshot(connector1));
        repo.SeedSnapshot(RichSnapshot(connector2));

        var provider = new OdooDiscoveryReadProvider(repo);

        var snapshot1 = await provider.GetLatestSnapshotAsync(Context(connector1));
        var snapshot2 = await provider.GetLatestSnapshotAsync(Context(connector2));

        snapshot1!.ConnectorId.Should().Be(connector1);
        snapshot2!.ConnectorId.Should().Be(connector2);
    }

    // ── Precondition guard ─────────────────────────────────────────────────────

    [Fact]
    public async Task NullConnectorIdOnContext_ThrowsRatherThanInferringASoleInstance()
    {
        var (provider, _) = Build();
        var contextWithNoConnector = ConnectorExecutionContext.ForOrganization(OrganizationId);

        var act = async () => await provider.GetLatestSnapshotAsync(contextWithNoConnector);

        await act.Should().ThrowAsync<ArgumentException>();
    }

    // ── No external system contact ─────────────────────────────────────────────

    [Fact]
    public void Provider_DeclaresNoDependencyOnVaultOdooApiOrIngest()
    {
        var ctor = typeof(OdooDiscoveryReadProvider).GetConstructors().Should().ContainSingle().Subject;
        var paramTypes = ctor.GetParameters().Select(p => p.ParameterType.Name).ToArray();

        paramTypes.Should().Equal("IOdooDiscoveryRepository");
    }
}
