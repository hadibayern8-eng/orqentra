using FluentAssertions;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// T1/T2 — THE SEVEN-STATE OWNERSHIP DERIVATION.
///
/// Every ownership decision in D5 routes through <see cref="ConnectorOwnershipRow.Ownership"/>, so
/// this suite exercises that ONE expression directly rather than re-deriving states from columns.
/// A test that computed its own expected state from the same four values would agree with a broken
/// implementation for the same reason the implementation was broken.
///
/// The rows here are built from the four durable values plus the legacy snapshot's PRESENCE, which
/// is the complete input. Nothing else can influence the answer.
/// </summary>
public sealed class ConnectorOwnershipStateTests
{
    private static readonly Guid ConnectorId = Guid.Parse("0d500000-0000-4000-8000-000000000001");
    private const string OrgA = "0d5a0000-0000-4000-8000-00000000000a";

    private static readonly Dictionary<string, string> LegacySnapshot = new(StringComparer.Ordinal)
    {
        ["url"] = "https://odoo.example.com",
        ["database"] = "orqentra_db",
        ["username"] = "admin",
        ["api_mode"] = "auto",
    };

    private static ConnectorOwnershipRow Row(
        long revision, long? verified = null, Guid? pending = null,
        bool legacySnapshot = false, int? schemaVersion = 1)
        => new()
        {
            ConnectorId = ConnectorId,
            OrganizationId = OrgA,
            SourceSystem = "odoo",
            CredentialRef = $"vault:secret/orqentra/development/organizations/{OrgA}/connectors/{ConnectorId}",
            Configuration = ConnectorConfigurationDocument.Empty,
            ConfigurationSchemaVersion = revision > 0 ? schemaVersion : null,
            ConfigurationRevision = revision,
            VerifiedConfigurationRevision = verified,
            PendingSecretMutationId = pending,
            PendingSecretMutationStartedAt = pending is null ? null : DateTimeOffset.UtcNow,
            LegacySnapshot = legacySnapshot ? LegacySnapshot : null,
            LegacyRuntimeHint = null,
            GenericRuntimeHint = null,
        };

    // ── T1: every state, named ────────────────────────────────────────────────

    [Fact]
    public void State1_RecoveryRequired_WhenAMarkerIsHeld()
        => Row(revision: 5, verified: 5, pending: Guid.NewGuid()).Ownership
            .Should().Be(ConnectorOwnershipState.RecoveryRequired);

    [Fact]
    public void State2_GenericActive_WhenTheCurrentEpochIsVerified()
        => Row(revision: 5, verified: 5).Ownership
            .Should().Be(ConnectorOwnershipState.GenericActive);

    [Fact]
    public void State3_GenericUnverifiedUpdate_WhenVerificationWentStale()
        => Row(revision: 6, verified: 5).Ownership
            .Should().Be(ConnectorOwnershipState.GenericUnverifiedUpdate);

    [Fact]
    public void State4_LegacyAdoptionCandidate_WhenAdoptedButNeverVerified()
        => Row(revision: 1, verified: null, legacySnapshot: true).Ownership
            .Should().Be(ConnectorOwnershipState.LegacyAdoptionCandidate);

    [Fact]
    public void State5_GenericInitialUnverified_WhenNeverLegacyAndNeverVerified()
        => Row(revision: 1, verified: null, legacySnapshot: false).Ownership
            .Should().Be(ConnectorOwnershipState.GenericInitialUnverified);

    [Fact]
    public void State6_LegacyManaged_AtEpochZeroWithASnapshot()
        => Row(revision: 0, legacySnapshot: true).Ownership
            .Should().Be(ConnectorOwnershipState.LegacyManaged);

    [Fact]
    public void State7_UnconfiguredGeneric_AtEpochZeroWithout()
        => Row(revision: 0, legacySnapshot: false).Ownership
            .Should().Be(ConnectorOwnershipState.UnconfiguredGeneric);

    // ── T1: precedence, which is where a wrong answer would actually come from ──

    /// <summary>
    /// The marker outranks EVERY other state, including a fully verified one.
    ///
    /// Mid-mutation the credential behind an epoch is legitimately ambiguous, so a connector that
    /// looks generic-active must still be refused. Reordering these two arms would let a connector
    /// execute with a half-written credential.
    /// </summary>
    [Theory]
    [InlineData(5L, 5L, true)]    // would otherwise be GenericActive
    [InlineData(6L, 5L, true)]    // would otherwise be GenericUnverifiedUpdate
    [InlineData(1L, null, true)]  // would otherwise be LegacyAdoptionCandidate
    [InlineData(0L, null, true)]  // would otherwise be LegacyManaged
    [InlineData(0L, null, false)] // would otherwise be UnconfiguredGeneric
    public void ThePendingMarker_OutranksEveryOtherState(
        long revision, long? verified, bool legacySnapshot)
        => Row(revision, verified, pending: Guid.NewGuid(), legacySnapshot: legacySnapshot).Ownership
            .Should().Be(ConnectorOwnershipState.RecoveryRequired);

