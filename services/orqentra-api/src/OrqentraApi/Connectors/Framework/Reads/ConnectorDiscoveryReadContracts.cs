using System.Text.Json.Serialization;
using OrqentraApi.Connectors.Framework;

namespace OrqentraApi.Connectors.Framework.Reads;

/// <summary>
/// Well-known values for <see cref="ConnectorDiscoverySnapshot.Status"/>.
///
/// DELIBERATELY NOT <see cref="ConnectorOperationStatus"/>. That enum models EXECUTION operation
/// outcomes (an in-flight or just-completed operation, which can legitimately fail, partially
/// succeed, or be skipped); this models the status of a PERSISTED READ, a different concept with a
/// narrower, currently-proven vocabulary. Reusing the execution enum would let a persisted-discovery
/// consumer declare <c>PartiallySucceeded</c>/<c>Failed</c>/<c>Skipped</c> as though they were
/// reachable states, when repository evidence proves they are not (see below) — and, separately,
/// serializing <see cref="ConnectorOperationStatus"/> directly would not even produce this
/// vocabulary: nothing in this API registers a <c>JsonStringEnumConverter</c> (confirmed by
/// inspecting <c>OrqentraApiServiceRegistration.AddControllers</c> and every
/// <c>JsonSerializerOptions</c> in the codebase), so a bare C# enum serializes as its underlying
/// integer, not a string. The project's own established convention for exposing an operation status
/// on the wire is a plain <c>string</c> with an explicit projection at the boundary — see
/// <c>ConnectorExecutionDtos.Describe(ConnectorOperationStatus)</c> — and the established convention
/// for a small closed string vocabulary that is NOT the execution-status enum is a
/// <c>public static class</c> of <c>const string</c> members, exactly like
/// <c>OrqentraApi.Connectors.Odoo.ModelPriority</c>. This type follows that second, already-used
/// pattern rather than inventing enum-plus-converter infrastructure that exists nowhere else in
/// this project.
///
/// VERIFIED AGAINST SOURCE: <c>OdooDiscoveryService</c> persists a snapshot through exactly one
/// call site, reached only after constructing one with <c>Status = "success"</c>; its failure path
/// (<c>FailSnapshot</c>, <c>Status = "failed"</c>) is returned directly to the caller of the live
/// execution operation and is NEVER persisted. A snapshot read through
/// <see cref="IConnectorDiscoveryReadProvider"/> can therefore currently only ever carry
/// <see cref="Success"/>. This class intentionally declares only that one member — a one-value
/// vocabulary is preferable to a broader one containing states that do not currently exist. It may
/// gain another member only once a persisted state actually exists and is reviewed.
/// </summary>
public static class ConnectorDiscoverySnapshotStatus
{
    /// <summary>The only value a persisted discovery snapshot can currently carry.</summary>
    public const string Success = "success";
}

/// <summary>
/// A persisted discovery snapshot that EXISTS, source-independent.
///
/// There is no "never run" state on this type — absence of a snapshot is represented by
/// <see cref="IConnectorDiscoveryReadProvider.GetLatestSnapshotAsync"/> returning
/// <see langword="null"/>, which the future route maps to 404 <c>NOT_FOUND</c>. An instance of this
/// record therefore always describes a snapshot that was actually persisted.
/// </summary>
public sealed record ConnectorDiscoverySnapshot
{
    /// <summary>
    /// Wire names added in C+1-C2, the first feature to actually put this type on the wire
    /// (<c>GET /v1/connectors/{connectorId}/discovery</c> — C+1-B's own doc comment notes "nothing
    /// wires it to any HTTP path" yet). Required because ASP.NET Core's default
    /// <c>System.Text.Json</c> policy for <c>AddControllers()</c> is camelCase — this API registers
    /// no <c>AddJsonOptions</c> override — so without an explicit name <c>ConnectorId</c> would
    /// serialize as <c>connectorId</c> rather than the frozen architecture's documented
    /// <c>connector_id</c>. Matches the sibling C+1-C1 type <c>ConnectorSyncRun</c>, which already
    /// does this for the same reason.
    /// </summary>
    [JsonPropertyName("connector_id")]
    public required Guid ConnectorId { get; init; }

    [JsonPropertyName("organization_id")]
    public required string OrganizationId { get; init; }

    /// <summary>
    /// One of the values in <see cref="ConnectorDiscoverySnapshotStatus"/> — currently always
    /// <see cref="ConnectorDiscoverySnapshotStatus.Success"/>, per the verification recorded there.
    /// A plain <c>string</c>, not <see cref="ConnectorOperationStatus"/> — see
    /// <see cref="ConnectorDiscoverySnapshotStatus"/> for why the two must not be conflated.
    /// </summary>
    [JsonPropertyName("status")]
    public required string Status { get; init; }

    /// <summary>Failure detail, when applicable. Never contains credential material.</summary>
    [JsonPropertyName("error")]
    public string? Error { get; init; }

    [JsonPropertyName("discovered_at")]
    public required DateTimeOffset DiscoveredAt { get; init; }

    /// <summary>
    /// What was discovered, using the existing generic execution-discovery shape
    /// (<see cref="ConnectorDiscoveredEntity"/>) unchanged. No source-specific vocabulary (ORM model
    /// names, module names, a fixed domain taxonomy) is added here — that stays on the Odoo-specific
    /// detail contract (see <c>OrqentraApi.Connectors.Odoo.OdooDiscoveryDetailResponse</c>).
    /// </summary>
    [JsonPropertyName("entities")]
    public IReadOnlyList<ConnectorDiscoveredEntity> Entities { get; init; } = [];
}
