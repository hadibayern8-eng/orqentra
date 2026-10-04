using System.Text;
using System.Text.Json.Serialization;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors.Dto;

/// <summary>
/// What the adapter behind a connector can be asked to do. Metadata only.
///
/// The capability list is DERIVED from the Phase A <see cref="ConnectorCapabilities"/> flags at
/// runtime rather than restated here. That matters: a hand-written list of booleans would be a
/// second source of truth that silently drifts the first time a capability is added to the
/// framework. Adding one to the enum makes it appear here automatically, and an adapter that stops
/// declaring one makes it disappear.
///
/// Only DECLARED capabilities are listed — webhook and grpc_streaming never appear for an adapter that
/// does not implement them.
///
/// POLLING IS RUNTIME-GATED (Connector Scheduler Identity, SI-3). <c>polling</c> means "this deployment can
/// actually execute scheduled runs for this connector": it is listed only when the adapter declares it AND
/// <c>Odoo:PollingEnabled</c> is true AND the scheduler's dedicated identity is verified. The descriptor is
/// never mutated; the effective set is computed per response from <c>pollingExecutable</c>, which depends on
/// process state only — never on the tenant, the connector's configuration or a secret.
///
/// No implementation class name is exposed, and nothing here requires reading a credential.
/// </summary>
public sealed class ConnectorCapabilitiesResponse
{
    [JsonPropertyName("connector_id")]
    public Guid ConnectorId { get; init; }

    [JsonPropertyName("source_system")]
    public string SourceSystem { get; init; } = "";

    [JsonPropertyName("connector_type")]
    public string ConnectorType { get; init; } = "";

    /// <summary>Declared capability identifiers, snake_case, ordinal-sorted for a stable response.</summary>
    [JsonPropertyName("capabilities")]
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    public static ConnectorCapabilitiesResponse From(
        ConnectorRecord connector, ConnectorAdapterDescriptor descriptor, bool pollingExecutable) => new()
    {
        ConnectorId = connector.ConnectorId,
        // From the DESCRIPTOR, not the record: these describe the adapter that would execute, and
        // for a resolved connector they are the same value by construction.
        SourceSystem = descriptor.SourceSystem,
        ConnectorType = descriptor.ConnectorType,
        Capabilities = DescribeCapabilities(EffectiveCapabilities(descriptor.Capabilities, pollingExecutable)),
    };

    /// <summary>
    /// Polling = descriptor ∧ executable. Every other flag is reported exactly as declared. Never ADDS Polling: an
    /// adapter that does not declare it (Business Central) cannot gain it from runtime state.
    /// </summary>
    public static ConnectorCapabilities EffectiveCapabilities(ConnectorCapabilities declared, bool pollingExecutable)
        => pollingExecutable ? declared : declared & ~ConnectorCapabilities.Polling;

    internal static IReadOnlyList<string> DescribeCapabilities(ConnectorCapabilities capabilities)
        => Enum.GetValues<ConnectorCapabilities>()
            .Where(c => c != ConnectorCapabilities.None && capabilities.HasFlag(c))
            .Select(c => ToSnakeCase(c.ToString()))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

    /// <summary>TestConnection -> test_connection, GrpcStreaming -> grpc_streaming.</summary>
    private static string ToSnakeCase(string pascalCase)
    {
        var builder = new StringBuilder(pascalCase.Length + 4);
        for (var i = 0; i < pascalCase.Length; i++)
        {
            var c = pascalCase[i];
            if (char.IsUpper(c))
            {
                if (i > 0) builder.Append('_');
                builder.Append(char.ToLowerInvariant(c));
            }
            else
            {
                builder.Append(c);
            }
        }
        return builder.ToString();
    }
}
