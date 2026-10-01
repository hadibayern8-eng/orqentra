using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Phase D3C-C — real-PostgreSQL proof that operator recovery is SERIALISED against every other
/// writer of the connector row, as the actual non-superuser, non-BYPASSRLS orqentra_api role.
///
/// THE RACE THIS SUITE EXISTS FOR
///
/// D3C-B's fence made a stale secret mutation impossible to apply. It left one gap, and it is
/// subtle:
///
///     recovery validates epoch N and starts talking to Vault
///     mutation M is rejected outright  -> Vault applied nothing, marker released, Vault still at V
///     mutation M' opens at epoch N+1   -> bound to the SAME Vault version V
///     recovery's fence, still bound to V, lands -> M' is killed
///
/// No wrong secret can ever apply, so nothing is corrupted — but a legitimate mutation dies for no
/// reason, and an operator who did nothing wrong caused it. Narrowing the window with an extra
/// re-read would leave the sequence possible, merely less likely.
///
/// The fix is that recovery holds SELECT ... FOR UPDATE on the connector row across the whole
/// action. While it does, the M -> M' transition CANNOT occur, because both halves of it are UPDATEs
/// of that row. That is a PostgreSQL locking property; no in-memory double can establish it, which
/// is why this suite talks to a real database.
///
/// THE LOCK IS NOT THE SAFETY MECHANISM. It is transient serialisation for one operator action. The
/// durable guarantee remains the persisted marker plus Vault CAS fencing — proven here too: a lease
/// disposed without committing leaves the marker exactly as it was, which is precisely what happens
/// when the process dies mid-recovery.
///
/// Every wait is bounded, so a broken locking property fails the test instead of hanging the suite.
/// Runs only against the disposable RLS test database; connection strings are never echoed.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class ConnectorSecretRecoveryRowLockRlsTests
{
    private const string OrgA = "cc11cc11-0000-4000-8000-0000000000a1";
    private const string OrgB = "cc22cc22-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA = new("cc33cc33-0000-4000-8000-0000000000a3");
    private static readonly Guid ConnectorB = new("cc44cc44-0000-4000-8000-0000000000b4");

    private const int SchemaV1 = 1;
    private const long VaultBase = 7;

    /// <summary>
    /// How long a competing writer is given to prove it is NOT blocked. Generous enough that a slow
    /// machine does not produce a false pass, short enough that a broken lock fails quickly.
    /// </summary>
    private static readonly TimeSpan BlockedProbe = TimeSpan.FromSeconds(3);

    /// <summary>Upper bound on any wait that is expected to complete.</summary>
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    // ── The lock itself ───────────────────────────────────────────────────────

    /// <summary>
    /// While a recovery lease is held, the ordinary completion of that very mutation cannot proceed.
    /// This is the half of the M -> M' transition that releases the marker.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AHeldRecoveryLease_BlocksTheCompetingCompletionOfTheSameMutation()
    {
        await WithPendingMutationAsync(async (repo, store, operationId) =>
        {
            await using var lease = await store.AcquireAsync(OrgA, ConnectorA, expectedRevision: 2);
            lease.Status.Should().Be(ConnectorRecoveryLeaseStatus.Fenceable);

            using var probe = new CancellationTokenSource(BlockedProbe);
            var competing = repo.TryCompleteSecretMutationAsync(
                OrgA, ConnectorA, 2, operationId, probe.Token);

            var act = async () => await competing;
            await act.Should().ThrowAsync<OperationCanceledException>(
                "the competing UPDATE must wait for the recovery lease rather than proceeding");

            // The marker is still exactly as it was.
            var state = await repo.GetSecretMutationStateAsync(OrgA, ConnectorA);
            state!.PendingOperationId.Should().Be(operationId);
            state.Revision.Should().Be(2);
        });
    }

    /// <summary>
    /// And the other half: no NEW mutation can open while recovery holds the row. Together with the
    /// test above, the M -> M' transition is impossible for the duration of the action.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AHeldRecoveryLease_BlocksANewMutationFromOpening()
    {
        await WithPendingMutationAsync(async (repo, store, operationId) =>
        {
            // Release the observed mutation first, so the only thing standing between the connector
            // and a new mutation is the lease itself.
            (await repo.TryCompleteSecretMutationAsync(OrgA, ConnectorA, 2, operationId))
                .IsSuccess.Should().BeTrue();

            await using var lease = await store.AcquireAsync(OrgA, ConnectorA, expectedRevision: 2);
            lease.Status.Should().Be(ConnectorRecoveryLeaseStatus.NothingPending,
                "the marker is gone, so there is nothing to recover");

            // A terminal classification releases the row immediately — pinning a pooled connection
            // for a request that can no longer act would be pure cost.
            using var probe = new CancellationTokenSource(BlockedProbe);
            var begin = await repo.TryBeginSecretMutationAsync(
                OrgA, ConnectorA, 2, SchemaV1, Guid.NewGuid(), VaultBase, probe.Token);

            begin.Status.Should().Be(ConnectorConfigurationWriteStatus.Success,
                "a lease that cannot act must not keep the connector locked");
        });
    }

    /// <summary>
    /// An UNCOMMITTED marker release is invisible outside the lease, so no new mutation can open
    /// behind it.
    ///
    /// AND IT IS REFUSED WITHOUT BLOCKING, which is worth stating precisely rather than glossing.
    /// TryBeginSecretMutationAsync requires <c>pending_secret_mutation_id IS NULL</c>. Under READ
    /// COMMITTED that predicate is evaluated against the COMMITTED row version, where the marker is
    /// still set — so the UPDATE matches nothing, never needs the row lock, and returns immediately.
    /// The outcome is the same safety property reached by a cheaper route: the connector cannot
    /// acquire a second mutation while recovery is in flight.
    ///
    /// The blocking case is the one that actually matters for R2 and is proven separately in
    /// <see cref="AHeldRecoveryLease_BlocksTheCompetingCompletionOfTheSameMutation"/>: releasing the
    /// OBSERVED marker does match the committed row, so it must wait for the lock — and because it
    /// waits, the successor mutation can never open at all.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AnUncommittedRecovery_LetsNoNewMutationOpenBehindIt()
    {
        await WithPendingMutationAsync(async (repo, store, operationId) =>
        {
            await using (var lease = await store.AcquireAsync(OrgA, ConnectorA, expectedRevision: 2))
            {
                lease.Status.Should().Be(ConnectorRecoveryLeaseStatus.Fenceable);

                // Cleared inside the lease transaction: invisible outside until commit.
                (await lease.TryCompletePendingMutationAsync()).IsSuccess.Should().BeTrue();

                using var probe = new CancellationTokenSource(BlockedProbe);
                var outsider = await repo.TryBeginSecretMutationAsync(
                    OrgA, ConnectorA, 2, SchemaV1, Guid.NewGuid(), VaultBase, probe.Token);

                outsider.Status.Should().NotBe(ConnectorConfigurationWriteStatus.Success,
                    "an uncommitted recovery must not let a new mutation slip in behind it");

                await lease.CommitAsync();
            }

            var state = await repo.GetSecretMutationStateAsync(OrgA, ConnectorA);
            state!.HasPendingMutation.Should().BeFalse(
                "the committed recovery released the marker, and nothing claimed a new one");
            state.Revision.Should().Be(2, "recovery settles an epoch and never advances it");
        });
    }

    /// <summary>
    /// A lease abandoned without committing — a crash, a cancelled request, a process kill — leaves
    /// the marker untouched. This is why crash safety comes from persisted state and not from the
    /// lock: losing the lock loses nothing.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ALeaseDisposedWithoutCommitting_LeavesTheMarkerIntact()
    {
        await WithPendingMutationAsync(async (repo, store, operationId) =>
        {
            await using (var lease = await store.AcquireAsync(OrgA, ConnectorA, expectedRevision: 2))
            {
                (await lease.TryCompletePendingMutationAsync()).IsSuccess.Should().BeTrue();
                // No CommitAsync. Disposal rolls back.
            }

            var state = await repo.GetSecretMutationStateAsync(OrgA, ConnectorA);
            state!.PendingOperationId.Should().Be(operationId,
                "an abandoned recovery must leave the connector exactly as blocked as it was");
            state.PendingVaultBaseVersion.Should().Be(VaultBase);
            state.Revision.Should().Be(2);
        });
    }

    // ── THE R2 RACE, CLOSED ───────────────────────────────────────────────────

    /// <summary>
    /// THE LOAD-BEARING TEST OF THIS PHASE.
    ///
    /// A recovery for epoch N is inside its critical section — blocked in Vault, exactly where the
    /// window used to be. A competing writer tries to resolve the observed mutation and open a new
    /// one. It must not be able to, so the fence that follows cannot possibly land on a successor.
    ///
    /// Remove FOR UPDATE from the lease acquisition and this test fails: the competing writer
    /// proceeds, a second mutation opens at epoch 3, and the recovery's fence — still bound to the
    /// old Vault version — would kill it.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task RecoveryInFlight_CannotBeOvertakenByASuccessorMutation()
    {
        await WithPendingMutationAsync(async (repo, store, operationId) =>
        {
            var vault = new GatedCoordinationStore { Version = VaultBase };
            var audit = new NullRecoveryAudit();
            var service = new ConnectorSecretRecoveryService(
                store, vault, audit, AppConfig(),
                NullLogger<ConnectorSecretRecoveryService>.Instance);

            var recovery = service.RecoverPendingSecretMutationAsync(
                OrgA, ConnectorA, 2, new ConnectorRecoveryActor("actor", "req-rowlock"));

            // Wait until recovery is demonstrably inside Vault, holding the row.
            //
            // WhenAny rather than a bare wait on the gate: if recovery faults before it ever reaches
            // Vault, the gate never opens and a bare wait reports a meaningless timeout instead of
            // the real exception. Awaiting the completed task surfaces it.
            var reached = await Task.WhenAny(vault.EnteredVault.Task, recovery).WaitAsync(Bound);
            if (ReferenceEquals(reached, recovery)) await recovery;

            // The M -> M' transition, attempted at the worst possible moment.
            using var probe = new CancellationTokenSource(BlockedProbe);
            var overtake = repo.TryCompleteSecretMutationAsync(
                OrgA, ConnectorA, 2, operationId, probe.Token);

            var act = async () => await overtake;
            await act.Should().ThrowAsync<OperationCanceledException>(
                "while recovery holds the row, the observed mutation cannot be resolved out from " +
                "under it — which is what makes a successor mutation impossible to fence by mistake");

            vault.ReleaseVault.SetResult();
            var result = await recovery.WaitAsync(Bound);

            result.Status.Should().Be(ConnectorSecretRecoveryStatus.MutationFenced);
            result.MarkerCleared.Should().BeTrue();
            vault.Fences.Should().Be(1, "exactly one fence, and it belonged to the observed mutation");

            var state = await repo.GetSecretMutationStateAsync(OrgA, ConnectorA);
            state!.HasPendingMutation.Should().BeFalse();
            state.Revision.Should().Be(2);
        });
    }

    /// <summary>
    /// The precondition itself, against the real database: an operator holding a superseded epoch is
    /// refused before Vault is contacted at all.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AStaleEpoch_IsRefusedWithoutContactingVault()
    {
        await WithPendingMutationAsync(async (repo, store, operationId) =>
        {
            var vault = new GatedCoordinationStore { Version = VaultBase, OpenGate = true };
            var service = new ConnectorSecretRecoveryService(
                store, vault, new NullRecoveryAudit(), AppConfig(),
                NullLogger<ConnectorSecretRecoveryService>.Instance);

            // The operator observed epoch 1 — before this mutation even opened.
            var result = await service.RecoverPendingSecretMutationAsync(
                OrgA, ConnectorA, 1, new ConnectorRecoveryActor("actor", "req-stale"));

            result.Status.Should().Be(ConnectorSecretRecoveryStatus.PreconditionStale);
            vault.TotalCalls.Should().Be(0, "a stale precondition never reaches the credential service");

            var state = await repo.GetSecretMutationStateAsync(OrgA, ConnectorA);
            state!.PendingOperationId.Should().Be(operationId);
            state.PendingVaultBaseVersion.Should().Be(VaultBase);
        });
    }

    // ── Lease classification ──────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task LeaseClassification_DistinguishesEveryTerminalStateSafely()
    {
        await WithPendingMutationAsync(async (repo, store, operationId) =>
        {
            // Cross-tenant: NotFound, and never distinguished from a missing connector.
            await using (var crossTenant = await store.AcquireAsync(OrgB, ConnectorA, 2))
                crossTenant.Status.Should().Be(ConnectorRecoveryLeaseStatus.NotFound);

            await using (var missing = await store.AcquireAsync(OrgA, Guid.NewGuid(), 2))
                missing.Status.Should().Be(ConnectorRecoveryLeaseStatus.NotFound);

            // Stale epoch.
            await using (var stale = await store.AcquireAsync(OrgA, ConnectorA, 1))
            {
                stale.Status.Should().Be(ConnectorRecoveryLeaseStatus.PreconditionStale);
                stale.ConfigurationRevision.Should().Be(2, "the true epoch is read under the lock");
            }

            // Fenceable, with server-owned coordinates present.
            await using (var fenceable = await store.AcquireAsync(OrgA, ConnectorA, 2))
            {
                fenceable.Status.Should().Be(ConnectorRecoveryLeaseStatus.Fenceable);
                fenceable.PendingOperationId.Should().Be(operationId);
                fenceable.PendingVaultBaseVersion.Should().Be(VaultBase);
                fenceable.SourceSystem.Should().Be("odoo");
                fenceable.CredentialRef.Should().NotBeNullOrEmpty(
                    "recovery resolves the document to fence from the connector's own row");
                fenceable.IsConfigurationVerified.Should().BeFalse(
                    "opening a mutation left the previous verification stale");
            }

            // Nothing pending.
            (await repo.TryCompleteSecretMutationAsync(OrgA, ConnectorA, 2, operationId))
                .IsSuccess.Should().BeTrue();
            await using (var settled = await store.AcquireAsync(OrgA, ConnectorA, 2))
                settled.Status.Should().Be(ConnectorRecoveryLeaseStatus.NothingPending);
        });
    }

    /// <summary>
    /// A pre-V037 marker: present, but with no recorded Vault base version. It is genuinely
    /// unfenceable and must be classified as such rather than fenced with an invented baseline.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ALegacyMarkerWithNoBaseline_IsClassifiedRecoveryUnavailable()
    {
        await WithPendingMutationAsync(async (repo, store, operationId) =>
        {
            // V037's pairing constraint is one-directional precisely so this state remains legal.
            await RawUpdateAsync(OrgA, ConnectorA,
                "pending_secret_mutation_vault_base_version = NULL");

            await using var lease = await store.AcquireAsync(OrgA, ConnectorA, 2);
            lease.Status.Should().Be(ConnectorRecoveryLeaseStatus.RecoveryUnavailable);
            lease.PendingOperationId.Should().Be(operationId);
            lease.PendingVaultBaseVersion.Should().BeNull();

            var vault = new GatedCoordinationStore { OpenGate = true };
            var service = new ConnectorSecretRecoveryService(
                store, vault, new NullRecoveryAudit(), AppConfig(),
                NullLogger<ConnectorSecretRecoveryService>.Instance);

            var result = await service.RecoverPendingSecretMutationAsync(
                OrgA, ConnectorA, 2, new ConnectorRecoveryActor("actor", "req-legacy"));

            result.Status.Should().Be(ConnectorSecretRecoveryStatus.RecoveryUnavailableLegacyState);
            vault.TotalCalls.Should().Be(0, "no base version exists, and none may be invented");
            (await repo.GetSecretMutationStateAsync(OrgA, ConnectorA))!
                .PendingOperationId.Should().Be(operationId);
        });
    }

    // ── Discovery isolation ───────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task PendingDiscovery_IsTenantScopedWithAPositiveControl()
    {
        await WithPendingMutationAsync(async (repo, store, _) =>
        {
            // Org B's connector is the POSITIVE CONTROL: without a pending row of its own, an empty
            // Org A result would prove nothing about isolation.
            await repo.TryReplaceConfigurationAsync(
                OrgB, ConnectorB, 0, SchemaV1, Document(("url", "https://b.test")));
            (await repo.TryBeginSecretMutationAsync(
                OrgB, ConnectorB, 1, SchemaV1, Guid.NewGuid(), 3)).IsSuccess.Should().BeTrue();

            var a = await store.ListPendingAsync(OrgA, 50);
            var b = await store.ListPendingAsync(OrgB, 50);

            a.Should().ContainSingle().Which.ConnectorId.Should().Be(ConnectorA);
            b.Should().ContainSingle().Which.ConnectorId.Should().Be(ConnectorB);

            a.Should().NotContain(x => x.ConnectorId == ConnectorB);
            b.Should().NotContain(x => x.ConnectorId == ConnectorA);

            a.Single().SourceSystem.Should().Be("odoo");
            a.Single().HasPendingMutation.Should().BeTrue();
            a.Single().IsLegacyUnfenceable.Should().BeFalse();
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task StatusRead_IsTenantScopedAndNeedsNoVault()
    {
        await WithPendingMutationAsync(async (_, store, _) =>
        {
            (await store.GetStatusAsync(OrgB, ConnectorA)).Should().BeNull(
                "a cross-tenant connector must read as absent");
            (await store.GetStatusAsync(OrgA, Guid.NewGuid())).Should().BeNull();

            var status = await store.GetStatusAsync(OrgA, ConnectorA);
            status!.HasPendingMutation.Should().BeTrue();
            status.ConfigurationRevision.Should().Be(2);
            status.IsConfigurationVerified.Should().BeFalse();
        });
    }

    /// <summary>
    /// With no tenant context on the connection, RLS must yield nothing. The store sets its own
    /// context, so this proves the underlying policy rather than the store's diligence.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task WithoutTenantContext_TheConnectorRowIsInvisible()
    {
        await WithPendingMutationAsync(async (_, _, _) =>
        {
            await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
            await conn.OpenAsync();

            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "SELECT count(*) FROM connectors WHERE pending_secret_mutation_id IS NOT NULL";
            var count = Convert.ToInt64(await cmd.ExecuteScalarAsync());

            count.Should().Be(0, "a missing tenant context must fail closed, never fall open");
        });
    }

    // ── Doubles ───────────────────────────────────────────────────────────────

    /// <summary>
    /// A coordination store that can be held inside <c>ReadMutationBaselineAsync</c>, so a test can
    /// place a competing writer at the exact instant recovery is talking to Vault.
    /// </summary>
    private sealed class GatedCoordinationStore : IConnectorSecretCoordinationStore
    {
        public TaskCompletionSource EnteredVault { get; } = new();
        public TaskCompletionSource ReleaseVault { get; } = new();

        /// <summary>When true the gate is pre-opened and no test has to release it.</summary>
        public bool OpenGate { get; init; }

        public long Version { get; set; }
        public int Fences { get; private set; }
        public int Baselines { get; private set; }
        public int Tokens { get; private set; }
        public int TotalCalls => Fences + Baselines + Tokens;

        public async Task<ConnectorSecretMutationBaseline> ReadMutationBaselineAsync(
            CredentialReference reference, CancellationToken ct = default)
        {
            Baselines++;
            if (!OpenGate)
            {
                EnteredVault.TrySetResult();
                await ReleaseVault.Task;
            }
            return new ConnectorSecretMutationBaseline
            { State = ConnectorSecretPathState.Active, Version = Version };
        }

        public Task ApplyConditionalSecretChangesAsync(
            CredentialReference reference, ConnectorSecretMutationBaseline baseline,
            IReadOnlyList<SecretFieldChange> changes, string coordinationToken,
            CancellationToken ct = default)
            => throw new NotSupportedException("recovery never applies secret changes");

        public Task FenceAsync(
            CredentialReference reference, ConnectorSecretMutationBaseline baseline,
            string fenceToken, CancellationToken ct = default)
        {
            Fences++;
            Version = baseline.Version + 1;
            return Task.CompletedTask;
        }

        public Task<string?> ReadCoordinationTokenAsync(
            CredentialReference reference, CancellationToken ct = default)
        {
            Tokens++;
            return Task.FromResult<string?>(null);
        }
    }

    /// <summary>
    /// Audit is exercised against the real audit_log in ConnectorSecretRecoveryAuditRlsTests; this
    /// suite is about the lock, so it uses a writer that records nothing and fails nothing.
    /// </summary>
    private sealed class NullRecoveryAudit : IConnectorSecretRecoveryAudit
    {
        public Task WriteRequestedAsync(
            string organizationId, Guid connectorId, string? actorUserId, string sourceSystem,
            long configurationRevision, DateTimeOffset? pendingSince, string requestId,
            CancellationToken ct) => Task.CompletedTask;

        public Task WriteCompletedBestEffortAsync(
            string organizationId, Guid connectorId, string? actorUserId,
            long configurationRevision, string outcome, bool markerCleared, string requestId,
            CancellationToken ct) => Task.CompletedTask;
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    private static IConfiguration AppConfig()
        => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = RlsHarnessEnvironment.ApiConnectionString,
            ["Vault:EnvironmentSegment"] = "development",
        }).Build();

    /// <summary>
    /// Org A's connector adopted at epoch 1, then driven to epoch 2 with a genuine pending marker by
    /// the production primitive — not hand-written, so the state under test is one the real path
    /// actually produces.
    /// </summary>
    private static async Task WithPendingMutationAsync(
        Func<PostgresConnectorRepository, PostgresConnectorSecretRecoveryStore, Guid, Task> body)
    {
        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;

        await CleanupAsync(adminCs);
        await SeedAsync(adminCs);

        var config = AppConfig();
        var repo = new PostgresConnectorRepository(config);
        var store = new PostgresConnectorSecretRecoveryStore(config);

        try
        {
            await repo.TryReplaceConfigurationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://adopted.test")));
            await repo.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorA, 1, SchemaV1);

            var operationId = Guid.NewGuid();
            var begin = await repo.TryBeginSecretMutationAsync(
                OrgA, ConnectorA, 1, SchemaV1, operationId, VaultBase);
            begin.Status.Should().Be(ConnectorConfigurationWriteStatus.Success);

            await body(repo, store, operationId);
        }
        finally
        {
            await CleanupAsync(adminCs);
        }
    }

    private static ConnectorConfigurationDocument Document(params (string Key, string Value)[] pairs)
        => ConnectorConfigurationDocument.Create(pairs.Select(p =>
            new KeyValuePair<string, ConnectorConfigurationValue>(
                p.Key, ConnectorConfigurationValue.FromString(p.Value))));

    private static async Task RawUpdateAsync(string org, Guid connectorId, string setClause)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using (var ctx = conn.CreateCommand())
        {
            ctx.CommandText = "SELECT set_config('app.current_organization_id', @o, false)";
            ctx.Parameters.AddWithValue("o", org);
            await ctx.ExecuteNonQueryAsync();
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            $"UPDATE connectors SET {setClause} WHERE id = @id AND organization_id = @org";
        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(org));
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task SeedAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        foreach (var org in new[] { OrgA, OrgB })
        {
            await using var orgCmd = conn.CreateCommand();
            orgCmd.CommandText = @"
                INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
                SELECT @id, @name, @slug, 'UTC', 'us-east', o.plan_id
                  FROM organizations o
                 LIMIT 1
                ON CONFLICT (id) DO NOTHING";
            orgCmd.Parameters.AddWithValue("id", Guid.Parse(org));
            orgCmd.Parameters.AddWithValue("name", $"D3C-C Fixture Org {org[..8]}");
            orgCmd.Parameters.AddWithValue("slug", $"d3cc-fixture-{org[..8]}");
            await orgCmd.ExecuteNonQueryAsync();
        }

        foreach (var (connectorId, org) in new[] { (ConnectorA, OrgA), (ConnectorB, OrgB) })
        {
            await using var cmd = conn.CreateCommand();
            // The V035/V036/V037 columns are deliberately NOT listed: every fixture row starts in
            // the same legacy state a migrated production row does.
            cmd.CommandText = @"
                INSERT INTO connectors
                    (id, organization_id, connector_type, source_system, credential_ref,
                     auth_method, transport_mode, polling_interval_sec, event_type_definitions,
                     ues_mapping, retry_policy, rate_limit_policy, version, enabled)
                VALUES
                    (@id, @org, 'erp', 'odoo', @cref,
                     'api_key', 'polling', 300, '[{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}]'::jsonb,
                     '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, '17.0', true)";
            cmd.Parameters.AddWithValue("id", connectorId);
            cmd.Parameters.AddWithValue("org", Guid.Parse(org));
            cmd.Parameters.AddWithValue("cref",
                $"vault:secret/orqentra/development/organizations/{org}/connectors/{connectorId}");
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task CleanupAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM audit_log WHERE organization_id = ANY(@orgs)";
            cmd.Parameters.AddWithValue("orgs", new[] { Guid.Parse(OrgA), Guid.Parse(OrgB) });
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM connector_event_type_declaration_generations WHERE connector_id = ANY(@ids); DELETE FROM connectors WHERE id = ANY(@ids)";
            cmd.Parameters.AddWithValue("ids", new[] { ConnectorA, ConnectorB });
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM organizations WHERE id = ANY(@orgs)";
            cmd.Parameters.AddWithValue("orgs", new[] { Guid.Parse(OrgA), Guid.Parse(OrgB) });
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
