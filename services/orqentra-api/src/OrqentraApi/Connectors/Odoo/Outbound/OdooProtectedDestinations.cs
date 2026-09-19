using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Npgsql;
using OrqentraApi.Health;
using OrqentraApi.Secrets;

namespace OrqentraApi.Connectors.Odoo.Outbound;

/// <summary>
/// ITEM 11, O2a — ORQENTRA'S OWN RUNTIME DEPENDENCIES ARE NEVER AN ODOO DESTINATION.
///
/// DERIVED, NOT LISTED. The protected set is read from the SAME application configuration the service already
/// uses to reach those dependencies — the PostgreSQL connection string, the Vault address, the ClickHouse URL,
/// the connector ingest base URL, the Odoo legacy ingest URL, the pipeline stage base URLs and the Kafka
/// bootstrap servers. Hard-coding <c>orqentra-postgres</c> would be a development-only security model that says
/// nothing about a real deployment; deriving from configuration means the protection moves with the deployment.
///
/// IT OUTRANKS THE OPERATOR ALLOWLIST. An operator who authorizes a private destination must not accidentally
/// hand a tenant the database, the secret store or the event pipeline, so this check runs after the allowlist
/// and refuses regardless.
///
/// NAME AND ADDRESS. A configured dependency is matched by host name (canonical, ordinal-ignore-case) and, when
/// the configuration names an IP literal, by address. Resolving every configured host name on each request would
/// add DNS to the hot path and make the check depend on the very resolution an attacker controls; the address
/// classes in <see cref="OdooAddressRules"/> already refuse the private space these dependencies live in unless
/// an operator listed it, which is exactly the case this type exists to override.
/// </summary>
public sealed class OdooProtectedDestinations
{
    private readonly HashSet<string> _hosts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<IPAddress> _addresses = [];

    public OdooProtectedDestinations(
        IConfiguration configuration,
        IOptions<VaultClientOptions> vault,
        IOptions<PlatformHealthOptions> platformHealth)
    {
        AddPostgres(configuration["ConnectionStrings:Postgres"]);
        AddUrl(vault.Value.Address);
        AddUrl(configuration["ClickHouse:Url"]);
        AddUrl(configuration["CLICKHOUSE_URL"]);
        AddUrl(configuration["Connectors:IngestBaseUrl"]);
        AddUrl(configuration["Odoo:IngestUrl"]);
        AddUrl(configuration["IngestBaseUrl"]);

        foreach (var stage in platformHealth.Value.Stages) AddUrl(stage.BaseUrl);
        AddHostList(platformHealth.Value.KafkaBootstrapServers);
    }

    private OdooProtectedDestinations() { }

    /// <summary>
    /// Test seam: an explicit set, so the RULE can be proven without booting the composition root. A static
    /// factory rather than a second constructor — two public constructors make the type ambiguous to activate,
    /// and startup validation rightly refuses that.
    /// </summary>
    public static OdooProtectedDestinations FromEndpoints(IEnumerable<string> configuredEndpoints)
    {
        var derived = new OdooProtectedDestinations();
        foreach (var endpoint in configuredEndpoints)
        {
            if (endpoint.Contains("://", StringComparison.Ordinal)) derived.AddUrl(endpoint);
            else derived.AddHostList(endpoint);
        }
        return derived;
    }

    /// <summary>True when this destination is one of Orqentra's own configured dependencies.</summary>
    public bool Contains(string host, IReadOnlyList<IPAddress> addresses)
    {
        if (_hosts.Contains(host)) return true;
        foreach (var address in addresses)
            if (_addresses.Contains(OdooAddressRules.Normalize(address)))
                return true;
        return false;
    }

    /// <summary>What was derived, for a startup diagnostic that names counts only — never a host.</summary>
    public int Count => _hosts.Count + _addresses.Count;

    private void AddPostgres(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return;
        try
        {
            var host = new NpgsqlConnectionStringBuilder(connectionString).Host;
            // Npgsql accepts a comma-separated host list for multi-host failover.
            if (!string.IsNullOrWhiteSpace(host)) AddHostList(host);
        }
        catch (ArgumentException)
        {
            // A malformed connection string is somebody else's startup failure, not this type's.
        }
    }

    private void AddUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return;
        if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)) AddHost(uri.Host);
    }

    private void AddHostList(string? hosts)
    {
        if (string.IsNullOrWhiteSpace(hosts)) return;
        foreach (var entry in hosts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var host = entry;
            if (host.StartsWith('['))
            {
                var close = host.IndexOf(']');
                if (close > 0) host = host[1..close];
            }
            else if (host.Count(c => c == ':') == 1)
            {
                host = host[..host.IndexOf(':')];
            }

            AddHost(host);
        }
    }

    private void AddHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return;
        var trimmed = host.Trim().Trim('[', ']');
        if (IPAddress.TryParse(trimmed, out var address)) _addresses.Add(OdooAddressRules.Normalize(address));
        else _hosts.Add(trimmed);
    }
}