    /// <summary>
    /// THE LATCH OUTRANKS THE SNAPSHOT, and this ordering is the reason the design needs no
    /// migration.
    ///
    /// Activation sets verified; deleting the frozen snapshot is separate, optional cleanup. If a
    /// process dies between the two — or the snapshot is retained deliberately, as D5 does for one
    /// release — the row reads (verified = N, snapshot present). Reading that as legacy would send
    /// an ACTIVATED connector back to configuration the operator has already replaced.
    ///
    /// Without this rule the deletion opens a crash window the columns cannot describe, and a
    /// durable ownership flag becomes genuinely necessary.
    /// </summary>
    [Theory]
    [InlineData(5L, 5L, ConnectorOwnershipState.GenericActive)]
    [InlineData(6L, 5L, ConnectorOwnershipState.GenericUnverifiedUpdate)]
    public void TheVerifiedLatch_OutranksTheLegacySnapshot(
        long revision, long verified, ConnectorOwnershipState expected)
        => Row(revision, verified, legacySnapshot: true).Ownership.Should().Be(expected);

    // ── T2: THE MANDATORY DISTINCTION ─────────────────────────────────────────

    /// <summary>
    /// STATE 4 AND STATE 5 ARE IDENTICAL IN THE COLUMNS AND OPPOSITE IN MEANING.
    ///
    /// Both are (verified = NULL, revision &gt; 0). The ONLY thing separating them is whether a
    /// frozen legacy snapshot exists — and that single bit decides whether the connector has a
    /// working fallback to keep running on, or nothing at all.
    ///
    /// Collapse them and one of two failures follows, both silent:
    ///   - treat 5 as 4  -> a never-legacy connector "falls back" to configuration that is not there
    ///   - treat 4 as 5  -> an adopted connector stops executing the moment it is adopted, which is
    ///                      exactly the downtime the candidate window exists to prevent
    ///
    /// This test fails if the two are collapsed in either direction.
    /// </summary>
    [Fact]
    public void State4AndState5_ShareTheirColumnsAndDifferOnlyByTheSnapshot()
    {
        var candidate = Row(revision: 1, verified: null, legacySnapshot: true);
        var initial = Row(revision: 1, verified: null, legacySnapshot: false);

        // Identical in every durable value the other states are decided by.
        candidate.ConfigurationRevision.Should().Be(initial.ConfigurationRevision);
        candidate.VerifiedConfigurationRevision.Should().Be(initial.VerifiedConfigurationRevision);
        candidate.PendingSecretMutationId.Should().Be(initial.PendingSecretMutationId);
        candidate.ConfigurationSchemaVersion.Should().Be(initial.ConfigurationSchemaVersion);

        // And opposite in what they mean.
        candidate.Ownership.Should().Be(ConnectorOwnershipState.LegacyAdoptionCandidate);
        initial.Ownership.Should().Be(ConnectorOwnershipState.GenericInitialUnverified);
        candidate.Ownership.Should().NotBe(initial.Ownership,
            "these two states are the whole reason the snapshot's presence is read at all");
    }

    /// <summary>
    /// The operational consequence of that single bit: one may keep running, the other may not.
    /// </summary>
    [Fact]
    public void OnlyTheCandidate_MayContinueOnFrozenLegacyExecution()
    {
        Row(revision: 1, verified: null, legacySnapshot: true)
            .IsLegacyExecutionPermitted.Should().BeTrue(
                "an adopted connector keeps running on the configuration that was working");

        Row(revision: 1, verified: null, legacySnapshot: false)
            .IsLegacyExecutionPermitted.Should().BeFalse(
                "a never-legacy connector has nothing to fall back TO");
    }

    /// <summary>
    /// Same distinction one epoch earlier: state 6 needs adoption, state 7 is freely writable.
    /// </summary>
    [Fact]
    public void State6AndState7_AlsoDifferOnlyByTheSnapshot()
    {
        Row(revision: 0, legacySnapshot: true).Ownership
            .Should().Be(ConnectorOwnershipState.LegacyManaged);
        Row(revision: 0, legacySnapshot: false).Ownership
            .Should().Be(ConnectorOwnershipState.UnconfiguredGeneric);
    }

    // ── The legacy-fallback predicate, clause by clause ───────────────────────

