using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using FluentAssertions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// T6/T7/T8 — RUNTIME HINTS: VERSIONED, REFUSED AT THE WRITE, AND ISOLATED.
///
/// Detection output is system-produced, not operator-supplied, so it deliberately has no home in
/// the D1 configuration schema. It used to live inside <c>_odoo_config</c>, written from five
/// execution call sites — which is what made freezing the legacy snapshot impossible and let an
/// ordinary sync CREATE that key on a never-legacy connector, flipping its ownership state just by
/// running. These tests pin the replacement.
/// </summary>
public sealed class OdooRuntimeHintTests
{
    private const string OrgA = "0e600000-0000-4000-8000-00000000000a";
    private static readonly Guid ConnectorId = Guid.Parse("0e600000-0000-4000-8000-000000000001");

    private static Dictionary<string, string> Snapshot() => new(StringComparer.Ordinal)
    {
        ["url"] = "https://legacy.example.com",
        ["database"] = "legacy_db",
        ["username"] = "legacy_user",
        ["api_mode"] = "auto",
    };

    private static (LegacyBackedConfigurationRepository Config, InMemoryConnectorRepository Repo,
        IOdooExecutionConfigurationResolver Resolver) Build(
        long revision, long? verified = null, Guid? pending = null, bool legacySnapshot = true)
    {
        var repo = new InMemoryConnectorRepository();
        var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();

        var record = new ConnectorRecord
        {
            ConnectorId = ConnectorId,
            OrganizationId = OrgA,
            ConnectorType = "erp",
            SourceSystem = OdooConnectorAdapter.OdooSourceSystem,
            AuthMethod = "api_key",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            CredentialRef =
                $"vault:secret/orqentra/development/organizations/{OrgA}/connectors/{ConnectorId}",
            Version = "17.0",
            Enabled = true,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
        };
        // An UNRELATED UES mapping entry, so patch isolation is proven against a real neighbour
        // rather than against an empty object.
        record.UesMapping["order_created"] = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["event_time"] = "$.write_date",
        };
        if (legacySnapshot)
            record.UesMapping[ReservedConnectorMetadataKeys.OdooConfig] = Snapshot();
        repo.CreateAsync(record).GetAwaiter().GetResult();

        var (resolver, config) = D5TestWiring.BuildResolver(repo, cfg);
        config.SetColumns(
            ConnectorId, revision,
            schemaVersion: revision > 0 ? OdooConfigurationProvider.CurrentSchemaVersion : null,
            verifiedRevision: verified,
            pending: pending,
            document: revision > 0 ? GenericDocument() : null);

