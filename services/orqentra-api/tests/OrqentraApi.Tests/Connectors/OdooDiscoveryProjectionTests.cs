using System.Reflection;
using FluentAssertions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Odoo;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C+1-C2 contract-boundary review: pins the SINGLE Odoo -> generic discovery-entity mapping.
///
/// Before this review the live-execution path (<see cref="OdooConnectorAdapter"/>) and the
/// persisted-read path (<see cref="OdooDiscoveryReadProvider"/>) each carried their own copy of the
/// mapping. They agreed on the six core fields, but only by coincidence of authorship — nothing
/// stopped them drifting. Both now call <see cref="OdooDiscoveryProjection.ToGenericEntities"/>, and
/// these tests exist so a future edit cannot quietly reintroduce a second copy.
///
/// The mapping's input is the same type on both paths (<see cref="OdooSyncPlanResponse"/>, always
/// produced by OdooDiscoveryService), which is exactly why one helper is correct here.
/// </summary>
public sealed class OdooDiscoveryProjectionTests
{
    // ── Field mapping ──────────────────────────────────────────────────────────

    [Fact]
    public void EveryGenericField_MapsFromItsDocumentedPersistedFact()
    {
        var entities = OdooDiscoveryProjection.ToGenericEntities(Plan());

        entities.Should().HaveCount(3, "the domain tree is flattened, not summarised");

        var saleOrder = entities.Single(e => e.Name == "sale.order");
        saleOrder.Group.Should().Be("sales", "Group is the Odoo functional domain");
        saleOrder.Available.Should().BeTrue();
        saleOrder.Accessible.Should().BeTrue();
        saleOrder.RecommendedForSync.Should().BeTrue("RecommendedForSync is SyncEnabledRecommended");
        saleOrder.FieldCount.Should().Be(3, "FieldCount is AvailableFields.Count");
        saleOrder.Warnings.Should().ContainSingle().Which.Should().Be("field 'x_custom' not mapped");
        saleOrder.AccessError.Should().BeNull();

        var partner = entities.Single(e => e.Name == "res.partner");
        partner.Accessible.Should().BeFalse();
        partner.RecommendedForSync.Should().BeFalse();
        partner.AccessError.Should().Be("insufficient Odoo group permissions");

        var accountMove = entities.Single(e => e.Name == "account.move");
        accountMove.Group.Should().Be("finance", "each entity keeps ITS OWN domain as Group");
    }

    [Fact]
    public void FieldCount_IsAvailableFieldsCount_NotAvailablePlusMissing()
    {
        // ONE proven meaning for FieldCount: the number of fields discovery confirmed present.
        // res.partner has 1 available + 1 missing; a count of 2 would mean the generic concept had
        // silently become "fields the model was probed for".
        var entities = OdooDiscoveryProjection.ToGenericEntities(Plan());

        entities.Single(e => e.Name == "res.partner").FieldCount.Should().Be(1);
    }

    [Fact]
    public void EmptyDomainTree_ProjectsToEmpty_NotNull()
    {
        var entities = OdooDiscoveryProjection.ToGenericEntities(
            new OdooSyncPlanResponse { OrganizationId = "org", ConnectorId = "c", Domains = [] });

        entities.Should().NotBeNull().And.BeEmpty();
    }

    [Fact]
    public void NullPlan_Throws_RatherThanProjectingSilentlyEmpty()
    {
        var act = () => OdooDiscoveryProjection.ToGenericEntities(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    // ── Single source of truth ─────────────────────────────────────────────────

    [Fact]
    public void BothDiscoveryPaths_CallTheSameProjection_NoSecondCopyOfTheMapping()
    {
        // A duplicated mapping shows up as a source-level construction of ConnectorDiscoveredEntity
        // outside the projection helper. Guarding structurally rather than by comparing two outputs:
        // two copies that agree today would pass an output comparison and still be two copies.
        var root = RepositoryRoot();
        var odooDir = Path.Combine(
            root, "services", "orqentra-api", "src", "OrqentraApi", "Connectors", "Odoo");

        var offenders = Directory
            .EnumerateFiles(odooDir, "*.cs", SearchOption.AllDirectories)
            .Where(path => !string.Equals(
                Path.GetFileName(path), "OdooDiscoveryProjection.cs", StringComparison.Ordinal))
            .Where(path => File.ReadAllText(path).Contains(
                "new ConnectorDiscoveredEntity", StringComparison.Ordinal))
            .Select(path => Path.GetFileName(path))
            .ToList();

        offenders.Should().BeEmpty(
            "OdooDiscoveryProjection must be the only place that builds a generic discovery " +
            "entity from Odoo data; found a second mapping in: {0}", string.Join(", ", offenders));
    }

    [Fact]
    public void Projection_IsPure_NoInjectedDependenciesAndNoState()
    {
        var type = typeof(OdooDiscoveryProjection);

        type.IsAbstract.Should().BeTrue("a pure helper is static");
        type.IsSealed.Should().BeTrue();
        type.GetConstructors().Should().BeEmpty("nothing can be injected into it");
        type.GetFields(BindingFlags.Instance | BindingFlags.Static |
                       BindingFlags.Public | BindingFlags.NonPublic)
            .Should().BeEmpty("no mutable or cached state");
    }

    // ── Fixture ────────────────────────────────────────────────────────────────

    private static OdooSyncPlanResponse Plan() => new()
    {
        OrganizationId = "11111111-1111-1111-1111-111111111111",
        ConnectorId = "22222222-2222-2222-2222-222222222222",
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
    };

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, ".git")))
        {
            dir = dir.Parent;
        }

        dir.Should().NotBeNull("the test must be able to locate the repository root");
        return dir!.FullName;
    }
}