    /// <summary>
    /// Every clause of <see cref="ConnectorOwnershipRow.IsLegacyExecutionPermitted"/> is
    /// load-bearing, so each is removed in turn by constructing the row that only that clause
    /// refuses.
    /// </summary>
    [Fact]
    public void LegacyExecution_RequiresEveryClauseOfThePredicate()
    {
        // The marker clause: a connector mid-mutation must not execute on anything.
        Row(revision: 1, verified: null, pending: Guid.NewGuid(), legacySnapshot: true)
            .IsLegacyExecutionPermitted.Should().BeFalse("a pending marker blocks all execution");

        // THE LATCH CLAUSE. Once generic ownership has activated, a later stale revision must never
        // revert to legacy — that is the failure the one-way latch exists to prevent, and it is the
        // reason the predicate reads verified IS NULL rather than comparing revisions.
        Row(revision: 6, verified: 5, legacySnapshot: true)
            .IsLegacyExecutionPermitted.Should().BeFalse(
                "this connector already surrendered legacy ownership; staleness does not give it back");

        // The snapshot clause.
        Row(revision: 1, verified: null, legacySnapshot: false)
            .IsLegacyExecutionPermitted.Should().BeFalse();

        // All three satisfied.
        Row(revision: 0, verified: null, legacySnapshot: true)
            .IsLegacyExecutionPermitted.Should().BeTrue();
    }

    // ── The operational eligibility rule, clause by clause ────────────────────

    /// <summary>
    /// The binding D4 → D5 rule. Each clause is removed in turn by the row that only it refuses.
    /// </summary>
    [Fact]
    public void OperationalEligibility_RequiresEveryClauseOfTheBindingRule()
    {
        const int Schema = 1;

        Row(revision: 5, verified: 5).IsOperationallyEligible(Schema)
            .Should().BeTrue("verified, current, no marker, matching schema");

        Row(revision: 5, verified: 5, pending: Guid.NewGuid()).IsOperationallyEligible(Schema)
            .Should().BeFalse("a marker means the secret behind this epoch is not known to be stable");

        Row(revision: 6, verified: 5).IsOperationallyEligible(Schema)
            .Should().BeFalse("the verified epoch is no longer the current one");

        Row(revision: 5, verified: null).IsOperationallyEligible(Schema)
            .Should().BeFalse("nothing has ever been verified");

        Row(revision: 5, verified: 5, schemaVersion: 2).IsOperationallyEligible(Schema)
            .Should().BeFalse(
                "a verification certifies a document against the contract it was tested under, so a "
                + "provider version bump must block execution rather than reinterpret the document");
    }

    // ── adoption_state projection ─────────────────────────────────────────────

    /// <summary>
    /// One derivation feeds every response, and recovery OVERLAYS ownership rather than erasing it.
    ///
    /// A connector can be generic-active AND blocked by a pending mutation; a client shown only
    /// "recovery_required" would not know whether resolving it returns to a working connector or to
    /// an unverified one.
    /// </summary>
    [Fact]
    public void AdoptionState_ReportsOwnershipEvenWhileRecoveryIsRequired()
    {
        ConnectorAdoptionState.From(Row(0, legacySnapshot: true))
            .Should().Be(ConnectorAdoptionState.LegacyManaged);
        ConnectorAdoptionState.From(Row(0, legacySnapshot: false))
            .Should().Be(ConnectorAdoptionState.Unconfigured);
        ConnectorAdoptionState.From(Row(1, verified: null, legacySnapshot: true))
            .Should().Be(ConnectorAdoptionState.LegacyAdoptionCandidate);
        ConnectorAdoptionState.From(Row(1, verified: null, legacySnapshot: false))
            .Should().Be(ConnectorAdoptionState.GenericInitialUnverified);
        ConnectorAdoptionState.From(Row(5, verified: 5))
            .Should().Be(ConnectorAdoptionState.GenericActive);
        ConnectorAdoptionState.From(Row(6, verified: 5))
            .Should().Be(ConnectorAdoptionState.GenericUnverifiedUpdate);

        // The overlay: the marker is set, and the ownership underneath still shows through.
        ConnectorAdoptionState.From(Row(5, verified: 5, pending: Guid.NewGuid()))
            .Should().Be(ConnectorAdoptionState.GenericActive);
        ConnectorAdoptionState.From(Row(0, pending: Guid.NewGuid(), legacySnapshot: true))
            .Should().Be(ConnectorAdoptionState.LegacyManaged);
    }

    // ── OD-2: FALLBACK PERMITTED IMPLIES A SNAPSHOT EXISTS ────────────────────