        return (config, repo, resolver);
    }

    private static ConnectorConfigurationDocument GenericDocument()
        => ConnectorConfigurationDocument.Create(
        [
            new(OdooConfigurationProvider.Keys.Url,
                ConnectorConfigurationValue.FromString("https://generic.example.com")),
            new(OdooConfigurationProvider.Keys.Database,
                ConnectorConfigurationValue.FromString("generic_db")),
            new(OdooConfigurationProvider.Keys.Username,
                ConnectorConfigurationValue.FromString("generic_user")),
            new(OdooConfigurationProvider.Keys.ApiMode,
                ConnectorConfigurationValue.FromString(OdooApiMode.Auto)),
        ]);

    /// <summary>
    /// The configuration EXECUTION would receive, from the gate that admits it. Hint projection is
    /// shared by the generic builder, so this observes exactly what sync and backfill act on.
    /// </summary>
    private static Task<ConnectorExecutionResolution<OdooRuntimeConfiguration>> OperationalAsync(
        LegacyBackedConfigurationRepository config)
        => D5TestWiring.OperationalEligibility(config)
            .ResolveOperationalAsync(ConnectorExecutionContext.ForOrganization(OrgA, ConnectorId));

    private static Dictionary<string, string> Hint(string mode) =>
        new(StringComparer.Ordinal)
        {
            [OdooRuntimeHintKeys.DetectedApiMode] = mode,
            [OdooRuntimeHintKeys.DetectedOdooVersion] = "17.0",
        };

    // ── T6: the generic hint is bound to the revision it was observed for ─────

    /// <summary>
    /// A hint stamped with a superseded revision is not merely old — it may have been observed
    /// against an entirely different endpoint, because the URL is part of the configuration the
    /// revision identifies. Consuming it would steer traffic somewhere the operator never
    /// configured.
    /// </summary>
    [Fact]
    public async Task AGenericHintFromAnEarlierRevision_IsIgnoredAfterTheConfigurationMoves()
    {
        var (config, repo, resolver) = Build(revision: 5, verified: 5, legacySnapshot: false);

        (await config.TryPatchGenericRuntimeHintAsync(OrgA, ConnectorId, 5, Hint(OdooApiMode.Json2)))
            .Should().BeTrue();

        // The hint is usable while it describes the current revision.
        (await OperationalAsync(config)).Configuration!
            .DetectedApiMode.Should().Be(OdooApiMode.Json2);

        // The configuration moves on, and is re-verified so execution stays eligible.
        config.SetColumns(ConnectorId, 6,
            schemaVersion: OdooConfigurationProvider.CurrentSchemaVersion,
            verifiedRevision: 6, document: GenericDocument());

        var stored = (await repo.FindAsync(ConnectorId, OrgA))!
            .UesMapping[ReservedConnectorMetadataKeys.OdooRuntimeGeneric];
        stored[OdooRuntimeHintKeys.ConfigurationRevision].Should().Be("5",
            "the stored hint still records the revision it was observed for");

        (await OperationalAsync(config)).Configuration!
            .DetectedApiMode.Should().BeNull(
                "a hint for revision 5 must not drive revision 6 - the runtime re-detects instead");
    }

    /// <summary>The two hint domains never cross. Each would be describing the wrong endpoint.</summary>
    [Fact]
    public async Task AGenericHint_NeverReachesLegacyExecution_AndViceVersa()
    {
        // A candidate: legacy owns execution, and a generic hint exists from an earlier life.
        var (config, repo, resolver) = Build(revision: 1, verified: null, legacySnapshot: true);
        (await config.TryPatchGenericRuntimeHintAsync(OrgA, ConnectorId, 1, Hint(OdooApiMode.Json2)))
            .Should().BeTrue();

        var legacy = await OperationalAsync(config);
        legacy.Configuration!.Scope.Should().Be(OdooConfigurationScope.Legacy);
        legacy.Configuration.DetectedApiMode.Should().BeNull(
            "the generic hint describes the generic document, not the frozen legacy one");

        // Now the reverse: an activated connector with a legacy hint left behind.
        var (config2, repo2, resolver2) = Build(revision: 5, verified: 5, legacySnapshot: true);
        (await repo2.FindAsync(ConnectorId, OrgA))!
            .UesMapping[ReservedConnectorMetadataKeys.OdooRuntimeLegacy] = Hint(OdooApiMode.XmlRpc);

        var generic = await OperationalAsync(config2);
        generic.Configuration!.Scope.Should().Be(OdooConfigurationScope.Generic);
        generic.Configuration.DetectedApiMode.Should().BeNull(
            "the legacy hint describes the snapshot this connector no longer runs on");
    }

    /// <summary>
    /// Backward read: rows written before D5 carry detection inside the frozen snapshot, and legacy
    /// execution still honours it until the first successful detection relocates it. No migration,
    /// no operator action.
    /// </summary>
    [Fact]
    public async Task LegacyExecution_FallsBackToDetectionStillInsideTheFrozenSnapshot()
    {
        var (config, repo, _) = Build(revision: 0, legacySnapshot: true);
        var record = (await repo.FindAsync(ConnectorId, OrgA))!;
        record.UesMapping[ReservedConnectorMetadataKeys.OdooConfig]["detected_api_mode"] =
            OdooApiMode.XmlRpc;

        (await OperationalAsync(config)).Configuration!
            .DetectedApiMode.Should().Be(OdooApiMode.XmlRpc,
                "a pre-D5 row must keep its detection until the next run relocates it");
    }

    // ── T7: refused at the WRITE, not filtered at the read ────────────────────

    /// <summary>
    /// T0 test begins at revision 5 · T1 admin saves revision 6 · T2 the revision-5 test detects a
    /// dialect · T3 the patch runs.
    ///
    /// The patch must be REFUSED. A consumer-side revision check is defence in depth; if the write
    /// itself were unconditional, revision 6 would be carrying a hint observed for a configuration
    /// nobody is running any more, and the only thing standing between that and the network would
    /// be every future reader remembering to compare.
    /// </summary>
    [Fact]
    public async Task AHintForASupersededRevision_IsRefusedAtTheWrite()
    {
        var (config, repo, _) = Build(revision: 5, verified: 5, legacySnapshot: false);

        // The configuration moves while the test is still in flight.
        config.SetColumns(ConnectorId, 6,
            schemaVersion: OdooConfigurationProvider.CurrentSchemaVersion,
            verifiedRevision: 6, document: GenericDocument());

        var accepted = await config.TryPatchGenericRuntimeHintAsync(
            OrgA, ConnectorId, testedRevision: 5, Hint(OdooApiMode.Json2));

        accepted.Should().BeFalse("the revision moved, so the observation no longer describes it");
        (await repo.FindAsync(ConnectorId, OrgA))!.UesMapping
            .Should().NotContainKey(ReservedConnectorMetadataKeys.OdooRuntimeGeneric,
                "and nothing at all may be written for the newer revision");
    }

    /// <summary>A marker blocks both hint writes: mid-mutation nobody may act on the connector.</summary>
    [Fact]
    public async Task APendingMarker_RefusesBothHintWrites()
    {
        var (config, repo, _) = Build(
            revision: 5, verified: 4, pending: Guid.NewGuid(), legacySnapshot: true);

        (await config.TryPatchGenericRuntimeHintAsync(OrgA, ConnectorId, 5, Hint(OdooApiMode.Json2)))
            .Should().BeFalse();
        (await config.TryPatchLegacyRuntimeHintAsync(OrgA, ConnectorId, Hint(OdooApiMode.XmlRpc)))
            .Should().BeFalse("recovery outranks every ownership state, including legacy");

        var mapping = (await repo.FindAsync(ConnectorId, OrgA))!.UesMapping;
        mapping.Should().NotContainKey(ReservedConnectorMetadataKeys.OdooRuntimeGeneric);
        mapping.Should().NotContainKey(ReservedConnectorMetadataKeys.OdooRuntimeLegacy);
    }

    /// <summary>The legacy hint is permitted only while legacy may still own execution.</summary>
    [Fact]
    public async Task TheLegacyHint_IsRefusedOnceTheLatchIsSet_OrWithoutASnapshot()
    {
        var (activated, _, _) = Build(revision: 5, verified: 5, legacySnapshot: true);
        (await activated.TryPatchLegacyRuntimeHintAsync(OrgA, ConnectorId, Hint(OdooApiMode.XmlRpc)))
            .Should().BeFalse("this connector has already surrendered legacy ownership");

        var (neverLegacy, _, _) = Build(revision: 1, verified: null, legacySnapshot: false);
        (await neverLegacy.TryPatchLegacyRuntimeHintAsync(OrgA, ConnectorId, Hint(OdooApiMode.XmlRpc)))
            .Should().BeFalse("there is no legacy configuration for a hint to describe");
    }

    // ── T8: patch isolation ───────────────────────────────────────────────────

    /// <summary>
    /// A hint patch touches exactly ONE top-level key. Everything else — the frozen snapshot, the
    /// sibling hint, unrelated UES mappings, the credential reference, and all seven configuration
    /// columns — must come back byte-identical.
    /// </summary>
    [Fact]
    public async Task AHintPatch_TouchesExactlyOneKeyAndNothingElse()
    {
        var (config, repo, _) = Build(revision: 1, verified: null, legacySnapshot: true);
        var record = (await repo.FindAsync(ConnectorId, OrgA))!;

        var snapshotBefore = Digest(record.UesMapping[ReservedConnectorMetadataKeys.OdooConfig]);
        var mappingBefore = Digest(record.UesMapping["order_created"]);
        var credentialBefore = record.CredentialRef;
        var columnsBefore = await config.GetOwnershipRowAsync(OrgA, ConnectorId);

        (await config.TryPatchLegacyRuntimeHintAsync(OrgA, ConnectorId, Hint(OdooApiMode.XmlRpc)))
            .Should().BeTrue();

        var after = (await repo.FindAsync(ConnectorId, OrgA))!;
        Digest(after.UesMapping[ReservedConnectorMetadataKeys.OdooConfig])
            .Should().Be(snapshotBefore, "_odoo_config must be byte-identical");
        Digest(after.UesMapping["order_created"])
            .Should().Be(mappingBefore, "unrelated UES mappings must be untouched");
        after.CredentialRef.Should().Be(credentialBefore);
        after.UesMapping.Should().NotContainKey(ReservedConnectorMetadataKeys.OdooRuntimeGeneric,
            "the sibling hint must not be created as a side effect");

        var columnsAfter = await config.GetOwnershipRowAsync(OrgA, ConnectorId);
        columnsAfter!.ConfigurationRevision.Should().Be(columnsBefore!.ConfigurationRevision);
        columnsAfter.ConfigurationSchemaVersion.Should().Be(columnsBefore.ConfigurationSchemaVersion);
        columnsAfter.VerifiedConfigurationRevision.Should().Be(columnsBefore.VerifiedConfigurationRevision);
        columnsAfter.PendingSecretMutationId.Should().Be(columnsBefore.PendingSecretMutationId);
        columnsAfter.PendingSecretMutationStartedAt.Should().Be(columnsBefore.PendingSecretMutationStartedAt);
        columnsAfter.Configuration.Values.Should().BeEquivalentTo(columnsBefore.Configuration.Values);
    }

    /// <summary>
    /// FLAT, NOT NESTED — and this is a deserialization constraint, not a style preference.
    ///
    /// <c>ConnectorRecord.UesMapping</c> is <c>Dictionary&lt;string, Dictionary&lt;string,string&gt;&gt;</c>.
    /// An object-of-objects under one reserved key would fail to deserialize on EVERY read of that
    /// connector row — the connector list, the scheduler, execution — not merely on a configuration
    /// read. Two flat sibling keys keep the column's declared shape honest.
    /// </summary>
    [Fact]
    public async Task BothHints_RoundTripThroughTheDeclaredMappingShape()
    {
        var (config, repo, _) = Build(revision: 1, verified: null, legacySnapshot: true);

        (await config.TryPatchLegacyRuntimeHintAsync(OrgA, ConnectorId, Hint(OdooApiMode.XmlRpc)))
            .Should().BeTrue();
        (await config.TryPatchGenericRuntimeHintAsync(OrgA, ConnectorId, 1, Hint(OdooApiMode.Json2)))
            .Should().BeTrue();

        var mapping = (await repo.FindAsync(ConnectorId, OrgA))!.UesMapping;

        // The declared type IS Dictionary<string, Dictionary<string,string>>; that this compiles and
        // reads back is the round-trip proof.
        Dictionary<string, Dictionary<string, string>> asDeclared = mapping;
        asDeclared[ReservedConnectorMetadataKeys.OdooRuntimeLegacy][OdooRuntimeHintKeys.DetectedApiMode]
            .Should().Be(OdooApiMode.XmlRpc);
        asDeclared[ReservedConnectorMetadataKeys.OdooRuntimeGeneric][OdooRuntimeHintKeys.ConfigurationRevision]
            .Should().Be("1", "every value is a string, including the revision stamp");
    }

    private static string Digest(IReadOnlyDictionary<string, string> map)
        => string.Join("|", map.OrderBy(k => k.Key, StringComparer.Ordinal)
            .Select(k => $"{k.Key}={k.Value}"));
}
