using System.Text.Json;
using Microsoft.Extensions.Logging;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Persistence;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Shared S4 fixtures. Every vendor body that COULD leak business data carries a distinctive canary, so
/// "nothing from the payload escaped" is a search, not a hope.
/// </summary>
public static class BusinessCentralDiscoveryFixtures
{
    public const string CustomerCanary = "LEAK-CANARY-CUSTOMER-NAME";
    public const string DocumentNumberCanary = "LEAK-CANARY-SO-1001";
    public const string ItemCanary = "LEAK-CANARY-ITEM-NUMBER";
    public const string ErrorMessageCanary = "LEAK-CANARY-BC-ERROR-MESSAGE";
    public const string ErrorCodeCanary = "Authorization_LEAK_CANARY_CODE";
    public const string TraceCanary = "LEAK-CANARY-BC-TRACE";

    /// <summary>The returned row id — validated by production code, and never allowed to escape it.</summary>
    public static readonly Guid ReturnedRowId = Guid.Parse("0bc70000-0000-4000-8000-00000000d0c1");

    /// <summary>
    /// One row carrying its id PLUS business fields a server that ignored <c>$select</c> might return.
    /// Production reads the id and nothing else.
    /// </summary>
    public static string OneRowBody(Guid? id = null)
        => $$"""
           {"@odata.context":"ctx","value":[{"@odata.etag":"W/\"x\"","id":"{{(id ?? ReturnedRowId):D}}",
            "number":"{{DocumentNumberCanary}}","customerName":"{{CustomerCanary}}",
            "itemNumber":"{{ItemCanary}}","description":"{{CustomerCanary}}","amount":1234.5,"quantity":7}]}
           """;

    public static string EmptyCollectionBody() => """{"@odata.context":"ctx","value":[]}""";

    public static string TwoRowBody()
        => $$"""{"value":[{"id":"{{Guid.NewGuid():D}}"},{"id":"{{Guid.NewGuid():D}}"}]}""";

    /// <summary>The Business Central OData error envelope, with a code and message nothing may read.</summary>
    public static string ErrorBody()
        => $$$"""{"error":{"code":"{{{ErrorCodeCanary}}}","message":"{{{ErrorMessageCanary}}} permission set missing CorrelationId: {{{TraceCanary}}}"}}""";

    public static readonly string[] Canaries =
    [
        CustomerCanary, DocumentNumberCanary, ItemCanary, ErrorMessageCanary, ErrorCodeCanary, TraceCanary,
        "LEAK-CANARY-COMPANY-NAME", "LEAK-CANARY-ERROR-DESCRIPTION",
    ];
}

/// <summary>
/// An in-memory generic discovery snapshot store that records every call. Faithful to the production
/// contract: append-only, database-authored id and time, latest by time then id.
/// </summary>
public sealed class RecordingDiscoverySnapshotRepository : IConnectorDiscoverySnapshotRepository
{
    public sealed record Append(
        string OrganizationId, Guid ConnectorId, IReadOnlyList<ConnectorDiscoveredEntity> Entities,
        string? SourceVersion, long ConfigurationRevision, string EntitiesJson);

    private readonly List<ConnectorPersistedDiscoverySnapshot> _rows = [];
    private readonly object _gate = new();

    public List<Append> Appends { get; } = [];
    public List<(string OrganizationId, Guid ConnectorId)> Reads { get; } = [];

    /// <summary>When set, AppendSuccessAsync throws it — the database-failure-after-source-success case.</summary>
    public Exception? FailAppendWith { get; set; }

    public Task<Guid> AppendSuccessAsync(
        string organizationId, Guid connectorId, IReadOnlyList<ConnectorDiscoveredEntity> entities,
        string? sourceVersion, long configurationRevision, CancellationToken ct = default)
    {
        lock (_gate)
        {
            Appends.Add(new Append(
                organizationId, connectorId, entities, sourceVersion, configurationRevision,
                JsonSerializer.Serialize(entities)));

            if (FailAppendWith is not null) throw FailAppendWith;

            var id = Guid.NewGuid();
            _rows.Add(new ConnectorPersistedDiscoverySnapshot
            {
                SnapshotId = id,
                OrganizationId = organizationId,
                ConnectorId = connectorId,
                DiscoveredAt = DateTimeOffset.UtcNow,
                ConfigurationRevision = configurationRevision,
                SourceVersion = sourceVersion,
                // Round-tripped through JSON, as the jsonb column does.
                Entities = JsonSerializer.Deserialize<List<ConnectorDiscoveredEntity>>(
                    JsonSerializer.Serialize(entities))!,
            });
            return Task.FromResult(id);
        }
    }

