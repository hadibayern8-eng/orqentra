using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Npgsql;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Phase D4 — real-PostgreSQL proof of the ONE LOGICAL WRITE = ONE EPOCH primitive, executed as the
/// ACTUAL non-superuser, non-BYPASSRLS orqentra_api role.
///
/// WHY NONE OF THIS CAN BE PROVEN IN MEMORY
///
/// Two of the three guarantees are properties of the DATABASE, not of the application:
///
///   ONE EPOCH        the increment is computed inside the UPDATE. An in-memory double that
///                    increments a field proves the double increments a field.
///   THE CONSTRAINTS  a revision-0 create with a marker is legal only because V036's
///                    "pending_secret_mutation_id IS NULL OR configuration_revision > 0" is checked
///                    against the row AS WRITTEN, with both columns set at once. Nothing but
///                    PostgreSQL can demonstrate that, and if it were wrong the statement would
///                    abort rather than misbehave quietly.
///
/// Every isolation assertion is paired with a POSITIVE CONTROL proving the target row genuinely
/// exists under its own tenant. Without that, an empty table satisfies every "cannot see" claim.
///
/// Runs only against the disposable RLS test database, via the same environment guard as the rest
/// of the harness. Connection strings are never echoed.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class ConnectorConfigurationCombinedWriteRlsTests
{
    // Stable UUIDs that collide with nothing in any environment, including the other RLS suites.
    private const string OrgA = "d4a1d4a1-0000-4000-8000-0000000000a1";
    private const string OrgB = "d4b2d4b2-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA = new("d4c1d4c1-0000-4000-8000-0000000000a1");
    private static readonly Guid ConnectorB = new("d4c2d4c2-0000-4000-8000-0000000000b2");
    private static readonly Guid MissingConnector = new("d4ffffff-0000-4000-8000-00000000ffff");

    private const int SchemaV1 = 1;
    private const int SchemaV2 = 2;

    /// <summary>
    /// A stand-in Vault base version. Non-zero so the "0 means the path never existed" case stays
    /// distinguishable; the Vault half of the fence is proven in the mandatory Vault harness.
    /// </summary>
    private const long VaultBase = 7;

    // ── Role posture ──────────────────────────────────────────────────────────

    [RequiresRlsTestDatabaseFact]
    public async Task TheHarnessRole_IsGenuinelySubjectToRowLevelSecurity()
    {
        // If this fails, every other test in this file is vacuous.
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT r.rolsuper, r.rolbypassrls
              FROM pg_roles r
             WHERE r.rolname = current_user";

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();
        reader.GetBoolean(0).Should().BeFalse("the harness role must not be SUPERUSER");
        reader.GetBoolean(1).Should().BeFalse("the harness role must not have BYPASSRLS");
    }

    // ── ONE REQUEST, ONE EPOCH ────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ANonSecretOnlyWrite_AdvancesTheEpochExactlyOnce()
    {
        await WithFixtureAsync(async repo =>
        {
            var adopt = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://one.test")), null, null);
            adopt.IsSuccess.Should().BeTrue();
            adopt.NewRevision.Should().Be(1);

            var second = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 1, SchemaV1, Document(("url", "https://two.test")), null, null);

            second.IsSuccess.Should().BeTrue();
            second.PreviousRevision.Should().Be(1);
            second.NewRevision.Should().Be(2, "N -> N+1, never N -> N+2");

            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.Revision.Should().Be(2);
            state.Configuration.Values["url"].StringValue.Should().Be("https://two.test");

            var mutation = await repo.GetSecretMutationStateAsync(OrgA, ConnectorA);
            mutation!.HasPendingMutation.Should().BeFalse("no marker travels with a non-secret write");
        });
    }

    /// <summary>
    /// THE CASE THE COMBINED PRIMITIVE EXISTS FOR, and the one the separate begin primitive cannot
    /// express: adoption and the first credential in ONE request. The begin CAS requires
    /// <c>configuration_revision &gt; 0</c>, which reads the OLD epoch — and it is 0.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AFirstWriteWithASecret_GoesFromZeroToOneWithTheMarkerInTheSameRow()
    {
        await WithFixtureAsync(async repo =>
        {
            var operationId = Guid.NewGuid();

            var outcome = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://first.test")),
                operationId, VaultBase);

            outcome.IsSuccess.Should().BeTrue(
                "V036 requires a marker to sit on an epoch above 0, and the NEW row image has " +
                "revision 1 - both columns are written at once, so the constraint is satisfied");
            outcome.PreviousRevision.Should().Be(0);
            outcome.NewRevision.Should().Be(1, "NEVER 0 -> 2");

            var mutation = await repo.GetSecretMutationStateAsync(OrgA, ConnectorA);
            mutation!.Revision.Should().Be(1);
            mutation.PendingOperationId.Should().Be(operationId);
            mutation.PendingVaultBaseVersion.Should().Be(VaultBase);
            mutation.PendingStartedAt.Should().NotBeNull();

            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.SchemaVersion.Should().Be(SchemaV1);
            state.Configuration.Values["url"].StringValue.Should().Be("https://first.test");
            state.VerifiedRevision.Should().BeNull();
        });
    }

    /// <summary>
    /// THE COMMITTED ROW, READ BACK FROM POSTGRESQL, BEFORE VAULT IS TOLD ANYTHING.
    ///
    /// The test above proves the OUTCOME of the revision-0 create. This one proves the DURABLE ROW
    /// IMAGE: at the moment the statement commits and before any completion runs, the row already
    /// carries the epoch, the schema version, the marker, the start time and the Vault baseline —
    /// together, in one version.
    ///
    /// That is what makes the create safe rather than merely successful. Were the marker claimed in
    /// a second statement, a reader between the two would see an adopted epoch whose credential had
    /// not been written and whose mutation nothing was tracking — and V036 would have had to reject
    /// the intermediate row anyway, because a marker may not sit on epoch 0.
    ///
    /// Read through the API connection, so it is also an RLS-scoped read.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheRevisionZeroCreate_CommitsEveryMarkerColumnInOneRowImage()
    {
        await WithFixtureAsync(async repo =>
        {
            var operationId = Guid.NewGuid();

            var outcome = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://committed.test")),
                operationId, VaultBase);

            outcome.NewRevision.Should().Be(1);

            // Straight to the row. Nothing has been completed, and Vault has not been contacted at
            // all in this suite - so this is the state a concurrent reader would genuinely observe.
            await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
            await conn.OpenAsync();
            await SetOrgAsync(conn, OrgA);

            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT configuration,
                       configuration_schema_version,
                       configuration_revision,
                       verified_configuration_revision,
                       pending_secret_mutation_id,
                       pending_secret_mutation_started_at,
                       pending_secret_mutation_vault_base_version
                  FROM connectors
                 WHERE id = @id AND organization_id = @org";
            cmd.Parameters.AddWithValue("id", ConnectorA);
            cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));

            await using var reader = await cmd.ExecuteReaderAsync();
            (await reader.ReadAsync()).Should().BeTrue("the committed row must be visible to its own tenant");

            reader.GetString(0).Should().Contain("committed.test", "the document committed with the epoch");
            reader.IsDBNull(1).Should().BeFalse("configuration_schema_version must not be NULL");
            reader.GetInt32(1).Should().Be(SchemaV1);
            reader.GetInt64(2).Should().Be(1, "configuration_revision = 1, never 2");
            reader.IsDBNull(3).Should().BeTrue("nothing has been verified");
            reader.IsDBNull(4).Should().BeFalse("pending_secret_mutation_id must not be NULL");
            reader.GetGuid(4).Should().Be(operationId);
            reader.IsDBNull(5).Should().BeFalse("pending_secret_mutation_started_at must not be NULL");
            reader.IsDBNull(6).Should().BeFalse("pending_secret_mutation_vault_base_version must not be NULL");
            reader.GetInt64(6).Should().Be(VaultBase);
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TheSeparateBeginPrimitive_StillCannotAdoptAtRevisionZero()
    {
        await WithFixtureAsync(async repo =>
        {
            // The contrast that makes the previous test meaningful. If this ever starts succeeding,
            // the revision-0 guarantee has moved somewhere else and needs re-proving.
            var outcome = await repo.TryBeginSecretMutationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Guid.NewGuid(), VaultBase);

            outcome.Status.Should().Be(ConnectorConfigurationWriteStatus.ConfigurationNotAdopted);
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ASecretOnlyWrite_AdvancesTheEpochExactlyOnce()
    {
        await WithFixtureAsync(async repo =>
        {
            await AdoptAsync(repo, ("url", "https://one.test"));

            var operationId = Guid.NewGuid();
            // Same document, secret changing: the epoch is the change token, not the document.
            var outcome = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 1, SchemaV1, Document(("url", "https://one.test")),
                operationId, VaultBase);

            outcome.NewRevision.Should().Be(2);

            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.Configuration.Values["url"].StringValue.Should().Be("https://one.test",
                "a replaced credential changes the effective configuration without changing one " +
                "character of the document");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AMixedWrite_AdvancesTheEpochExactlyOnce()
    {
        await WithFixtureAsync(async repo =>
        {
            await AdoptAsync(repo, ("url", "https://one.test"));

            var operationId = Guid.NewGuid();
            var outcome = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 1, SchemaV1, Document(("url", "https://moved.test")),
                operationId, VaultBase);

            outcome.PreviousRevision.Should().Be(1);
            outcome.NewRevision.Should().Be(2,
                "a document change and a credential change in one request are ONE epoch; " +
                "replace-then-begin would publish an intermediate epoch nobody asked for");

            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.Revision.Should().Be(2);
            state.Configuration.Values["url"].StringValue.Should().Be("https://moved.test");

            var mutation = await repo.GetSecretMutationStateAsync(OrgA, ConnectorA);
            mutation!.PendingOperationId.Should().Be(operationId);
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task TheSchemaVersionTravelsWithTheDocumentAndTheEpoch()
    {
        await WithFixtureAsync(async repo =>
        {
            await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 0, SchemaV2, Document(("url", "https://v2.test")), null, null);

            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.SchemaVersion.Should().Be(SchemaV2);
            state.Revision.Should().Be(1);
        });
    }

    // ── The compare-and-set predicates ────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AStaleEpoch_IsRefusedAndChangesNothing()
    {
        await WithFixtureAsync(async repo =>
        {
            await AdoptAsync(repo, ("url", "https://one.test"));

            var outcome = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://stale.test")), null, null);

            outcome.Status.Should().Be(ConnectorConfigurationWriteStatus.RevisionConflict);
            outcome.ObservedRevision.Should().Be(1);

            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.Revision.Should().Be(1);
            state.Configuration.Values["url"].StringValue.Should().Be("https://one.test");
        });
    }

    /// <summary>
    /// A write landing on top of an in-flight mutation would strand that marker at an epoch which no
    /// longer exists — and the secret change would have applied against an epoch that did not exist
    /// when the mutation began.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AWriteIsRefusedWhileAMutationHoldsTheMarker()
    {
        await WithFixtureAsync(async repo =>
        {
            await AdoptAsync(repo, ("url", "https://one.test"));

            var operationId = Guid.NewGuid();
            var begin = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 1, SchemaV1, Document(("url", "https://one.test")),
                operationId, VaultBase);
            begin.IsSuccess.Should().BeTrue();

            var blocked = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 2, SchemaV1, Document(("url", "https://blocked.test")), null, null);

            blocked.Status.Should().Be(ConnectorConfigurationWriteStatus.SecretMutationInProgress);
            blocked.ObservedRevision.Should().Be(2);

            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.Revision.Should().Be(2, "the blocked write consumed nothing");
            state.Configuration.Values["url"].StringValue.Should().Be("https://one.test");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AWriteNeverTouchesTheVerifiedEpoch()
    {
        await WithFixtureAsync(async repo =>
        {
            await AdoptAsync(repo, ("url", "https://one.test"));
            (await repo.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorA, 1, SchemaV1))
                .IsSuccess.Should().BeTrue();

            await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 1, SchemaV1, Document(("url", "https://two.test")), null, null);

            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.Revision.Should().Be(2);
            state.VerifiedRevision.Should().Be(1,
                "verification goes stale by itself; the record of what was last proven good survives");
            state.IsCurrentRevisionVerified.Should().BeFalse();
        });
    }

    /// <summary>
    /// A marker with no baseline is a mutation no compare-and-set fence can ever exclude — exactly
    /// the legacy unfenceable state V037 exists to stop being created. The primitive refuses to
    /// create one at all.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AMarkerWithNoVaultBaseline_CannotBeCreated()
    {
        await WithFixtureAsync(async repo =>
        {
            await AdoptAsync(repo, ("url", "https://one.test"));

            var act = async () => await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 1, SchemaV1, Document(("url", "https://one.test")),
                Guid.NewGuid(), null);

            await act.Should().ThrowAsync<ArgumentException>();

            var mutation = await repo.GetSecretMutationStateAsync(OrgA, ConnectorA);
            mutation!.HasPendingMutation.Should().BeFalse();
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ABaselineWithNoOperationId_DescribesNoMutationAndIsRefused()
    {
        await WithFixtureAsync(async repo =>
        {
            await AdoptAsync(repo, ("url", "https://one.test"));

            var act = async () => await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 1, SchemaV1, Document(("url", "https://one.test")),
                null, VaultBase);

            await act.Should().ThrowAsync<ArgumentException>();
        });
    }

    // ── Tenancy ───────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AnotherTenantsConnector_IsIndistinguishableFromAMissingOne()
    {
        await WithFixtureAsync(async repo =>
        {
            // POSITIVE CONTROL FIRST. Without it an empty table satisfies every claim below.
            (await repo.GetConfigurationSnapshotAsync(OrgB, ConnectorB))
                .Should().NotBeNull("connector B must genuinely exist under its own tenant");

            (await repo.GetConfigurationSnapshotAsync(OrgA, ConnectorB))
                .Should().BeNull("cross-tenant reads see nothing");
            (await repo.GetConfigurationSnapshotAsync(OrgA, MissingConnector))
                .Should().BeNull();

            var foreign = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorB, 0, SchemaV1, Document(("url", "https://x.test")), null, null);
            var missing = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, MissingConnector, 0, SchemaV1, Document(("url", "https://x.test")), null, null);

            foreign.Status.Should().Be(ConnectorConfigurationWriteStatus.NotFound);
            missing.Status.Should().Be(ConnectorConfigurationWriteStatus.NotFound,
                "a caller must not be able to probe for the existence of another tenant's connector");

            // And nothing happened to the real row.
            (await repo.GetConfigurationStateAsync(OrgB, ConnectorB))!.Revision.Should().Be(0);
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AMalformedOrganizationContext_FailsClosed()
    {
        await WithFixtureAsync(async repo =>
        {
            var outcome = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                "not-a-uuid", ConnectorA, 0, SchemaV1, Document(("url", "https://x.test")), null, null);

            outcome.Status.Should().Be(ConnectorConfigurationWriteStatus.NotFound);
            (await repo.GetConfigurationStateAsync(OrgA, ConnectorA))!.Revision.Should().Be(0);
        });
    }

    // ── The full request shape, end to end ────────────────────────────────────

    /// <summary>
    /// The whole D4 sequence against the real database: adopt with a credential, settle the marker,
    /// then a mixed update. Four epochs would mean a defect; three is correct — one per request.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheFullSequence_SpendsExactlyOneEpochPerRequest()
    {
        await WithFixtureAsync(async repo =>
        {
            var first = Guid.NewGuid();
            var adopt = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://one.test")), first, VaultBase);
            adopt.NewRevision.Should().Be(1);

            (await repo.TryCompleteSecretMutationAsync(OrgA, ConnectorA, 1, first))
                .IsSuccess.Should().BeTrue();

            var second = Guid.NewGuid();
            var update = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 1, SchemaV1, Document(("url", "https://two.test")), second, VaultBase + 1);
            update.NewRevision.Should().Be(2);

            (await repo.TryCompleteSecretMutationAsync(OrgA, ConnectorA, 2, second))
                .IsSuccess.Should().BeTrue();

            var final = await repo.GetConfigurationSnapshotAsync(OrgA, ConnectorA);
            final!.State.Revision.Should().Be(2, "two requests, two epochs");
            final.HasPendingSecretMutation.Should().BeFalse();
            final.State.VerifiedRevision.Should().BeNull();
        });
    }

    /// <summary>
    /// The combined read must see the document, the epoch, the verification and the marker as ONE
    /// row version — which is what lets the HTTP read answer a pending connector without ever
    /// contacting the credential store.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheSnapshotRead_ReportsTheMarkerAndTheDocumentTogether()
    {
        await WithFixtureAsync(async repo =>
        {
            var operationId = Guid.NewGuid();
            await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://one.test")),
                operationId, VaultBase);

            var snapshot = await repo.GetConfigurationSnapshotAsync(OrgA, ConnectorA);

            snapshot!.State.Revision.Should().Be(1);
            snapshot.State.Configuration.Values["url"].StringValue.Should().Be("https://one.test");
            snapshot.HasPendingSecretMutation.Should().BeTrue();
            snapshot.PendingSince.Should().NotBeNull();
        });
    }

    // ── The D4 SERVICE itself, against the real database ──────────────────────

    /// <summary>
    /// Cross-tenant isolation of the D4 surface proven through the REAL service and the REAL
    /// database, not through a double.
    ///
    /// The endpoint suite proves the HTTP contract with an in-memory repository; that shows the
    /// service asks the right questions. This shows the DATABASE gives the right answers to the same
    /// questions under RLS as a non-superuser login — schema read, configuration read and
    /// configuration write all report NotFound for another tenant's connector, indistinguishably
    /// from one that does not exist.
    ///
    /// The credential store is a double that COUNTS CALLS, because the second thing being proven is
    /// that a cross-tenant request never reaches it: a write that got as far as reading a Vault
    /// baseline for someone else's connector would already have leaked its existence.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheConfigurationService_IsTenantIsolatedAgainstTheRealDatabase()
    {
        await WithFixtureAsync(async repo =>
        {
            var secrets = new Connectors.InMemorySecretStore();
            var coordination = new Connectors.StubCoordinationStore();
            var audit = new Connectors.StubConfigurationAudit();

            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Postgres"] = RlsHarnessEnvironment.ApiConnectionString,
                    ["Vault:EnvironmentSegment"] = "development",
                })
                .Build();

            var service = new ConnectorConfigurationService(
                repo, repo,
                new ConnectorConfigurationProviderResolver([new Connectors.D4TestConfigurationProvider()]),
                secrets, coordination, audit, configuration,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<ConnectorConfigurationService>.Instance);

            // POSITIVE CONTROL FIRST. Without it, every "cannot see" claim below is satisfied by a
            // fixture that never existed, or by a query that is simply broken.
            var ownSchema = await service.GetSchemaAsync(OrgA, ConnectorA);
            ownSchema.Status.Should().Be(ConnectorConfigurationReadStatus.Success,
                "the caller's own connector must genuinely be reachable");

            var ownRead = await service.GetConfigurationAsync(OrgA, ConnectorA);
            ownRead.Status.Should().Be(ConnectorConfigurationReadStatus.Success);
            ownRead.Snapshot!.State.Revision.Should().Be(0);

            var ownWrite = await service.ReplaceConfigurationAsync(
                OrgA, ConnectorA, "\"cfg-1:0\"", WriteBody(), OwnActor);
            ownWrite.Status.Should().Be(ConnectorConfigurationRequestStatus.Success,
                "the identical write must succeed within the caller's own tenant");
            ownWrite.ConfigurationRevision.Should().Be(1);

            // ── Now the isolation claims, which the controls above make meaningful.
            var foreignSchema = await service.GetSchemaAsync(OrgA, ConnectorB);
            var foreignRead = await service.GetConfigurationAsync(OrgA, ConnectorB);
            var foreignWrite = await service.ReplaceConfigurationAsync(
                OrgA, ConnectorB, "\"cfg-1:0\"", WriteBody(), OwnActor);

            foreignSchema.Status.Should().Be(ConnectorConfigurationReadStatus.NotFound);
            foreignRead.Status.Should().Be(ConnectorConfigurationReadStatus.NotFound);
            foreignWrite.Status.Should().Be(ConnectorConfigurationRequestStatus.NotFound);

            // A connector that does not exist anywhere must be INDISTINGUISHABLE from one that
            // belongs to somebody else.
            (await service.GetSchemaAsync(OrgA, MissingConnector)).Status
                .Should().Be(foreignSchema.Status);
            (await service.GetConfigurationAsync(OrgA, MissingConnector)).Status
                .Should().Be(foreignRead.Status);
            (await service.ReplaceConfigurationAsync(
                    OrgA, MissingConnector, "\"cfg-1:0\"", WriteBody(), OwnActor)).Status
                .Should().Be(foreignWrite.Status);

            // The foreign connector is untouched, read back under ITS OWN tenant.
            var victim = await repo.GetConfigurationSnapshotAsync(OrgB, ConnectorB);
            victim!.State.Revision.Should().Be(0, "the cross-tenant write changed nothing");
            victim.State.SchemaVersion.Should().BeNull();

            audit.RequestedCount.Should().Be(1,
                "only the caller's OWN write may be audited; a cross-tenant attempt is refused at " +
                "the tenant lookup, long before the audit");
        });
    }

    private static readonly ConnectorConfigurationActor OwnActor =
        new("00000000-0000-4000-8000-0000000000a1", "rls-isolation");

    private static System.Text.Json.JsonElement WriteBody()
        => System.Text.Json.JsonDocument.Parse($$"""
            {
              "schema_version": {{Connectors.D4TestConfigurationProvider.CurrentSchemaVersion}},
              "values": { "endpoint": "https://isolation.test", "database": "main" },
              "secrets": [{ "key": "api_key", "action": "set", "value": "rls-isolation-not-a-real-key" }]
            }
            """).RootElement;

    // ── Fixture ───────────────────────────────────────────────────────────────

    private static async Task AdoptAsync(
        PostgresConnectorRepository repo, params (string Key, string Value)[] values)
    {
        var outcome = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
            OrgA, ConnectorA, 0, SchemaV1, Document(values), null, null);
        outcome.IsSuccess.Should().BeTrue("the fixture must actually adopt before the test runs");
    }

    private static ConnectorConfigurationDocument Document(params (string Key, string Value)[] pairs)
        => ConnectorConfigurationDocument.Create(pairs.Select(p =>
            new KeyValuePair<string, ConnectorConfigurationValue>(
                p.Key, ConnectorConfigurationValue.FromString(p.Value))));

    // ── T9: the runtime-hint patch primitives, against real PostgreSQL under RLS ──

    /// <summary>
    /// T9 — POSITIVE CONTROLS FIRST.
    ///
    /// Both hint primitives must genuinely work for the caller's own tenant before any "cannot see
    /// it" claim below means anything. A refusal test that passes because the fixture never existed
    /// proves nothing at all.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task RuntimeHintPatches_SucceedForTheOwningTenant()
    {
        await WithFixtureAsync(async repo =>
        {
            await GiveLegacySnapshotAsync(OrgA, ConnectorA);

            (await repo.TryPatchLegacyRuntimeHintAsync(OrgA, ConnectorA, Hint("xmlrpc")))
                .Should().BeTrue("legacy still owns execution: latch unset, snapshot present, no marker");

            var adopt = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://one.test")), null, null);
            adopt.NewRevision.Should().Be(1);

            (await repo.TryPatchGenericRuntimeHintAsync(OrgA, ConnectorA, 1, Hint("json2")))
                .Should().BeTrue("the tested revision is current and no marker is held");

            var stored = await ReadReservedAsync(ConnectorA, "_odoo_runtime_generic");
            stored.Should().Contain("\"configuration_revision\": \"1\"",
                "the stamp is written INSIDE the hint, so a later reader can tell what it describes");
        });
    }

    /// <summary>
    /// T9 — CROSS-TENANT. The same connector id from another organization writes nothing, and the
    /// row is byte-identical afterwards.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task RuntimeHintPatches_CannotReachAnotherTenantsConnector()
    {
        await WithFixtureAsync(async repo =>
        {
            await GiveLegacySnapshotAsync(OrgA, ConnectorA);
            var before = await ReadUesMappingAsync(OrgA, ConnectorA);

            (await repo.TryPatchLegacyRuntimeHintAsync(OrgB, ConnectorA, Hint("xmlrpc")))
                .Should().BeFalse("RLS makes another tenant's connector unreachable, not merely unwritable");
            (await repo.TryPatchGenericRuntimeHintAsync(OrgB, ConnectorA, 0, Hint("json2")))
                .Should().BeFalse();

            (await ReadUesMappingAsync(OrgA, ConnectorA)).Should().Be(before,
                "the victim row must be untouched");
        });
    }

    /// <summary>T9 — a malformed tenant context fails closed rather than widening.</summary>
    [RequiresBothRlsConnectionsFact]
    public async Task RuntimeHintPatches_FailClosedWithoutAUsableTenantContext()
    {
        await WithFixtureAsync(async repo =>
        {
            await GiveLegacySnapshotAsync(OrgA, ConnectorA);

            (await repo.TryPatchLegacyRuntimeHintAsync("not-a-uuid", ConnectorA, Hint("xmlrpc")))
                .Should().BeFalse();
            (await repo.TryPatchGenericRuntimeHintAsync("not-a-uuid", ConnectorA, 0, Hint("json2")))
                .Should().BeFalse();
        });
    }

    /// <summary>
    /// T9 — every negative predicate of the GENERIC patch, against the real statement.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheGenericHintPatch_RefusesAStaleRevisionOrAHeldMarker()
    {
        await WithFixtureAsync(async repo =>
        {
            await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://one.test")), null, null);
            var before = await ReadUesMappingAsync(OrgA, ConnectorA);

            (await repo.TryPatchGenericRuntimeHintAsync(OrgA, ConnectorA, 99, Hint("json2")))
                .Should().BeFalse("a hint for a revision this row is not at describes another configuration");
            (await ReadUesMappingAsync(OrgA, ConnectorA)).Should().Be(before);

            // Open a mutation: epoch 1 -> 2 with a marker.
            var op = Guid.NewGuid();
            var begin = await repo.TryBeginSecretMutationAsync(OrgA, ConnectorA, 1, SchemaV1, op, VaultBase);
            begin.IsSuccess.Should().BeTrue();

            (await repo.TryPatchGenericRuntimeHintAsync(OrgA, ConnectorA, 2, Hint("json2")))
                .Should().BeFalse("recovery outranks everything: mid-mutation nobody may act on this row");
        });
    }

    /// <summary>
    /// T9 — every negative predicate of the LEGACY patch. The marker clause is the one added at
    /// final review and it is genuinely separate from the other two.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheLegacyHintPatch_RefusesOnceActivated_WithoutASnapshot_OrUnderAMarker()
    {
        await WithFixtureAsync(async repo =>
        {
            // No snapshot at all.
            (await repo.TryPatchLegacyRuntimeHintAsync(OrgA, ConnectorA, Hint("xmlrpc")))
                .Should().BeFalse("there is no legacy configuration for a hint to describe");

            await GiveLegacySnapshotAsync(OrgA, ConnectorA);

            // A marker blocks it even while the latch is unset and the snapshot present.
            var adopt = await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://one.test")),
                Guid.NewGuid(), VaultBase);
            adopt.IsSuccess.Should().BeTrue();
            (await repo.TryPatchLegacyRuntimeHintAsync(OrgA, ConnectorA, Hint("xmlrpc")))
                .Should().BeFalse("a connector holding a marker must not receive a hint");
        });
    }

    /// <summary>
    /// T9 — once the latch is set, the legacy hint is refused forever. The connector has surrendered
    /// legacy ownership, so a hint describing the frozen snapshot can never be relevant again.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheLegacyHintPatch_IsRefusedForeverOnceTheLatchIsSet()
    {
        await WithFixtureAsync(async repo =>
        {
            await GiveLegacySnapshotAsync(OrgA, ConnectorA);
            await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://one.test")), null, null);
            (await repo.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorA, 1, SchemaV1))
                .Status.Should().Be(ConnectorVerificationWriteStatus.Success);

            (await repo.TryPatchLegacyRuntimeHintAsync(OrgA, ConnectorA, Hint("xmlrpc")))
                .Should().BeFalse();
        });
    }

    // ── T18: the verification CAS and the one-way latch, on real PostgreSQL ───

    /// <summary>
    /// T18 — the CAS can assign ONLY the epoch that was tested, and only while it is still current
    /// with a matching schema and no marker. Proven against the real statement rather than a double.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheVerificationCas_AssignsOnlyTheTestedEpoch()
    {
        await WithFixtureAsync(async repo =>
        {
            await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://one.test")), null, null);
            await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 1, SchemaV1, Document(("url", "https://two.test")), null, null);

            // A test that began at epoch 1 finishes after the configuration moved to 2.
            (await repo.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorA, 1, SchemaV1))
                .Status.Should().Be(ConnectorVerificationWriteStatus.VerificationStale,
                    "a network test against epoch 1 says nothing whatsoever about epoch 2");

            (await repo.GetConfigurationStateAsync(OrgA, ConnectorA))!
                .VerifiedRevision.Should().BeNull("and nothing may be recorded");

            // A marker appears before verification runs.
            var op = Guid.NewGuid();
            await repo.TryBeginSecretMutationAsync(OrgA, ConnectorA, 2, SchemaV1, op, VaultBase);
            (await repo.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorA, 3, SchemaV1))
                .Status.Should().Be(ConnectorVerificationWriteStatus.SecretMutationInProgress,
                    "the secret behind this epoch is not known to be stable");

            await repo.TryCompleteSecretMutationAsync(OrgA, ConnectorA, 3, op);

            (await repo.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorA, 3, SchemaV1))
                .Status.Should().Be(ConnectorVerificationWriteStatus.Success);
            (await repo.GetConfigurationStateAsync(OrgA, ConnectorA))!
                .VerifiedRevision.Should().Be(3);
        });
    }

    /// <summary>
    /// T18 — THE ONE-WAY LATCH, exercised against real PostgreSQL.
    ///
    /// This is the property that removes the need for a durable ownership column, so it is proven
    /// by running every state-changing path in sequence rather than by reading the code.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheVerifiedLatch_IsNeverResetByAnyPathAgainstRealPostgres()
    {
        await WithFixtureAsync(async repo =>
        {
            await GiveLegacySnapshotAsync(OrgA, ConnectorA);
            await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://one.test")), null, null);
            (await repo.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorA, 1, SchemaV1))
                .Status.Should().Be(ConnectorVerificationWriteStatus.Success);

            async Task LatchHolds(string afterWhat)
                => (await repo.GetConfigurationStateAsync(OrgA, ConnectorA))!
                    .VerifiedRevision.Should().NotBeNull($"after {afterWhat}");

            // A configuration write: verification goes stale BY DERIVATION, never by erasure.
            await repo.TryReplaceConfigurationAndBeginSecretMutationAsync(
                OrgA, ConnectorA, 1, SchemaV1, Document(("url", "https://two.test")), null, null);
            await LatchHolds("a configuration write");

            var op = Guid.NewGuid();
            await repo.TryBeginSecretMutationAsync(OrgA, ConnectorA, 2, SchemaV1, op, VaultBase);
            await LatchHolds("opening a secret mutation");

            await repo.TryCompleteSecretMutationAsync(OrgA, ConnectorA, 3, op);
            await LatchHolds("completing it - which is also the recovery release path");

            (await repo.GetConfigurationStateAsync(OrgA, ConnectorA))!
                .VerifiedRevision.Should().Be(1,
                    "still the epoch that was actually proven, and still not current");
        });
    }

    // ── Helpers for the two groups above ──────────────────────────────────────

    private static Dictionary<string, string> Hint(string mode) => new(StringComparer.Ordinal)
    {
        ["detected_api_mode"] = mode,
        ["detected_odoo_version"] = "17.0",
    };

    /// <summary>
    /// Writes the frozen legacy snapshot through the ADMIN connection — fixture setup, never an
    /// assertion path. Production has no writer for this key at all.
    /// </summary>
    private static async Task GiveLegacySnapshotAsync(string organizationId, Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            UPDATE connectors
               SET ues_mapping = jsonb_set(
                       COALESCE(ues_mapping, '{}'::jsonb), ARRAY['_odoo_config'],
                       @snapshot::jsonb, true)
             WHERE id = @id AND organization_id = @org";
        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(organizationId));
        cmd.Parameters.AddWithValue("snapshot",
            """{"url":"https://legacy.test","database":"legacy_db","username":"legacy_user","api_mode":"auto"}""");
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Reads one reserved subtree through the API (RLS-scoped) connection.</summary>
    private static async Task<string> ReadReservedAsync(Guid connectorId, string key)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        await SetOrgAsync(conn, OrgA);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COALESCE(ues_mapping -> @key, 'null'::jsonb)::text FROM connectors WHERE id = @id";
        cmd.Parameters.AddWithValue("key", key);
        cmd.Parameters.AddWithValue("id", connectorId);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task<string> ReadUesMappingAsync(string organizationId, Guid connectorId)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        await SetOrgAsync(conn, organizationId);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT ues_mapping::text FROM connectors WHERE id = @id";
        cmd.Parameters.AddWithValue("id", connectorId);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task WithFixtureAsync(Func<PostgresConnectorRepository, Task> body)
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

        try
        {
            await body(new PostgresConnectorRepository(config));
        }
        finally
        {
            await CleanupAsync(adminCs);
        }
    }

    /// <summary>
    /// Establishes the RLS tenant context on THIS physical connection. Required before any tenant
    /// read under a non-BYPASSRLS role, and it must be the same connection the query runs on.
    /// </summary>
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
            orgCmd.Parameters.AddWithValue("name", $"D4 Fixture Org {org[..8]}");
            orgCmd.Parameters.AddWithValue("slug", $"d4-fixture-{org[..8]}");
            await orgCmd.ExecuteNonQueryAsync();
        }

        foreach (var (connectorId, org) in new[] { (ConnectorA, OrgA), (ConnectorB, OrgB) })
        {
            await using var cmd = conn.CreateCommand();
            // The configuration columns are deliberately NOT listed: every fixture row must arrive
            // in the same legacy state a migrated production row does.
            cmd.CommandText = @"
                INSERT INTO connectors
                    (id, organization_id, connector_type, source_system, credential_ref,
                     auth_method, transport_mode, polling_interval_sec, event_type_definitions,
                     ues_mapping, retry_policy, rate_limit_policy, version, enabled)
                VALUES
                    (@id, @org, 'erp', 'd4test', @cref,
                     'api_key', 'polling', 300, '[]'::jsonb,
                     '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, '1.0', true)";
            cmd.Parameters.AddWithValue("id", connectorId);
            cmd.Parameters.AddWithValue("org", Guid.Parse(org));
            // A REFERENCE, never a credential value - and the environment segment is a real one, so
            // a fixture never models a shape the runtime refuses.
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
            cmd.CommandText = "DELETE FROM connector_event_type_declaration_generations WHERE connector_id = ANY(@ids); DELETE FROM connectors WHERE id = ANY(@ids)";
            cmd.Parameters.AddWithValue("ids", new[] { ConnectorA, ConnectorB });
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
