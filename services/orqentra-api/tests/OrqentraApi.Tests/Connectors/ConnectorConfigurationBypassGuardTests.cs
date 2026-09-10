using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase D2 structural guards — the CONTRACT that makes the compare-and-set design hard to lose.
///
/// The behavioural PostgreSQL suite remains authoritative: only a real database can prove a WHERE
/// clause works. These tests protect something it cannot — that no OTHER code path exists which
/// could write configuration state without going through the CAS at all.
///
/// The specific hazard is the one Phase D0 already had to close once for `_odoo_config`: a generic
/// connector update that writes every mapped column will happily flatten anything it was not told
/// about. If the four configuration columns joined ConnectorRecord, `PUT /v1/connectors/{id}` would
/// silently reset a connector's epoch and verification state on every unrelated edit, and every
/// concurrency guarantee below it would become decorative.
/// </summary>
public sealed class ConnectorConfigurationBypassGuardTests
{
    private static readonly string[] ConfigurationColumns =
    [
        "configuration",
        "configuration_schema_version",
        "configuration_revision",
        "verified_configuration_revision",
    ];

    /// <summary>
    /// The subset safe to grep for across ORDINARY source files. "configuration" alone is an
    /// everyday English word and a common identifier (<c>IConfiguration configuration</c>), so
    /// scanning for it produces false positives that would have to be excused one by one until the
    /// guard means nothing. These three are unmistakable: nothing spells them by accident.
    /// </summary>
    private static readonly string[] UnmistakableConfigurationIdentifiers =
    [
        "configuration_schema_version",
        "configuration_revision",
        "verified_configuration_revision",
        "IConnectorConfigurationRepository",
        "ConnectorConfigurationState",
    ];

    // ── ConnectorRecord must stay clean ───────────────────────────────────────

    [Fact]
    public void ConnectorRecord_HasNoneOfTheConfigurationPersistenceProperties()
    {
        var forbidden = new[]
        {
            "Configuration", "ConfigurationSchemaVersion", "SchemaVersion",
            "ConfigurationRevision", "Revision",
            "VerifiedConfigurationRevision", "VerifiedRevision",
        };

        var present = typeof(ConnectorRecord)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .Where(name => forbidden.Contains(name, StringComparer.Ordinal))
            .ToList();

        present.Should().BeEmpty(
            "configuration state must be unreachable from ordinary connector CRUD; the moment it " +
            "lives on ConnectorRecord, UpdateAsync can overwrite it");
    }

    [Fact]
    public void ConnectorRecord_CannotCarryAConfigurationDocumentUnderAnyName()
    {
        // A rename would defeat the name-based check above; the type is the thing that matters.
        var offenders = typeof(ConnectorRecord)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(ConnectorConfigurationDocument)
                     || p.PropertyType == typeof(ConnectorConfigurationState))
            .Select(p => p.Name)
            .ToList();

