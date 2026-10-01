using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Npgsql;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Phase D2 — real-PostgreSQL proof of the configuration compare-and-set semantics, executed as the
/// ACTUAL non-superuser, non-BYPASSRLS orqentra_api role.
///
/// WHY NONE OF THIS CAN BE PROVEN IN MEMORY
///
/// The entire mechanism is a WHERE clause. An in-memory double would have to reimplement the CAS to
/// be testable, at which point it proves that the reimplementation works — not that the SQL does.
/// The stale-verification race in particular has no in-memory analogue at all: it exists precisely
/// because a network round trip elapses between reading an epoch and acting on it, and only a real
/// row with real concurrency can demonstrate that the database refuses the write.
///
/// Every isolation assertion is paired with a POSITIVE CONTROL proving the target row genuinely
/// exists under its own tenant. Without that, an empty table satisfies every "cannot see" claim in
/// this file and the suite proves nothing.
///
/// Runs only against the disposable RLS test database, via the same environment guard as the rest
/// of the harness. Connection strings are never echoed.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class ConnectorConfigurationCasRlsTests
{
    // Stable UUIDs that collide with nothing in any environment, including the other RLS suites.
    private const string OrgA = "d2a1d2a1-0000-4000-8000-0000000000a1";
    private const string OrgB = "d2b2d2b2-0000-4000-8000-0000000000b2";
    private static readonly Guid ConnectorA = new("d2c1d2c1-0000-4000-8000-0000000000a1");
    private static readonly Guid ConnectorB = new("d2c2d2c2-0000-4000-8000-0000000000b2");
    private static readonly Guid MissingConnector = new("d2ffffff-0000-4000-8000-00000000ffff");

    private const int SchemaV1 = 1;

    /// <summary>
    /// A stand-in Vault base version for these PostgreSQL-only suites: they prove the SQL
    /// coordination, while the Vault half of the fence is proven in the recovery and Vault-harness
    /// suites. Non-zero so the "0 means the path never existed" case stays distinguishable.
    /// </summary>
    private const long VaultBase = 7;

    // ── Role posture ──────────────────────────────────────────────────────────

    [RequiresRlsTestDatabaseFact]
    public async Task TheHarnessRole_IsGenuinelySubjectToRowLevelSecurity()
    {
        // If this fails, every other test in this file is vacuous: a BYPASSRLS role would pass all
        // of them while proving nothing about tenant isolation.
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

    // ── Read ──────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task FreshlyMigratedConnector_ReadsBackAsLegacyNotAdopted()
    {
        await WithFixtureAsync(async repo =>
        {
            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);

            state.Should().NotBeNull();
            state!.Configuration.Values.Should().BeEmpty();
            state.SchemaVersion.Should().BeNull("V035 must not claim any adapter schema was adopted");
            state.Revision.Should().Be(0);
            state.VerifiedRevision.Should().BeNull("NULL means unverified; 0 is a real epoch value");

            state.HasGenericConfiguration.Should().BeFalse();
            state.IsCurrentRevisionVerified.Should().BeFalse();
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task GetConfigurationState_ReturnsNullForAnotherTenantsConnector()
    {
        await WithFixtureAsync(async repo =>
        {
            // POSITIVE CONTROL first: org B's connector genuinely exists under org B.
            (await repo.GetConfigurationStateAsync(OrgB, ConnectorB)).Should().NotBeNull(
                "the fixture row must exist, or the isolation assertion below proves nothing");

            (await repo.GetConfigurationStateAsync(OrgA, ConnectorB)).Should().BeNull(
                "another tenant's connector must be indistinguishable from one that does not exist");

            (await repo.GetConfigurationStateAsync(OrgA, MissingConnector)).Should().BeNull();
        });
    }

    // ── Configuration write CAS ───────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ReplaceWithTheCurrentEpoch_SucceedsAndAdvancesIt()
    {
        await WithFixtureAsync(async repo =>
        {
            var document = Document(("url", "https://odoo.example.com"), ("database", "main"));

            var outcome = await repo.TryReplaceConfigurationAsync(
                OrgA, ConnectorA, expectedRevision: 0, SchemaV1, document);

            outcome.Status.Should().Be(ConnectorConfigurationWriteStatus.Success);
            outcome.PreviousRevision.Should().Be(0);
            outcome.NewRevision.Should().Be(1, "first adoption moves the epoch 0 -> 1");

            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.Revision.Should().Be(1);
            state.SchemaVersion.Should().Be(SchemaV1);
            state.HasGenericConfiguration.Should().BeTrue();
            state.Configuration.Values["url"].StringValue.Should().Be("https://odoo.example.com");
            state.Configuration.Values["database"].StringValue.Should().Be("main");
            state.VerifiedRevision.Should().BeNull("adoption is not verification");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ReplaceWithAStaleEpoch_ConflictsAndChangesNothing()
    {
        await WithFixtureAsync(async repo =>
        {
            await repo.TryReplaceConfigurationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("database", "first")));

            // A second administrator still holding the epoch they read before the first write.
            var outcome = await repo.TryReplaceConfigurationAsync(
                OrgA, ConnectorA, expectedRevision: 0, SchemaV1, Document(("database", "second")));

            outcome.Status.Should().Be(ConnectorConfigurationWriteStatus.RevisionConflict);
            outcome.NewRevision.Should().BeNull();
            outcome.ObservedRevision.Should().Be(1);

            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.Revision.Should().Be(1, "a conflicted write must not advance the epoch");
            state.Configuration.Values["database"].StringValue.Should().Be("first",
                "the first writer's value must survive; silently overwriting it is the lost update " +
                "this design exists to prevent");
        });
    }

    /// <summary>
    /// THE LOST-UPDATE PROOF. Two administrators submit from the same observed epoch at the same
    /// moment. Exactly one may win, and the epoch must land on N+1 — never N+2, which would mean
    /// both writes applied and one silently overwrote the other.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task ConcurrentWritesFromTheSameEpoch_ApplyExactlyOnce()
    {
        await WithFixtureAsync(async repo =>
        {
            await repo.TryReplaceConfigurationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("database", "base")));

            var both = await Task.WhenAll(
                repo.TryReplaceConfigurationAsync(
                    OrgA, ConnectorA, expectedRevision: 1, SchemaV1, Document(("database", "alice"))),
                repo.TryReplaceConfigurationAsync(
                    OrgA, ConnectorA, expectedRevision: 1, SchemaV1, Document(("database", "bob"))));

            both.Count(o => o.Status == ConnectorConfigurationWriteStatus.Success)
                .Should().Be(1, "exactly one writer may win");
            both.Count(o => o.Status == ConnectorConfigurationWriteStatus.RevisionConflict)
                .Should().Be(1, "the loser must be told, not silently discarded");

            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.Revision.Should().Be(2,
                "one write applied, so the epoch is 2 — a value of 3 would mean both applied and " +
                "one overwrote the other");

            var winner = both.Single(o => o.IsSuccess);
            winner.NewRevision.Should().Be(2);
            state.Configuration.Values["database"].StringValue.Should().BeOneOf("alice", "bob");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ReplaceOnAnotherTenantsConnector_IsNotFoundAndLeavesItUntouched()
    {
        await WithFixtureAsync(async repo =>
        {
            // POSITIVE CONTROL: org B's connector exists and is writable BY ORG B.
            (await repo.TryReplaceConfigurationAsync(
                OrgB, ConnectorB, 0, SchemaV1, Document(("database", "b-owned")))).IsSuccess
                .Should().BeTrue("the cross-tenant assertion below is meaningless if the row is unwritable anyway");

            var outcome = await repo.TryReplaceConfigurationAsync(
                OrgA, ConnectorB, expectedRevision: 1, SchemaV1, Document(("database", "stolen")));

            outcome.Status.Should().Be(ConnectorConfigurationWriteStatus.NotFound);
            outcome.ObservedRevision.Should().BeNull(
                "a cross-tenant caller must not learn another organization's epoch");

            var victim = await repo.GetConfigurationStateAsync(OrgB, ConnectorB);
            victim!.Revision.Should().Be(1, "org A must not have advanced org B's epoch");
            victim.Configuration.Values["database"].StringValue.Should().Be("b-owned");
        });
    }

    // ── Verification CAS ──────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task VerifyingTheCurrentEpoch_RecordsExactlyThatEpoch()
    {
        await WithFixtureAsync(async repo =>
        {
            await repo.TryReplaceConfigurationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("database", "main")));

            var outcome = await repo.TryMarkConfigurationVerifiedAsync(
                OrgA, ConnectorA, expectedRevision: 1, expectedSchemaVersion: SchemaV1);

            outcome.Status.Should().Be(ConnectorVerificationWriteStatus.Success);
            outcome.VerifiedRevision.Should().Be(1);

            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.VerifiedRevision.Should().Be(1);
            state.IsCurrentRevisionVerified.Should().BeTrue();
        });
    }

    /// <summary>
    /// THE STALE-VERIFICATION RACE, end to end and in order.
    ///
    ///     epoch 7 -> test-connection starts
    ///             -> configuration changes, epoch becomes 8
    ///             -> the old (epoch-7) test succeeds
    ///             -> the write MUST NOT record 8
    ///
    /// A network test performed against epoch 7 certifies epoch 7 and nothing else. The result is
    /// discarded, NOT retried against 8.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task AVerificationThatOutlivedItsEpoch_IsRefusedAndCertifiesNothing()
    {
        await WithFixtureAsync(async repo =>
        {
            // Reach an epoch of 7 the way real writes would.
            for (var i = 0; i < 7; i++)
            {
                var applied = await repo.TryReplaceConfigurationAsync(
                    OrgA, ConnectorA, expectedRevision: i, SchemaV1,
                    Document(("database", $"main-{i}")));
                applied.IsSuccess.Should().BeTrue();
            }

            var beforeTest = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            beforeTest!.Revision.Should().Be(7);

            // ── the test-connection captures epoch 7 and begins its network round trip ──
            const long testedEpoch = 7;

            // ── meanwhile, the configuration changes ──
            var change = await repo.TryReplaceConfigurationAsync(
                OrgA, ConnectorA, expectedRevision: 7, SchemaV1, Document(("database", "changed")));
            change.NewRevision.Should().Be(8);

            // ── the old test now returns SUCCESS and tries to record itself ──
            var outcome = await repo.TryMarkConfigurationVerifiedAsync(
                OrgA, ConnectorA, expectedRevision: testedEpoch, expectedSchemaVersion: SchemaV1);

            outcome.Status.Should().Be(ConnectorVerificationWriteStatus.VerificationStale);
            outcome.VerifiedRevision.Should().BeNull();

            var after = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            after!.VerifiedRevision.Should().NotBe(8,
                "epoch 8 was never tested; recording it would be a false claim of verification");
            after.VerifiedRevision.Should().BeNull(
                "nothing had been verified before, and a stale result adds nothing");
            after.Revision.Should().Be(8);
            after.IsCurrentRevisionVerified.Should().BeFalse();
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task ConfigurationChange_KeepsVerificationHistoryButMakesItStale()
    {
        await WithFixtureAsync(async repo =>
        {
            for (var i = 0; i < 10; i++)
                await repo.TryReplaceConfigurationAsync(
                    OrgA, ConnectorA, i, SchemaV1, Document(("database", $"v{i}")));

            (await repo.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorA, 10, SchemaV1))
                .IsSuccess.Should().BeTrue();

            var verified = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            verified!.IsCurrentRevisionVerified.Should().BeTrue();

            await repo.TryReplaceConfigurationAsync(
                OrgA, ConnectorA, 10, SchemaV1, Document(("database", "v10")));

            var after = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            after!.Revision.Should().Be(11);
            after.VerifiedRevision.Should().Be(10,
                "the record of what was last proven good must survive; clearing it to NULL would " +
                "destroy useful knowledge for no gain");
            after.IsCurrentRevisionVerified.Should().BeFalse(
                "10 == 11 is false, so verification goes stale by derivation rather than by erasure");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task VerifyingAnotherTenantsConnector_IsNotFoundAndLeavesItUnverified()
    {
        await WithFixtureAsync(async repo =>
        {
            // POSITIVE CONTROL: the row exists and org B can verify it.
            await repo.TryReplaceConfigurationAsync(OrgB, ConnectorB, 0, SchemaV1, Document(("database", "b")));

            var outcome = await repo.TryMarkConfigurationVerifiedAsync(
                OrgA, ConnectorB, expectedRevision: 1, expectedSchemaVersion: SchemaV1);

            outcome.Status.Should().Be(ConnectorVerificationWriteStatus.NotFound);
            outcome.ObservedRevision.Should().BeNull();

            (await repo.GetConfigurationStateAsync(OrgB, ConnectorB))!.VerifiedRevision
                .Should().BeNull("org A must not be able to certify org B's connector");

            // And org B genuinely can — proving the refusal above was isolation, not impossibility.
            (await repo.TryMarkConfigurationVerifiedAsync(OrgB, ConnectorB, 1, SchemaV1))
                .IsSuccess.Should().BeTrue();
        });
    }

    // ── Secret-only epoch advance ─────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task SecretOnlyAdvance_MovesTheEpochWithoutTouchingTheDocument()
    {
        await WithFixtureAsync(async repo =>
        {
            await repo.TryReplaceConfigurationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://odoo.example.com")));
            (await repo.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorA, 1, SchemaV1))
                .IsSuccess.Should().BeTrue();

            var before = await ReadRawConfigurationJsonAsync(OrgA, ConnectorA);

            var operationId = Guid.NewGuid();
            var outcome = await repo.TryBeginSecretMutationAsync(
                OrgA, ConnectorA, expectedRevision: 1, expectedSchemaVersion: SchemaV1, operationId, VaultBase);

            outcome.Status.Should().Be(ConnectorConfigurationWriteStatus.Success);
            outcome.NewRevision.Should().Be(2);

            (await repo.TryCompleteSecretMutationAsync(OrgA, ConnectorA, 2, operationId))
                .IsSuccess.Should().BeTrue();

            var after = await ReadRawConfigurationJsonAsync(OrgA, ConnectorA);
            after.Should().Be(before,
                "a credential change alters the effective configuration without altering one " +
                "character of this JSON — which is exactly why the epoch, not the document, is the " +
                "change token");

            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.VerifiedRevision.Should().Be(1, "verification history is retained");
            state.IsCurrentRevisionVerified.Should().BeFalse(
                "a secret change MUST invalidate the current verification — this is the property " +
                "the D3 ordering depends on");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task SecretOnlyAdvance_RespectsTenancyAndTheExpectedEpoch()
    {
        await WithFixtureAsync(async repo =>
        {
            await repo.TryReplaceConfigurationAsync(OrgA, ConnectorA, 0, SchemaV1, Document(("database", "a")));

            (await repo.TryBeginSecretMutationAsync(OrgA, ConnectorA, 0, SchemaV1, Guid.NewGuid(), VaultBase))
                .Status.Should().Be(ConnectorConfigurationWriteStatus.RevisionConflict);

            (await repo.TryBeginSecretMutationAsync(OrgB, ConnectorA, 1, SchemaV1, Guid.NewGuid(), VaultBase))
                .Status.Should().Be(ConnectorConfigurationWriteStatus.NotFound);

            (await repo.GetConfigurationStateAsync(OrgA, ConnectorA))!.Revision.Should().Be(1);
        });
    }

    // ── Database-level refusals, as the runtime role ──────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task PostgresRefusesAVerifiedEpochGreaterThanTheCurrentOne()
    {
        await WithFixtureAsync(async repo =>
        {
            await repo.TryReplaceConfigurationAsync(OrgA, ConnectorA, 0, SchemaV1, Document(("database", "a")));

            // Bypassing the repository on purpose: this proves the DATABASE refuses it, not that
            // the application declines to ask.
            var act = () => RawUpdateAsync(OrgA, ConnectorA,
                "verified_configuration_revision = 99");

            (await act.Should().ThrowAsync<PostgresException>())
                .Which.ConstraintName.Should().Be("connectors_verified_revision_range");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task PostgresRefusesAConfigurationDocumentThatIsNotAnObject()
    {
        await WithFixtureAsync(async _ =>
        {
            foreach (var bad in new[] { "'[]'::jsonb", "'null'::jsonb", "'42'::jsonb", "'\"x\"'::jsonb" })
            {
                var act = () => RawUpdateAsync(OrgA, ConnectorA, $"configuration = {bad}");

                (await act.Should().ThrowAsync<PostgresException>($"{bad} is not a JSON object"))
                    .Which.ConstraintName.Should().Be("connectors_configuration_is_object");
            }
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task PostgresRefusesAnAdoptedEpochWithoutASchemaVersion()
    {
        await WithFixtureAsync(async _ =>
        {
            var act = () => RawUpdateAsync(OrgA, ConnectorA,
                "configuration_revision = 3, configuration_schema_version = NULL");

            (await act.Should().ThrowAsync<PostgresException>())
                .Which.ConstraintName.Should().Be("connectors_configuration_revision_has_schema");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task PostgresRefusesANonEmptyDocumentWithoutASchemaVersion()
    {
        await WithFixtureAsync(async _ =>
        {
            // Even at epoch 0 — non-authoritative — a populated document with no schema version is
            // uninterpretable, because nothing records which definition produced those keys.
            var act = () => RawUpdateAsync(OrgA, ConnectorA,
                "configuration = '{\"url\":\"https://x.test\"}'::jsonb, " +
                "configuration_schema_version = NULL");

            (await act.Should().ThrowAsync<PostgresException>())
                .Which.ConstraintName.Should().Be("connectors_configuration_without_schema_is_empty");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task PostgresPermitsTheApprovedShadowState()
    {
        await WithFixtureAsync(async repo =>
        {
            // {...} / schema 1 / revision 0 — populated, interpretable, NOT yet authoritative.
            // This is the D5 read-comparison shape, and it is exactly what the rejected
            // biconditional would have made impossible.
            await RawUpdateAsync(OrgA, ConnectorA,
                "configuration = '{\"url\":\"https://shadow.test\"}'::jsonb, " +
                "configuration_schema_version = 1");

            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.Revision.Should().Be(0);
            state.SchemaVersion.Should().Be(1);
            state.HasGenericConfiguration.Should().BeFalse(
                "a shadow document is populated but not authoritative");
            state.Configuration.Values["url"].StringValue.Should().Be("https://shadow.test");
        });
    }

    // ── Tenant context handling ───────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task WithNoTenantContext_TheConfigurationColumnsAreInvisible()
    {
        await WithFixtureAsync(async _ =>
        {
            await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
            await conn.OpenAsync();

            // Deliberately no set_config: the NULLIF-based policy yields NULL -> zero rows.
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT count(*) FROM connectors
                 WHERE id = ANY(@ids)
                   AND configuration_revision IS NOT NULL";
            cmd.Parameters.AddWithValue("ids", new[] { ConnectorA, ConnectorB });

            ((long)(await cmd.ExecuteScalarAsync())!).Should().Be(0,
                "a missing tenant context must fail closed, including for the new columns — RLS " +
                "protects the ROW, so it covers every column on it");
        });
    }

    [RequiresBothRlsConnectionsFact]
    public async Task SwitchingTenantsAcrossPooledConnections_LeaksNothing()
    {
        await WithFixtureAsync(async repo =>
        {
            await repo.TryReplaceConfigurationAsync(OrgA, ConnectorA, 0, SchemaV1, Document(("database", "a-only")));
            await repo.TryReplaceConfigurationAsync(OrgB, ConnectorB, 0, SchemaV1, Document(("database", "b-only")));

            // Interleave the two tenants repeatedly over the shared pool. If a SET leaked across a
            // connection return, one of these would eventually see the other tenant's row.
            for (var i = 0; i < 6; i++)
            {
                (await repo.GetConfigurationStateAsync(OrgA, ConnectorB)).Should().BeNull();
                (await repo.GetConfigurationStateAsync(OrgB, ConnectorA)).Should().BeNull();

                (await repo.GetConfigurationStateAsync(OrgA, ConnectorA))!
                    .Configuration.Values["database"].StringValue.Should().Be("a-only");
                (await repo.GetConfigurationStateAsync(OrgB, ConnectorB))!
                    .Configuration.Values["database"].StringValue.Should().Be("b-only");
            }

            // And a brand-new connection with NO context set still sees nothing, proving the
            // session variable does not survive the return to the pool.
            await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT count(*) FROM connectors";
            ((long)(await cmd.ExecuteScalarAsync())!).Should().Be(0,
                "a pooled connection must not carry a previous request's tenant context");
        });
    }

    // ── Isolation from the legacy store ───────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ConfigurationCas_NeverReadsOrWritesTheLegacyOdooConfig()
    {
        await WithFixtureAsync(async repo =>
        {
            // Give the fixture a legacy configuration bag, exactly as the real connector has.
            await RawUpdateAsync(OrgA, ConnectorA,
                "ues_mapping = '{\"_odoo_config\":{\"url\":\"https://legacy.test\",\"database\":\"legacy\"}}'::jsonb");

            var legacyBefore = await ReadRawUesMappingAsync(OrgA, ConnectorA);

            await repo.TryReplaceConfigurationAsync(
                OrgA, ConnectorA, 0, SchemaV1, Document(("url", "https://generic.test")));
            await repo.TryMarkConfigurationVerifiedAsync(OrgA, ConnectorA, 1, SchemaV1);
            var legacyOpId = Guid.NewGuid();
            await repo.TryBeginSecretMutationAsync(OrgA, ConnectorA, 1, SchemaV1, legacyOpId, VaultBase);
            await repo.TryCompleteSecretMutationAsync(OrgA, ConnectorA, 2, legacyOpId);

            var legacyAfter = await ReadRawUesMappingAsync(OrgA, ConnectorA);

            legacyAfter.Should().Be(legacyBefore,
                "the two stores must be independent: D2 creates the generic one and leaves the " +
                "legacy one authoritative and byte-identical until the D5 cutover");

            // And the generic store did not inherit the legacy values either.
            var state = await repo.GetConfigurationStateAsync(OrgA, ConnectorA);
            state!.Configuration.Values["url"].StringValue.Should().Be("https://generic.test");
            state.Configuration.Values.Should().NotContainKey("_odoo_config");
        });
    }

    // ── Fixture ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Seeds two tenants with one connector each, runs the body against a repository bound to the
    /// real orqentra_api connection, then removes the fixture. Cleanup runs even on failure so a
    /// broken test cannot poison the next one.
    /// </summary>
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

    private static ConnectorConfigurationDocument Document(params (string Key, string Value)[] pairs)
        => ConnectorConfigurationDocument.Create(pairs.Select(p =>
            new KeyValuePair<string, ConnectorConfigurationValue>(
                p.Key, ConnectorConfigurationValue.FromString(p.Value))));

    /// <summary>Reads the stored jsonb text directly, to prove byte-level stability.</summary>
    private static async Task<string> ReadRawConfigurationJsonAsync(string org, Guid connectorId)
        => await ReadRawColumnAsync(org, connectorId, "configuration");

    private static async Task<string> ReadRawUesMappingAsync(string org, Guid connectorId)
        => await ReadRawColumnAsync(org, connectorId, "ues_mapping");

    private static async Task<string> ReadRawColumnAsync(string org, Guid connectorId, string column)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();
        await SetOrgAsync(conn, org);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            $"SELECT {column}::text FROM connectors WHERE id = @id AND organization_id = @org";
        cmd.Parameters.AddWithValue("id", connectorId);
        cmd.Parameters.AddWithValue("org", Guid.Parse(org));

        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    /// <summary>
    /// A deliberate bypass of the repository, as the real runtime role, used only to prove that
    /// PostgreSQL itself refuses an impossible state rather than the application declining to ask.
    /// </summary>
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
            orgCmd.Parameters.AddWithValue("name", $"D2 Fixture Org {org[..8]}");
            orgCmd.Parameters.AddWithValue("slug", $"d2-fixture-{org[..8]}");
            await orgCmd.ExecuteNonQueryAsync();
        }

        foreach (var (connectorId, org) in new[] { (ConnectorA, OrgA), (ConnectorB, OrgB) })
        {
            await using var cmd = conn.CreateCommand();
            // The four configuration columns are deliberately NOT listed: every fixture row must
            // arrive in the same legacy state a migrated production row does.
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
            // A reference, never a credential value — and this is a disposable test database.
            cmd.Parameters.AddWithValue("cref", $"vault:secret/orqentra/test/organizations/{org}/connectors/{connectorId}");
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