    public Task<ConnectorPersistedDiscoverySnapshot?> GetLatestAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        lock (_gate)
        {
            Reads.Add((organizationId, connectorId));
            return Task.FromResult(_rows
                .Where(r => r.OrganizationId == organizationId && r.ConnectorId == connectorId)
                .OrderByDescending(r => r.DiscoveredAt)
                .ThenByDescending(r => r.SnapshotId)
                .FirstOrDefault());
        }
    }
}

/// <summary>Counts reads and existence probes, so "one authoritative read" is provable.</summary>
public sealed class DiscoveryCountingSecretStore(InMemorySecretStore inner) : ISecretStore
{
    public int Reads { get; private set; }
    public int Probes { get; private set; }

    public Task<string?> GetSecretAsync(CredentialReference r, string n, CancellationToken ct = default)
    {
        Reads++;
        return inner.GetSecretAsync(r, n, ct);
    }

    public Task<bool> HasSecretAsync(CredentialReference r, string n, CancellationToken ct = default)
    {
        Probes++;
        return inner.HasSecretAsync(r, n, ct);
    }

    public Task StoreSecretAsync(CredentialReference r, string n, string v, CancellationToken ct = default)
        => inner.StoreSecretAsync(r, n, v, ct);
    public Task ApplySecretChangesAsync(CredentialReference r, IReadOnlyList<SecretFieldChange> c, CancellationToken ct = default)
        => inner.ApplySecretChangesAsync(r, c, ct);
    public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(CredentialReference r, CancellationToken ct = default)
        => inner.GetConfiguredSecretKeysAsync(r, ct);
}

/// <summary>A store whose read throws the Vault infrastructure failure, and counts the attempt.</summary>
public sealed class DiscoveryUnavailableSecretStore : ISecretStore
{
    public int Reads { get; private set; }

    public Task<string?> GetSecretAsync(CredentialReference r, string n, CancellationToken ct = default)
    {
        Reads++;
        throw new VaultSecretStoreException("simulated Vault outage");
    }

    public Task StoreSecretAsync(CredentialReference r, string n, string v, CancellationToken ct = default)
        => throw new VaultSecretStoreException("simulated Vault outage");
    public Task<bool> HasSecretAsync(CredentialReference r, string n, CancellationToken ct = default)
        => throw new VaultSecretStoreException("simulated Vault outage");
    public Task ApplySecretChangesAsync(CredentialReference r, IReadOnlyList<SecretFieldChange> c, CancellationToken ct = default)
        => throw new VaultSecretStoreException("simulated Vault outage");
    public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(CredentialReference r, CancellationToken ct = default)
        => throw new VaultSecretStoreException("simulated Vault outage");
}

/// <summary>
/// A health writer that records every call. Discovery is not a health writer, so every S4 test that
/// installs one asserts it stayed EMPTY.
/// </summary>
public sealed class DiscoveryHealthSentinel : IConnectorHealthWriter
{
    private int _calls;
    public int Calls => _calls;

    public Task<bool> RecordSourceReachableAsync(string o, Guid c, CancellationToken ct = default) => Record();
    public Task<bool> RecordSourceUnreachableAsync(string o, Guid c, string m, CancellationToken ct = default) => Record();
    public Task<bool> RecordConfigurationFaultAsync(string o, Guid c, string m, CancellationToken ct = default) => Record();
    public Task<bool> RecordSuccessfulSyncAsync(string o, Guid c, CancellationToken ct = default) => Record();

    private Task<bool> Record()
    {
        Interlocked.Increment(ref _calls);
        return Task.FromResult(true);
    }
}

/// <summary>Captures every formatted log line, so "nothing leaked into a log" is an assertion.</summary>
public sealed class DiscoveryCapturingLogger<T>(List<string> sink) : ILogger<T>
{
    private sealed class NoScope : IDisposable { public void Dispose() { } }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => new NoScope();
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        lock (sink) sink.Add($"{formatter(state, exception)} {exception}");
    }
}
