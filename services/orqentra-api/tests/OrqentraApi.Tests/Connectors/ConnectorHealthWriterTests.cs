using FluentAssertions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Models;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// THE HEALTH RULES, AS BEHAVIOUR.
///
/// These run against <see cref="InMemoryConnectorRepository"/>, which implements the writer with the
/// same semantics the SQL implements — including the shared
/// <see cref="ConnectorHealthThresholds"/> rule and the disabled no-op.
///
/// WHAT THIS SUITE CANNOT PROVE, AND DOES NOT CLAIM TO. An in-memory dictionary cannot demonstrate
/// that the counter increment is atomic, that a row lock serialises two concurrent failures, that the
/// statement touches only five columns, or that the restricted runtime role is allowed to perform it.
/// Those are properties of PostgreSQL and are proven in
/// <c>Tenancy/ConnectorHealthWriterRlsTests</c> against a real database as the actual runtime role.
/// This suite proves the DECISION TABLE: which fact moves which field, and when.
/// </summary>
public sealed class ConnectorHealthWriterTests
{
    private const string OrgA = "0aa00000-0000-4000-8000-00000000000a";
    private const string OrgB = "0bb00000-0000-4000-8000-00000000000b";
    private static readonly Guid ConnectorA = new("0cc00000-0000-4000-8000-00000000000c");

    private const string SourceError = "Cannot connect to Odoo at https://odoo.example.com.";
    private const string ConfigError = "Odoo connector credential is missing from the secret store.";

    // ── H-1: the documented threshold model ───────────────────────────────────

    /// <summary>
    /// FAILURES 1 AND 2 LEAVE A CONNECTOR HEALTHY.
    ///
    /// This is the operator-visible consequence of H-1 and the reason it needed a decision rather than
    /// a defect fix: before this, ONE refused connection turned a connector red. A single failure is
    /// most often a restarted Odoo instance, a redeployed container or a brief network partition, and
    /// paging on it teaches operators to ignore the badge. The streak is recorded from the first
    /// failure, so nothing is lost — only the STATUS waits for evidence.
    /// </summary>
    [Theory]
    [InlineData(1, "healthy")]
    [InlineData(2, "healthy")]
    [InlineData(3, "degraded")]
    [InlineData(4, "degraded")]
    [InlineData(9, "degraded")]
    [InlineData(10, "failed")]
    [InlineData(11, "failed")]
    public async Task TheStatus_FollowsTheDocumentedThresholds(int failures, string expectedStatus)
    {
        var (repo, writer) = await SeedAsync();

        for (var i = 0; i < failures; i++)
            (await writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError))
                .Should().BeTrue();

