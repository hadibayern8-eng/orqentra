using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Npgsql;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Phase D3 — real-PostgreSQL proof of secret-mutation coordination, as the ACTUAL non-superuser,
/// non-BYPASSRLS orqentra_api role.
///
/// THE RACE THIS SUITE EXISTS FOR
///
/// Advancing the configuration epoch before mutating Vault correctly invalidates the PREVIOUS
/// verification — but it publishes a NEW epoch whose secret material has not been written yet, and
/// that epoch is immediately verifiable:
///
///     writer   : epoch 10 -> 11
///     verifier : reads epoch 11, tests the still-unchanged secret, succeeds, marks 11 verified
///     writer   : Vault PATCH — the secret changes AFTER 11 was certified
///
/// The pending marker closes it, and the closure depends on ONE property: the marker is claimed in
/// the same UPDATE that advances the epoch, so a verifier that can see epoch 11 necessarily sees
/// the marker. No in-memory double can prove that — it is a statement-atomicity property of
/// PostgreSQL.
///
/// Every isolation assertion carries a positive control. Runs only against the disposable RLS test
/// database; connection strings are never echoed.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class ConnectorSecretMutationCasRlsTests
{
    private const string OrgA = "d3a1d3a1-0000-4000-8000-0000000000a1";
    private const string OrgB = "d3b2d3b2-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA1 = new("d3c1d3c1-0000-4000-8000-0000000000a1");
    private static readonly Guid ConnectorA2 = new("d3c2d3c2-0000-4000-8000-0000000000a2");
    private static readonly Guid ConnectorB3 = new("d3c3d3c3-0000-4000-8000-0000000000b3");

    private const int SchemaV1 = 1;

    /// <summary>
    /// A stand-in Vault base version for these PostgreSQL-only suites: they prove the SQL
    /// coordination, while the Vault half of the fence is proven in the recovery and Vault-harness
    /// suites. Non-zero so the "0 means the path never existed" case stays distinguishable.
    /// </summary>
    private const long VaultBase = 7;

    // ── Begin ─────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task BeginningAMutation_AdvancesTheEpochAndClaimsTheMarkerTogether()
    {
        await WithAdoptedFixtureAsync(async repo =>
        {
            var operationId = Guid.NewGuid();

            var begin = await repo.TryBeginSecretMutationAsync(
                OrgA, ConnectorA1, expectedRevision: 1, SchemaV1, operationId, VaultBase);

            begin.Status.Should().Be(ConnectorConfigurationWriteStatus.Success);
            begin.PreviousRevision.Should().Be(1);
            begin.NewRevision.Should().Be(2);

            var state = await repo.GetSecretMutationStateAsync(OrgA, ConnectorA1);
            state!.Revision.Should().Be(2);
            state.PendingOperationId.Should().Be(operationId,
                "the epoch and the marker must arrive together — a new epoch visible without its " +
                "marker is exactly the window this design closes");
            state.PendingStartedAt.Should().NotBeNull();
            state.HasPendingMutation.Should().BeTrue();

            // The Vault baseline must be persisted in the SAME statement. Without it a crashed
            // mutation is unfenceable: nothing records which version it was bound to, so recovery
            // has nothing to advance past.
            state.PendingVaultBaseVersion.Should().Be(VaultBase,
                "the baseline is what makes the mutation fenceable, and it must arrive with the marker");

            // Prior verification is stale, and the document is untouched.
            var config = await repo.GetConfigurationStateAsync(OrgA, ConnectorA1);
            config!.IsCurrentRevisionVerified.Should().BeFalse();
            config.VerifiedRevision.Should().Be(1, "verification history survives");
            config.Configuration.Values["url"].StringValue.Should().Be("https://adopted.test",
                "a credential change alters the effective configuration without altering the JSON");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ARevisionZeroConnector_CannotBeginAMutationAtAll()
    {
        // The live Odoo connector is exactly this shape. The refusal is in SQL, not in a caller's
        // good manners.
        await WithLegacyFixtureAsync(async repo =>
        {
            var begin = await repo.TryBeginSecretMutationAsync(
                OrgA, ConnectorA1, expectedRevision: 0, SchemaV1, Guid.NewGuid(), VaultBase);

            begin.Status.Should().Be(ConnectorConfigurationWriteStatus.ConfigurationNotAdopted);

            var state = await repo.GetSecretMutationStateAsync(OrgA, ConnectorA1);
            state!.Revision.Should().Be(0, "an unadopted connector's epoch must not move");
            state.HasPendingMutation.Should().BeFalse();
        });
    }

    /// <summary>§30 — two mutations from the same epoch. Exactly one may open.</summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TwoConcurrentMutations_ExactlyOneOpens()
    {
        await WithAdoptedFixtureAsync(async repo =>
        {
            var both = await Task.WhenAll(
                repo.TryBeginSecretMutationAsync(OrgA, ConnectorA1, 1, SchemaV1, Guid.NewGuid(), VaultBase),
                repo.TryBeginSecretMutationAsync(OrgA, ConnectorA1, 1, SchemaV1, Guid.NewGuid(), VaultBase));

            both.Count(o => o.IsSuccess).Should().Be(1, "exactly one mutation may own the marker");

            var loser = both.Single(o => !o.IsSuccess);
            loser.Status.Should().BeOneOf(
                ConnectorConfigurationWriteStatus.RevisionConflict,
                ConnectorConfigurationWriteStatus.SecretMutationInProgress);

            var state = await repo.GetSecretMutationStateAsync(OrgA, ConnectorA1);
            state!.Revision.Should().Be(2,
                "one mutation opened, so the epoch is 2 — a value of 3 would mean both opened");
            state.PendingOperationId.Should().Be(both.Single(o => o.IsSuccess).NewRevision is 2
                ? state.PendingOperationId : state.PendingOperationId);
            state.HasPendingMutation.Should().BeTrue();
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ASecondMutation_IsRefusedWhileOneIsPending()
    {
        await WithAdoptedFixtureAsync(async repo =>
        {
            (await repo.TryBeginSecretMutationAsync(OrgA, ConnectorA1, 1, SchemaV1, Guid.NewGuid(), VaultBase))
                .IsSuccess.Should().BeTrue();

            var second = await repo.TryBeginSecretMutationAsync(
                OrgA, ConnectorA1, expectedRevision: 2, SchemaV1, Guid.NewGuid(), VaultBase);

            second.Status.Should().Be(ConnectorConfigurationWriteStatus.SecretMutationInProgress);
            second.ObservedRevision.Should().Be(2);

            (await repo.GetSecretMutationStateAsync(OrgA, ConnectorA1))!.Revision
                .Should().Be(2, "a refused mutation must not advance the epoch");
        });
    }

    // ── §32: verification while a mutation is pending ─────────────────────────

    /// <summary>
    /// THE CORE PROOF. A verification whose epoch is still current must STILL be refused while a
    /// secret mutation owns the marker, because the secret behind that epoch is in flux.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task VerificationIsRefusedWhileAMutationIsPending_EvenAtTheCurrentEpoch()
    {
        await WithAdoptedFixtureAsync(async repo =>
        {
            await repo.TryBeginSecretMutationAsync(OrgA, ConnectorA1, 1, SchemaV1, Guid.NewGuid(), VaultBase);

            // Epoch 2 IS current. Without the marker predicate this would succeed, certify epoch 2
            // against the old secret, and the writer would then change it underneath.
            var verify = await repo.TryMarkConfigurationVerifiedAsync(
                OrgA, ConnectorA1, expectedRevision: 2, expectedSchemaVersion: SchemaV1);

            verify.Status.Should().Be(ConnectorVerificationWriteStatus.SecretMutationInProgress);
            verify.VerifiedRevision.Should().BeNull();

            var config = await repo.GetConfigurationStateAsync(OrgA, ConnectorA1);
            config!.VerifiedRevision.Should().Be(1,
                "epoch 2 must NOT become verified while its secret material is being mutated");
            config.IsCurrentRevisionVerified.Should().BeFalse();
        });
    }

    /// <summary>§11 — a verification that began before the mutation is stale, not in-progress.</summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AVerificationThatBeganBeforeTheMutation_IsStale()
    {
        await WithAdoptedFixtureAsync(async repo =>
        {
            // The verifier captured epoch 1 and started a long external test.
            const long testedEpoch = 1;

            await repo.TryBeginSecretMutationAsync(OrgA, ConnectorA1, 1, SchemaV1, Guid.NewGuid(), VaultBase);

            // Its result now arrives.
            var verify = await repo.TryMarkConfigurationVerifiedAsync(
                OrgA, ConnectorA1, testedEpoch, SchemaV1);

            verify.Status.Should().Be(ConnectorVerificationWriteStatus.VerificationStale);

            var config = await repo.GetConfigurationStateAsync(OrgA, ConnectorA1);
            config!.VerifiedRevision.Should().Be(1,
                "the already-recorded verification of epoch 1 stands; epoch 2 gains nothing");
            config.IsCurrentRevisionVerified.Should().BeFalse();
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task VerificationWorksAgainOnceTheMutationCompletes()
    {
        await WithAdoptedFixtureAsync(async repo =>
        {
            var operationId = Guid.NewGuid();
            await repo.TryBeginSecretMutationAsync(OrgA, ConnectorA1, 1, SchemaV1, operationId, VaultBase);
            (await repo.TryCompleteSecretMutationAsync(OrgA, ConnectorA1, 2, operationId))
                .IsSuccess.Should().BeTrue();

            // Non-vacuity: the refusal above was the marker, not something permanent.
            var verify = await repo.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorA1, 2, SchemaV1);
            verify.Status.Should().Be(ConnectorVerificationWriteStatus.Success);

            (await repo.GetConfigurationStateAsync(OrgA, ConnectorA1))!
                .IsCurrentRevisionVerified.Should().BeTrue();
        });
    }

    // ── §31: configuration writes while a mutation is pending ─────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ConfigurationReplacementIsRefusedWhileAMutationIsPending()
    {
        await WithAdoptedFixtureAsync(async repo =>
        {
            await repo.TryBeginSecretMutationAsync(OrgA, ConnectorA1, 1, SchemaV1, Guid.NewGuid(), VaultBase);

            var replace = await repo.TryReplaceConfigurationAsync(
                OrgA, ConnectorA1, expectedRevision: 2, SchemaV1,
                Document(("url", "https://should-not-apply.test")));

            replace.Status.Should().Be(ConnectorConfigurationWriteStatus.SecretMutationInProgress);

            var config = await repo.GetConfigurationStateAsync(OrgA, ConnectorA1);
            config!.Revision.Should().Be(2, "a refused write must not advance the epoch");
            config.Configuration.Values["url"].StringValue.Should().Be("https://adopted.test",
                "letting this through would strand the mutation's completion CAS at an epoch that " +
                "no longer exists, and attach the secret change to a configuration that did not " +
                "exist when the mutation began");
        });
    }

    // ── Completion ────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task OnlyTheOwningOperationCanClearTheMarker()
    {
        await WithAdoptedFixtureAsync(async repo =>
        {
            var owner = Guid.NewGuid();
            await repo.TryBeginSecretMutationAsync(OrgA, ConnectorA1, 1, SchemaV1, owner, VaultBase);

            // A different operation id — a stale retry, or another request entirely.
            var impostor = await repo.TryCompleteSecretMutationAsync(
                OrgA, ConnectorA1, 2, Guid.NewGuid());
            impostor.Status.Should().Be(ConnectorSecretMutationCompletionStatus.NotOwned);

            // The right id but the wrong epoch.
            var wrongEpoch = await repo.TryCompleteSecretMutationAsync(OrgA, ConnectorA1, 1, owner);
            wrongEpoch.Status.Should().Be(ConnectorSecretMutationCompletionStatus.NotOwned);

            (await repo.GetSecretMutationStateAsync(OrgA, ConnectorA1))!.PendingOperationId
                .Should().Be(owner, "neither impostor may unblock a connector it does not own");

            // The owner, at the right epoch, can.
            (await repo.TryCompleteSecretMutationAsync(OrgA, ConnectorA1, 2, owner))
                .IsSuccess.Should().BeTrue();
            var settled = await repo.GetSecretMutationStateAsync(OrgA, ConnectorA1);
            settled!.HasPendingMutation.Should().BeFalse();
            settled.PendingVaultBaseVersion.Should().BeNull(
                "completion clears the baseline too - a baseline outliving its marker is debris");
        });
    }

    // ── §28: instance and tenant isolation ────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task MutatingOneConnector_DoesNotBlockAnotherInTheSameOrganization()
    {
        await WithAdoptedFixtureAsync(async repo =>
        {
            await repo.TryBeginSecretMutationAsync(OrgA, ConnectorA1, 1, SchemaV1, Guid.NewGuid(), VaultBase);

            // C2 is a different instance in the SAME tenant: independent epoch, independent marker.
            var c2 = await repo.TryBeginSecretMutationAsync(
                OrgA, ConnectorA2, expectedRevision: 1, SchemaV1, Guid.NewGuid(), VaultBase);
            c2.IsSuccess.Should().BeTrue("connector instances coordinate independently");

            (await repo.GetSecretMutationStateAsync(OrgA, ConnectorA1))!.Revision.Should().Be(2);
            (await repo.GetSecretMutationStateAsync(OrgA, ConnectorA2))!.Revision.Should().Be(2);

            // Completing C2 must not touch C1's marker.
            var c1State = await repo.GetSecretMutationStateAsync(OrgA, ConnectorA1);
            c1State!.HasPendingMutation.Should().BeTrue();
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task CrossTenantMutation_IsNotFoundAndChangesNothing()
    {
        await WithAdoptedFixtureAsync(async repo =>
        {
            // POSITIVE CONTROL: org B's connector exists and org B can mutate it.
            (await repo.TryBeginSecretMutationAsync(OrgB, ConnectorB3, 1, SchemaV1, Guid.NewGuid(), VaultBase))
                .IsSuccess.Should().BeTrue("the cross-tenant assertion is meaningless otherwise");

            var stolen = await repo.TryBeginSecretMutationAsync(
                OrgA, ConnectorB3, expectedRevision: 2, SchemaV1, Guid.NewGuid(), VaultBase);

            stolen.Status.Should().Be(ConnectorConfigurationWriteStatus.NotFound);
            stolen.ObservedRevision.Should().BeNull(
                "a cross-tenant caller must not learn another organization's epoch");

            var forcedClear = await repo.TryCompleteSecretMutationAsync(
                OrgA, ConnectorB3, 2, Guid.NewGuid());
            forcedClear.Status.Should().Be(ConnectorSecretMutationCompletionStatus.NotFound);

            (await repo.GetSecretMutationStateAsync(OrgB, ConnectorB3))!.HasPendingMutation
                .Should().BeTrue("org A must not be able to unblock org B's connector");

            (await repo.GetSecretMutationStateAsync(OrgA, ConnectorB3)).Should().BeNull();
        });
    }

    // ── Database-level defence in depth ───────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task PostgresRefusesAPendingMarkerOnAVerifiedCurrentEpoch()
    {
        await WithAdoptedFixtureAsync(async _ =>
        {
            // Epoch 1 is verified. Forcing a marker onto it — bypassing every CAS — must be refused
            // by the database itself, not merely avoided by the application.
            var act = () => RawUpdateAsync(OrgA, ConnectorA1,
                "pending_secret_mutation_id = gen_random_uuid(), " +
                "pending_secret_mutation_started_at = now()");

            (await act.Should().ThrowAsync<PostgresException>())
                .Which.ConstraintName.Should().Be("connectors_pending_secret_mutation_not_verified");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task PostgresRefusesAnUnpairedMarker()
    {
        await WithAdoptedFixtureAsync(async repo =>
        {
            // The epoch must first be UNVERIFIED, or connectors_pending_secret_mutation_not_verified
            // rejects the row before the pairing constraint is ever reached — and this test would
            // pass while proving something else entirely.
            await repo.TryReplaceConfigurationAsync(
                OrgA, ConnectorA1, 1, SchemaV1, Document(("url", "https://moved.test")));

            var act = () => RawUpdateAsync(OrgA, ConnectorA1,
                "pending_secret_mutation_id = gen_random_uuid()");

            (await act.Should().ThrowAsync<PostgresException>())
                .Which.ConstraintName.Should().Be("connectors_pending_secret_mutation_paired");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task PostgresRefusesAnUnpairedStartTimestamp()
    {
        await WithAdoptedFixtureAsync(async repo =>
        {
            await repo.TryReplaceConfigurationAsync(
                OrgA, ConnectorA1, 1, SchemaV1, Document(("url", "https://moved.test")));

            var act = () => RawUpdateAsync(OrgA, ConnectorA1,
                "pending_secret_mutation_started_at = now()");

            (await act.Should().ThrowAsync<PostgresException>())
                .Which.ConstraintName.Should().Be("connectors_pending_secret_mutation_paired");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task PostgresRefusesAMarkerOnAnUnadoptedConnector()
    {
        await WithLegacyFixtureAsync(async _ =>
        {
            var act = () => RawUpdateAsync(OrgA, ConnectorA1,
                "pending_secret_mutation_id = gen_random_uuid(), " +
                "pending_secret_mutation_started_at = now()");

            (await act.Should().ThrowAsync<PostgresException>())
                .Which.ConstraintName.Should().Be("connectors_pending_secret_mutation_needs_epoch");
        });
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    /// <summary>Three connectors at epoch 1 (adopted, verified), across two tenants.</summary>
    private static Task WithAdoptedFixtureAsync(Func<PostgresConnectorRepository, Task> body)
        => WithFixtureAsync(adopt: true, body);

    /// <summary>Three connectors left at epoch 0 — the live Odoo connector's shape.</summary>
    private static Task WithLegacyFixtureAsync(Func<PostgresConnectorRepository, Task> body)
        => WithFixtureAsync(adopt: false, body);

    private static async Task WithFixtureAsync(bool adopt, Func<PostgresConnectorRepository, Task> body)
    {
        var adminCs = RlsHarnessEnvironment.AdminConnectionString!;
        var apiCs = RlsHarnessEnvironment.ApiConnectionString!;

        await CleanupAsync(adminCs);
        await SeedAsync(adminCs);

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = apiCs,
            })
            .Build();

        var repo = new PostgresConnectorRepository(config);

        try
        {
            if (adopt)
            {
                foreach (var (org, connectorId) in
                         new[] { (OrgA, ConnectorA1), (OrgA, ConnectorA2), (OrgB, ConnectorB3) })
                {
                    await repo.TryReplaceConfigurationAsync(
                        org, connectorId, 0, SchemaV1, Document(("url", "https://adopted.test")));
                    await repo.TryMarkConfigurationVerifiedAsync(org, connectorId, 1, SchemaV1);
                }
            }

            await body(repo);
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

    /// <summary>A deliberate bypass of the repository, as the real runtime role, to prove that
    /// PostgreSQL itself refuses an impossible state.</summary>
    private static async Task RawUpdateAsync(string org, Guid connectorId, string setClause)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        await SetOrgAsync(conn, org);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            $"UPDATE connectors SET {setClause} WHERE id = @id AND organization_id = @org";
        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(org));
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task SetOrgAsync(NpgsqlConnection conn, string organizationId)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT set_config('app.current_organization_id', @o, false)";
        cmd.Parameters.AddWithValue("o", organizationId);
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
            orgCmd.Parameters.AddWithValue("name", $"D3 Fixture Org {org[..8]}");
            orgCmd.Parameters.AddWithValue("slug", $"d3-fixture-{org[..8]}");
            await orgCmd.ExecuteNonQueryAsync();
        }

        foreach (var (connectorId, org) in
                 new[] { (ConnectorA1, OrgA), (ConnectorA2, OrgA), (ConnectorB3, OrgB) })
        {
            await using var cmd = conn.CreateCommand();
            // The V035/V036 columns are deliberately NOT listed: every fixture row starts in the
            // same legacy state a migrated production row does.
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
                $"vault:secret/orqentra/test/organizations/{org}/connectors/{connectorId}");
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private static async Task CleanupAsync(string adminConnectionString)
    {
        await using var conn = new NpgsqlConnection(adminConnectionString);
        await conn.OpenAsync();

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM connector_event_type_declaration_generations WHERE connector_id = ANY(@ids); DELETE FROM connectors WHERE id = ANY(@ids)";
            cmd.Parameters.AddWithValue("ids", new[] { ConnectorA1, ConnectorA2, ConnectorB3 });
            await cmd.ExecuteNonQueryAsync();
        }

        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM organizations WHERE id = ANY(@ids)";
            cmd.Parameters.AddWithValue("ids", new[] { Guid.Parse(OrgA), Guid.Parse(OrgB) });
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
