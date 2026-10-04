using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Connectors.Framework;

/// <summary>
/// AC-0 — WHAT A NEW REGISTRATION OF THIS ADAPTER SHOULD LOOK LIKE: the server-owned choices and defaults the
/// registration catalog (<c>GET /v1/connector-types</c>) offers the Add Connector workflow.
///
/// CATALOG METADATA ONLY — REGISTRATION VALIDATION NEVER READS IT. <c>POST /v1/connectors</c> and <c>PUT</c> are judged by
/// the descriptor's <see cref="ConnectorAdapterDescriptor.SupportedAuthMethods"/>,
/// <see cref="ConnectorAdapterDescriptor.SupportedTransportModes"/>, capabilities and event-type catalogs, exactly as before.
/// That separation is deliberate: Odoo's descriptor constrains neither auth nor transport, so populating those sets to
/// advertise <c>api_key</c> / <c>polling</c> would silently TIGHTEN registration and update. The profile says what to
/// OFFER; the descriptor still says what is ACCEPTED, and <see cref="AssertConsistentWith"/> proves every offer is
/// accepted.
/// </summary>
public sealed record ConnectorRegistrationProfile
{
    /// <summary>Presentation only. Never an identity, a key or a route — <c>source_system</c> is the identity.</summary>
    public required string DisplayName { get; init; }

    /// <summary>The auth methods a new registration of this adapter truthfully uses (each accepted by the descriptor).</summary>
    public required IReadOnlyList<string> AuthMethods { get; init; }

    /// <summary>The registration transport (pull / push metadata) — NOT the executable Polling capability.</summary>
    public required IReadOnlyList<string> TransportModes { get; init; }

    /// <summary>Required when a transport is <c>polling</c> (POST requires an interval then); otherwise null.</summary>
    public int? DefaultPollingIntervalSec { get; init; }

    /// <summary>The descriptive version string recorded at registration (stored and displayed; not consumed at runtime).</summary>
    public required string Version { get; init; }

    /// <summary>
    /// The declaration a new connector starts with, as identifiers of the descriptor's declarable catalog: the narrowest
    /// set its FIRST normal execution can emit (so H1 admission never finds it under-declared) and every required type.
    /// </summary>
    public required IReadOnlySet<string> InitialEventTypes { get; init; }

    /// <summary>
    /// Proves the profile is something registration ACCEPTS: offered auth / transport are accepted by the descriptor, a
    /// polling transport has a positive default interval, and the initial declaration is within the declarable catalog and
    /// contains every required type. A profile that would produce a rejected registration is refused, never served.
    /// </summary>
    public void AssertConsistentWith(ConnectorAdapterDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Fail(string.IsNullOrWhiteSpace(DisplayName), descriptor, "has no display name");
        Fail(AuthMethods.Count == 0 || AuthMethods.Any(a => !descriptor.AcceptsAuthMethod(a)), descriptor,
            "offers an auth method its descriptor does not accept");
        Fail(TransportModes.Count == 0 || TransportModes.Any(t => !descriptor.AcceptsTransportMode(t)), descriptor,
            "offers a transport mode its descriptor does not accept");
        Fail(TransportModes.Contains("polling", StringComparer.Ordinal) && DefaultPollingIntervalSec is not > 0, descriptor,
            "offers the polling transport without a positive default polling interval");
        Fail(string.IsNullOrWhiteSpace(Version), descriptor, "has no default version");
        Fail(InitialEventTypes.Count == 0, descriptor, "has an empty initial declaration");
        Fail(descriptor.CountUndeclarableEventTypes(InitialEventTypes) != 0, descriptor,
            "has an initial declaration outside its declarable catalog");
        Fail(descriptor.MissingRequiredEventTypes(InitialEventTypes).Count != 0, descriptor,
            "has an initial declaration missing a required event type");
    }

    private static void Fail(bool condition, ConnectorAdapterDescriptor descriptor, string problem)
    {
        if (condition)
            throw new ConnectorAdapterRegistrationException(
                $"The registration profile of source system '{descriptor.SourceSystem}' {problem}.");
    }
}

/// <summary>
/// AC-0 — the ONE server-owned source of the generic registration fields every new connector needs but no person should
/// invent. <c>retry_policy</c> and <c>rate_limit_policy</c> are stored and echoed but have no runtime consumer today (a
/// policy engine is future work), so these are valid, conventional, inert values: the platform pipeline DLQ topic,
/// exponential backoff, and a modest request ceiling. <c>ues_mapping</c> starts empty — its server-owned entries are written
/// by the connector's own configuration endpoint, and a registration may not supply them.
/// </summary>
public static class ConnectorRegistrationDefaults
{
    public const string PipelineDlqTopic = "orqentra.dlq.pipeline";

    public static RetryPolicy RetryPolicy() => new() { MaxRetries = 3, BackoffStrategy = "exponential", DlqTopic = PipelineDlqTopic };

    public static RateLimitPolicy RateLimitPolicy() => new() { MaxRequestsPerMinute = 60, BurstCeiling = 10 };

    public static Dictionary<string, Dictionary<string, string>> UesMapping() => [];
}
