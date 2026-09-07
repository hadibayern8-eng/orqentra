using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Framework.Reads;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C+1-B — the generic, source-independent sync-run contract.
///
/// <see cref="ConnectorSyncRun"/> is field-for-field identical to the existing
/// <c>OrqentraApi.Connectors.Odoo.OdooSyncRun</c> (verified during the C+1 audit: every one of its
/// fields was already adapter-independent). These tests pin the wire shape so a later change cannot
/// silently rename a field C+1-C1's route will depend on.
/// </summary>
public sealed class ConnectorSyncRunTests
{
    private static ConnectorSyncRun BuildSample() => new(
        SyncRunId: Guid.Parse("11111111-1111-1111-1111-111111111111"),
        ConnectorId: Guid.Parse("22222222-2222-2222-2222-222222222222"),
        OrganizationId: "00000000-0000-0000-0000-000000000001",
        Mode: "real",
        Trigger: "manual",
        StartedAt: DateTimeOffset.Parse("2026-01-01T00:00:00Z"),
        FinishedAt: DateTimeOffset.Parse("2026-01-01T00:00:05Z"),
        Status: "success",
        RecordsFetched: 10,
        EventsDispatched: 9,
        DuplicatesSkipped: 1,
        FailedRecords: 0,
        ErrorMessage: null);

    [Fact]
    public void SerializesWithTheApprovedSnakeCaseWireFieldNames()
    {
        var json = JsonSerializer.Serialize(BuildSample());
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var expectedFields = new[]
        {
            "sync_run_id", "connector_id", "organization_id", "mode", "trigger",
            "started_at", "finished_at", "status", "records_fetched", "events_dispatched",
            "duplicates_skipped", "failed_records", "error_message",
        };

        foreach (var field in expectedFields)
        {
            root.TryGetProperty(field, out _).Should().BeTrue($"field '{field}' must be present on the wire");
        }

        // Exactly these fields — nothing per-model, nothing Odoo-specific, no extension blob.
        root.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(expectedFields);
    }

    [Fact]
    public void FinishedAtAndErrorMessage_AreGenuinelyNullable()
    {
        var run = BuildSample() with { FinishedAt = null, ErrorMessage = null };

        var json = JsonSerializer.Serialize(run);
        using var doc = JsonDocument.Parse(json);

        doc.RootElement.GetProperty("finished_at").ValueKind.Should().Be(JsonValueKind.Null);
        doc.RootElement.GetProperty("error_message").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void RoundTripsThroughSerialization()
    {
        var original = BuildSample();
        var json = JsonSerializer.Serialize(original);
        var restored = JsonSerializer.Deserialize<ConnectorSyncRun>(json);

        restored.Should().Be(original);
    }

    [Fact]
    public void CarriesNoPerModelOrOdooSpecificData()
    {
        // Structural guard against scope creep: the generic contract must never grow an Odoo ORM
        // field or an untyped extension point.
        var properties = typeof(ConnectorSyncRun).GetProperties().Select(p => p.Name).ToList();

        properties.Should().NotContain(p =>
            p.Contains("Model", StringComparison.OrdinalIgnoreCase)
            || p.Contains("Odoo", StringComparison.OrdinalIgnoreCase)
            || p.Contains("Domain", StringComparison.OrdinalIgnoreCase));

        typeof(ConnectorSyncRun).GetProperties().Select(p => p.PropertyType)
            .Should().NotContain(t => t == typeof(object) || t == typeof(Dictionary<string, object>));
    }
}

/// <summary>
/// Phase C+1-B — the additive <see cref="ConnectorDiscoveredEntity"/> extension (<c>Warnings</c>,
/// <c>AccessError</c>), proven not to disturb the existing generic execution-discovery contract.
/// </summary>
public sealed class ConnectorDiscoveredEntityReadExtensionTests
{
    [Fact]
    public void Warnings_DefaultsToAnEmptyCollection_NeverNull()
    {
        var entity = new OrqentraApi.Connectors.Framework.ConnectorDiscoveredEntity { Name = "sale.order" };

        entity.Warnings.Should().NotBeNull();
        entity.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void AccessError_DefaultsToNull()
    {
        var entity = new OrqentraApi.Connectors.Framework.ConnectorDiscoveredEntity { Name = "sale.order" };

        entity.AccessError.Should().BeNull();
    }

    [Fact]
    public void AdditiveFields_CanBeSetIndependentlyOfExistingFields()
    {
        var entity = new OrqentraApi.Connectors.Framework.ConnectorDiscoveredEntity
        {
            Name = "sale.order",
            Available = true,
            Accessible = false,
            RecommendedForSync = true,
            Group = "sales",
            FieldCount = 12,
            Warnings = ["required field missing"],
            AccessError = "permission denied",
        };

        entity.Name.Should().Be("sale.order");
        entity.Available.Should().BeTrue();
        entity.Accessible.Should().BeFalse();
        entity.RecommendedForSync.Should().BeTrue();
        entity.Group.Should().Be("sales");
        entity.FieldCount.Should().Be(12);
        entity.Warnings.Should().ContainSingle().Which.Should().Be("required field missing");
        entity.AccessError.Should().Be("permission denied");
    }

    [Fact]
    public void ExistingSixFields_AreUnchangedByTheExtension()
    {
        // Pins the property SET so a future edit cannot silently rename/remove one of the six
        // pre-existing members while adding the two new ones.
        var properties = typeof(OrqentraApi.Connectors.Framework.ConnectorDiscoveredEntity)
            .GetProperties().Select(p => p.Name).ToList();

        properties.Should().BeEquivalentTo(
            ["Name", "Available", "Accessible", "RecommendedForSync", "Group", "FieldCount",
             "Warnings", "AccessError"]);
    }
}
