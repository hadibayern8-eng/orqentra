using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase D3 — the source-agnostic secret-routing orchestration.
///
/// These prove the ORDER OF OPERATIONS and the failure handling, using in-memory doubles so every
/// interleaving is reachable. The compare-and-set semantics they depend on are proven separately
/// against real PostgreSQL in ConnectorSecretMutationCasRlsTests — a fake repository could satisfy
/// these tests while the SQL was wrong.
///
/// THE MOST IMPORTANT TEST IN THIS FILE is the unknown-Vault-outcome one: after a timeout, the
/// pending marker must REMAIN SET and the connector must stay blocked. Nothing clears it on a
/// timer, on restart, or because Vault became reachable again.
/// </summary>
public sealed class ConnectorSecretRoutingTests
{
    private const string OrgA = "e1e1e1e1-0000-4000-8000-0000000000a1";
    private const string OrgB = "e2e2e2e2-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA = new("e1c1e1c1-0000-4000-8000-0000000000a1");
    private static readonly Guid ConnectorB = new("e2c2e2c2-0000-4000-8000-0000000000b2");

    private const string ApiKey = "api_key";

    // ── Happy path ────────────────────────────────────────────────────────────

    [Fact]
    public async Task OneRequest_BecomesOneEpochOneMarkerAndOneVaultPatch()
    {
        var h = Harness.Adopted();

        var result = await h.Service.ApplySecretChangesAsync(OrgA, ConnectorA,
        [
            ConnectorSecretFieldInput.Set("secret_a", "value-a"),
            ConnectorSecretFieldInput.Set("secret_b", "value-b"),
            ConnectorSecretFieldInput.Clear("optional_c"),
        ]);

        result.Status.Should().Be(ConnectorSecretRoutingStatus.Success);
        result.PreviousRevision.Should().Be(1);
        result.NewRevision.Should().Be(2, "one request advances the epoch exactly once");
        result.ChangedKeys.Should().BeEquivalentTo(["optional_c", "secret_a", "secret_b"]);

        h.Secrets.BatchCallCount.Should().Be(1,
            "one configuration request is ONE atomic Vault patch, not one call per field");
        h.Secrets.LastBatchSize.Should().Be(3);

        var state = await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA);
        state!.HasPendingMutation.Should().BeFalse("a successful mutation releases its marker");
        state.Revision.Should().Be(2);
    }

    [Fact]
    public async Task RetainOnly_CostsNoEpochAndNeverReachesVault()
    {
        var h = Harness.Adopted();

        var result = await h.Service.ApplySecretChangesAsync(OrgA, ConnectorA,
            [ConnectorSecretFieldInput.Retain(ApiKey)]);

        result.Status.Should().Be(ConnectorSecretRoutingStatus.Success);
        h.Secrets.BatchCallCount.Should().Be(0, "changing nothing must cost nothing");

        var state = await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA);
        state!.Revision.Should().Be(1, "a retain-only request must not consume an epoch");
        state.HasPendingMutation.Should().BeFalse();
    }

    // ── §33: unknown Vault outcome leaves the connector safely stuck ──────────

    [Fact]
    public async Task UnknownVaultOutcome_LeavesTheMarkerSetAndTheConnectorBlocked()
    {
        var h = Harness.Adopted();
        h.Secrets.ThrowOnNextBatch = new SecretMutationException(
            SecretMutationFailureKind.OutcomeUnknown,
            "Vault secret mutation outcome is unknown (TaskCanceledException).");

        var result = await h.Service.ApplySecretChangesAsync(OrgA, ConnectorA,
            [ConnectorSecretFieldInput.Set(ApiKey, "new-value")]);

        result.Status.Should().Be(ConnectorSecretRoutingStatus.VaultOutcomeUnknown);
        result.LeftPendingMarker.Should().BeTrue();

        // THE MARKER MUST STILL BE THERE. A client-side timeout is not evidence that the server did
        // not apply the write.
        var state = await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA);
        state!.HasPendingMutation.Should().BeTrue(
            "an unknown outcome must never release the marker — that is the whole safety property");
        state.Revision.Should().Be(2);

        // And everything is now blocked, which is the point of being stuck.
        (await h.Configuration.TryReplaceConfigurationAsync(
                OrgA, ConnectorA, 2, 1, Document(("url", "https://x.test"))))
            .Status.Should().Be(ConnectorConfigurationWriteStatus.SecretMutationInProgress);

        (await h.Configuration.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorA, 2, 1))
            .Status.Should().Be(ConnectorVerificationWriteStatus.SecretMutationInProgress);

        (await h.Service.ApplySecretChangesAsync(OrgA, ConnectorA,
                [ConnectorSecretFieldInput.Set(ApiKey, "another")]))
            .Status.Should().Be(ConnectorSecretRoutingStatus.SecretMutationInProgress);
    }

    [Fact]
    public async Task NothingClearsAStuckMarkerOnItsOwn()
    {
        var h = Harness.Adopted();
        h.Secrets.ThrowOnNextBatch = new SecretMutationException(
            SecretMutationFailureKind.OutcomeUnknown, "unknown");

        await h.Service.ApplySecretChangesAsync(OrgA, ConnectorA,
            [ConnectorSecretFieldInput.Set(ApiKey, "v")]);

        // Repeated reads and attempts stand in for time passing and processes restarting: there is
        // no background task, no timer, and no lazy cleanup anywhere in this phase.
        for (var i = 0; i < 5; i++)
        {
            (await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA))!
                .HasPendingMutation.Should().BeTrue();
            await h.Service.ApplySecretChangesAsync(OrgA, ConnectorA,
                [ConnectorSecretFieldInput.Set(ApiKey, "v")]);
        }

        (await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA))!
            .HasPendingMutation.Should().BeTrue(
                "recovery is deliberately out of scope; a stuck connector stays stuck until it is " +
                "resolved on purpose");
    }

    [Fact]
    public async Task DefiniteVaultRejection_ReleasesTheMarkerButKeepsTheEpochConsumed()
    {
        var h = Harness.Adopted();
        h.Secrets.ThrowOnNextBatch = new SecretMutationException(
            SecretMutationFailureKind.DefinitelyRejected, "Vault secret mutation failed (HTTP 403).");

        var result = await h.Service.ApplySecretChangesAsync(OrgA, ConnectorA,
            [ConnectorSecretFieldInput.Set(ApiKey, "new-value")]);

        result.Status.Should().Be(ConnectorSecretRoutingStatus.VaultRejected);
        result.LeftPendingMarker.Should().BeFalse(
            "a proven rejection means nothing was applied, so THIS attempt may release its own marker");

        var state = await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA);
        state!.HasPendingMutation.Should().BeFalse();
        state.Revision.Should().Be(2, "the epoch stays consumed — a gap is expected and harmless");

        var config = await h.Configuration.GetConfigurationStateAsync(OrgA, ConnectorA);
        config!.IsCurrentRevisionVerified.Should().BeFalse("verification stays stale");
    }

    // ── Validation happens before any epoch is consumed ───────────────────────

    [Theory]
    [InlineData("not_a_field")]
    [InlineData("url")]          // declared, but NOT a secret
    public async Task InvalidFields_AreRejectedBeforeAnyEpochOrVaultCall(string key)
    {
        var h = Harness.Adopted();

        var result = await h.Service.ApplySecretChangesAsync(OrgA, ConnectorA,
            [ConnectorSecretFieldInput.Set(key, "value")]);

        result.Status.Should().Be(ConnectorSecretRoutingStatus.ValidationFailed);
        result.Errors.Should().NotBeEmpty();

        h.Secrets.BatchCallCount.Should().Be(0);
        (await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA))!
            .Revision.Should().Be(1, "a validation failure must not consume an epoch");
    }

    [Fact]
    public async Task ClearingARequiredSecret_IsRejected()
    {
        var h = Harness.Adopted();

        var result = await h.Service.ApplySecretChangesAsync(OrgA, ConnectorA,
            [ConnectorSecretFieldInput.Clear("secret_a")]);   // required in the test provider

        result.Status.Should().Be(ConnectorSecretRoutingStatus.ValidationFailed);
        result.Errors.Should().Contain(e => e.Message.Contains("cannot be cleared"));
        h.Secrets.BatchCallCount.Should().Be(0);
    }

    [Fact]
    public async Task ErrorMessages_NeverContainASecretValue()
    {
        const string secret = "sk-super-secret-abcdef123456";
        var h = Harness.Adopted();

        var result = await h.Service.ApplySecretChangesAsync(OrgA, ConnectorA,
            [ConnectorSecretFieldInput.Set("unknown_field", secret)]);

        result.Status.Should().Be(ConnectorSecretRoutingStatus.ValidationFailed);
        string.Join(" ", result.Errors.Select(e => e.Message)).Should().NotContain(secret);
        string.Join(" ", result.ChangedKeys).Should().NotContain(secret);
    }

    // ── §26/§27: generic adoption gate and the legacy-Odoo exclusion ──────────

    [Fact]
    public async Task ARevisionZeroConnector_IsRefusedBeforeVaultIsTouched()
    {
        // This is the live Odoo connector's exact shape: {} / NULL / 0 / NULL.
        var h = Harness.Legacy();

        var result = await h.Service.ApplySecretChangesAsync(OrgA, ConnectorA,
            [ConnectorSecretFieldInput.Set(ApiKey, "would-overwrite-production")]);

        result.Status.Should().Be(ConnectorSecretRoutingStatus.ConfigurationNotAdopted);
        h.Secrets.BatchCallCount.Should().Be(0,
            "generic routing must not reach Vault for a connector that has not adopted generic " +
            "configuration — this is what keeps the real Odoo credential out of this path");

        var state = await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA);
        state!.Revision.Should().Be(0);
        state.HasPendingMutation.Should().BeFalse();
    }

    [Fact]
    public async Task AStaleSchemaVersion_IsRefused()
    {
        var h = Harness.Adopted(storedSchemaVersion: 99);

        var result = await h.Service.ApplySecretChangesAsync(OrgA, ConnectorA,
            [ConnectorSecretFieldInput.Set(ApiKey, "v")]);

        result.Status.Should().Be(ConnectorSecretRoutingStatus.RevisionConflict);
        h.Secrets.BatchCallCount.Should().Be(0);
    }

    // ── Tenancy ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task CrossTenantRouting_IsNotFoundAndNeverReachesVault()
    {
        var h = Harness.Adopted();

        var result = await h.Service.ApplySecretChangesAsync(OrgA, ConnectorB,
            [ConnectorSecretFieldInput.Set(ApiKey, "v")]);

        result.Status.Should().Be(ConnectorSecretRoutingStatus.NotFound);
        h.Secrets.BatchCallCount.Should().Be(0,
            "a failed tenant lookup must short-circuit before any credential is resolved");
        result.PreviousRevision.Should().BeNull();
    }

    // ── Harness ───────────────────────────────────────────────────────────────

    private static ConnectorConfigurationDocument Document(params (string Key, string Value)[] pairs)
        => ConnectorConfigurationDocument.Create(pairs.Select(p =>
            new KeyValuePair<string, ConnectorConfigurationValue>(
                p.Key, ConnectorConfigurationValue.FromString(p.Value))));

    private sealed class Harness
    {
        public required ConnectorSecretRoutingService Service { get; init; }
        public required FakeConfigurationRepository Configuration { get; init; }
        public required RecordingSecretStore Secrets { get; init; }

        public static Harness Adopted(int storedSchemaVersion = 1) => Build(revision: 1, storedSchemaVersion);
        public static Harness Legacy() => Build(revision: 0, schemaVersion: null);

        private static Harness Build(long revision, int? schemaVersion)
        {
            var connectors = new FakeConnectorRepository();
            var configuration = new FakeConfigurationRepository(revision, schemaVersion);
            var secrets = new RecordingSecretStore();
            var providers = new ConnectorConfigurationProviderResolver([new TestSecretProvider()]);

            var appConfig = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Vault:EnvironmentSegment"] = "development",
                })
                .Build();

            return new Harness
            {
                Service = new ConnectorSecretRoutingService(
                    connectors, configuration, providers, secrets, appConfig,
                    NullLogger<ConnectorSecretRoutingService>.Instance),
                Configuration = configuration,
                Secrets = secrets,
            };
        }
    }

    /// <summary>A provider with three secret fields plus one non-secret, so field authority is testable.</summary>
    private sealed class TestSecretProvider : IConnectorConfigurationProvider
    {
        public string SourceSystem => "odoo";

        public ConnectorConfigurationDefinition Definition { get; } =
            ConnectorConfigurationDefinition.Create("odoo", 1,
            [
                new ConnectorConfigurationField
                {
                    Key = "url", Label = "URL", Description = "Non-secret.",
                    Type = ConnectorConfigurationFieldType.Uri, Required = true,
                },
                new ConnectorConfigurationField
                {
                    Key = "api_key", Label = "API Key", Description = "Optional secret.",
                    Type = ConnectorConfigurationFieldType.String, Secret = true, Required = false,
                },
                new ConnectorConfigurationField
                {
                    Key = "secret_a", Label = "Secret A", Description = "Required secret.",
                    Type = ConnectorConfigurationFieldType.String, Secret = true, Required = true,
                },
                new ConnectorConfigurationField
                {
                    Key = "secret_b", Label = "Secret B", Description = "Optional secret.",
                    Type = ConnectorConfigurationFieldType.String, Secret = true, Required = false,
                },
                new ConnectorConfigurationField
                {
                    Key = "optional_c", Label = "Optional C", Description = "Optional secret.",
                    Type = ConnectorConfigurationFieldType.String, Secret = true, Required = false,
                },
            ]);

        public IReadOnlyList<ConnectorConfigurationError> ValidateSemantics(
            ConnectorConfigurationDocument document,
            IReadOnlyList<ConnectorSecretFieldInput> secrets,
            ConnectorConfigurationValidationMode mode) => [];
    }

    private sealed class FakeConnectorRepository : IConnectorRepository
    {
        public Task<ConnectorRecord?> FindAsync(Guid connectorId, string organizationId, CancellationToken ct = default)
        {
            // Only org A owns connector A. Everything else is indistinguishably absent.
            if (connectorId != ConnectorA || organizationId != OrgA)
                return Task.FromResult<ConnectorRecord?>(null);

            return Task.FromResult<ConnectorRecord?>(new ConnectorRecord
            {
                ConnectorId = ConnectorA,
                OrganizationId = OrgA,
                SourceSystem = "odoo",
                ConnectorType = "erp",
                CredentialRef =
                    $"vault:secret/orqentra/development/organizations/{OrgA}/connectors/{ConnectorA}",
                TransportMode = "polling",
                Enabled = true,
            });
        }

        public Task<ConnectorRecord> CreateAsync(ConnectorRecord r, CancellationToken ct = default) => Task.FromResult(r);
        public Task<ConnectorRecord> UpdateAsync(ConnectorRecord r, CancellationToken ct = default) => Task.FromResult(r);
        public Task<IReadOnlyList<ConnectorRecord>> ListByOrgAsync(string o, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ConnectorRecord>>([]);
        public Task<IReadOnlyList<ConnectorRecord>> ListAllEnabledBySourceSystemAsync(string s, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Models the CAS predicates faithfully enough to exercise the orchestration. The real SQL is
    /// what actually enforces them, and ConnectorSecretMutationCasRlsTests proves that separately.
    /// </summary>
    private sealed class FakeConfigurationRepository(long revision, int? schemaVersion)
        : IConnectorConfigurationRepository
    {
    // D5 ownership, derived from the SAME fields the rest of this double already keeps — the
    // configuration surface reads ownership on paths these suites exercise, so a throwing stub was
    // wrong: it made unrelated recovery/routing assertions fail for a reason they do not care about.
    public Task<ConnectorOwnershipRow?> GetOwnershipRowAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
        => Task.FromResult<ConnectorOwnershipRow?>(new ConnectorOwnershipRow
        {
            ConnectorId = connectorId,
            OrganizationId = organizationId,
            SourceSystem = "odoo",
            CredentialRef = null,
            Configuration = _doc,
            ConfigurationSchemaVersion = _schema,
            ConfigurationRevision = _revision,
            VerifiedConfigurationRevision = _verified,
            PendingSecretMutationId = _pending,
            PendingSecretMutationStartedAt = _pendingAt,
            // No legacy snapshot: these fixtures are generic connectors, so they derive to a
            // generic ownership state rather than to LEGACY_MANAGED.
            LegacySnapshot = null,
            LegacyRuntimeHint = null,
            GenericRuntimeHint = null,
        });

    public Task<bool> TryPatchGenericRuntimeHintAsync(
        string organizationId, Guid connectorId, long testedRevision,
        IReadOnlyDictionary<string, string> hint, CancellationToken ct = default)
        => Task.FromResult(_revision == testedRevision && _pending is null);

    public Task<bool> TryPatchLegacyRuntimeHintAsync(
        string organizationId, Guid connectorId,
        IReadOnlyDictionary<string, string> hint, CancellationToken ct = default)
        => Task.FromResult(false);   // no legacy snapshot on these fixtures


        private long _revision = revision;
        private int? _schema = schemaVersion;
        private long? _verified = revision > 0 ? revision : null;
        private Guid? _pending;
        private DateTimeOffset? _pendingAt;
        private long? _baseVersion;
        private ConnectorConfigurationDocument _doc = ConnectorConfigurationDocument.Empty;

        private static bool Owns(string org, Guid id) => org == OrgA && id == ConnectorA;

        public Task<ConnectorConfigurationState?> GetConfigurationStateAsync(
            string org, Guid id, CancellationToken ct = default)
            => Task.FromResult(Owns(org, id)
                ? new ConnectorConfigurationState
                {
                    Configuration = _doc, SchemaVersion = _schema,
                    Revision = _revision, VerifiedRevision = _verified,
                }
                : null);

        public Task<ConnectorSecretMutationState?> GetSecretMutationStateAsync(
            string org, Guid id, CancellationToken ct = default)
            => Task.FromResult(Owns(org, id)
                ? new ConnectorSecretMutationState
                {
                    Revision = _revision, PendingOperationId = _pending, PendingStartedAt = _pendingAt,
                    PendingVaultBaseVersion = _baseVersion,
                }
                : null);

        public Task<ConnectorConfigurationSnapshot?> GetConfigurationSnapshotAsync(
            string org, Guid id, CancellationToken ct = default)
            => Task.FromResult(Owns(org, id)
                ? new ConnectorConfigurationSnapshot
                {
                    State = new ConnectorConfigurationState
                    {
                        Configuration = _doc, SchemaVersion = _schema,
                        Revision = _revision, VerifiedRevision = _verified,
                    },
                    HasPendingSecretMutation = _pending is not null,
                    PendingSince = _pendingAt,
                } : null);

        /// <summary>
        /// D4 combined primitive. Not exercised by THIS suite, whose subject is the D3 secret
        /// protocol - it is modelled rather than thrown so the double stays a faithful stand-in for
        /// the contract, and so a future test here can reach for it without first fixing the double.
        /// </summary>
        public Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAndBeginSecretMutationAsync(
            string org, Guid id, long expected, int schema, ConnectorConfigurationDocument document,
            Guid? operationId, long? vaultBaseVersion, CancellationToken ct = default)
        {
            if (!Owns(org, id)) return Task.FromResult(ConnectorConfigurationWriteOutcome.NotFound());
            if (_revision != expected)
                return Task.FromResult(ConnectorConfigurationWriteOutcome.Conflict(_revision));
            if (_pending is not null)
                return Task.FromResult(ConnectorConfigurationWriteOutcome.MutationInProgress(_revision));

            var previousRevision = _revision;
            _revision++;
            _schema = schema;
            _doc = document;

            // ONE epoch, whether or not a marker is claimed with it.
            if (operationId is not null)
            {
                _pending = operationId;
                _pendingAt = DateTimeOffset.UtcNow;
                _baseVersion = vaultBaseVersion;
            }

            return Task.FromResult(
                ConnectorConfigurationWriteOutcome.Succeeded(previousRevision, _revision));
        }

        public Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAsync(
            string org, Guid id, long expected, int schema,
            ConnectorConfigurationDocument document, CancellationToken ct = default)
        {
            if (!Owns(org, id)) return Task.FromResult(ConnectorConfigurationWriteOutcome.NotFound());
            if (_revision != expected)
                return Task.FromResult(ConnectorConfigurationWriteOutcome.Conflict(_revision));
            if (_pending is not null)
                return Task.FromResult(ConnectorConfigurationWriteOutcome.MutationInProgress(_revision));

            var previous = _revision;
            _revision++; _schema = schema; _doc = document;
            return Task.FromResult(ConnectorConfigurationWriteOutcome.Succeeded(previous, _revision));
        }

        public Task<ConnectorConfigurationWriteOutcome> TryBeginSecretMutationAsync(
            string org, Guid id, long expected, int schema, Guid operationId, long vaultBaseVersion,
            CancellationToken ct = default)
        {
            if (!Owns(org, id)) return Task.FromResult(ConnectorConfigurationWriteOutcome.NotFound());
            if (_revision != expected)
                return Task.FromResult(ConnectorConfigurationWriteOutcome.Conflict(_revision));
            if (_pending is not null)
                return Task.FromResult(ConnectorConfigurationWriteOutcome.MutationInProgress(_revision));
            if (_revision == 0)
                return Task.FromResult(ConnectorConfigurationWriteOutcome.NotAdopted(_revision));
            if (_schema != schema)
                return Task.FromResult(ConnectorConfigurationWriteOutcome.Conflict(_revision));

            var previous = _revision;
            _revision++; _pending = operationId; _pendingAt = DateTimeOffset.UtcNow; _baseVersion = vaultBaseVersion;
            return Task.FromResult(ConnectorConfigurationWriteOutcome.Succeeded(previous, _revision));
        }

        public Task<ConnectorSecretMutationCompletionOutcome> TryCompleteSecretMutationAsync(
            string org, Guid id, long mutationRevision, Guid operationId, CancellationToken ct = default)
        {
            if (!Owns(org, id)) return Task.FromResult(ConnectorSecretMutationCompletionOutcome.NotFound());
            if (_revision != mutationRevision || _pending != operationId)
                return Task.FromResult(ConnectorSecretMutationCompletionOutcome.NotOwned(_revision));

            _pending = null; _pendingAt = null; _baseVersion = null;
            return Task.FromResult(ConnectorSecretMutationCompletionOutcome.Succeeded(_revision));
        }

        public Task<ConnectorVerificationWriteOutcome> TryMarkConfigurationVerifiedAsync(
            string org, Guid id, long expected, int schema, CancellationToken ct = default)
        {
            if (!Owns(org, id)) return Task.FromResult(ConnectorVerificationWriteOutcome.NotFound());
            if (_revision != expected || _schema != schema)
                return Task.FromResult(ConnectorVerificationWriteOutcome.Stale(_revision));
            if (_pending is not null)
                return Task.FromResult(ConnectorVerificationWriteOutcome.MutationInProgress(_revision));

            _verified = expected;
            return Task.FromResult(ConnectorVerificationWriteOutcome.Succeeded(expected));
        }
    }

    /// <summary>
    /// Records what the orchestration asked Vault to do, without modelling Vault itself. The CAS
    /// semantics it would exercise are proven against a real server in VaultHarnessTests and against
    /// a CAS-modelling double in the recovery suite; here the point is the ORDER of operations.
    /// </summary>
    private sealed class RecordingSecretStore : IConnectorSecretCoordinationStore
    {
        public ConnectorSecretMutationBaseline Baseline { get; set; } =
            new() { State = ConnectorSecretPathState.Active, Version = 7 };

        public long? LastBoundBaseVersion { get; private set; }
        public string? LastCoordinationToken { get; private set; }

        public Task<ConnectorSecretMutationBaseline> ReadMutationBaselineAsync(
            CredentialReference reference, CancellationToken ct = default)
            => Task.FromResult(Baseline);

        public Task ApplyConditionalSecretChangesAsync(
            CredentialReference reference, ConnectorSecretMutationBaseline baseline,
            IReadOnlyList<SecretFieldChange> changes, string coordinationToken,
            CancellationToken ct = default)
        {
            LastBoundBaseVersion = baseline.Version;
            LastCoordinationToken = coordinationToken;
            return ApplySecretChangesAsync(reference, changes, ct);
        }

        public Task FenceAsync(
            CredentialReference reference, ConnectorSecretMutationBaseline baseline,
            string fenceToken, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<string?> ReadCoordinationTokenAsync(
            CredentialReference reference, CancellationToken ct = default)
            => Task.FromResult(LastCoordinationToken);

        private readonly Dictionary<string, string> _store = new(StringComparer.Ordinal);

        public int BatchCallCount { get; private set; }
        public int LastBatchSize { get; private set; }
        public Exception? ThrowOnNextBatch { get; set; }

        public Task ApplySecretChangesAsync(
            CredentialReference reference, IReadOnlyList<SecretFieldChange> changes,
            CancellationToken ct = default)
        {
            BatchCallCount++;
            LastBatchSize = changes.Count;
            if (ThrowOnNextBatch is { } ex) { ThrowOnNextBatch = null; throw ex; }

            foreach (var c in changes)
            {
                if (c.Kind == SecretFieldChangeKind.Set) _store[c.Key] = c.Value!;
                else _store.Remove(c.Key);
            }
            return Task.CompletedTask;
        }

        public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(
            CredentialReference reference, CancellationToken ct = default)
            => Task.FromResult<IReadOnlySet<string>>(_store.Keys.ToHashSet(StringComparer.Ordinal));

        public Task StoreSecretAsync(CredentialReference r, string n, string v, CancellationToken ct = default)
        { _store[n] = v; return Task.CompletedTask; }

        public Task<string?> GetSecretAsync(CredentialReference r, string n, CancellationToken ct = default)
            => Task.FromResult(_store.TryGetValue(n, out var v) ? v : null);

        public Task<bool> HasSecretAsync(CredentialReference r, string n, CancellationToken ct = default)
            => Task.FromResult(_store.ContainsKey(n));
    }
}
