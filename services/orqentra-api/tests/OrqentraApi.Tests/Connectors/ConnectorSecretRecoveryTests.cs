using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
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
        var r = await h.RecoverAsync(OrgA, ConnectorA);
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

        var r = await h.RecoverAsync(OrgB, ConnectorB);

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

        var r = await h.RecoverAsync(OrgA, ConnectorA);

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

        var r = await h.RecoverAsync(OrgA, ConnectorA);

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

        var r = await h.RecoverAsync(OrgA, ConnectorA);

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

        var r = await h.RecoverAsync(OrgA, ConnectorA);

        r.Status.Should().Be(ConnectorSecretRecoveryStatus.VaultOutcomeUnknown);
        r.StillPending.Should().BeTrue();
        (await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA))!
            .HasPendingMutation.Should().BeTrue(
                "a lost fence response concludes nothing, so the connector stays blocked");

        // And a later attempt, once Vault answers, does resolve it — proving the first refusal was
        // caution rather than a dead end.
        var second = await h.RecoverAsync(OrgA, ConnectorA);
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

        var r = await h.RecoverAsync(OrgA, ConnectorA);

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
        var r = await h.RecoverAsync(OrgA, ConnectorA);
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

        var r = await h.RecoverAsync(OrgA, ConnectorA);

        r.Status.Should().Be(ConnectorSecretRecoveryStatus.MutationFenced);
        r.StillPending.Should().BeFalse();
        h.Vault.VersionOf(VaultPath).Should().Be(baseVersion + 1);

        // The fence writes only coordination metadata; it must not resurrect connector values.
        h.Vault.Peek(VaultPath)!.Keys.Should().BeEquivalentTo([ReservedSecretKeys.CoordinationKey]);
    }

    // ── Concurrency ───────────────────────────────────────────────────────────

    /// <summary>
    /// Two authorised operators pressing Recover on the SAME observed state.
    ///
    /// Since the row lock, this is no longer a Vault race at all: the second recovery cannot begin
    /// until the first has committed, so it finds the marker already gone and reports that. Vault
    /// sees ONE fence, not two attempts of which one loses — which is both stronger and simpler than
    /// relying on compare-and-set to sort out two simultaneous fences.
    /// </summary>
    [Fact]
    public async Task TwoConcurrentRecoveries_AreSerialisedAndOnlyOneFences()
    {
        var h = Harness.Build();
        await h.OpenStuckMutationAsync();
        var baseVersion = h.Vault.VersionOf(VaultPath);
        var epoch = h.ObservedRevision;

        var both = await Task.WhenAll(
            h.RecoverAsync(OrgA, ConnectorA, epoch),
            h.RecoverAsync(OrgA, ConnectorA, epoch));

        h.Vault.VersionOf(VaultPath).Should().Be(baseVersion + 1,
            "the lock serialises the two operators, so exactly one fence is ever issued");

        both.Should().ContainSingle(x => x.Status == ConnectorSecretRecoveryStatus.MutationFenced,
            "exactly one operator performs the fence");
        both.Should().ContainSingle(x => x.Status == ConnectorSecretRecoveryStatus.NothingPending,
            "the other waits for the lock and then finds nothing left to recover");

        (await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA))!
            .HasPendingMutation.Should().BeFalse();

        // The epoch is settled, never advanced — recovery is not a configuration change.
        h.ObservedRevision.Should().Be(epoch);
    }

    /// <summary>
    /// THE RACE D3C-C EXISTS TO CLOSE, at the service level.
    ///
    /// An operator observed epoch N. Before their request lands, that mutation resolves and a NEW
    /// one opens at N+1 — bound, in the worst case, to the very same Vault version. Acting on it
    /// would kill a legitimate mutation for no reason.
    /// </summary>
    [Fact]
    public async Task StaleEpochRecovery_IsRefusedWithoutTouchingVault()
    {
        var h = Harness.Build();
        await h.OpenStuckMutationAsync();
        var observedEpoch = h.ObservedRevision;

        // The observed mutation resolves, and a second one opens at the next epoch.
        await h.RecoverAsync(OrgA, ConnectorA, observedEpoch);
        await h.OpenStuckMutationAsync();
        var newEpoch = h.ObservedRevision;
        newEpoch.Should().BeGreaterThan(observedEpoch,
            "opening a mutation advances the epoch in the same statement that claims the marker");

        var pendingBefore = await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA);
        var baselineReadsBefore = h.Vault.BaselineCallCount;
        var patchesBefore = h.Vault.PatchCallCount;

        var stale = await h.RecoverAsync(OrgA, ConnectorA, observedEpoch);

        stale.Status.Should().Be(ConnectorSecretRecoveryStatus.PreconditionStale);
        h.Vault.BaselineCallCount.Should().Be(baselineReadsBefore,
            "a stale precondition must be refused before Vault is contacted at all");
        h.Vault.PatchCallCount.Should().Be(patchesBefore);

        var pendingAfter = await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA);
        pendingAfter!.PendingOperationId.Should().Be(pendingBefore!.PendingOperationId,
            "the newer mutation must be untouched");
        pendingAfter.PendingVaultBaseVersion.Should().Be(pendingBefore.PendingVaultBaseVersion);
        h.ObservedRevision.Should().Be(newEpoch);
    }

    // ── Audit ordering ────────────────────────────────────────────────────────

    /// <summary>
    /// The pre-action audit fails, so recovery must abort BEFORE Vault — the whole reason that
    /// write is placed where it is.
    /// </summary>
    [Fact]
    public async Task PreActionAuditFailure_AbortsBeforeVaultAndLeavesTheMarker()
    {
        var h = Harness.Build();
        await h.OpenStuckMutationAsync();
        h.Audit.FailRequestedWith = new AuditLogWriteException(
            "audit unavailable", new InvalidOperationException("fixture"));

        var baselineReadsBefore = h.Vault.BaselineCallCount;
        var patchesBefore = h.Vault.PatchCallCount;

        var act = async () => await h.RecoverAsync(OrgA, ConnectorA);
        await act.Should().ThrowAsync<AuditLogWriteException>();

        h.Vault.BaselineCallCount.Should().Be(baselineReadsBefore,
            "failing closed means Vault is never contacted");
        h.Vault.PatchCallCount.Should().Be(patchesBefore);
        (await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA))!
            .HasPendingMutation.Should().BeTrue("the marker must survive an aborted recovery");
    }

    /// <summary>
    /// The outcome audit fails AFTER a successful recovery. The client must still be told the truth:
    /// reporting failure would send an operator to re-recover an already-resolved connector because
    /// of an audit-database problem.
    /// </summary>
    [Fact]
    public async Task PostActionAuditFailure_DoesNotFabricateAFailedRecovery()
    {
        var h = Harness.Build();
        await h.OpenStuckMutationAsync();
        h.Audit.FailCompleted = true;

        var r = await h.RecoverAsync(OrgA, ConnectorA);

        r.Status.Should().Be(ConnectorSecretRecoveryStatus.MutationFenced);
        r.MarkerCleared.Should().BeTrue();
        (await h.Configuration.GetSecretMutationStateAsync(OrgA, ConnectorA))!
            .HasPendingMutation.Should().BeFalse();
        h.Audit.Actions.Should().NotContain(ConnectorSecretRecoveryAuditWriter.CompletedAction);
    }

    /// <summary>The request audit precedes the outcome audit, and neither carries anything secret.</summary>
    [Fact]
    public async Task RecoveryAudit_RecordsRequestThenOutcomeAndLeaksNothing()
    {
        var h = Harness.Build();
        var op = await h.OpenStuckMutationAsync();
        var baseVersion = h.Vault.VersionOf(VaultPath);

        await h.RecoverAsync(OrgA, ConnectorA);

        h.Audit.Actions.Should().Equal(
            ConnectorSecretRecoveryAuditWriter.RequestedAction,
            ConnectorSecretRecoveryAuditWriter.CompletedAction);

        var serialised = string.Join("\n", h.Audit.Serialised);
        serialised.Should().NotContain(op.ToString(), "the operation id is a fencing identity");
        serialised.Should().NotContain("vault:", "no credential reference may be audited");
        serialised.Should().NotContain(VaultPath);
        serialised.Should().NotContain("original", "no secret value may be audited");
        serialised.Should().Contain("MutationFenced").And.Contain("req-test");
        baseVersion.Should().BeGreaterThan(0);
        serialised.Should().NotContain("|" + baseVersion + "|",
            "the Vault base version is a fencing coordinate, not audit data");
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
        public required FakeRecoveryAudit Audit { get; init; }
        public IConnectorSecretCoordinationStore Coordination => Store;

        /// <summary>The epoch an operator would have observed, i.e. what their ETag would carry.</summary>
        public long ObservedRevision => Configuration.CurrentRevision;

        public Task<ConnectorSecretRecoveryResult> RecoverAsync(
            string org, Guid connector, long? expectedRevision = null)
            => Recovery.RecoverPendingSecretMutationAsync(
                org, connector, expectedRevision ?? ObservedRevision,
                new ConnectorRecoveryActor("00000000-0000-4000-8000-00000000ac70", "req-test"));

        public static Harness Build()
        {
            var vault = new FakeVaultClient();
            var store = new VaultSecretStore(vault);
            var config = new FakeConfigRepo();
            var connectors = new FakeConnectorRepo();
            var providers = new ConnectorConfigurationProviderResolver([new TestProvider()]);
            var app = new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["Vault:EnvironmentSegment"] = "development" }).Build();

            var audit = new FakeRecoveryAudit();

            return new Harness
            {
                Recovery = new ConnectorSecretRecoveryService(
                    new FakeRecoveryStore(config), store, audit, app,
                    NullLogger<ConnectorSecretRecoveryService>.Instance),
                Routing = new ConnectorSecretRoutingService(
                    connectors, config, providers, store, app,
                    NullLogger<ConnectorSecretRoutingService>.Instance),
                Configuration = config,
                Vault = vault,
                Store = store,
                Audit = audit,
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

    /// <summary>
    /// A recovery lease over <see cref="FakeConfigRepo"/>, modelling the two properties the real
    /// PostgreSQL lease provides: classification of the recovery state under the lock, and exclusion
    /// of other writers for as long as the lease is held.
    /// </summary>
    private sealed class FakeRecoveryStore(FakeConfigRepo repo) : IConnectorSecretRecoveryStore
    {
        public async Task<IConnectorSecretRecoveryLease> AcquireAsync(
            string organizationId, Guid connectorId, long expectedRevision, CancellationToken ct = default)
        {
            if (organizationId != OrgA || connectorId != ConnectorA)
                return new FakeLease(null, ConnectorRecoveryLeaseStatus.NotFound, repo);

            await repo.RowLock.WaitAsync(ct);

            var status = repo.CurrentRevision != expectedRevision
                ? ConnectorRecoveryLeaseStatus.PreconditionStale
                : repo.CurrentPending is null
                    ? ConnectorRecoveryLeaseStatus.NothingPending
                    : repo.CurrentBaseVersion is null
                        ? ConnectorRecoveryLeaseStatus.RecoveryUnavailable
                        : ConnectorRecoveryLeaseStatus.Fenceable;

            // Terminal read-only classifications release immediately, as the real store does.
            if (status is not ConnectorRecoveryLeaseStatus.Fenceable)
            {
                repo.RowLock.Release();
                return new FakeLease(null, status, repo)
                {
                    ConfigurationRevisionValue = repo.CurrentRevision,
                    PendingOperationIdValue = repo.CurrentPending,
                };
            }

            return new FakeLease(repo.RowLock, status, repo)
            {
                ConfigurationRevisionValue = repo.CurrentRevision,
                PendingOperationIdValue = repo.CurrentPending,
                PendingVaultBaseVersionValue = repo.CurrentBaseVersion,
                PendingSinceValue = repo.CurrentPendingAt,
                IsVerifiedValue = repo.CurrentVerified,
            };
        }

        public Task<IReadOnlyList<ConnectorRecoveryStatusSnapshot>> ListPendingAsync(
            string organizationId, int limit, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ConnectorRecoveryStatusSnapshot>>(
                organizationId == OrgA && repo.CurrentPending is not null ? [Snapshot()] : []);

        public Task<ConnectorRecoveryStatusSnapshot?> GetStatusAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
            => Task.FromResult(organizationId == OrgA && connectorId == ConnectorA
                ? Snapshot() : null);

        private ConnectorRecoveryStatusSnapshot Snapshot() => new()
        {
            ConnectorId = ConnectorA,
            SourceSystem = "odoo",
            ConfigurationRevision = repo.CurrentRevision,
            IsConfigurationVerified = repo.CurrentVerified,
            PendingSince = repo.CurrentPendingAt,
            HasPendingMutation = repo.CurrentPending is not null,
            IsLegacyUnfenceable = repo.CurrentPending is not null && repo.CurrentBaseVersion is null,
        };

        private sealed class FakeLease(
            SemaphoreSlim? held, ConnectorRecoveryLeaseStatus status, FakeConfigRepo repo)
            : IConnectorSecretRecoveryLease
        {
            private SemaphoreSlim? _held = held;

            public ConnectorRecoveryLeaseStatus Status => status;
            public Guid ConnectorId => ConnectorA;
            public string SourceSystem => "odoo";
            public long ConfigurationRevisionValue { get; init; }
            public long ConfigurationRevision => ConfigurationRevisionValue;
            public bool IsVerifiedValue { get; init; }
            public bool IsConfigurationVerified => IsVerifiedValue;
            public DateTimeOffset? PendingSinceValue { get; init; }
            public DateTimeOffset? PendingSince => PendingSinceValue;
            public Guid? PendingOperationIdValue { get; init; }
            public Guid? PendingOperationId => PendingOperationIdValue;
            public long? PendingVaultBaseVersionValue { get; init; }
            public long? PendingVaultBaseVersion => PendingVaultBaseVersionValue;
            public string? CredentialRef =>
                "vault:secret/orqentra/development/organizations/" + OrgA + "/connectors/" + ConnectorA;

            public Task<ConnectorSecretMutationCompletionOutcome> TryCompletePendingMutationAsync(
                CancellationToken ct = default)
            {
                if (PendingOperationIdValue is null)
                    return Task.FromResult(ConnectorSecretMutationCompletionOutcome.NotFound());

                // The real lease runs this on its own transaction, inside the lock it already holds.
                // The fake bypasses the repo semaphore for the same reason: re-entering it here would
                // deadlock against the lock this lease is holding.
                return repo.CompleteUnderLeaseAsync(
                    ConfigurationRevisionValue, PendingOperationIdValue.Value);
            }

            public Task CommitAsync(CancellationToken ct = default) => Task.CompletedTask;

            public ValueTask DisposeAsync()
            {
                if (_held is not null) { _held.Release(); _held = null; }
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>Records what was audited, and can be made to fail either write.</summary>
    private sealed class FakeRecoveryAudit : IConnectorSecretRecoveryAudit
    {
        public List<string> Actions { get; } = [];
        public List<string> Serialised { get; } = [];
        public Exception? FailRequestedWith { get; set; }
        public bool FailCompleted { get; set; }

        public Task WriteRequestedAsync(
            string organizationId, Guid connectorId, string? actorUserId, string sourceSystem,
            long configurationRevision, DateTimeOffset? pendingSince, string requestId,
            CancellationToken ct)
        {
            if (FailRequestedWith is not null) throw FailRequestedWith;
            Actions.Add(ConnectorSecretRecoveryAuditWriter.RequestedAction);
            Serialised.Add(string.Join("|",
                ConnectorSecretRecoveryAuditWriter.RequestedAction, organizationId, connectorId,
                actorUserId, sourceSystem, configurationRevision, pendingSince, requestId));
            return Task.CompletedTask;
        }

        public Task WriteCompletedBestEffortAsync(
            string organizationId, Guid connectorId, string? actorUserId,
            long configurationRevision, string outcome, bool markerCleared, string requestId,
            CancellationToken ct)
        {
            // Mirrors the real writer: a failure here is swallowed, never surfaced to the caller.
            if (FailCompleted) return Task.CompletedTask;
            Actions.Add(ConnectorSecretRecoveryAuditWriter.CompletedAction);
            Serialised.Add(string.Join("|",
                ConnectorSecretRecoveryAuditWriter.CompletedAction, organizationId, connectorId,
                actorUserId, configurationRevision, outcome, markerCleared, requestId));
            return Task.CompletedTask;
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


        private long _revision = 1;
        private int? _schema = 1;
        private long? _verified = 1;
        private Guid? _pending;
        private DateTimeOffset? _pendingAt;
        private long? _baseVersion;
        private ConnectorConfigurationDocument _doc = ConnectorConfigurationDocument.Empty;
        private readonly SemaphoreSlim _lock = new(1, 1);

        /// <summary>
        /// Stands in for the connector row lock. The real guarantee is PostgreSQL's
        /// SELECT ... FOR UPDATE, proven in ConnectorSecretRecoveryRowLockRlsTests against the actual
        /// database; modelling it here lets the orchestration races be driven deterministically
        /// without a database, exactly as FakeVaultClient models Vault's CAS rule.
        /// </summary>
        public SemaphoreSlim RowLock => _lock;

        public long CurrentRevision => _revision;
        public Guid? CurrentPending => _pending;
        public long? CurrentBaseVersion => _baseVersion;
        public DateTimeOffset? CurrentPendingAt => _pendingAt;
        public bool CurrentVerified => _verified is not null && _verified == _revision;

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

        /// <summary>
        /// The completion a lease performs while it already owns the lock. Same predicates as
        /// TryCompleteSecretMutationAsync; it simply does not re-acquire the semaphore.
        /// </summary>
        public Task<ConnectorSecretMutationCompletionOutcome> CompleteUnderLeaseAsync(
            long mutationRevision, Guid operationId)
        {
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
}
