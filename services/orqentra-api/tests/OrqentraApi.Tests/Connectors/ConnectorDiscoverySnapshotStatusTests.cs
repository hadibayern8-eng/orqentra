using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Reads;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C+1-B correction — <see cref="ConnectorDiscoverySnapshot.Status"/> must NOT couple to
/// <see cref="ConnectorOperationStatus"/> (an execution-outcome vocabulary), must preserve the
/// exact persisted wire value <c>"success"</c>, and must not advertise any status repository
/// evidence does not currently prove is persisted.
/// </summary>
public sealed class ConnectorDiscoverySnapshotStatusTests
{
    private static ConnectorDiscoverySnapshot BuildSample(string status) => new()
    {
        ConnectorId = Guid.Parse("22222222-2222-2222-2222-222222222222"),
        OrganizationId = "00000000-0000-0000-0000-000000000001",
        Status = status,
        DiscoveredAt = DateTimeOffset.Parse("2026-01-01T00:00:00Z"),
    };

    // ── No coupling to ConnectorOperationStatus ───────────────────────────────────────────────

    [Fact]
    public void Status_IsAPlainString_NotConnectorOperationStatus()
    {
        var property = typeof(ConnectorDiscoverySnapshot).GetProperty(nameof(ConnectorDiscoverySnapshot.Status));

        property.Should().NotBeNull();
        property!.PropertyType.Should().Be(typeof(string));
        property.PropertyType.Should().NotBe(typeof(ConnectorOperationStatus));
    }

    [Fact]
    public void ConnectorDiscoverySnapshot_ReferencesNoMemberOfType_ConnectorOperationStatus()
    {
        // Structural guard: no property, field, or method on the type may be typed
        // ConnectorOperationStatus (or a nullable/collection thereof), now or in a future edit.
        var members = typeof(ConnectorDiscoverySnapshot)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.PropertyType)
            .ToList();

        members.Should().NotContain(t =>
            (Nullable.GetUnderlyingType(t) ?? t) == typeof(ConnectorOperationStatus)
            || (t.IsGenericType
                && t.GetGenericArguments().Any(a => (Nullable.GetUnderlyingType(a) ?? a) == typeof(ConnectorOperationStatus))));
    }

    [Fact]
    public void ConnectorDiscoverySnapshotStatus_ReferencesNoMemberOfType_ConnectorOperationStatus()
    {
        var fields = typeof(ConnectorDiscoverySnapshotStatus)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => f.FieldType)
            .ToList();

        fields.Should().NotContain(typeof(ConnectorOperationStatus));
    }

    // ── Exact persisted wire vocabulary ────────────────────────────────────────────────────────

    [Fact]
    public void SuccessConstant_IsExactlyTheLowercasePersistedWireValue()
    {
        ConnectorDiscoverySnapshotStatus.Success.Should().Be("success");
    }

    [Fact]
    public void SerializingASnapshot_EmitsTheStatusFieldAsExactlyTheStringSuccess_WithNoConverterNeeded()
    {
        var snapshot = BuildSample(ConnectorDiscoverySnapshotStatus.Success);

        var json = JsonSerializer.Serialize(snapshot);
        using var doc = JsonDocument.Parse(json);

        var statusProperty = doc.RootElement.EnumerateObject()
            .FirstOrDefault(p => p.Name.Equals("Status", StringComparison.OrdinalIgnoreCase));

        statusProperty.Value.ValueKind.Should().Be(JsonValueKind.String);
        statusProperty.Value.GetString().Should().Be("success");
    }

    // ── Exactly one member, pinned ─────────────────────────────────────────────────────────────

    [Fact]
    public void ConnectorDiscoverySnapshotStatus_DeclaresExactlyOneMember_Success()
    {
        // Pins the vocabulary so a future edit cannot silently add "failed"/"partial"/"pending"/
        // "running"/"never_run" without updating this test and the architecture record in
        // docs/06_CONNECTOR_FRAMEWORK.md — repository evidence must justify each addition.
        var constants = typeof(ConnectorDiscoverySnapshotStatus)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f.IsLiteral && !f.IsInitOnly)
            .ToList();

        constants.Should().ContainSingle();
        constants[0].Name.Should().Be("Success");
        constants[0].GetRawConstantValue().Should().Be("success");
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("partial")]
    [InlineData("pending")]
    [InlineData("running")]
    [InlineData("never_run")]
    [InlineData("skipped")]
    [InlineData("partially_succeeded")]
    public void NoExecutionOnlyOrSyntheticStatusValue_IsDeclaredByTheConstantsClass(string forbidden)
    {
        var declaredValues = typeof(ConnectorDiscoverySnapshotStatus)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToList();

        declaredValues.Should().NotContain(forbidden);
    }

    // ── No escape hatches ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void NeitherTypeIntroducesAnEscapeHatch()
    {
        var statusPropertyType = typeof(ConnectorDiscoverySnapshot)
            .GetProperty(nameof(ConnectorDiscoverySnapshot.Status))!.PropertyType;

        statusPropertyType.Should().NotBe(typeof(object));
        statusPropertyType.Should().NotBe(typeof(JsonElement));
        statusPropertyType.IsEnum.Should().BeFalse(
            "the evidence-based choice was a plain string constant, not an enum requiring new " +
            "JsonStringEnumConverter infrastructure that exists nowhere else in this project");
    }

    // ── ConnectorOperationStatus itself is completely unaffected ──────────────────────────────

    [Fact]
    public void ConnectorOperationStatus_StillDeclaresExactlyItsFourOriginalExecutionValues()
    {
        Enum.GetNames<ConnectorOperationStatus>().Should().BeEquivalentTo(
            ["Succeeded", "PartiallySucceeded", "Failed", "Skipped"]);
    }

    [Fact]
    public void ConnectorDiscoveryOutcome_StillUsesConnectorOperationStatus_Unchanged()
    {
        // The EXECUTION outcome type is untouched by this correction — only the PERSISTED READ
        // snapshot stopped referencing the execution vocabulary.
        typeof(ConnectorDiscoveryOutcome).GetProperty(nameof(ConnectorOperationOutcome.Status))!
            .PropertyType.Should().Be(typeof(ConnectorOperationStatus));
    }
}
