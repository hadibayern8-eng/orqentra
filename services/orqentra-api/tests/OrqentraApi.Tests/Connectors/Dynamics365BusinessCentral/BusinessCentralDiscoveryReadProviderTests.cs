using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Reads;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S4 — the generic discovery READ. A pure projection of the persisted snapshot onto the
/// public read contract: status success, error null, the persisted time and entities, and the context's
/// own organization and connector. Nothing persistence-only reaches the wire.
/// </summary>
public sealed class BusinessCentralDiscoveryReadProviderTests
{
    private const string Org = "0bc90000-0000-4000-8000-0000000000a1";
    private static readonly Guid Connector = Guid.Parse("0bc90000-0000-4000-8000-000000000001");

    private static readonly IReadOnlyList<ConnectorDiscoveredEntity> Entities =
    [
        new()
        {
            Name = "salesOrders", Group = "sales", Available = true, Accessible = true,
            RecommendedForSync = true, FieldCount = 1,
        },
        new()
        {
            Name = "itemLedgerEntries", Group = "inventory", Available = true, Accessible = false,
            RecommendedForSync = false, FieldCount = 0,
            AccessError = BusinessCentralSourceMessages.EntityAccessDenied,
        },
    ];

    private static ConnectorExecutionContext Context() => ConnectorExecutionContext.ForOrganization(Org, Connector);

    [Fact]
    public async Task APersistedSnapshot_ProjectsToExactlyTheReadContract()
    {
        var store = new RecordingDiscoverySnapshotRepository();
        await store.AppendSuccessAsync(Org, Connector, Entities, sourceVersion: "never-exposed", configurationRevision: 9);
        var persisted = (await store.GetLatestAsync(Org, Connector))!;

        var snapshot = await new BusinessCentralDiscoveryReadProvider(store).GetLatestSnapshotAsync(Context());

        snapshot.Should().NotBeNull();
        snapshot!.ConnectorId.Should().Be(Connector);
        snapshot.OrganizationId.Should().Be(Org);
        snapshot.Status.Should().Be(ConnectorDiscoverySnapshotStatus.Success,
            "only successful discoveries are persisted, so the projection is the constant");
        snapshot.Error.Should().BeNull();
        snapshot.DiscoveredAt.Should().Be(persisted.DiscoveredAt);
        snapshot.Entities.Should().BeEquivalentTo(Entities, o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task NoSnapshot_IsNull_SoTheGenericRouteAnswers404()
    {
        var store = new RecordingDiscoverySnapshotRepository();

        (await new BusinessCentralDiscoveryReadProvider(store).GetLatestSnapshotAsync(Context()))
            .Should().BeNull("absence is null, never a manufactured 'never run' snapshot");
    }

    [Fact]
    public async Task TheRead_IsForTheExactOrganizationAndConnectorOnTheContext()
    {
        var store = new RecordingDiscoverySnapshotRepository();
        await store.AppendSuccessAsync(Org, Guid.NewGuid(), Entities, null, 1);

        await new BusinessCentralDiscoveryReadProvider(store).GetLatestSnapshotAsync(Context());

        store.Reads.Should().Equal((Org, Connector));
    }

    [Fact]
    public async Task TheLatestSnapshotWins()
    {
        var store = new RecordingDiscoverySnapshotRepository();
        await store.AppendSuccessAsync(Org, Connector, [Entities[0]], null, 1);
        await Task.Delay(5);
        await store.AppendSuccessAsync(Org, Connector, Entities, null, 2);

        var snapshot = await new BusinessCentralDiscoveryReadProvider(store).GetLatestSnapshotAsync(Context());

        snapshot!.Entities.Should().HaveCount(2);
    }

    [Fact]
    public async Task AContextWithoutAConnectorId_IsRefused_NeverInferred()
    {
        var provider = new BusinessCentralDiscoveryReadProvider(new RecordingDiscoverySnapshotRepository());

        var act = () => provider.GetLatestSnapshotAsync(ConnectorExecutionContext.ForOrganization(Org));

        await act.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public void TheProvider_ServesExactlyTheBusinessCentralIdentity()
        => new BusinessCentralDiscoveryReadProvider(new RecordingDiscoverySnapshotRepository())
            .SourceSystem.Should().Be(BusinessCentralSourceIdentity.SourceSystem);

    /// <summary>
    /// THE WIRE SHAPE. The projected snapshot serializes to exactly the frozen read-contract fields — no
    /// configuration_revision, no source_version, no Business Central-specific field.
    /// </summary>
    [Fact]
    public async Task TheProjectedSnapshot_SerializesToExactlyTheFrozenReadFields()
    {
        var store = new RecordingDiscoverySnapshotRepository();
        await store.AppendSuccessAsync(Org, Connector, Entities, "never-exposed", 9);

        var snapshot = await new BusinessCentralDiscoveryReadProvider(store).GetLatestSnapshotAsync(Context());

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(snapshot));
        document.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
            ["connector_id", "organization_id", "status", "error", "discovered_at", "entities"]);

        var raw = document.RootElement.GetRawText();
        raw.Should().NotContain("configuration_revision").And.NotContain("source_version")
            .And.NotContain("never-exposed");

        foreach (var entity in document.RootElement.GetProperty("entities").EnumerateArray())
        {
            entity.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
                ["name", "available", "accessible", "recommended_for_sync", "group", "field_count", "warnings", "access_error"]);
        }
    }
}
