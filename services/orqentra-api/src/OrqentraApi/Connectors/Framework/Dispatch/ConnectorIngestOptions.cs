using Microsoft.Extensions.Options;

namespace OrqentraApi.Connectors.Framework.Dispatch;

/// <summary>
/// WHERE connector raw events are submitted — an INTERNAL Orqentra service location, and therefore
/// environment-supplied rather than compiled in.
///
/// NO REPOSITORY DEFAULT, BY DESIGN. A tracked default would silently select an ingest destination for
/// every deployment that forgot to configure one: events would flow to whatever the default names, or
/// to nothing, and the mistake would be invisible until somebody audited a pipeline. The service
/// therefore FAILS TO START without it, which is the documented rule for required configuration.
///
/// NO HOST IS PINNED EITHER. Unlike a vendor origin — where the vendor's identity IS the endpoint and
/// pinning it in code is the security control — this address legitimately differs per environment:
/// loopback locally, a Kubernetes service name in a cluster, something else in a test harness. What is
/// enforced is the SHAPE, not one value.
///
/// NOTHING TENANT-SUPPLIED CAN REACH IT. Connector configuration has no URL field, a source record
/// cannot influence it, and a continuation link never becomes an ingest destination: the only authority
/// is application configuration bound here, once, at startup.
/// </summary>
public sealed class ConnectorIngestOptions
{
    /// <summary>Configuration section; the environment spelling is <c>Connectors__IngestBaseUrl</c>.</summary>
    public const string SectionName = "Connectors";

    /// <summary>
    /// The ingest SERVICE BASE URL — origin and optional base path, never the events route itself. The
    /// dispatcher owns appending <c>/v1/events</c> exactly once, so a base that already contains it
    /// would produce <c>/v1/events/v1/events</c> and is refused rather than silently repaired.
    /// </summary>
    public string? IngestBaseUrl { get; init; }
}

/// <summary>
/// Fail-closed validation of the ingest destination, run at STARTUP rather than on first dispatch: a
/// misconfigured address must stop a deployment, not surface hours later as a connector that quietly
/// cannot publish.
/// </summary>
public sealed class ConnectorIngestOptionsValidator : IValidateOptions<ConnectorIngestOptions>
{
    /// <summary>The route the dispatcher appends. A base URL may never already contain it.</summary>
    public const string EventsPath = "/v1/events";

    public ValidateOptionsResult Validate(string? name, ConnectorIngestOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(options.IngestBaseUrl))
        {
            return ValidateOptionsResult.Fail(
                "Connectors:IngestBaseUrl is required (environment: Connectors__IngestBaseUrl). It is the " +
                "orqentra-ingest service base URL and has no repository default, so a deployment cannot " +
                "dispatch connector events to an unintended destination by omission.");
        }

        if (!Uri.TryCreate(options.IngestBaseUrl.Trim(), UriKind.Absolute, out var uri))
            return Fail("must be an ABSOLUTE URI, for example http://orqentra-ingest:3001");

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return Fail("must use the http or https scheme");

        if (string.IsNullOrEmpty(uri.Host))
            return Fail("must name a host");

        if (!string.IsNullOrEmpty(uri.UserInfo))
            return Fail("must not carry userinfo; credentials never belong in a service address");

        if (!string.IsNullOrEmpty(uri.Fragment))
            return Fail("must not carry a fragment; it is a base address, not a document reference");

        if (uri.AbsolutePath.Contains(EventsPath, StringComparison.OrdinalIgnoreCase))
        {
            return Fail(
                "is the ingest service BASE url and must not already contain /v1/events; the dispatcher " +
                "appends that route exactly once");
        }

        return ValidateOptionsResult.Success;
    }

    // The offending VALUE is never echoed: an address can carry deployment detail, and a validation
    // message is read from logs and consoles that are not necessarily as protected as configuration is.
    private static ValidateOptionsResult Fail(string requirement)
        => ValidateOptionsResult.Fail($"Connectors:IngestBaseUrl {requirement}.");
}
