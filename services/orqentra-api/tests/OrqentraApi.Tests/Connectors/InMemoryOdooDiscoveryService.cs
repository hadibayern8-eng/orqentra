using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// In-memory test double for IOdooDiscoveryService.
/// Returns deterministic mock responses without making HTTP calls.
/// </summary>
public sealed class InMemoryOdooDiscoveryService : IOdooDiscoveryService
{
    private static readonly Guid StubConnectorId =
        new("a1b2c3d4-e5f6-7890-abcd-ef1234567890");

    public Task<OdooDiscoverySnapshot> RunDiscoveryAsync(
        ConnectorExecutionContext context, CancellationToken ct = default)
        => Task.FromResult(MakeSnapshot(context.OrganizationId));

    public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult<OdooDiscoverySnapshot?>(MakeSnapshot(organizationId));

    public Task<OdooSyncPlanResponse?> GetSyncPlanAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult<OdooSyncPlanResponse?>(MakeSnapshot(organizationId).SyncPlan);

    private static OdooDiscoverySnapshot MakeSnapshot(string orgId) =>
        new()
        {
            SnapshotId     = new Guid("cc000000-0000-0000-0000-000000000001"),
            OrganizationId = orgId,
            ConnectorId    = StubConnectorId.ToString(),
            OdooVersion    = "17.0",
            ApiMode        = "xmlrpc",
            Timezone       = "UTC",
            DateFormat     = null,
            Modules        = [],
            Status         = "success",
            Error          = null,
            DiscoveredAt   = DateTimeOffset.UtcNow,
            SyncPlan = new OdooSyncPlanResponse
            {
                OrganizationId      = orgId,
                ConnectorId         = StubConnectorId.ToString(),
                OdooVersion         = "17.0",
                ApiMode             = "xmlrpc",
                Timezone            = "UTC",
                DateFormat          = null,
                ModulesDetected     = [],
                RecommendedNextSyncs= ["sale.order", "res.partner"],
                Domains =
                [
                    new OdooDiscoveryDomain
                    {
                        Domain   = "sales",
                        Status   = "available",
                        Priority = "core",
                        Models   =
                        [
                            new OdooDiscoveryModelResult
                            {
                                Model                   = "sale.order",
                                Available               = true,
                                Accessible              = true,
                                SyncEnabledRecommended  = true,
                                SyncType                = "event_and_snapshot",
                                Priority                = "core",
                                RequiredFieldsAvailable = true,
                                AvailableFields         = ["id", "name", "state"],
                                MissingFields           = [],
                                Warnings                = [],
                            },
                        ],
                    },
                ],
            },
        };
}
