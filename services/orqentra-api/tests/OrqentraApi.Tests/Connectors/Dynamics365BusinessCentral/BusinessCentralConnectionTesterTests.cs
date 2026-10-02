using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Secrets;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S2 — the tester: one Vault read, one token request, one company probe, and the
/// health observation each outcome earns.
///
/// The committed health semantics are the contract being pinned here: a missing secret is a
/// CONFIGURATION FAULT (failed at once, streak untouched), a source refusal is a REACHABILITY failure
/// (streak +1), a Vault outage writes NOTHING, and a test connection never advances
/// last_successful_sync_at.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class BusinessCentralConnectionTesterTests
{
    private const string Org = "0bc30000-0000-4000-8000-0000000000a1";
    private static readonly Guid Connector = Guid.Parse("0bc30000-0000-4000-8000-000000000001");

    /// <summary>Records WHICH health observation was made, which is the fact under test.</summary>
    private sealed class RecordingHealthWriter : IConnectorHealthWriter
    {
        public List<string> Calls { get; } = [];
        public List<string> Messages { get; } = [];

        public Task<bool> RecordSourceReachableAsync(string o, Guid c, CancellationToken ct = default)
        {
            Calls.Add(nameof(RecordSourceReachableAsync));
            return Task.FromResult(true);
        }

        public Task<bool> RecordSourceUnreachableAsync(string o, Guid c, string message, CancellationToken ct = default)
        {
            Calls.Add(nameof(RecordSourceUnreachableAsync));
            Messages.Add(message);
            return Task.FromResult(true);
        }

        public Task<bool> RecordConfigurationFaultAsync(string o, Guid c, string message, CancellationToken ct = default)
        {
            Calls.Add(nameof(RecordConfigurationFaultAsync));
            Messages.Add(message);
            return Task.FromResult(true);
        }

        public Task<bool> RecordSuccessfulSyncAsync(string o, Guid c, CancellationToken ct = default)
        {
            Calls.Add(nameof(RecordSuccessfulSyncAsync));
            return Task.FromResult(true);
        }
    }

    /// <summary>A store whose every member throws the Vault infrastructure failure.</summary>
    private sealed class UnavailableSecretStore : ISecretStore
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

    /// <summary>Counts reads, so "exactly one authoritative read" is provable.</summary>
    private sealed class CountingSecretStore(InMemorySecretStore inner) : ISecretStore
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

    private sealed record Rig(
        BusinessCentralConnectionTester Tester,
        RecordingHttpHandler Http,
        RecordingHealthWriter Health,
        CountingSecretStore Secrets,
        BusinessCentralRuntimeConfiguration Configuration);

    private static CredentialReference Reference()
        => CredentialReference.Create("development", Guid.Parse(Org), Connector);

    private static BusinessCentralRuntimeConfiguration Configuration() => new()
    {
        OrganizationId = Org,
        ConnectorId = Connector,
        EntraTenantId = TenantId,
        ClientId = ClientId,
        EnvironmentName = BusinessCentralS2Fixtures.EnvironmentName,
        CompanyId = CompanyId,
        SyncSalesOrders = true,
        SyncInventoryLedgerEntries = true,
        InitialLookbackDays = 30,
        CredentialReference = Reference(),
        ConfigurationRevision = 1,
    };

    private static Rig Build(bool withSecret = true, ISecretStore? store = null)
    {
        var inner = new InMemorySecretStore();
        if (withSecret)
        {
            inner.StoreSecretAsync(
                Reference(), BusinessCentralConfigurationProvider.Keys.ClientSecret, ClientSecret)
                .GetAwaiter().GetResult();
        }

        var counting = new CountingSecretStore(inner);
        var http = new RecordingHttpHandler();
        var factory = new BusinessCentralClientFactory(http);
        var health = new RecordingHealthWriter();

        var tester = new BusinessCentralConnectionTester(
            store ?? counting,
            new BusinessCentralTokenClient(factory, BusinessCentralHttpDeadlines.Default, NullLogger<BusinessCentralTokenClient>.Instance),
            new BusinessCentralApiClient(factory, BusinessCentralHttpDeadlines.Default, NullLogger<BusinessCentralApiClient>.Instance),
            health,
            NullLogger<BusinessCentralConnectionTester>.Instance);

        return new Rig(tester, http, health, counting, Configuration());
    }

    private static ConnectorExecutionContext Context()
        => ConnectorExecutionContext.ForOrganization(Org, Connector);

    private static void ScriptSuccess(RecordingHttpHandler http)
        => http.Respond(HttpStatusCode.OK, TokenSuccessBody())
               .Respond(HttpStatusCode.OK, CompanyBody(CompanyId));

    // ── The happy path ────────────────────────────────────────────────────────

    [Fact]
    public async Task ASuccessfulTest_ReadsOneSecret_AcquiresOneToken_ProbesOnce_AndRecordsReachable()
    {
        var rig = Build();
        ScriptSuccess(rig.Http);

        var result = await rig.Tester.TestAsync(Context(), rig.Configuration);

        result.Succeeded.Should().BeTrue();
        result.Message.Should().Be(BusinessCentralSourceMessages.Connected);

        rig.Secrets.Reads.Should().Be(1);
        rig.Secrets.Probes.Should().Be(0, "one authoritative read replaces the Has-then-Get pair");
        rig.Http.CallCount.Should().Be(2, "exactly one token request and one company probe");
        rig.Health.Calls.Should().Equal(nameof(IConnectorHealthWriter.RecordSourceReachableAsync));
    }

    [Fact]
    public async Task ATestConnection_NeverRecordsASuccessfulSync()
    {
        var rig = Build();
        ScriptSuccess(rig.Http);

        await rig.Tester.TestAsync(Context(), rig.Configuration);

        rig.Health.Calls.Should().NotContain(nameof(IConnectorHealthWriter.RecordSuccessfulSyncAsync),
            "reaching a source is not completing a sync, and last_successful_sync_at must not move");
    }

    [Fact]
    public async Task TheProbeCarriesTheAcquiredToken()
    {
        var rig = Build();
        ScriptSuccess(rig.Http);

        await rig.Tester.TestAsync(Context(), rig.Configuration);

        rig.Http.Requests[1].Headers.Authorization!.Parameter.Should().Be(AccessToken);
    }

    [Fact]
    public async Task TwoIndependentTests_AcquireTwoTokens_ProvingThereIsNoCache()
    {
        var rig = Build();
        ScriptSuccess(rig.Http);
        ScriptSuccess(rig.Http);

        await rig.Tester.TestAsync(Context(), rig.Configuration);
        await rig.Tester.TestAsync(Context(), rig.Configuration);

        rig.Secrets.Reads.Should().Be(2);
        rig.Http.CallCount.Should().Be(4, "two tokens and two probes: a cached token would make this 3");
        rig.Http.Requests.Count(r => r.Method == HttpMethod.Post).Should().Be(2);
    }

    // ── Missing secret: a configuration fault, and nothing is dialled ─────────

    [Fact]
    public async Task AMissingClientSecret_IsAConfigurationFault_AndNoTokenIsRequested()
    {
        var rig = Build(withSecret: false);

        var result = await rig.Tester.TestAsync(Context(), rig.Configuration);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(BusinessCentralSourceMessages.MissingClientSecret);

        rig.Secrets.Reads.Should().Be(1);
        rig.Http.CallCount.Should().Be(0, "a connector with no secret never contacts Microsoft");
        rig.Health.Calls.Should().Equal(nameof(IConnectorHealthWriter.RecordConfigurationFaultAsync));
    }

    // ── Vault outage: no health write, nothing dialled, exception propagates ──

    [Fact]
    public async Task AVaultOutage_WritesNoHealth_AndContactsMicrosoftZeroTimes()
    {
        var unavailable = new UnavailableSecretStore();
        var rig = Build(store: unavailable);

        var act = () => rig.Tester.TestAsync(Context(), rig.Configuration);

        await act.Should().ThrowAsync<VaultSecretStoreException>();
        rig.Http.CallCount.Should().Be(0);
        rig.Health.Calls.Should().BeEmpty(
            "blaming the connector for a platform outage would turn one incident into a fleet of " +
            "false connector failures");
    }

    // ── Source refusals: reachability failures ───────────────────────────────

    [Fact]
    public async Task ATokenRefusal_RecordsSourceUnreachable_AndNeverProbes()
    {
        var rig = Build();
        rig.Http.Respond(HttpStatusCode.BadRequest, TokenErrorBody("invalid_client"));

        var result = await rig.Tester.TestAsync(Context(), rig.Configuration);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(BusinessCentralSourceMessages.CredentialsRejected);
        rig.Http.CallCount.Should().Be(1, "the probe is never attempted without a token");
        rig.Health.Calls.Should().Equal(nameof(IConnectorHealthWriter.RecordSourceUnreachableAsync));
    }

    [Fact]
    public async Task ABusinessCentralRefusal_RecordsSourceUnreachable_WithTheActionableMessage()
    {
        var rig = Build();
        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                .Respond(HttpStatusCode.Unauthorized, "{}");

        var result = await rig.Tester.TestAsync(Context(), rig.Configuration);

        result.Message.Should().Be(BusinessCentralSourceMessages.BusinessCentralRefused);
        rig.Health.Calls.Should().Equal(nameof(IConnectorHealthWriter.RecordSourceUnreachableAsync));
        rig.Health.Messages.Single().Should().Be(BusinessCentralSourceMessages.BusinessCentralRefused);
    }

    [Fact]
    public async Task AWrongCompany_FailsTheTest_RatherThanPassingOnAnyAnswer()
    {
        var rig = Build();
        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                .Respond(HttpStatusCode.OK, CompanyBody(OtherCompanyId));

        var result = await rig.Tester.TestAsync(Context(), rig.Configuration);

        result.Succeeded.Should().BeFalse();
        result.Message.Should().Be(BusinessCentralSourceMessages.CompanyNotResolved);
        rig.Health.Calls.Should().Equal(nameof(IConnectorHealthWriter.RecordSourceUnreachableAsync));
    }

    // ── Cancellation ──────────────────────────────────────────────────────────

    [Fact]
    public async Task CallerCancellation_WritesNoHealth_AndIsNotRewrittenAsAFailure()
    {
        var rig = Build();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => rig.Tester.TestAsync(Context(), rig.Configuration, cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        rig.Health.Calls.Should().BeEmpty();
    }

    // ── The secret never escapes ──────────────────────────────────────────────

    [Fact]
    public async Task NeitherTheSecretNorTheToken_AppearsInAnyResultOrHealthMessage()
    {
        var rig = Build();
        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                .Respond(HttpStatusCode.Unauthorized, "{}");

        var result = await rig.Tester.TestAsync(Context(), rig.Configuration);

        var surfaces = new List<string> { result.Message ?? "" };
        surfaces.AddRange(result.Warnings);
        surfaces.AddRange(rig.Health.Messages);

        foreach (var surface in surfaces)
            surface.Should().NotContain(ClientSecret).And.NotContain(AccessToken);
    }

    /// <summary>
    /// Captures every formatted log line, so "the secret and the token are never logged" is an
    /// assertion rather than a hope. The repository has no HTTP logging, but a connector author adding
    /// one diagnostic line is exactly how a credential reaches a log file.
    /// </summary>
    private sealed class CapturingLogger<T>(List<string> sink) : ILogger<T>
    {
        private sealed class NoScope : IDisposable { public void Dispose() { } }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => new NoScope();
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => sink.Add($"{formatter(state, exception)} {exception}");
    }

    [Fact]
    public async Task NeitherTheSecretNorTheToken_IsEverWrittenToALogLine()
    {
        var lines = new List<string>();

        Rig BuildLogging(bool withSecret = true)
        {
            var inner = new InMemorySecretStore();
            if (withSecret)
            {
                inner.StoreSecretAsync(
                        Reference(), BusinessCentralConfigurationProvider.Keys.ClientSecret, ClientSecret)
                    .GetAwaiter().GetResult();
            }

            var counting = new CountingSecretStore(inner);
            var http = new RecordingHttpHandler();
            var factory = new BusinessCentralClientFactory(http);
            var health = new RecordingHealthWriter();

            var tester = new BusinessCentralConnectionTester(
                counting,
                new BusinessCentralTokenClient(factory, BusinessCentralHttpDeadlines.Default, new CapturingLogger<BusinessCentralTokenClient>(lines)),
                new BusinessCentralApiClient(factory, BusinessCentralHttpDeadlines.Default, new CapturingLogger<BusinessCentralApiClient>(lines)),
                health,
                new CapturingLogger<BusinessCentralConnectionTester>(lines));

            return new Rig(tester, http, health, counting, Configuration());
        }

        // A success (the only path that handles a real token), a token refusal, a Business Central
        // refusal, and a missing secret — between them every logging site this slice has.
        var success = BuildLogging();
        ScriptSuccess(success.Http);
        await success.Tester.TestAsync(Context(), success.Configuration);

        var refused = BuildLogging();
        refused.Http.Respond(HttpStatusCode.BadRequest, TokenErrorBody("invalid_client"));
        await refused.Tester.TestAsync(Context(), refused.Configuration);

        var denied = BuildLogging();
        denied.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                   .Respond(HttpStatusCode.Forbidden, "{}");
        await denied.Tester.TestAsync(Context(), denied.Configuration);

        var missing = BuildLogging(withSecret: false);
        await missing.Tester.TestAsync(Context(), missing.Configuration);

        lines.Should().NotBeEmpty("anti-vacuity: the capturing logger must actually have recorded lines");

        foreach (var line in lines)
        {
            line.Should().NotContain(ClientSecret, "the client secret must never be logged");
            line.Should().NotContain(AccessToken, "the access token must never be logged");
            line.Should().NotContain("LEAK-CANARY-ERROR-DESCRIPTION",
                "Microsoft documents error_description as human-readable and not to be reacted to");
            line.Should().NotContain("LEAK-CANARY-TRACE");
            line.Should().NotContain("LEAK-CANARY-CORRELATION");
        }
    }

    [Fact]
    public void TheTester_HoldsNoRepositoryEligibilityOrVerificationDependency()
    {
        var parameters = typeof(BusinessCentralConnectionTester)
            .GetConstructors().Single().GetParameters()
            .Select(p => p.ParameterType.Name)
            .ToList();

        parameters.Should().BeEquivalentTo(
            "ISecretStore", "BusinessCentralTokenClient", "BusinessCentralApiClient",
            "IConnectorHealthWriter", "ILogger`1");

        var forbidden = new[]
        {
            "IConnectorRepository", "IConnectorConfigurationRepository",
            "IConnectorExecutionEligibilityService`1", "IConnectorRuntimeConfigurationBuilder`1",
            "ConnectorRecord", "TimeProvider",
        };

        parameters.Should().NotIntersectWith(forbidden,
            "a tester that could re-open admission or certify an epoch would make the gate decorative");
    }
}
