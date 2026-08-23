using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase D3C — recovering a secret mutation that got stuck.
///
/// THE QUESTION UNDER TEST is not "did the mutation finish?" but "can it still take effect?".
/// Releasing the marker while a delayed request could still arrive would undo D3B entirely: the
/// connector would look settled while its credential changed underneath.
///
/// The answer is a FENCE, never a clock. Every request is compare-and-set bound to a Vault version,
/// and recovery issues its own CAS operation against the same version. Vault admits exactly one, so
/// afterwards the original is permanently dead whichever won. No test here waits for anything.
///
/// The real Vault semantics these rely on are measured in VaultHarnessTests; the double used here
/// enforces the same CAS rule so the orchestration races can be driven deterministically.
/// </summary>
public sealed class ConnectorSecretRecoveryTests
{
    private const string OrgA = "f1f1f1f1-0000-4000-8000-0000000000a1";
    private const string OrgB = "f2f2f2f2-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA = new("f1c1f1c1-0000-4000-8000-0000000000a1");
    private static readonly Guid ConnectorB = new("f2c2f2c2-0000-4000-8000-0000000000b2");

    private const string VaultPath =
        "orqentra/development/organizations/f1f1f1f1-0000-4000-8000-0000000000a1/connectors/f1c1f1c1-0000-4000-8000-0000000000a1";

    // ── Nothing to do ─────────────────────────────────────────────────────────

    [Fact]
    public async Task NoPendingMutation_IsNothingToRecover()
    {
        var h = Harness.Build();
        var r = await h.Recovery.RecoverPendingSecretMutationAsync(OrgA, ConnectorA);
        r.Status.Should().Be(ConnectorSecretRecoveryStatus.NothingPending);
    }