        offenders.Should().BeEmpty();
    }

    // ── The CRUD SQL must not name the configuration columns ──────────────────

    [Fact]
    public void OrdinaryConnectorCrudSql_NeverMentionsAConfigurationColumn()
    {
        var source = StripComments(ReadSource("src/OrqentraApi/Connectors/PostgresConnectorRepository.cs"));

        // The CAS statements legitimately name every one of these, so the check is scoped to the
        // CRUD half of the file: everything before the configuration region begins.
        var boundary = source.IndexOf("IConnectorConfigurationRepository", StringComparison.Ordinal);
        boundary.Should().BeGreaterThan(0, "the configuration region must be locatable");

        // Skip past the class declaration's own interface list to the region marker.
        var regionStart = source.IndexOf("GetConfigurationStateAsync", StringComparison.Ordinal);
        regionStart.Should().BeGreaterThan(0);

        var crudHalf = source[..regionStart];

        foreach (var column in ConfigurationColumns)
        {
            crudHalf.Should().NotContain(column,
                $"CreateAsync/UpdateAsync/SelectBase/BindAll/MapRow must not reference {column}; " +
                "generic connector CRUD is required to be structurally incapable of touching " +
                "configuration state");
        }
    }

    [Fact]
    public void ConnectorResponseDto_DoesNotExposeConfigurationState()
    {
        var source = StripComments(ReadSource("src/OrqentraApi/Connectors/Dto/ConnectorResponse.cs"));

        foreach (var column in ConfigurationColumns)
            source.Should().NotContain(column,
                "D2 is persistence only; exposing configuration state over HTTP is D4");
    }

    // ── No arbitrary revision assignment anywhere ─────────────────────────────

    [Fact]
    public void NoRepositoryMethod_AcceptsACallerChosenRevisionToStore()
    {
        // Callers supply the revision they EXPECT; PostgreSQL decides the next one. A parameter
        // named newRevision/nextRevision/revision would mean somebody can pick.
        var forbidden = new[] { "newrevision", "nextrevision", "revision", "setrevision" };

        foreach (var method in typeof(IConnectorConfigurationRepository).GetMethods())
        {
            foreach (var p in method.GetParameters())
            {
                var name = p.Name!.ToLowerInvariant();
                forbidden.Should().NotContain(name,
                    $"{method.Name}'s '{p.Name}' would let a caller choose an epoch; only " +
                    "expectedRevision is legitimate, and PostgreSQL computes the rest");
            }
        }
    }

    [Fact]
    public void NoSetRevisionStyleMethod_ExistsOnTheConfigurationRepository()
    {
        var offenders = typeof(IConnectorConfigurationRepository).GetMethods()
            .Select(m => m.Name)
            .Where(n => n.Contains("SetRevision", StringComparison.OrdinalIgnoreCase)
                     || n.Contains("SetConfigurationRevision", StringComparison.OrdinalIgnoreCase)
                     || n.Contains("ForceVerified", StringComparison.OrdinalIgnoreCase))
            .ToList();

        offenders.Should().BeEmpty();
    }

    [Fact]
    public void EveryConfigurationRepositoryMethod_RequiresAnOrganizationId()
    {
        foreach (var method in typeof(IConnectorConfigurationRepository).GetMethods())
        {
            var org = method.GetParameters().SingleOrDefault(p => p.Name == "organizationId");

            org.Should().NotBeNull(
                $"{method.Name} must be tenant-scoped; there is no connectorId-only overload");
            org!.HasDefaultValue.Should().BeFalse(
                $"{method.Name}'s organizationId must not be optional — a default is omission by " +
                "another name");
        }
    }

    // ── The epoch is only ever incremented by PostgreSQL ──────────────────────

    [Fact]
    public void ApplicationCode_NeverAssignsConfigurationRevisionItself()
    {
        var source = StripComments(ReadSource("src/OrqentraApi/Connectors/PostgresConnectorRepository.cs"));

        // The one legitimate form is PostgreSQL computing it inside the CAS.
        var increments = Regex.Matches(
            source, @"configuration_revision\s*=\s*[^@\r\n]*?configuration_revision\s*\+\s*1");
        increments.Count.Should().Be(3,
            "exactly THREE statements advance the epoch — the D2 configuration replace, the D3 " +
            "secret-only advance, and the D4 combined write that carries a document AND a marker " +
            "in one epoch. The verification CAS deliberately does not, because recording a " +
            "verification is not a configuration change");

        // A parameterised assignment would mean the value came from application memory.
        Regex.Matches(source, @"SET\s+configuration_revision\s*=\s*@").Should().BeEmpty(
            "an epoch supplied as a parameter is an epoch chosen by a caller");
    }

    [Fact]
    public void VerifiedRevision_IsWrittenOnlyByTheVerificationCas()
    {
        var source = StripComments(ReadSource("src/OrqentraApi/Connectors/PostgresConnectorRepository.cs"));

        var assignments = Regex.Matches(source, @"verified_configuration_revision\s*=\s*@(\w+)");
        assignments.Count.Should().Be(1,
            "exactly one statement may write the verified epoch, and it may only ever assign the " +
            "revision that was actually tested");

        assignments[0].Groups[1].Value.Should().Be("expected_revision",
            "the verification CAS must assign the TESTED epoch, never the current one — assigning " +
            "the current revision is precisely the race this design exists to prevent");

        // The SQL-computed forms would be that same mistake, written two other ways.
        source.Should().NotContain("verified_configuration_revision = c.configuration_revision")
              .And.NotContain("verified_configuration_revision = configuration_revision",
                  "assigning the CURRENT epoch would certify a configuration nobody tested");
    }

    [Fact]
    public void TheConfigurationWriteCas_DoesNotTouchVerifiedRevision()
    {
        var source = StripComments(ReadSource("src/OrqentraApi/Connectors/PostgresConnectorRepository.cs"));

        var replaceStart = source.IndexOf("TryReplaceConfigurationAsync", StringComparison.Ordinal);
        var replaceEnd   = source.IndexOf("TryBeginSecretMutationAsync", StringComparison.Ordinal);
        replaceStart.Should().BeGreaterThan(0);
        replaceEnd.Should().BeGreaterThan(replaceStart);

        source[replaceStart..replaceEnd].Should().NotContain("verified_configuration_revision",
            "a configuration write must leave the verified epoch alone so verification goes stale " +
            "by derivation; clearing it would destroy the record of what was last proven good");
    }

    // ── The CAS is isolated from the legacy store and from Vault ──────────────

    [Fact]
    public void NoConfigurationCasPath_TouchesTheLegacyOdooConfigKey()
    {
        var source = StripComments(ReadSource("src/OrqentraApi/Connectors/PostgresConnectorRepository.cs"));

        // D5-B CHANGES WHAT THIS GUARDS, NOT WHY.
        //
        // The original rule was "the CAS must not touch the legacy store", and its purpose was to
        // prevent TWO WRITABLE CONFIGURATION STORES. That purpose is unchanged and is now enforced
        // more strongly: the legacy snapshot has ZERO production writers at all.
        //
        // The repository does now NAME the key, because ownership derivation needs the snapshot's
        // PRESENCE and must read it in the SAME statement as the four durable columns — reading
        // them apart would derive ownership across a row-version boundary. That is a READ.
        source.Should().NotContain("ues_mapping[\"_odoo_config\"] =",
            "the repository may READ the legacy snapshot for ownership derivation, but nothing may " +
            "write it: a writable rollback artifact is a second source of truth");

        source.Should().Contain("ues_mapping -> '_odoo_config'",
            "and the read must be part of the single-statement ownership read, not a second query");
    }

    [Fact]
    public void NoConfigurationPersistenceFile_ReferencesVaultOrSecretStorage()
    {
        var files = new[]
        {
            "src/OrqentraApi/Connectors/IConnectorConfigurationRepository.cs",
            "src/OrqentraApi/Connectors/Framework/Configuration/ConnectorConfigurationJson.cs",
            "src/OrqentraApi/Connectors/Framework/Configuration/ConnectorConfigurationState.cs",
            "src/OrqentraApi/Connectors/Framework/Configuration/ConnectorConfigurationWriteOutcome.cs",
        };

        foreach (var file in files)
        {
            var code = StripComments(ReadSource(file));
            code.Should().NotContain("ISecretStore").And.NotContain("VaultSecretStore")
                .And.NotContain("credential_ref",
                    $"{file} must not reach secret storage — secret routing is D3, and D2 writes " +
                    "no Vault");
        }

        // PostgresConnectorRepository is scanned by REGION, not whole-file: its CRUD half writes
        // credential_ref legitimately and always has. What matters is that the configuration CAS
        // half does not — a Vault reference reaching these statements would mean D3 arrived early.
        var repo = StripComments(ReadSource("src/OrqentraApi/Connectors/PostgresConnectorRepository.cs"));
        var casRegion = repo[repo.IndexOf("GetConfigurationStateAsync", StringComparison.Ordinal)..];

        // The CAS statements themselves still touch no secret storage. The ownership READ added
        // in D5-B does SELECT credential_ref — deliberately, because the resolver must decide
        // eligibility from one row version and a second lookup for the reference would reintroduce
        // exactly the split-read this guard exists to prevent. It selects the REFERENCE, never a
        // secret, and still reaches no secret store.
        casRegion.Should().NotContain("ISecretStore").And.NotContain("VaultSecretStore",
            "the configuration statements must never reach the credential STORE; routing secrets " +
            "is D3's job and belongs nowhere near a compare-and-set");
    }

    [Fact]
    public void NoOdooRuntimeFile_ConsumesTheNewConfigurationColumnsYet()
    {
        var odooDir = Path.Combine(RepoRoot(), "src/OrqentraApi/Connectors/Odoo");

        var consumers = Directory
            .EnumerateFiles(odooDir, "*.cs", SearchOption.AllDirectories)
            .Select(path => (Name: Path.GetFileName(path), Code: StripComments(File.ReadAllText(path))))
            .Where(f => UnmistakableConfigurationIdentifiers
                .Any(c => f.Code.Contains(c, StringComparison.Ordinal)))
            .Select(f => f.Name)
            .ToList();

        // SUPERSEDED BY D5-B, and this is the phase the old comment was waiting for.
        //
        // The rule was "the new persistence must be DORMANT" — correct while no eligibility gate
        // existed, because a consumer would have been reading configuration nothing had proven.
        // D5 built that gate, so consumption is now REQUIRED and constrained instead of forbidden:
        // the resolver decides ownership, and the three Odoo services consume only through it.
        //
        // The replacement guarantee is stronger than dormancy and lives in the behavioural suite
        // (T17): generic execution EXISTS, and is eligible only in GENERIC_ACTIVE.
        // NARROWED AGAIN BY THE TEST-CONNECTION VERIFICATION SLICE.
        //
        // OdooConnectorService used to appear here because it held IConnectorConfigurationRepository
        // to patch runtime hints — which also handed it TryMarkConfigurationVerifiedAsync, an
        // authority it must never exercise. It now takes the one-method IOdooRuntimeHintStore
        // instead, so the live Odoo service can no longer reach the verification CAS at all, and the
        // narrow port is the consumer in its place.
        consumers.Should().BeEquivalentTo(
            new[]
            {
                "OdooExecutionConfigurationResolver.cs",  // owns the eligibility decision
                "OdooLegacyAdoptionService.cs",           // adoption + activation CAS
                "OdooRuntimeHintStore.cs",                // the narrow hint-patch capability
            },
            "generic configuration has a CLOSED set of Odoo consumers, and every one of them goes " +
            "through the ownership resolver rather than reading columns for itself");
    }

    [Fact]
    public void NoControllerOrService_ExposesConfigurationPersistenceYet()
    {
        var dirs = new[]
        {
            Path.Combine(RepoRoot(), "src/OrqentraApi/Controllers"),
            Path.Combine(RepoRoot(), "src/OrqentraApi/Connectors/Dto"),
        };

        var consumers = dirs
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .Where(path => StripComments(File.ReadAllText(path))
                .Contains("IConnectorConfigurationRepository", StringComparison.Ordinal))
            .Select(Path.GetFileName)
            .ToList();

        consumers.Should().BeEmpty(
            "generic configuration API routes are D4; D2 is persistence only");
    }

    // ── DI wiring ─────────────────────────────────────────────────────────────

    [Fact]
    public void BothRepositoryInterfaces_ResolveToOneSharedScopedInstance()
    {
        // The registrations moved out of Program.cs into the single callable pipeline both the
        // host and the production-composition gate use. The invariant is unchanged; only its
        // address is.
        var program = StripComments(ReadSource(RegistrationSourcePath));

        program.Should().Contain("AddScoped<PostgresConnectorRepository>()",
            "the concrete repository must be registered once so both interfaces can share it");

        // Two independent AddScoped<IFoo, PostgresConnectorRepository>() registrations would build
        // two repositories per request, each with its own connection and its own RLS context.
        Regex.Matches(program, @"AddScoped<\s*IConnector(Configuration)?Repository\s*,\s*PostgresConnectorRepository\s*>")
            .Should().BeEmpty(
                "registering an interface directly against the concrete type creates a SECOND " +
                "instance; both interfaces must delegate to the one scoped registration");

        program.Should().Contain("AddScoped<IConnectorRepository>(")
            .And.Contain("AddScoped<IConnectorConfigurationRepository>(")
            .And.Contain("GetRequiredService<PostgresConnectorRepository>()");
    }

    // ── V035 is frozen ────────────────────────────────────────────────────────

    /// <summary>
    /// V035 has been applied to real development, which makes it applied history. Editing it now
    /// would silently diverge the file from what every migrated database actually ran, and
    /// `flyway validate` would start failing on a checksum mismatch in whichever environment
    /// noticed first.
    ///
    /// This pins the exact bytes so an edit fails HERE — immediately, with an explanation — rather
    /// than at someone else's deployment. A genuine SQL correction is V036, after approval.
    /// </summary>
    [Fact]
    public void V035_MigrationFile_IsFrozenAtItsAppliedContent()
    {
        const string FrozenSha256 =
            "8ce817ff8f0d15891ad70d3d881d1b8add54b0777cb9645bc80272baba1c7f5d";

        var path = Path.Combine(RepoRoot(), "..", "..", "migrations", "postgresql",
                                "V035__connector_configuration_persistence.sql");
        File.Exists(path).Should().BeTrue($"V035 must exist at {Path.GetFullPath(path)}");

        var actual = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

        actual.Should().Be(FrozenSha256,
            "V035 is applied history and is NEVER edited. If a SQL-level correction is genuinely " +
            "needed, add V036 after approval — do not change V035 and do not update this hash.");
    }

    /// <summary>
    /// The companion rule: V035 must contain no DML. A backfill added later would be an
    /// unreviewed data migration hiding inside a schema migration.
    /// </summary>
    [Fact]
    public void V035_ContainsNoDataManipulationOutsideComments()
    {
        var path = Path.Combine(RepoRoot(), "..", "..", "migrations", "postgresql",
                                "V035__connector_configuration_persistence.sql");

        // Strip -- comments AND single-quoted string literals before scanning. Both legitimately
        // contain these words as prose: the file's own commentary explains that it performs no DML,
        // and the COMMENT ON bodies describe the epoch as being incremented "inside a
        // compare-and-set UPDATE". What must be absent is a DML STATEMENT, not the English word.
        var sql = Regex.Replace(File.ReadAllText(path), @"--.*?$", "", RegexOptions.Multiline);
        sql = Regex.Replace(sql, @"'(?:[^']|'')*'", "''", RegexOptions.Singleline);

        foreach (var verb in new[] { "INSERT", "UPDATE", "DELETE", "MERGE", "TRUNCATE" })
        {
            Regex.IsMatch(sql, $@"\b{verb}\b", RegexOptions.IgnoreCase).Should().BeFalse(
                $"V035 must contain no {verb}: copying _odoo_config into the new columns is the D5 " +
                "cutover and needs its own review, not a line inside a schema migration");
        }
    }

    // ── D3: secret-mutation coordination ──────────────────────────────────────

    /// <summary>
    /// Both migrations are applied to real development and frozen at these hashes. Any SQL
    /// correction is a NEW migration, never an edit — Flyway records a checksum at apply time, so
    /// editing an applied migration makes every future `flyway validate` fail against a database
    /// that already ran the old text.
    /// </summary>
    [Theory]
    [InlineData("V035__connector_configuration_persistence.sql",
                "8ce817ff8f0d15891ad70d3d881d1b8add54b0777cb9645bc80272baba1c7f5d")]
    [InlineData("V036__connector_secret_mutation_state.sql",
                "1b41cf30039abb7df814e91402471009d39576669e07e3232d99579c0094e94c")]
    [InlineData("V037__connector_secret_mutation_vault_baseline.sql",
                "55bd147a4b4906a6bad276f4c1f76bd370a755a52f39dabe0ad15b9b7a27c521")]
    public void AppliedMigrations_AreFrozenAtTheirAppliedHashes(string fileName, string expected)
    {
        HashOfMigration(fileName).Should().Be(expected,
            $"{fileName} is applied to real development and must never be edited");
    }

    [Theory]
    [InlineData("V035__connector_configuration_persistence.sql")]
    [InlineData("V036__connector_secret_mutation_state.sql")]
    [InlineData("V037__connector_secret_mutation_vault_baseline.sql")]
    public void ConfigurationMigrations_ContainNoDataManipulation(string fileName)
    {
        var sql = StripSqlComments(File.ReadAllText(MigrationPath(fileName)));

        var upper = sql.ToUpperInvariant();

        foreach (var verb in new[] { "INSERT", "UPDATE", "DELETE", "MERGE", "TRUNCATE", "GRANT" })
            upper.Should().NotContain(verb,
                $"{fileName} must be purely additive — no backfill, no data change, no grant");

        upper.Should().NotContain("_ODOO_CONFIG",
            $"{fileName} must not touch the legacy Odoo configuration store");
    }

    [Fact]
    public void ConnectorRecord_HasNoMutationMarkerProperties()
    {
        var forbidden = new[]
        {
            "PendingSecretMutationId", "PendingSecretMutationStartedAt",
            "PendingOperationId", "PendingStartedAt",
        };

        typeof(ConnectorRecord)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .Where(n => forbidden.Contains(n, StringComparer.Ordinal))
            .Should().BeEmpty(
                "ordinary connector CRUD must stay structurally unable to touch mutation state");
    }

    [Fact]
    public void OrdinaryConnectorCrudSql_NeverMentionsAMutationMarkerColumn()
    {
        var source = StripComments(ReadSource("src/OrqentraApi/Connectors/PostgresConnectorRepository.cs"));
        var regionStart = source.IndexOf("GetConfigurationStateAsync", StringComparison.Ordinal);
        regionStart.Should().BeGreaterThan(0);

        foreach (var column in new[] { "pending_secret_mutation_id", "pending_secret_mutation_started_at" })
            source[..regionStart].Should().NotContain(column);
    }

    [Fact]
    public void TheMarkerIsSetOnlyByBeginAndClearedOnlyByCompletion()
    {
        var source = StripComments(ReadSource("src/OrqentraApi/Connectors/PostgresConnectorRepository.cs"));

        // The operation id appears exactly three times: assigned in the D3 begin CAS, assigned in
        // the D4 combined write, and tested in the completion CAS. A fourth occurrence would mean
        // some other statement can claim or release a marker.
        Regex.Matches(source, "pending_secret_mutation_id\\s*=\\s*@operation_id")
            .Count.Should().Be(3,
                "one assignment in the begin CAS, one in the combined configuration write, and one " +
                "predicate in the completion CAS");

        Regex.Matches(source, "pending_secret_mutation_id\\s*=\\s*NULL")
            .Count.Should().Be(1, "exactly one statement clears the marker");

        var beginStart = source.IndexOf("TryBeginSecretMutationAsync", StringComparison.Ordinal);
        var beginEnd   = source.IndexOf("TryCompleteSecretMutationAsync", StringComparison.Ordinal);
        var begin = source[beginStart..beginEnd];

        // THE ATOMICITY THAT CLOSES THE RACE: the epoch advance and the marker claim are in one
        // SET list. Split them into two statements and a verifier can observe the new epoch before
        // the marker exists — which is the exact window this phase was built to remove.
        Regex.IsMatch(begin,
                "SET[\\s\\S]{0,400}?configuration_revision\\s*=\\s*c\\.configuration_revision \\+ 1" +
                "[\\s\\S]{0,400}?pending_secret_mutation_id\\s*=\\s*@operation_id")
            .Should().BeTrue(
                "the epoch advance and the marker claim must be in the SAME UPDATE statement");

        // The D4 combined write carries the same atomicity, and one more besides: the DOCUMENT and
        // the schema version travel with the epoch and the marker, so one request produces one
        // epoch. Split into replace-then-begin it would produce N -> N+2, publishing an
        // intermediate epoch with the new document and the old credential that nobody asked for.
        var combinedStart = source.IndexOf(
            "TryReplaceConfigurationAndBeginSecretMutationAsync", StringComparison.Ordinal);
        combinedStart.Should().BeGreaterThan(0, "the combined write must be locatable");
        var combined = source[combinedStart..source.IndexOf(
            "TryBeginSecretMutationAsync", combinedStart, StringComparison.Ordinal)];

        Regex.IsMatch(combined,
                "SET[\\s\\S]{0,600}?configuration\\s*=\\s*@configuration" +
                "[\\s\\S]{0,600}?configuration_revision\\s*=\\s*c\\.configuration_revision \\+ 1" +
                "[\\s\\S]{0,600}?pending_secret_mutation_id\\s*=\\s*@operation_id")
            .Should().BeTrue(
                "the document, the epoch advance and the marker claim must be ONE UPDATE statement");
    }

    [Fact]
    public void VerificationAndConfigurationWrites_BothRequireANullMarker()
    {
        var source = StripComments(ReadSource("src/OrqentraApi/Connectors/PostgresConnectorRepository.cs"));

        Regex.Matches(source, "pending_secret_mutation_id\\s*IS NULL")
            .Count.Should().Be(6,
                "the replace CAS, the begin CAS, the verification CAS, the D4 combined write " +
                "and BOTH D5 runtime-hint patches each require it - a write landing on top of " +
                "an in-flight mutation would strand that marker at an epoch which no longer " +
                "exists, and a hint written mid-mutation would describe a connector nobody " +
                "may act on");
    }

    /// <summary>
    /// The GENERIC runtime-hint patch must be compare-and-set bound to the revision it was
    /// observed for.
    ///
    /// This structural detector exists because injection I22 — deleting
    /// <c>configuration_revision = @tested_revision</c> from that statement — went UNDETECTED. The
    /// behavioural hint tests run against a double that reproduces the predicate faithfully, and
    /// the real-RLS test that would have caught it is infrastructure-skipped in the ordinary suite,
    /// so nothing in an ordinary run looked at the actual SQL.
    ///
    /// Without the predicate a test that began at revision 5 and finished after the admin saved
    /// revision 6 would install revision 5's observed dialect as revision 6's hint — an
    /// observation made against a configuration that may point at an entirely different endpoint.
    /// </summary>
    [Fact]
    public void TheGenericRuntimeHintPatch_IsBoundToTheRevisionItWasObservedFor()
    {
        var source = StripComments(ReadSource("src/OrqentraApi/Connectors/PostgresConnectorRepository.cs"));

        var patchRegion = source[source.IndexOf(
            "TryPatchGenericRuntimeHintAsync", StringComparison.Ordinal)..];

        patchRegion.Should().Contain("configuration_revision      = @tested_revision",
            "the generic hint write must refuse a superseded revision AT THE WRITE; filtering it " +
            "on the read afterwards leaves the stale hint stored and every future reader " +
            "responsible for remembering to compare");
    }

    [Fact]
    public void NoForceClearOrRevisionOnlyAdvancePrimitiveRemains()
    {
        var names = typeof(IConnectorConfigurationRepository).GetMethods().Select(m => m.Name).ToList();

        names.Should().NotContain("TryAdvanceConfigurationRevisionAsync",
            "advancing an epoch WITHOUT claiming a marker is the unsafe half of a secret mutation " +
            "and must not remain callable");

        names.Where(n => n.Contains("Force", StringComparison.OrdinalIgnoreCase)
                      || n.Contains("ClearAny", StringComparison.OrdinalIgnoreCase))
             .Should().BeEmpty();
    }

    [Fact]
    public void NothingSchedulesAutomaticMarkerRecovery()
    {
        var dir = Path.Combine(RepoRoot(), "src/OrqentraApi/Connectors");
        var offenders = Directory
            .EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
            .Select(p => (Name: Path.GetFileName(p), Code: StripComments(File.ReadAllText(p))))
            .Where(f => f.Code.Contains("pending_secret_mutation", StringComparison.Ordinal)
                     || f.Code.Contains("PendingOperationId", StringComparison.Ordinal))
            .Where(f => f.Code.Contains("BackgroundService", StringComparison.Ordinal)
                     || f.Code.Contains("Timer", StringComparison.Ordinal)
                     || f.Code.Contains("Task.Delay", StringComparison.Ordinal))
            .Select(f => f.Name)
            .ToList();

        offenders.Should().BeEmpty(
            "an unknown Vault outcome must leave the marker set; nothing may clear it on a timer");
    }

    [Fact]
    public void SecretRouting_ContainsNoSourceSystemSpecificBranching()
    {
        var code = StripComments(ReadSource(
            "src/OrqentraApi/Connectors/Framework/Configuration/ConnectorSecretRoutingService.cs"));

        code.Should().NotContain("\"odoo\"",
            "the routing service is source-agnostic; the adapter comes from the persisted " +
            "source_system and the provider resolver, never from a literal");
        code.Should().NotContain("_odoo_config");
    }

    // ── D3C: every Vault mutation is compare-and-set bound ────────────────────

    /// <summary>
    /// The Vault client must never issue an unconditional mutation.
    ///
    /// This is a SOURCE guard because the behavioural proof lives in the real-Vault harness, which
    /// is environment-gated and skipped on a machine without a disposable Vault. Losing the CAS
    /// binding is the single change that would silently make every stuck mutation unfenceable, so it
    /// needs a check that runs everywhere.
    /// </summary>
    [Fact]
    public void EveryVaultMutation_IsCompareAndSetBound()
    {
        var code = StripComments(ReadSource("src/OrqentraApi/Secrets/VaultSharpClient.cs"));

        code.Should().Contain("[\"cas\"] = baseline.Version",
            "the PATCH path must carry the compare-and-set option");
        code.Should().Contain("checkAndSet: (int)baseline.Version",
            "the WRITE path must carry the compare-and-set version");

        Regex.Matches(code, @"checkAndSet:s*null").Should().BeEmpty(
            "an unconditional write can still apply long after the caller gave up on it, which is " +
            "exactly what makes a fence impossible");

        // The old shape: PATCH, and on 404 fall back to a create. That fallback was never bound to
        // the version the caller reasoned about, so a copy of it delayed in the network could apply
        // at any later time and no fence could exclude it.
        //
        // Scoped to the MUTATION method: the two read methods legitimately treat 404 as "absent",
        // and a whole-file check would flag them — which is how a guard ends up being disabled for
        // producing noise.
        var applyStart = code.IndexOf("ApplyConditionalAsync", StringComparison.Ordinal);
        applyStart.Should().BeGreaterThan(0);

        code[applyStart..].Should().NotContain("HttpStatusCode.NotFound",
            "ApplyConditionalAsync must choose ONE operation from the baseline before sending " +
            "anything - there is no try-then-fall-back path");
    }

    [Fact]
    public void TheBaselineComesFromMetadataNotData()
    {
        var code = StripComments(ReadSource("src/OrqentraApi/Secrets/VaultSharpClient.cs"));

        var start = code.IndexOf("ReadBaselineAsync", StringComparison.Ordinal);
        var end   = code.IndexOf("ApplyConditionalAsync", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0); end.Should().BeGreaterThan(start);

        code[start..end].Should().Contain("ReadSecretMetadataAsync",
            "a soft-deleted latest version reads 404 on DATA while metadata still reports its " +
            "version, so a data-derived baseline would bind every mutation to cas=0 and fail");
    }

    [Fact]
    public void RecoveryHasNoForceClearAndNoTimeBasedFencing()
    {
        var code = StripComments(ReadSource(
            "src/OrqentraApi/Connectors/Framework/Configuration/ConnectorSecretRecoveryService.cs"));

        foreach (var forbidden in new[] { "BackgroundService", "Timer", "Task.Delay", "TimeSpan.From" })
            code.Should().NotContain(forbidden,
                "elapsed time is not part of the safety argument - a fence is, and it needs no clock");

        code.Should().NotContain("PendingStartedAt",
            "started_at is diagnostic only and must never influence whether a marker is released");

        foreach (var forbidden in new[] { "force", "Force", "ignoreVault", "clearAnyway" })
            code.Should().NotContain(forbidden);
    }

    [Fact]
    public void RecoveryNeverWritesVerificationOrAdvancesTheEpoch()
    {
        var code = StripComments(ReadSource(
            "src/OrqentraApi/Connectors/Framework/Configuration/ConnectorSecretRecoveryService.cs"));

        code.Should().NotContain("TryMarkConfigurationVerifiedAsync",
            "only a fresh test-connection against the settled secret may certify an epoch");
        code.Should().NotContain("TryBeginSecretMutationAsync",
            "recovery settles the epoch the mutation created; it does not create another");
        code.Should().NotContain("TryReplaceConfigurationAsync");
    }

    [Fact]
    public void CredentialRefIsImmutableAfterRegistration()
    {
        var code = StripComments(ReadSource("src/OrqentraApi/Connectors/ConnectorService.cs"));

        var start = code.IndexOf("UpdateAsync", StringComparison.Ordinal);
        var end   = code.IndexOf("EnableAsync", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0); end.Should().BeGreaterThan(start);

        Regex.Matches(code[start..end], @"record.CredentialRefs*=").Should().BeEmpty(
            "the generic update path must not assign credential_ref - it is an identity property, " +
            "and a reference edited under a pending mutation would send recovery to the wrong path");
    }

    [Fact]
    public void NoConnectorDeletePathExists()
    {
        // A connector vanishing while a mutation is pending would erase the only record of it.
        var dirs = new[]
        {
            Path.Combine(RepoRoot(), "src/OrqentraApi/Controllers"),
            Path.Combine(RepoRoot(), "src/OrqentraApi/Connectors"),
        };

        var offenders = dirs
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories))
            .Select(p => (Name: Path.GetFileName(p), Code: StripComments(File.ReadAllText(p))))
            .Where(f => f.Code.Contains("HttpDelete", StringComparison.Ordinal)
                     || f.Code.Contains("DELETE FROM connectors", StringComparison.Ordinal))
            .Select(f => f.Name)
            .ToList();

        offenders.Should().BeEmpty();
    }

    // ── D3C-C: the operator recovery surface ──────────────────────────────────

    private const string RecoveryController =
        "src/OrqentraApi/Controllers/ConnectorSecretRecoveryController.cs";

    /// <summary>
    /// The recovery POST must take NO body. That is what makes a force flag, a caller-supplied Vault
    /// version and a caller-chosen operation id impossible to SEND rather than merely rejected —
    /// there is no field to put them in, so no future validation gap can let one through.
    /// </summary>
    [Fact]
    public void RecoveryController_BindsNoRequestBody()
    {
        var code = StripComments(ReadSource(RecoveryController));

        code.Should().NotContain("[FromBody]",
            "the recovery surface accepts no request body under any circumstance");
        code.Should().NotContain("FromForm");
    }

    /// <summary>
    /// No force path, in any spelling. D3C-B established that an unfenceable state must stay
    /// unfenceable; an override parameter would undo that in one line.
    /// </summary>
    [Fact]
    public void RecoverySurface_ExposesNoForceOrOverridePath()
    {
        var forbidden = new[]
        {
            "force", "clearAnyway", "clear_anyway", "ignoreVault", "ignore_vault",
            "skipFence", "skip_fence", "assumeFailed", "assume_failed",
            "assumeSucceeded", "assume_succeeded",
        };

        var files = new[]
        {
            RecoveryController,
            "src/OrqentraApi/Connectors/Dto/ConnectorSecretRecoveryDto.cs",
            "src/OrqentraApi/Connectors/Framework/Configuration/ConnectorSecretRecoveryService.cs",
            "src/OrqentraApi/Connectors/Framework/Configuration/ConnectorSecretRecoveryLease.cs",
            "src/OrqentraApi/Connectors/PostgresConnectorSecretRecoveryStore.cs",
        };

        foreach (var file in files)
        {
            var code = StripComments(ReadSource(file));
            foreach (var token in forbidden)
                code.Should().NotContain(token, $"{file} must expose no override path ({token})");
        }
    }

    /// <summary>
    /// The organization is never a route, query or body value on this surface — it comes from the
    /// validated token. A recovery route that accepted a tenant id would let any admin of any tenant
    /// name someone else's.
    /// </summary>
    [Fact]
    public void RecoveryRoutes_NeverAcceptAnOrganizationFromTheClient()
    {
        var code = StripComments(ReadSource(RecoveryController));

        code.Should().NotContain("organizationId}", "no route template may carry a tenant id");
        code.Should().NotContain("organization_id");
        code.Should().Contain("RequireOrganizationId()",
            "the tenant must be resolved from the validated token");
    }

    /// <summary>
    /// Every route on the recovery controller is gated by the organization-admin policy — not plain
    /// [Authorize], which is all any other connector route requires today.
    /// </summary>
    [Fact]
    public void RecoveryController_RequiresTheOrganizationAdminPolicy()
    {
        var code = StripComments(ReadSource(RecoveryController));

        code.Should().Contain("[Authorize(Policy = OrganizationAuthorization.AdminPolicyName)]",
            "recovery is credential control and must be narrower than ordinary tenant access");

        Regex.Matches(code, @"\[Authorize\]").Should().BeEmpty(
            "an un-policied [Authorize] on this controller would silently widen the surface");
    }

    /// <summary>
    /// platform_role must never satisfy a tenant policy. It carries no organization, so accepting it
    /// would let a platform operator act inside a tenant where their membership grants nothing.
    /// </summary>
    [Fact]
    public void OrganizationAdminPolicy_DoesNotConsultPlatformRole()
    {
        var code = StripComments(ReadSource("src/OrqentraApi/Auth/OrganizationAdminPolicy.cs"));

        code.Should().NotContain("platform_role");
        code.Should().NotContain("PlatformAuthorization");
        code.Should().Contain("StringComparison.Ordinal",
            "the role claim must be matched exactly, never case-insensitively");
        code.Should().NotContain("OrdinalIgnoreCase");
    }

    /// <summary>
    /// The response DTOs must not carry a fencing coordinate or a pointer into secret storage. This
    /// is a property of the TYPE, so it survives any future controller that serialises it.
    /// </summary>
    [Fact]
    public void RecoveryResponseDtos_ExposeNoInternalCoordinates()
    {
        var forbidden = new[]
        {
            "OperationId", "VaultVersion", "BaseVersion", "CredentialRef",
            "VaultPath", "CoordinationToken", "SecretKeys",
        };

        var dtoTypes = new[]
        {
            typeof(OrqentraApi.Connectors.Dto.ConnectorRecoveryStatusResponse),
            typeof(OrqentraApi.Connectors.Dto.ConnectorRecoveryOutcomeResponse),
        };

        foreach (var type in dtoTypes)
        {
            var present = type
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(x => x.Name)
                .Where(name => forbidden.Contains(name, StringComparer.Ordinal))
                .ToList();

            present.Should().BeEmpty(
                $"{type.Name} is client-visible and must carry no fencing coordinate");
        }
    }

    /// <summary>
    /// The lease acquisition must take a row lock. Without FOR UPDATE the whole R2 race reopens: a
    /// recovery validated at one epoch can be overtaken and fence a successor mutation.
    ///
    /// A grep alone does not prove the lock works — ConnectorSecretRecoveryRowLockRlsTests does that
    /// against a real database. This guard exists so the clause cannot be dropped silently by an
    /// unrelated refactor.
    /// </summary>
    [Fact]
    public void RecoveryLeaseAcquisition_TakesARowLock()
    {
        var code = StripComments(
            ReadSource("src/OrqentraApi/Connectors/PostgresConnectorSecretRecoveryStore.cs"));

        var start = code.IndexOf("AcquireAsync", StringComparison.Ordinal);
        var end   = code.IndexOf("ListPendingAsync", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0); end.Should().BeGreaterThan(start);

        code[start..end].Should().Contain("FOR UPDATE",
            "recovery must hold the connector row for the whole action");
    }

    /// <summary>
    /// The status and discovery reads must never select the pending operation id. It may appear in a
    /// predicate — that is how a pending connector is found — but selecting it puts a fencing
    /// identity one serialisation away from a client.
    /// </summary>
    [Fact]
    public void DiscoveryQueries_NeverSelectThePendingOperationId()
    {
        var code = StripComments(
            ReadSource("src/OrqentraApi/Connectors/PostgresConnectorSecretRecoveryStore.cs"));

        var start = code.IndexOf("ListPendingAsync", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0);

        var reads = code[start..];
        Regex.Matches(reads, @"c\.pending_secret_mutation_id\s*,").Should().BeEmpty(
            "the operation id must appear only in predicates, never in a select list");
    }

    /// <summary>
    /// The ETag must carry the configuration epoch and nothing else. It is client-visible, so a Vault
    /// version or an operation id inside it would be a disclosure and would also let a caller name a
    /// specific mutation.
    /// </summary>
    [Fact]
    public void RecoveryETag_CarriesOnlyTheConfigurationEpoch()
    {
        var code = StripComments(
            ReadSource("src/OrqentraApi/Connectors/Framework/Configuration/ConnectorRecoveryETag.cs"));

        code.Should().NotContainAny("OperationId", "operation_id", "VaultVersion", "BaseVersion");
    }

    /// <summary>
    /// Recovery must never verify a configuration. It settles the epoch a mutation created; deciding
    /// that the new credential works is a separate act that requires actually testing it.
    /// </summary>
    [Fact]
    public void RecoverySurface_NeverMarksAnythingVerified()
    {
        var files = new[]
        {
            RecoveryController,
            "src/OrqentraApi/Connectors/Framework/Configuration/ConnectorSecretRecoveryService.cs",
            "src/OrqentraApi/Connectors/PostgresConnectorSecretRecoveryStore.cs",
        };

        foreach (var file in files)
        {
            var code = StripComments(ReadSource(file));
            code.Should().NotContain("TryMarkConfigurationVerified",
                $"{file} must not certify a configuration it never tested");
            code.Should().NotContain("verified_configuration_revision =",
                $"{file} must not write the verification column");
        }
    }

    /// <summary>
    /// The recovery store must never advance the configuration epoch. Recovery is not a
    /// configuration change, and an epoch bump would invalidate a verification that is already
    /// stale for a different reason.
    /// </summary>
    [Fact]
    public void RecoveryStore_NeverAdvancesTheConfigurationEpoch()
    {
        var code = StripComments(
            ReadSource("src/OrqentraApi/Connectors/PostgresConnectorSecretRecoveryStore.cs"));

        // [^@\s] rather than [^@]: without excluding whitespace the pattern backtracks and matches
        // the space in "configuration_revision = @mutation_revision", flagging every legitimate
        // comparison against a bound parameter.
        Regex.Matches(code, @"configuration_revision\s*=\s*[^@\s]").Should().BeEmpty(
            "the epoch may be compared against a bound parameter here, never assigned a new value");
    }

    /// <summary>
    /// The audit writer must establish the RLS tenant context on its own connection before inserting,
    /// or the write fails under the non-BYPASSRLS runtime role — and must never record a secret
    /// coordinate.
    /// </summary>
    [Fact]
    public void RecoveryAuditWriter_SetsTenantContextAndRecordsNoCoordinates()
    {
        var code = StripComments(ReadSource(
            "src/OrqentraApi/Connectors/Framework/Configuration/ConnectorSecretRecoveryAuditWriter.cs"));

        code.Should().Contain("app.current_organization_id",
            "audit_log is under FORCE RLS; the context must be set on the inserting connection");
        code.Should().Contain("INSERT INTO audit_log");

        code.Should().NotContainAny(
            "credential_ref", "vault_base_version", "observed_version",
            "coordination_token", "operation_id");

        Regex.Matches(code, @"(SELECT|UPDATE|DELETE)\s+.*audit_log").Should().BeEmpty(
            "orqentra_api holds INSERT only on audit_log, and must not assume otherwise");
    }

    /// <summary>
    /// No time-based reasoning may enter the recovery decision. pending_started_at is diagnostic;
    /// the moment elapsed time influences whether a marker clears, the fence stops meaning anything.
    /// </summary>
    [Fact]
    public void RecoverySurface_ContainsNoTimeBasedDecision()
    {
        var files = new[]
        {
            RecoveryController,
            "src/OrqentraApi/Connectors/Framework/Configuration/ConnectorSecretRecoveryService.cs",
            "src/OrqentraApi/Connectors/PostgresConnectorSecretRecoveryStore.cs",
        };

        foreach (var file in files)
        {
            var code = StripComments(ReadSource(file));
            code.Should().NotContainAny("TimeSpan.From", "DateTimeOffset.UtcNow -", "Timer",
                "staleAfter", "maxAge", "timeout");
        }
    }

    /// <summary>
    /// Every statement on the recovery store that reads or writes <c>connectors</c> must carry an
    /// EXPLICIT organization predicate.
    ///
    /// WHY A STRUCTURAL GUARD RATHER THAN A BEHAVIOURAL ONE. Deleting the predicate does not leak
    /// anything today, because the RLS policy on <c>connectors</c> filters by
    /// <c>app.current_organization_id</c> and catches it — so a cross-tenant test cannot observe its
    /// absence, and proving that was how this guard came to exist. That is exactly the point: the
    /// predicate is defence in depth, and defence in depth is invisible until the layer in front of
    /// it fails. A future statement that runs before the context is set, or under a role posture
    /// nobody rechecked, would have nothing left.
    /// </summary>
    [Fact]
    public void RecoveryStoreStatements_AllCarryAnExplicitOrganizationPredicate()
    {
        var code = StripComments(
            ReadSource("src/OrqentraApi/Connectors/PostgresConnectorSecretRecoveryStore.cs"));

        var statements = Regex.Matches(code, @"CommandText\s*=\s*@""(?<sql>.*?)""", RegexOptions.Singleline)
            .Select(m => m.Groups["sql"].Value)
            .Where(sql => sql.Contains("connectors", StringComparison.Ordinal))
            .ToList();

        statements.Should().NotBeEmpty("the guard must actually find the store's SQL");

        // Whitespace-tolerant: these statements align their '=' signs, so a literal match would
        // report a missing predicate that is plainly there.
        foreach (var sql in statements)
            Regex.IsMatch(sql, @"organization_id\s*=\s*@org_id").Should().BeTrue(
                "every connectors statement needs its own tenant predicate, not just RLS behind it");
    }

    /// <summary>
    /// The coordination store and the ordinary secret store must share a lifetime.
    ///
    /// THIS GUARD EXISTS BECAUSE THE MISMATCH SHIPPED. IConnectorSecretCoordinationStore was
    /// registered as a SINGLETON whose factory resolved the SCOPED ISecretStore, which runs against
    /// the root provider and throws "Cannot resolve scoped service ... from root provider". It was
    /// invisible for a whole phase because nothing could reach the coordination store from a request
    /// — the routing and recovery services existed but no route resolved them. The first live call to
    /// the operator recovery surface failed on it.
    ///
    /// Every test host replaces both registrations with doubles, so no behavioural test can see this.
    /// Only the composition root can.
    /// </summary>
    [Fact]
    public void TheCoordinationStore_SharesALifetimeWithTheSecretStore()
    {
        var program = StripComments(ReadSource(RegistrationSourcePath));

        var secretStore = Regex.Match(program,
            @"services\.Add(?<lifetime>Scoped|Singleton|Transient)<ISecretStore,");
        secretStore.Success.Should().BeTrue("the ISecretStore registration must be locatable");

        var coordination = Regex.Match(program,
            @"services\.Add(?<lifetime>Scoped|Singleton|Transient)<IConnectorSecretCoordinationStore>");
        coordination.Success.Should().BeTrue("the coordination-store registration must be locatable");

        coordination.Groups["lifetime"].Value.Should().Be(secretStore.Groups["lifetime"].Value,
            "a coordination store with a longer lifetime than ISecretStore captures it, and " +
            "resolving a scoped dependency from the root provider throws at the first request");
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static string MigrationPath(string fileName)
    {
        var dir = new DirectoryInfo(RepoRoot());
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "migrations", "postgresql")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the migrations directory must be locatable");
        return Path.Combine(dir!.FullName, "migrations", "postgresql", fileName);
    }

    private static string HashOfMigration(string fileName)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(MigrationPath(fileName))))
            .ToLowerInvariant();
    }

    /// <summary>
    /// Removes -- comments AND single-quoted string literals before scanning for DML verbs.
    ///
    /// Both matter. These migrations carry long explanatory comments and COMMENT ON ... IS '...'
    /// bodies that deliberately discuss what the code does — V035's own column comment contains the
    /// phrase "inside a compare-and-set UPDATE". Scanning raw text would flag the documentation
    /// that exists to explain why there is no DML.
    /// </summary>
    private static string StripSqlComments(string sql)
    {
        var withoutLineComments = Regex.Replace(sql, "--.*?$", "", RegexOptions.Multiline);
        return Regex.Replace(withoutLineComments, "'(?:[^']|'')*'", "''", RegexOptions.Singleline);
    }

    /// <summary>
    /// THE registration pipeline. Program.cs now contains only the host and the middleware
    /// pipeline; every service registration lives here, in the one definition the
    /// production-composition gate also validates.
    /// </summary>
    private const string RegistrationSourcePath = "src/OrqentraApi/OrqentraApiServiceRegistration.cs";

    private static string ReadSource(string relativePath)
        => File.ReadAllText(Path.Combine(RepoRoot(), relativePath));

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi")))
            dir = dir.Parent;

        dir.Should().NotBeNull("the orqentra-api project root must be locatable from the test output");
        return dir!.FullName;
    }

    /// <summary>
    /// Removes // and /* */ comments so the deliberate prose explaining these rules — which names
    /// every forbidden identifier — is not mistaken for live code.
    /// </summary>
    private static string StripComments(string source)
    {
        var withoutBlock = Regex.Replace(source, @"/\*.*?\*/", "", RegexOptions.Singleline);
        return Regex.Replace(withoutBlock, @"//.*?$", "", RegexOptions.Multiline);
    }
}
