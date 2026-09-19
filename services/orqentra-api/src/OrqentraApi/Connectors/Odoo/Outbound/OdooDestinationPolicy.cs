using System.Net;
using Microsoft.Extensions.Options;

namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>Why a destination was refused. A CLASS, never a value: no host, port, address or URL.</summary>
public enum OdooDestinationRefusal
{
    None = 0,
    NotAbsolute,
    UnsupportedScheme,
    UserInfoPresent,
    PathQueryOrFragment,
    InsecureHttp,
    DeniedAddress,
    PrivateNotAuthorized,
    OrqentraInfrastructure,
    ResolutionFailed,
    Undeclared,
    RedirectRefused,
}

/// <summary>The decision. Either one pinned endpoint to dial, or a refusal class.</summary>
public sealed record OdooDestinationDecision(OdooDestinationRefusal Refusal, IPEndPoint? Endpoint)
{
    public bool Allowed => Refusal == OdooDestinationRefusal.None && Endpoint is not null;

    public static OdooDestinationDecision Refuse(OdooDestinationRefusal refusal) => new(refusal, null);
    public static OdooDestinationDecision Allow(IPEndPoint endpoint) => new(OdooDestinationRefusal.None, endpoint);
}

/// <summary>
/// ITEM 11, O2a — THE ODOO DESTINATION DECISION, IN ONE PLACE.
///
/// Every Odoo request — test connection, discovery, sync, backfill, scheduled sync — is decided here, at the
/// transport boundary, because an executor-level check is a check somebody can forget to call. Save-time
/// validation refuses new bad shapes, but RUNTIME IS AUTHORITATIVE: DNS moves, operator allowlists change, and
/// stored rows predate this policy.
///
/// THE ORDER MATTERS.
///   1. URI shape — absolute, http/https, no userinfo, no path/query/fragment beyond the base.
///   2. Resolution — one resolution per request, ALL answers kept.
///   3. Address class — the STRICTEST answer decides; one denied answer refuses the whole destination.
///   4. Orqentra infrastructure — refused even when an operator authorized the destination.
///   5. Private — refused unless the operator listed this exact host/address AND this exact port.
///   6. Scheme — plain HTTP only for an allowlisted private destination, and only when the operator switched it on.
/// The winner is then PINNED: the decided address is what the socket dials, so a second resolution cannot rebind
/// the connection to an address this policy never saw.
/// </summary>
public sealed class OdooDestinationPolicy(
    IOptions<OdooOutboundOptions> options,
    IOdooAddressResolver resolver,
    OdooProtectedDestinations protectedDestinations)
{
    private readonly IReadOnlyList<OdooAllowedDestination> _allowed =
        OdooOutboundOptionsValidator.Parse(options.Value);

    private readonly bool _insecureHttpAllowed = options.Value.AllowInsecureHttpForAllowedPrivateDestinations;

    /// <summary>Shape only — no DNS. Shared with save-time validation so both judge the same URI rules.</summary>
    public static OdooDestinationRefusal ValidateShape(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri) return OdooDestinationRefusal.NotAbsolute;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return OdooDestinationRefusal.UnsupportedScheme;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return OdooDestinationRefusal.UserInfoPresent;
        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment)) return OdooDestinationRefusal.PathQueryOrFragment;
        return OdooDestinationRefusal.None;
    }

    public async Task<OdooDestinationDecision> DecideAsync(Uri uri, CancellationToken ct)
    {
        var shape = ValidateShape(uri);
        if (shape != OdooDestinationRefusal.None) return OdooDestinationDecision.Refuse(shape);

        IReadOnlyList<IPAddress> addresses;
        if (IPAddress.TryParse(uri.IdnHost, out var literal))
        {
            // An IP literal is its own resolution: classified directly, with no DNS at all.
            addresses = [OdooAddressRules.Normalize(literal)];
        }
        else
        {
            try
            {
                addresses = await resolver.ResolveAsync(uri.IdnHost, ct);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                return OdooDestinationDecision.Refuse(OdooDestinationRefusal.ResolutionFailed);
            }

            if (addresses.Count == 0) return OdooDestinationDecision.Refuse(OdooDestinationRefusal.ResolutionFailed);
        }

        // EVERY answer is classified, and the strictest wins. Picking the convenient public answer out of a
        // mixed reply is precisely the rebinding trick this refuses.
        var strictest = OdooAddressClass.Public;
        foreach (var address in addresses)
        {
            var classified = OdooAddressRules.Classify(address);
            if (classified == OdooAddressClass.AlwaysDenied) return OdooDestinationDecision.Refuse(OdooDestinationRefusal.DeniedAddress);
            if (classified == OdooAddressClass.Private) strictest = OdooAddressClass.Private;
        }

        var port = uri.Port;
        if (protectedDestinations.Contains(uri.IdnHost, addresses))
            return OdooDestinationDecision.Refuse(OdooDestinationRefusal.OrqentraInfrastructure);

        var authorized = false;
        if (strictest == OdooAddressClass.Private)
        {
            foreach (var address in addresses)
            foreach (var entry in _allowed)
            {
                if (!entry.Matches(uri.IdnHost, address, port)) continue;
                authorized = true;
                break;
            }

            if (!authorized) return OdooDestinationDecision.Refuse(OdooDestinationRefusal.PrivateNotAuthorized);
        }

        if (uri.Scheme == Uri.UriSchemeHttp && !(authorized && _insecureHttpAllowed))
            return OdooDestinationDecision.Refuse(OdooDestinationRefusal.InsecureHttp);

        // The pinned address. The first answer is the one dialled, and it is one this policy classified.
        return OdooDestinationDecision.Allow(new IPEndPoint(OdooAddressRules.Normalize(addresses[0]), port));
    }
}