    [Fact]
    public async Task CrossTenantRecovery_IsNotFoundAndTouchesNothing()
    {
        var h = Harness.Build();
        await h.OpenStuckMutationAsync();

        // Captured BEFORE the call, or the comparison below compares a number to itself.
        var patchesBefore = h.Vault.PatchCallCount;
        var baselineReadsBefore = h.Vault.BaselineCallCount;

        var r = await h.Recovery.RecoverPendingSecretMutationAsync(OrgB, ConnectorB);

        r.Status.Should().Be(ConnectorSecretRecoveryStatus.NotFound);
        h.Vault.PatchCallCount.Should().Be(patchesBefore,
            "a cross-tenant recovery must not write to Vault at all");
        h.Vault.BaselineCallCount.Should().Be(baselineReadsBefore,
            "it must short-circuit on the tenant lookup, before any credential is resolved");
        (await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA))!
            .HasPendingMutation.Should().BeTrue("another tenant must not be able to unblock this");
    }

    // ── The fence ─────────────────────────────────────────────────────────────

    /// <summary>
    /// Vault is still at the base version, so the mutation might yet arrive. Recovery fences with
    /// its own CAS operation, which advances the version — and the marker may then be released.
    /// </summary>
    [Fact]
    public async Task StillAtBaseVersion_RecoveryFencesAndReleasesTheMarker()
    {
        var h = Harness.Build();
        var op = await h.OpenStuckMutationAsync();
        var baseVersion = h.Vault.VersionOf(VaultPath);

        var r = await h.Recovery.RecoverPendingSecretMutationAsync(OrgA, ConnectorA);

        r.Status.Should().Be(ConnectorSecretRecoveryStatus.MutationFenced);
        r.StillPending.Should().BeFalse();
        r.MarkerCleared.Should().BeTrue();

        h.Vault.VersionOf(VaultPath).Should().Be(baseVersion + 1,
            "the fence must ADVANCE the version — that is what makes the stale request impossible");

        // THE PROOF: the original mutation, still bound to the old version, can never apply now.
        var late = async () => await h.Coordination.ApplyConditionalSecretChangesAsync(
            h.Reference,
            new ConnectorSecretMutationBaseline
            { State = ConnectorSecretPathState.Active, Version = baseVersion },
            [SecretFieldChange.Set("api_key", "late-arrival")],
            ReservedSecretKeys.MutationToken(op));

        (await late.Should().ThrowAsync<SecretMutationException>())
            .Which.IsVersionConflict.Should().BeTrue();

        h.Vault.Peek(VaultPath)!["api_key"].Should().Be("original",
            "the fenced-out mutation must not have written its value over the original");

        (await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA))!
            .HasPendingMutation.Should().BeFalse();
    }

    /// <summary>
    /// THE RACE, in the direction where the original mutation wins. It applies, which advances the
    /// version, which is itself the fence — so recovery's own CAS loses and it re-reads instead.
    /// </summary>
    [Fact]
    public async Task MutationWinsTheRace_RecoveryObservesItLandedAndStillReleases()
    {
        var h = Harness.Build();
        var op = await h.OpenStuckMutationAsync();
        var baseVersion = h.Vault.VersionOf(VaultPath);

        // The delayed original arrives just before recovery's fence would.
        h.Vault.BeforeApply = async () =>
        {
            await h.Coordination.ApplyConditionalSecretChangesAsync(
                h.Reference,
                new ConnectorSecretMutationBaseline
                { State = ConnectorSecretPathState.Active, Version = baseVersion },
                [SecretFieldChange.Set("api_key", "the-real-new-value")],
                ReservedSecretKeys.MutationToken(op));
        };

        var r = await h.Recovery.RecoverPendingSecretMutationAsync(OrgA, ConnectorA);

        r.Status.Should().Be(ConnectorSecretRecoveryStatus.MutationObservedLanded,
            "the coordination token names the mutation, so it is known to have applied");
        r.StillPending.Should().BeFalse();

        h.Vault.Peek(VaultPath)!["api_key"].Should().Be("the-real-new-value");
        h.Vault.VersionOf(VaultPath).Should().Be(baseVersion + 1,
            "exactly ONE cas operation won — the fence lost and applied nothing");
    }

    [Fact]
    public async Task VaultAlreadyAdvancedBySomethingElse_IsStillFenced()
    {
        var h = Harness.Build();
        await h.OpenStuckMutationAsync();
        var baseVersion = h.Vault.VersionOf(VaultPath);

        // Someone with Vault access wrote directly. Attribution is unavailable, but the version
        // moved, so the stale mutation is dead regardless.
        await h.Coordination.ApplyConditionalSecretChangesAsync(
            h.Reference,
            new ConnectorSecretMutationBaseline
            { State = ConnectorSecretPathState.Active, Version = baseVersion },
            [SecretFieldChange.Set("api_key", "changed-outside")],
            "something-else-entirely");

        var r = await h.Recovery.RecoverPendingSecretMutationAsync(OrgA, ConnectorA);

        r.Status.Should().Be(ConnectorSecretRecoveryStatus.VaultAdvanceObserved,
            "version advancement proves FENCING, not attribution — we must not claim who did it");
        r.StillPending.Should().BeFalse();
    }

    // ── Fail closed ───────────────────────────────────────────────────────────

    [Fact]
    public async Task FenceOutcomeUnknown_LeavesTheMarkerSet()
    {
        var h = Harness.Build();
        await h.OpenStuckMutationAsync();

        h.Vault.ThrowOnNextPatch = new SecretMutationException(
            SecretMutationFailureKind.OutcomeUnknown, "Vault outcome unknown (TaskCanceledException).");

        var r = await h.Recovery.RecoverPendingSecretMutationAsync(OrgA, ConnectorA);

        r.Status.Should().Be(ConnectorSecretRecoveryStatus.VaultOutcomeUnknown);
        r.StillPending.Should().BeTrue();
        (await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA))!
            .HasPendingMutation.Should().BeTrue(
                "a lost fence response concludes nothing, so the connector stays blocked");

        // And a later attempt, once Vault answers, does resolve it — proving the first refusal was
        // caution rather than a dead end.
        var second = await h.Recovery.RecoverPendingSecretMutationAsync(OrgA, ConnectorA);
        second.Status.Should().Be(ConnectorSecretRecoveryStatus.MutationFenced);
        second.StillPending.Should().BeFalse();
    }

    /// <summary>
    /// LINEAGE LOSS. PostgreSQL says the mutation was bound to a real version; Vault reports no
    /// metadata at all. Fencing with cas=0 would start a NEW lineage and prove nothing about the
    /// old one, so recovery must refuse.
    /// </summary>
    [Fact]
    public async Task VaultLineageDeletedOutOfBand_IsUninterpretableAndLeavesTheMarker()
    {
        var h = Harness.Build();
        await h.OpenStuckMutationAsync();

        h.Vault.DeleteMetadata(VaultPath);

        var r = await h.Recovery.RecoverPendingSecretMutationAsync(OrgA, ConnectorA);

        r.Status.Should().Be(ConnectorSecretRecoveryStatus.VaultStateUninterpretable);
        r.StillPending.Should().BeTrue();
        h.Vault.VersionOf(VaultPath).Should().Be(0,
            "recovery must NOT have created a new lineage with cas=0");
    }

    [Fact]
    public async Task RecoveryNeverVerifiesAndNeverAdvancesTheEpoch()
    {
        var h = Harness.Build();
        await h.OpenStuckMutationAsync();

        var before = await h.Configuration.GetConfigurationStateAsync(OrgA, ConnectorA);
        var r = await h.Recovery.RecoverPendingSecretMutationAsync(OrgA, ConnectorA);
        r.MarkerCleared.Should().BeTrue();

        var after = await h.Configuration.GetConfigurationStateAsync(OrgA, ConnectorA);
        after!.Revision.Should().Be(before!.Revision,
            "recovery settles the epoch the mutation created; it does not create another");
        after.VerifiedRevision.Should().Be(before.VerifiedRevision);
        after.IsCurrentRevisionVerified.Should().BeFalse(
            "only a fresh test-connection against the settled secret may certify the epoch");
    }

    // ── Deleted / destroyed latest version ────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeletedOrDestroyedLatestVersion_CanStillBeFenced(bool destroyed)
    {
        var h = Harness.Build();
        await h.OpenStuckMutationAsync();
        var baseVersion = h.Vault.VersionOf(VaultPath);

        if (destroyed) h.Vault.Destroy(VaultPath); else h.Vault.SoftDelete(VaultPath);

        var r = await h.Recovery.RecoverPendingSecretMutationAsync(OrgA, ConnectorA);

        r.Status.Should().Be(ConnectorSecretRecoveryStatus.MutationFenced);
        r.StillPending.Should().BeFalse();
        h.Vault.VersionOf(VaultPath).Should().Be(baseVersion + 1);

        // The fence writes only coordination metadata; it must not resurrect connector values.
        h.Vault.Peek(VaultPath)!.Keys.Should().BeEquivalentTo([ReservedSecretKeys.CoordinationKey]);
    }

    // ── Concurrency ───────────────────────────────────────────────────────────

    [Fact]
    public async Task TwoConcurrentRecoveries_ExactlyOneFencesAndNeitherCorruptsState()
    {
        var h = Harness.Build();
        await h.OpenStuckMutationAsync();
        var baseVersion = h.Vault.VersionOf(VaultPath);

        var both = await Task.WhenAll(
            h.Recovery.RecoverPendingSecretMutationAsync(OrgA, ConnectorA),
            h.Recovery.RecoverPendingSecretMutationAsync(OrgA, ConnectorA));

        h.Vault.VersionOf(VaultPath).Should().Be(baseVersion + 1,
            "Vault admits exactly one cas operation, so only one fence can have applied");

        both.Should().OnlyContain(x =>
            x.Status == ConnectorSecretRecoveryStatus.MutationFenced ||
            x.Status == ConnectorSecretRecoveryStatus.VaultAdvanceObserved ||
            x.Status == ConnectorSecretRecoveryStatus.NothingPending);

        (await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA))!
            .HasPendingMutation.Should().BeFalse();
    }

    // ── Reserved namespace ────────────────────────────────────────────────────

    [Fact]
    public async Task CoordinationMetadata_IsInvisibleToConfiguredKeys()
    {
        var h = Harness.Build();

        // A SUCCESSFUL mutation, so the coordination token is genuinely written alongside the secret.
        await h.Store.StoreSecretAsync(h.Reference, "api_key", "original");
        var applied = await h.Routing.ApplySecretChangesAsync(OrgA, ConnectorA,
            [ConnectorSecretFieldInput.Set("api_key", "rotated")]);
        applied.Status.Should().Be(ConnectorSecretRoutingStatus.Success);

        h.Vault.Peek(VaultPath).Should().ContainKey(ReservedSecretKeys.CoordinationKey,
            "the token must genuinely be in the document, or the filter test proves nothing");
        h.Vault.Peek(VaultPath).Should().ContainKey("api_key",
            "and the real secret must be there too, or the filter has nothing to distinguish");

        var keys = await h.Store.GetConfiguredSecretKeysAsync(h.Reference);

        keys.Should().NotContain(ReservedSecretKeys.CoordinationKey);
        keys.Should().OnlyContain(k => !k.StartsWith(ReservedSecretKeys.Prefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReservedKeys_AreRejectedByTheOrdinarySecretApi()
    {
        var h = Harness.Build();

        var read = async () => await h.Store.GetSecretAsync(h.Reference, ReservedSecretKeys.CoordinationKey);
        var has = async () => await h.Store.HasSecretAsync(h.Reference, ReservedSecretKeys.CoordinationKey);
        var write = async () => await h.Store.StoreSecretAsync(h.Reference, ReservedSecretKeys.CoordinationKey, "x");
        var batch = async () => await h.Store.ApplySecretChangesAsync(
            h.Reference, [SecretFieldChange.Set(ReservedSecretKeys.CoordinationKey, "x")]);

        await read.Should().ThrowAsync<ArgumentException>();
        await has.Should().ThrowAsync<ArgumentException>();
        await write.Should().ThrowAsync<ArgumentException>();
        await batch.Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public void AProviderCannotDeclareAFieldInTheReservedNamespace()
    {
        var act = () => ConnectorConfigurationDefinition.Create("odoo", 1,
        [
            new ConnectorConfigurationField
            {
                Key = ReservedSecretKeys.CoordinationKey,
                Label = "Sneaky", Description = "Would shadow Orqentra's coordination state.",
                Type = ConnectorConfigurationFieldType.String, Secret = true,
            },
        ]);

        act.Should().Throw<ConnectorConfigurationDefinitionException>()
            .WithMessage("*reserved*");
    }

    // ── Harness ───────────────────────────────────────────────────────────────

    private sealed class Harness
    {
        public required ConnectorSecretRecoveryService Recovery { get; init; }
        public required ConnectorSecretRoutingService Routing { get; init; }
        public required FakeConfigRepo Configuration { get; init; }
        public required FakeVaultClient Vault { get; init; }
        public required VaultSecretStore Store { get; init; }
        public required CredentialReference Reference { get; init; }
        public IConnectorSecretCoordinationStore Coordination => Store;

        public static Harness Build()
        {
            var vault = new FakeVaultClient();
            var store = new VaultSecretStore(vault);
            var config = new FakeConfigRepo();
            var connectors = new FakeConnectorRepo();
            var providers = new ConnectorConfigurationProviderResolver([new TestProvider()]);
            var app = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Vault:EnvironmentSegment"] = "development" }).Build();

            return new Harness
            {
                Recovery = new ConnectorSecretRecoveryService(
                    connectors, config, store, app,
                    NullLogger<ConnectorSecretRecoveryService>.Instance),
                Routing = new ConnectorSecretRoutingService(
                    connectors, config, providers, store, app,
                    NullLogger<ConnectorSecretRoutingService>.Instance),
                Configuration = config,
                Vault = vault,
                Store = store,
                Reference = CredentialReference.Create("development", Guid.Parse(OrgA), ConnectorA),
            };
        }

        /// <summary>
        /// Drives a real mutation to the point where Vault's outcome is unknown, leaving a genuine
        /// stuck marker — rather than hand-crafting the state, which could be a state the production
        /// path never actually produces.
        /// </summary>
        public async Task<Guid> OpenStuckMutationAsync()
        {
            // Seed the path so the baseline is Active with a real version.
            await Store.StoreSecretAsync(Reference, "api_key", "original");

            Vault.ThrowOnNextPatch = new SecretMutationException(
                SecretMutationFailureKind.OutcomeUnknown, "Vault outcome unknown.");

            var result = await Routing.ApplySecretChangesAsync(OrgA, ConnectorA,
                [ConnectorSecretFieldInput.Set("api_key", "replacement")]);

            result.Status.Should().Be(ConnectorSecretRoutingStatus.VaultOutcomeUnknown);
            var state = await Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA);
            state!.HasPendingMutation.Should().BeTrue();
            state.PendingVaultBaseVersion.Should().NotBeNull(
                "the baseline must have been persisted, or recovery has nothing to fence against");
            return state.PendingOperationId!.Value;
        }
    }

    private sealed class TestProvider : IConnectorConfigurationProvider
    {
        public string SourceSystem => "odoo";
        public ConnectorConfigurationDefinition Definition { get; } =
            ConnectorConfigurationDefinition.Create("odoo", 1,
            [
                new ConnectorConfigurationField
                {
                    Key = "api_key", Label = "API Key", Description = "Secret.",
                    Type = ConnectorConfigurationFieldType.String, Secret = true, Required = false,
                },
            ]);
        public IReadOnlyList<ConnectorConfigurationError> ValidateSemantics(
            ConnectorConfigurationDocument d, IReadOnlyList<ConnectorSecretFieldInput> s,
            ConnectorConfigurationValidationMode m) => [];
    }

    private sealed class FakeConnectorRepo : IConnectorRepository
    {
        public Task<ConnectorRecord?> FindAsync(Guid id, string org, CancellationToken ct = default)
            => Task.FromResult(id == ConnectorA && org == OrgA
                ? new ConnectorRecord
                {
                    ConnectorId = ConnectorA, OrganizationId = OrgA, SourceSystem = "odoo",
                    ConnectorType = "erp", TransportMode = "polling", Enabled = true,
                    CredentialRef =
                        $"vault:secret/orqentra/development/organizations/{OrgA}/connectors/{ConnectorA}",
                }
                : null);

        public Task<ConnectorRecord> CreateAsync(ConnectorRecord r, CancellationToken ct = default) => Task.FromResult(r);
        public Task<ConnectorRecord> UpdateAsync(ConnectorRecord r, CancellationToken ct = default) => Task.FromResult(r);
        public Task<IReadOnlyList<ConnectorRecord>> ListByOrgAsync(string o, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ConnectorRecord>>([]);
        public Task<IReadOnlyList<ConnectorRecord>> ListAllEnabledBySourceSystemAsync(string s, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    /// <summary>Models the CAS predicates faithfully; the real SQL is proven against PostgreSQL.</summary>
    public sealed class FakeConfigRepo : IConnectorConfigurationRepository
    {
        private long _revision = 1;
        private int? _schema = 1;
        private long? _verified = 1;
        private Guid? _pending;
        private DateTimeOffset? _pendingAt;
        private long? _baseVersion;
        private ConnectorConfigurationDocument _doc = ConnectorConfigurationDocument.Empty;
        private readonly SemaphoreSlim _lock = new(1, 1);

        private static bool Owns(string org, Guid id) => org == OrgA && id == ConnectorA;

        public Task<ConnectorConfigurationState?> GetConfigurationStateAsync(
            string org, Guid id, CancellationToken ct = default)
            => Task.FromResult(Owns(org, id)
                ? new ConnectorConfigurationState
                {
                    Configuration = _doc, SchemaVersion = _schema,
                    Revision = _revision, VerifiedRevision = _verified,
                } : null);

        public Task<ConnectorSecretMutationState?> GetSecretMutationStateAsync(
            string org, Guid id, CancellationToken ct = default)
            => Task.FromResult(Owns(org, id)
                ? new ConnectorSecretMutationState
                {
                    Revision = _revision, PendingOperationId = _pending,
                    PendingStartedAt = _pendingAt, PendingVaultBaseVersion = _baseVersion,
                } : null);

        public Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAsync(
            string org, Guid id, long expected, int schema,
            ConnectorConfigurationDocument document, CancellationToken ct = default)
        {
            if (!Owns(org, id)) return Task.FromResult(ConnectorConfigurationWriteOutcome.NotFound());
            if (_revision != expected) return Task.FromResult(ConnectorConfigurationWriteOutcome.Conflict(_revision));
            if (_pending is not null) return Task.FromResult(ConnectorConfigurationWriteOutcome.MutationInProgress(_revision));
            var prev = _revision; _revision++; _schema = schema; _doc = document;
            return Task.FromResult(ConnectorConfigurationWriteOutcome.Succeeded(prev, _revision));
        }

        public async Task<ConnectorConfigurationWriteOutcome> TryBeginSecretMutationAsync(
            string org, Guid id, long expected, int schema, Guid operationId, long vaultBaseVersion,
            CancellationToken ct = default)
        {
            if (!Owns(org, id)) return ConnectorConfigurationWriteOutcome.NotFound();
            await _lock.WaitAsync(ct);
            try
            {
                if (_revision != expected) return ConnectorConfigurationWriteOutcome.Conflict(_revision);
                if (_pending is not null) return ConnectorConfigurationWriteOutcome.MutationInProgress(_revision);
                if (_revision == 0) return ConnectorConfigurationWriteOutcome.NotAdopted(_revision);
                if (_schema != schema) return ConnectorConfigurationWriteOutcome.Conflict(_revision);

                var prev = _revision;
                _revision++; _pending = operationId; _pendingAt = DateTimeOffset.UtcNow;
                _baseVersion = vaultBaseVersion;
                return ConnectorConfigurationWriteOutcome.Succeeded(prev, _revision);
            }
            finally { _lock.Release(); }
        }

        public async Task<ConnectorSecretMutationCompletionOutcome> TryCompleteSecretMutationAsync(
            string org, Guid id, long mutationRevision, Guid operationId, CancellationToken ct = default)
        {
            if (!Owns(org, id)) return ConnectorSecretMutationCompletionOutcome.NotFound();
            await _lock.WaitAsync(ct);
            try
            {
                if (_revision != mutationRevision || _pending != operationId)
                    return ConnectorSecretMutationCompletionOutcome.NotOwned(_revision);
                _pending = null; _pendingAt = null; _baseVersion = null;
                return ConnectorSecretMutationCompletionOutcome.Succeeded(_revision);
            }
            finally { _lock.Release(); }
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
}
