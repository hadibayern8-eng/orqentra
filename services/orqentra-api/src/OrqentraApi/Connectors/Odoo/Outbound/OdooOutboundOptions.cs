using System.Net;
using Microsoft.Extensions.Options;

namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>
/// ITEM 11, O2a — THE OPERATOR'S DESTINATION AUTHORITY.
///
/// A tenant configures WHICH Odoo instance to read; an operator decides whether a PRIVATE destination may be
/// dialled at all. The two authorities are deliberately different: tenant configuration is caller input, and
/// caller input must never be able to authorize reach into a private network. So this section is application
/// configuration only — no database table, no connector row field, no secret, and nothing a request body,
/// organization, role or connector id can influence.
///
/// EMPTY AND INSECURE-OFF BY DEFAULT. A deployment that configures nothing reaches public destinations only.
/// </summary>
public sealed class OdooOutboundOptions
{
    /// <summary>Configuration section; the environment spelling is <c>Connectors__Odoo__Outbound__…</c>.</summary>
    public const string SectionName = "Connectors:Odoo:Outbound";

    /// <summary>
    /// EXACT network endpoints, never ranges and never whole hosts: <c>host:port</c>, <c>10.1.2.3:8069</c>,
    /// <c>[fd00::15]:8069</c>. THE PORT IS MANDATORY — this list grants an exception to the private-network deny
    /// boundary, so least privilege applies to the service, not merely to the machine: authorizing
    /// <c>10.20.30.40:8069</c> must not also authorize <c>:22</c>, <c>:5432</c>, <c>:6379</c> or <c>:8200</c> on
    /// the same host. A missing port is INVALID configuration and is never read as "any port", "the scheme
    /// default" or a guessed 443/8069. No scheme, no path, no wildcard, no CIDR.
    /// </summary>
    public IReadOnlyList<string> AllowedPrivateDestinations { get; init; } = [];

    /// <summary>
    /// Whether an ALLOWLISTED PRIVATE destination may be dialled over plain HTTP. Never applies to a public
    /// destination, and never to a destination the operator did not list. Default false.
    /// </summary>
    public bool AllowInsecureHttpForAllowedPrivateDestinations { get; init; }
}

/// <summary>One parsed operator entry: an exact host or address AND the exact port it authorizes.</summary>
public sealed record OdooAllowedDestination(string? Host, IPAddress? Address, int Port)
{
    /// <summary>
    /// Exact on both halves: canonical host (ordinal-ignore-case on the WHOLE label, never a suffix, substring
    /// or parent domain) or normalized address, and the request's EFFECTIVE port — the URI's own port, or the
    /// scheme default the URI implies. There is no port fallback and no any-port form.
    /// </summary>
    public bool Matches(string host, IPAddress address, int port)
    {
        if (Port != port) return false;
        if (Address is not null) return Address.Equals(OdooAddressRules.Normalize(address));
        return Host is not null && string.Equals(Host, host, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// FAIL-CLOSED AT STARTUP. A malformed entry is a deployment mistake, and a deployment mistake in a destination
/// allowlist must stop the service rather than silently authorize (or silently drop) a destination.
/// </summary>
public sealed class OdooOutboundOptionsValidator : IValidateOptions<OdooOutboundOptions>
{
    public ValidateOptionsResult Validate(string? name, OdooOutboundOptions options)
    {
        foreach (var raw in options.AllowedPrivateDestinations)
        {
            if (!TryParse(raw, out _, out var error))
                return ValidateOptionsResult.Fail(
                    $"{OdooOutboundOptions.SectionName}:AllowedPrivateDestinations entry {error}.");
        }

        return ValidateOptionsResult.Success;
    }

    /// <summary>
    /// Parses one entry. The error text names the SHAPE, never the entry: operator configuration is not secret,
    /// but echoing it into a startup failure puts a destination into logs for no benefit.
    /// </summary>
    public static bool TryParse(string raw, out OdooAllowedDestination destination, out string error)
    {
        destination = new OdooAllowedDestination(null, null, 0);
        error = "";
        var value = raw.Trim();

        if (value.Length == 0) { error = "must not be empty"; return false; }
        if (value.Contains("://", StringComparison.Ordinal)) { error = "must not contain a scheme"; return false; }
        if (value.Contains('/')) { error = "must not contain a path"; return false; }
        if (value.Contains('*')) { error = "must not contain a wildcard"; return false; }

        var host = value;
        int? port = null;

        // [::1]:8069 — a bracketed IPv6 literal, optionally with a port.
        if (value.StartsWith('['))
        {
            var close = value.IndexOf(']');
            if (close < 0) { error = "has an unterminated IPv6 literal"; return false; }
            host = value[1..close];
            var rest = value[(close + 1)..];
            if (rest.Length > 0)
            {
                if (rest[0] != ':') { error = "has trailing characters after the IPv6 literal"; return false; }
                if (!TryPort(rest[1..], out port, out error)) return false;
            }
        }
        else
        {
            var colons = value.Count(c => c == ':');
            if (colons == 1)
            {
                var split = value.Split(':');
                host = split[0];
                if (!TryPort(split[1], out port, out error)) return false;
            }
            else if (colons > 1)
            {
                // A bare IPv6 literal: ports require the bracketed form, so there is nothing to split.
                host = value;
            }
        }

        if (host.Length == 0) { error = "must name a host or address"; return false; }

        // THE PORT IS MANDATORY. A portless entry would authorize every service on that machine, which is
        // broader than an exception to the private-network boundary may be.
        if (port is not { } exactPort)
        {
            error = "must name an explicit port, as host:port (IPv6 as [address]:port)";
            return false;
        }

        if (IPAddress.TryParse(host, out var address))
        {
            destination = new OdooAllowedDestination(null, OdooAddressRules.Normalize(address), exactPort);
            return true;
        }

        if (Uri.CheckHostName(host) != UriHostNameType.Dns) { error = "must be a DNS host name or an IP address"; return false; }

        destination = new OdooAllowedDestination(host, null, exactPort);
        return true;

        static bool TryPort(string text, out int? port, out string error)
        {
            port = null;
            error = "";
            if (!int.TryParse(text, out var parsed) || parsed is < 1 or > 65535)
            {
                error = "has a port outside 1-65535";
                return false;
            }
            port = parsed;
            return true;
        }
    }

    /// <summary>Every valid entry, parsed. Startup validation has already refused a deployment with a bad one.</summary>
    public static IReadOnlyList<OdooAllowedDestination> Parse(OdooOutboundOptions options)
    {
        var parsed = new List<OdooAllowedDestination>();
        foreach (var raw in options.AllowedPrivateDestinations)
            if (TryParse(raw, out var destination, out _))
                parsed.Add(destination);
        return parsed;
    }
}