        var health = await HealthOfAsync(repo);
        health.ConsecutiveFailures.Should().Be(failures, "every failure is counted from the first");
        health.HealthStatus.Should().Be(expectedStatus);
    }

    [Fact]
    public async Task TheDegradedBoundary_IsExactlyThreeAndTheFailedBoundaryExactlyTen()
    {
        // Pinned against the shared constants rather than literals, so a future threshold change has
        // to move the definition and cannot leave a stale test agreeing with a stale document.
        ConnectorHealthThresholds.DegradedAt.Should().Be(3);
        ConnectorHealthThresholds.FailedAt.Should().Be(10);

        ConnectorHealthThresholds.StatusAfterFailure("healthy", ConnectorHealthThresholds.DegradedAt - 1)
            .Should().Be("healthy");
        ConnectorHealthThresholds.StatusAfterFailure("healthy", ConnectorHealthThresholds.DegradedAt)
            .Should().Be("degraded");
        ConnectorHealthThresholds.StatusAfterFailure("degraded", ConnectorHealthThresholds.FailedAt - 1)
            .Should().Be("degraded");
        ConnectorHealthThresholds.StatusAfterFailure("degraded", ConnectorHealthThresholds.FailedAt)
            .Should().Be("failed");
    }

    /// <summary>
    /// A REACHABILITY SUCCESS RESETS THE WHOLE FAILURE STORY — and nothing else.
    /// </summary>
    [Fact]
    public async Task ASuccessfulReachability_ResetsTheStreakAndClearsTheError()
    {
        var (repo, writer) = await SeedAsync();

        for (var i = 0; i < 4; i++)
            await writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError);

        (await HealthOfAsync(repo)).HealthStatus.Should().Be("degraded");

        (await writer.RecordSourceReachableAsync(OrgA, ConnectorA)).Should().BeTrue();

        var health = await HealthOfAsync(repo);
        health.HealthStatus.Should().Be("healthy");
        health.ConsecutiveFailures.Should().Be(0);
        health.LastError.Should().BeNull(
            "last_error is the CURRENT unresolved problem, not a log — history lives in " +
            "odoo_sync_runs and the audit trail");
    }

    /// <summary>
    /// REACHING A SOURCE IS NOT COMPLETING A SYNC. A test connection must never make the dashboard
    /// claim data moved, so the timestamp is left exactly where the last real cycle put it.
    /// </summary>
    [Fact]
    public async Task ASuccessfulReachability_DoesNotAdvanceLastSuccessfulSync()
    {
        var (repo, writer) = await SeedAsync();

        var before = DateTimeOffset.UtcNow.AddDays(-3);
        (await ConnectorOfAsync(repo)).Health.LastSuccessfulSyncAt = before;

        await writer.RecordSourceReachableAsync(OrgA, ConnectorA);

        (await HealthOfAsync(repo)).LastSuccessfulSyncAt.Should().Be(before,
            "only a completed sync cycle owns this column");
    }

    // ── Configuration fault: failed now, streak untouched ─────────────────────

    /// <summary>
    /// A DETERMINISTIC CONFIGURATION FAULT IS FAILED IMMEDIATELY, AND DOES NOT FEED THE STREAK.
    ///
    /// Both halves matter. Immediately, because three retries cannot learn anything new about an
    /// absent secret and hiding a definitively unusable connector behind a healthy badge for two more
    /// attempts would be worse than the old behaviour. Not the streak, because
    /// <c>consecutive_failures</c> means "the source keeps refusing us" and nothing was dialled — a
    /// missing credential is not a flaky network, and counting it would make the threshold describe
    /// something it does not measure.
    /// </summary>
    [Fact]
    public async Task AConfigurationFault_FailsImmediatelyWithoutTouchingTheStreak()
    {
        var (repo, writer) = await SeedAsync();

        (await writer.RecordConfigurationFaultAsync(OrgA, ConnectorA, ConfigError)).Should().BeTrue();

        var health = await HealthOfAsync(repo);
        health.HealthStatus.Should().Be("failed",
            "this preserves the operator-visible truth the previous implementation already showed");
        health.ConsecutiveFailures.Should().Be(0,
            "the connectivity streak measures source reachability, and no source was contacted");
        health.LastError!.Message.Should().Be(ConfigError);
    }

    [Fact]
    public async Task AConfigurationFault_LeavesLastSuccessfulSyncAlone()
    {
        var (repo, writer) = await SeedAsync();

        var before = DateTimeOffset.UtcNow.AddHours(-6);
        (await ConnectorOfAsync(repo)).Health.LastSuccessfulSyncAt = before;

        await writer.RecordConfigurationFaultAsync(OrgA, ConnectorA, ConfigError);

        (await HealthOfAsync(repo)).LastSuccessfulSyncAt.Should().Be(before,
            "a failure must not rewrite when data last moved");
    }

    /// <summary>
    /// FAILED IS NOT DOWNGRADED BY THE NEXT UNREACHABLE OBSERVATION.
    ///
    /// Without this, a connector failed for a missing credential would be shown as merely "degraded"
    /// the moment someone retried it — a milder status on strictly more evidence of breakage. The
    /// streak still advances underneath; only the status is held.
    /// </summary>
    [Fact]
    public async Task AFailedConnector_IsNotDowngradedToDegradedByAFurtherFailure()
    {
        var (repo, writer) = await SeedAsync();

        await writer.RecordConfigurationFaultAsync(OrgA, ConnectorA, ConfigError);
        await writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError);

        var health = await HealthOfAsync(repo);
        health.HealthStatus.Should().Be("failed");
        health.ConsecutiveFailures.Should().Be(1, "the reachability streak still starts counting");
    }

    /// <summary>
    /// AND THE WAY OUT IS A SUCCESS, NOT A TIMEOUT. Only a source that actually answered clears a
    /// configuration fault — which is correct, because answering proves the credential now works.
    /// </summary>
    [Fact]
    public async Task AConfigurationFault_IsClearedByASubsequentSuccessfulReachability()
    {
        var (repo, writer) = await SeedAsync();

        await writer.RecordConfigurationFaultAsync(OrgA, ConnectorA, ConfigError);
        await writer.RecordSourceReachableAsync(OrgA, ConnectorA);

        var health = await HealthOfAsync(repo);
        health.HealthStatus.Should().Be("healthy");
        health.ConsecutiveFailures.Should().Be(0);
        health.LastError.Should().BeNull();
    }

    // ── Clean sync owns last_successful_sync_at ───────────────────────────────

    [Fact]
    public async Task ACleanSync_AdvancesLastSuccessfulSyncAndNothingElse()
    {
        var (repo, writer) = await SeedAsync();

        // A pre-existing failure state, so "nothing else" is observable rather than trivially true.
        await writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError);
        await writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError);
        await writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError);

        (await writer.RecordSuccessfulSyncAsync(OrgA, ConnectorA)).Should().BeTrue();

        var health = await HealthOfAsync(repo);
        health.LastSuccessfulSyncAt.Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromSeconds(10));
        health.HealthStatus.Should().Be("degraded",
            "recording a completed cycle asserts nothing about status — the reachability observation " +
            "in the same run does that, and two writes claiming one fact could disagree");
        health.ConsecutiveFailures.Should().Be(3,
            "nor does it independently reset the streak");
    }

    // ── Disabled is sticky, and owned by the control plane ────────────────────

    /// <summary>
    /// A DISABLED CONNECTOR ABSORBS EVERY HEALTH OBSERVATION WITHOUT MOVING.
    ///
    /// <c>disabled</c> is a LIFECYCLE decision the control plane made, not an observation about a
    /// source. An in-flight or scheduled run finishing just after an operator disables a connector
    /// must not resurrect it to healthy — the operator's action would appear to have been undone by
    /// the platform. Every method is no-op, and every runtime health field is left exactly as it was.
    ///
    /// This says nothing about whether execution SHOULD have started for a disabled connector. That is
    /// the separate, still-open finding that operational eligibility does not consult
    /// <c>ConnectorRecord.Enabled</c>, deliberately untouched by this slice.
    /// </summary>
    [Fact]
    public async Task ADisabledConnector_AbsorbsEveryObservationAndKeepsItsStatus()
    {
        var (repo, writer) = await SeedAsync();

        var connector = await ConnectorOfAsync(repo);
        connector.Health.HealthStatus = ConnectorHealthStatuses.Disabled;
        connector.Health.ConsecutiveFailures = 7;
        connector.Health.LastError = new ConnectorLastError("pre-existing", DateTimeOffset.UtcNow);
        var pinnedSync = DateTimeOffset.UtcNow.AddDays(-2);
        connector.Health.LastSuccessfulSyncAt = pinnedSync;

        (await writer.RecordSourceReachableAsync(OrgA, ConnectorA)).Should().BeFalse();
        (await writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, SourceError)).Should().BeFalse();
        (await writer.RecordConfigurationFaultAsync(OrgA, ConnectorA, ConfigError)).Should().BeFalse();
        (await writer.RecordSuccessfulSyncAsync(OrgA, ConnectorA)).Should().BeFalse();

        var health = await HealthOfAsync(repo);
        health.HealthStatus.Should().Be(ConnectorHealthStatuses.Disabled);
        health.ConsecutiveFailures.Should().Be(7, "no runtime health field may move");
        health.LastError!.Message.Should().Be("pre-existing");
        health.LastSuccessfulSyncAt.Should().Be(pinnedSync);
    }

    // ── Not applied: tenant and existence ─────────────────────────────────────

    /// <summary>
    /// A CROSS-TENANT OR MISSING CONNECTOR IS NOT-APPLIED, NOT AN ERROR.
    ///
    /// The health layer deliberately cannot tell those apart, and does not need to: tenant existence
    /// and access were already decided by the execution context that produced these identifiers, and a
    /// second read to distinguish them would change nothing about what the caller does next. False is
    /// a reporting outcome.
    /// </summary>
    [Fact]
    public async Task AnotherTenantsConnectorOrAMissingOne_IsNotApplied()
    {
        var (repo, writer) = await SeedAsync();

        (await writer.RecordSourceUnreachableAsync(OrgB, ConnectorA, SourceError)).Should().BeFalse(
            "OrgB must not be able to record health against OrgA's connector");
        (await writer.RecordSourceReachableAsync(OrgA, Guid.NewGuid())).Should().BeFalse(
            "a connector that does not exist");

        var health = await HealthOfAsync(repo);
        health.HealthStatus.Should().Be("healthy", "the real row was untouched");
        health.ConsecutiveFailures.Should().Be(0);
    }

    /// <summary>
    /// AN ERROR MESSAGE IS REQUIRED WHERE ONE IS PERSISTED. A blank last_error would show an operator
    /// a failed connector with no reason, which is worse than no status at all.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AFailureObservation_RefusesAnEmptyErrorMessage(string blank)
    {
        var (_, writer) = await SeedAsync();

        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => writer.RecordSourceUnreachableAsync(OrgA, ConnectorA, blank));
        await Assert.ThrowsAnyAsync<ArgumentException>(
            () => writer.RecordConfigurationFaultAsync(OrgA, ConnectorA, blank));
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private static async Task<(InMemoryConnectorRepository Repo, IConnectorHealthWriter Writer)> SeedAsync()
    {
        var repo = new InMemoryConnectorRepository();
        await repo.CreateAsync(new ConnectorRecord
        {
            ConnectorId = ConnectorA,
            OrganizationId = OrgA,
            ConnectorType = "erp",
            SourceSystem = "odoo",
            CredentialRef =
                $"vault:secret/orqentra/development/organizations/{OrgA}/connectors/{ConnectorA}",
            AuthMethod = "api_key",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            Version = "17.0",
            Enabled = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        });

        // ONE object under both contracts, exactly as production resolves both to one
        // PostgresConnectorRepository — so a health write lands on the same row everything else reads.
        return (repo, repo);
    }

    private static async Task<ConnectorRecord> ConnectorOfAsync(InMemoryConnectorRepository repo)
        => (await repo.FindAsync(ConnectorA, OrgA))!;

    private static async Task<ConnectorHealth> HealthOfAsync(InMemoryConnectorRepository repo)
        => (await ConnectorOfAsync(repo)).Health;
}