    /// <summary>
    /// THE INVARIANT THE TWO ELIGIBILITY ENGINES BOTH DEPEND ON.
    ///
    /// The operational-consumer audit asked whether
    /// <c>IsLegacyExecutionPermitted == true</c> can coexist with <c>LegacySnapshot == null</c>. If
    /// it could, the live resolver and the generic gate would disagree about that row: the live one
    /// enters ResolveLegacy, finds no snapshot and answers "unconfigured", while the generic one
    /// enters the fallback branch, hands the builder no fallback, and answers "credential invalid".
    /// Two different wire values for one row is exactly the kind of drift a live consumer switch
    /// must not be built on top of.
    ///
    /// IT CANNOT. <see cref="ConnectorOwnershipRow.IsLegacyExecutionPermitted"/> has
    /// <see cref="ConnectorOwnershipRow.HasLegacySnapshot"/> as a CONJUNCT, and that property IS
    /// <c>LegacySnapshot is not null</c>. The implication is therefore true by the shape of the
    /// expression, not by a data convention someone has to maintain — and <c>LegacySnapshot</c> is
    /// <c>required init</c>, so it cannot be removed after construction either.
    ///
    /// This sweep covers the entire input space: every combination of the four durable values that
    /// matters, with and without a snapshot. No sampled subset — the whole cross product.
    /// </summary>
    [Fact]
    public void FallbackPermitted_ImpliesALegacySnapshotExists_AcrossEveryColumnCombination()
    {
        long[] revisions = [0, 1, 5, 6];
        long?[] verifieds = [null, 1, 5];
        Guid?[] markers = [null, Guid.NewGuid()];
        bool[] snapshots = [false, true];

        var permittedCount = 0;

        foreach (var revision in revisions)
        foreach (var verified in verifieds)
        foreach (var marker in markers)
        foreach (var snapshot in snapshots)
        {
            var row = Row(revision, verified, marker, snapshot);

            if (!row.IsLegacyExecutionPermitted) continue;

            permittedCount++;
            row.LegacySnapshot.Should().NotBeNull(
                "fallback permitted with no snapshot would mean there is nothing to fall back TO, " +
                "and would make the live resolver and the generic gate answer differently for one " +
                "row (revision={0} verified={1} marker={2})", revision, verified, marker);
            row.HasLegacySnapshot.Should().BeTrue();
        }

        // Anti-vacuity: a sweep in which the property is never true would satisfy every assertion
        // above while proving nothing about the implication.
        permittedCount.Should().BeGreaterThan(0,
            "the sweep must actually reach rows where legacy execution IS permitted");
    }

    /// <summary>
    /// The converse half, so the invariant is pinned from both directions: a row with NO snapshot
    /// never permits fallback, whatever the other three values say.
    /// </summary>
    [Fact]
    public void NoSnapshot_NeverPermitsFallback_AcrossEveryColumnCombination()
    {
        long[] revisions = [0, 1, 5, 6];
        long?[] verifieds = [null, 1, 5];
        Guid?[] markers = [null, Guid.NewGuid()];

        foreach (var revision in revisions)
        foreach (var verified in verifieds)
        foreach (var marker in markers)
        {
            Row(revision, verified, marker, legacySnapshot: false)
                .IsLegacyExecutionPermitted.Should().BeFalse(
                    "revision={0} verified={1} marker={2}", revision, verified, marker);
        }
    }

    /// <summary>
    /// And the two ownership states that DO permit fallback are exactly the two the seven-state
    /// model names — so the implication above is not merely true, it is true for the right rows.
    /// No eighth state, and no state permitted to fall back that the model does not describe.
    /// </summary>
    [Fact]
    public void ExactlyTwoOwnershipStates_PermitFallback()
    {
        long[] revisions = [0, 1, 5, 6];
        long?[] verifieds = [null, 1, 5];
        Guid?[] markers = [null, Guid.NewGuid()];
        bool[] snapshots = [false, true];

        var permitting = new HashSet<ConnectorOwnershipState>();

        foreach (var revision in revisions)
        foreach (var verified in verifieds)
        foreach (var marker in markers)
        foreach (var snapshot in snapshots)
        {
            var row = Row(revision, verified, marker, snapshot);
            if (row.IsLegacyExecutionPermitted) permitting.Add(row.Ownership);
        }

        permitting.Should().BeEquivalentTo(new[]
        {
            ConnectorOwnershipState.LegacyManaged,
            ConnectorOwnershipState.LegacyAdoptionCandidate,
        }, "adopting does not stop a connector working, which is the point of the candidate " +
           "window — but nothing else may ever run on frozen legacy configuration");
    }
}
