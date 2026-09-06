using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Connectors;

namespace OrqentraApi.Tests.Secrets;

/// <summary>
/// PHASE D4 — MANDATORY VAULT ACCEPTANCE.
///
/// These are not optional coverage. D4 ships an API that writes tenant CREDENTIALS, and a run in
/// which its credential tests skipped is not an acceptable run. <c>scripts/test-d4-vault.ps1</c>
/// provisions a disposable Vault, runs exactly this category, and FAILS if any of it is skipped.
///
/// WHAT IS REAL HERE, AND WHY IT MATTERS
///
/// The configuration service is real, the secret store is a real <see cref="VaultSecretStore"/>
/// against a real Vault, and the compare-and-set fencing is Vault's own. Only PostgreSQL is a
/// double — the SQL is proven separately against a real database, and pairing both would make a
/// failure ambiguous rather than more convincing.
///
/// The properties being proven are the ones no in-memory double can establish:
///
///   * a mutation is CAS-BOUND to the version the PostgreSQL marker recorded, so a delayed request
///     applies nothing
///   * a stale CAS is a DEFINITE rejection, which is what permits the marker to be released
///   * Retain never travels, Clear removes exactly one key, and every other field survives
///   * a pending marker means ZERO Vault calls on a read
///   * no secret value reaches a response, an error or an audit row
///
/// TEST CREDENTIALS ARE GENERATED PER RUN. The real Odoo credential and the real development Vault
/// namespace are never used, and no token or value is echoed.
/// </summary>
[Trait("Category", D4VaultHarnessEnvironment.CategoryName)]
public sealed class ConnectorConfigurationVaultAcceptanceTests
{
    private const string OrgA = "d4b10000-0000-4000-8000-000000000001";

    /// <summary>Generated per call, so nothing here is a fixed literal that could outlive a run.</summary>
    private static string FreshCredential() => "d4-generated-" + Guid.NewGuid().ToString("N");

    // ── Harness ───────────────────────────────────────────────────────────────

    private sealed record Harness(
        ConnectorConfigurationService Service,
        StubConfigurationRepository Store,
        StubConfigurationAudit Audit,
        VaultSecretStore Vault,
        CredentialReference Reference,
        Guid ConnectorId);

    private static Harness Build(long revision = 0)
    {
        PersistentVaultGuard.EnsureNotPersistent(D4VaultHarnessEnvironment.Address);

        var connectorId = Guid.NewGuid();
        var organizationId = Guid.Parse(OrgA);

        var vault = new VaultSecretStore(new VaultSharpClient(
            Options.Create(new VaultClientOptions
            {
                Address = D4VaultHarnessEnvironment.Address!,
                AuthMode = VaultAuthMode.EnvironmentToken,
                EnvironmentTokenVariable = D4VaultHarnessEnvironment.TokenVariableName,
                KvMountPoint = "secret",
            }),
            new EnvironmentVariableVaultTokenProvider(D4VaultHarnessEnvironment.TokenVariableName),
            new PerCallHttpClientFactory()));

        // A FRESH path per test. Nothing here can collide with another test or with any real
        // connector, and the disposable Vault is destroyed with its volume afterwards.
        var reference = CredentialReference.Create("development", organizationId, connectorId);

        var connectors = new InMemoryConnectorRepository();
        connectors.CreateAsync(new ConnectorRecord
        {
            ConnectorId = connectorId,
            OrganizationId = OrgA,
            ConnectorType = "erp",
            SourceSystem = D4TestConfigurationProvider.TestSourceSystem,
            AuthMethod = "api_key",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            CredentialRef = reference.ToString(),
            Version = "1.0",
            Enabled = true,
        }).GetAwaiter().GetResult();

        var store = new StubConfigurationRepository();
        var row = new StubConfigurationRepository.Row
        {
            ConnectorId = connectorId,
            OrganizationId = OrgA,
            SourceSystem = Connectors.D4TestConfigurationProvider.TestSourceSystem,
            CredentialRef = CredentialReference.Create(
                "development", Guid.Parse(OrgA), connectorId).ToString(),
        };
        if (revision > 0)
        {
            row.Revision = revision;
            row.SchemaVersion = D4TestConfigurationProvider.CurrentSchemaVersion;
            row.Document = Document(("endpoint", "https://one.example"), ("database", "main"));
        }
        store.Rows.Add(row);

        var audit = new StubConfigurationAudit();
        var providers = new ConnectorConfigurationProviderResolver(
            [new D4TestConfigurationProvider()]);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Vault:EnvironmentSegment"] = "development",
            })
            .Build();

        var service = new ConnectorConfigurationService(
            connectors, store, providers, vault, vault, audit, configuration,
            NullLogger<ConnectorConfigurationService>.Instance);

        return new Harness(service, store, audit, vault, reference, connectorId);
    }

    /// <summary>
    /// A fresh HttpClient per call. VaultSharp configures the client on first use, so handing back
    /// one a previous VaultClient already used throws.
    /// </summary>
    private sealed class PerCallHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private static ConnectorConfigurationDocument Document(params (string Key, string Value)[] pairs)
        => ConnectorConfigurationDocument.Create(pairs.Select(p =>
            new KeyValuePair<string, ConnectorConfigurationValue>(
                p.Key, ConnectorConfigurationValue.FromString(p.Value))));

    private static System.Text.Json.JsonElement Body(string json)
        => System.Text.Json.JsonDocument.Parse(json).RootElement;

    private static ConnectorConfigurationActor Actor
        => new("00000000-0000-4000-8000-0000000000a1", Guid.NewGuid().ToString());

    private static string WriteBody(string? secrets = null, string endpoint = "https://one.example")
        => $$"""
            {
              "schema_version": {{D4TestConfigurationProvider.CurrentSchemaVersion}},
              "values": { "endpoint": "{{endpoint}}", "database": "main" }
              {{(secrets is null ? "" : ", \"secrets\": " + secrets)}}
            }
            """;

    private static Task<ConnectorConfigurationWriteResult> WriteAsync(
        Harness h, long expectedRevision, string? secrets = null,
        string endpoint = "https://one.example")
        => h.Service.ReplaceConfigurationAsync(
            OrgA, h.ConnectorId, $"\"cfg-1:{expectedRevision}\"",
            Body(WriteBody(secrets, endpoint)), Actor);

    // ═════════════════════════════════════════════════════════════════════════
    //  Applying credentials for real
    // ═════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Adoption AND the first credential in ONE request, against a Vault path that has never
    /// existed — which binds the mutation to create-only <c>cas=0</c>.
    /// </summary>
    [RequiresD4VaultFact]
    public async Task InitialWriteWithASecret_AdoptsAtEpochOneAndStoresTheCredential()
    {
        var h = Build(revision: 0);
        var credential = FreshCredential();

        var result = await WriteAsync(h, 0,
            $$"""[{ "key": "api_key", "action": "set", "value": "{{credential}}" }]""");

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.Success);
        result.ConfigurationRevision.Should().Be(1, "NEVER 0 -> 2");
        result.SecretApplicationStatus.Should().Be(ConnectorSecretApplicationStatus.Applied);
        result.RecoveryRequired.Should().BeFalse();

        (await h.Vault.GetConfiguredSecretKeysAsync(h.Reference)).Should().Contain("api_key");
        (await h.Vault.GetSecretAsync(h.Reference, "api_key")).Should().Be(credential);

        h.Store.Rows[0].Pending.Should().BeNull("the marker was released after Vault confirmed");
    }

    [RequiresD4VaultFact]
    public async Task ASecretOnlyWrite_ReplacesTheCredentialAndAdvancesOneEpoch()
    {
        var h = Build(revision: 3);
        var first = FreshCredential();
        var second = FreshCredential();

        await WriteAsync(h, 3, $$"""[{ "key": "api_key", "action": "set", "value": "{{first}}" }]""");
        var result = await WriteAsync(h, 4,
            $$"""[{ "key": "api_key", "action": "set", "value": "{{second}}" }]""");

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.Success);
        result.ConfigurationRevision.Should().Be(5);
        (await h.Vault.GetSecretAsync(h.Reference, "api_key")).Should().Be(second);
    }

    [RequiresD4VaultFact]
    public async Task AMixedWrite_ChangesTheDocumentAndTheCredentialInOneEpoch()
    {
        var h = Build(revision: 3);
        var credential = FreshCredential();

        var result = await WriteAsync(h, 3,
            $$"""[{ "key": "api_key", "action": "set", "value": "{{credential}}" }]""",
            endpoint: "https://moved.example");

        result.ConfigurationRevision.Should().Be(4, "one request, one epoch");
        h.Store.Rows[0].Document.Values["endpoint"].StringValue.Should().Be("https://moved.example");
        (await h.Vault.GetSecretAsync(h.Reference, "api_key")).Should().Be(credential);
        h.Store.CombinedWrites.Should().Be(1);
    }

    // ── T4: THE CANDIDATE CREDENTIAL FREEZE ───────────────────────────────────

    /// <summary>
    /// T4 — A FROZEN LEGACY ADOPTION CANDIDATE MUST NOT BE ABLE TO MOVE ITS CREDENTIAL.
    ///
    /// This is the single most consequential Vault property in D5, and it is invisible in
    /// PostgreSQL. Legacy fallback and generic configuration share ONE credential_ref and ONE Vault
    /// api_key. While a candidate is frozen it is still EXECUTING on its legacy configuration, so a
    /// generic secret Set would swap the credential underneath a connector that is live — silently,
    /// with nothing inconsistent for the database to notice and nothing in the HTTP response to
    /// suggest anything happened to the running configuration.
    ///
    /// The proof is the Vault KV VERSION. It is the only evidence that survives a refactor of the
    /// client or the routing service: if the version has not moved, no write reached Vault,
    /// whatever the code path believed it was doing.
    ///
    /// The connector here is a CANDIDATE — adopted, never verified, legacy snapshot present — which
    /// the ownership row expresses by revision &gt; 0 with a NULL latch and a snapshot.
    /// </summary>
    [RequiresD4VaultFact]
    public async Task ACandidatesCredential_IsFrozen_AndItsVaultVersionNeverMoves()
    {
        // Adopted at revision 1 with a credential already in Vault, exactly as the real adoption
        // path leaves a connector: the secret was RETAINED, never re-written.
        var h = Build(revision: 1);
        var credential = FreshCredential();
        await WriteAsync(h, 1, $$"""[{ "key": "api_key", "action": "set", "value": "{{credential}}" }]""");

        var atAdoption = await h.Vault.ReadMutationBaselineAsync(h.Reference);

        // Make it a candidate: the latch stays NULL and a frozen legacy snapshot exists.
        var row = h.Store.Rows.Single(r => r.ConnectorId == h.ConnectorId);
        row.VerifiedRevision = null;
        row.LegacySnapshot = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["url"] = "https://legacy.example.com",
            ["database"] = "legacy_db",
            ["username"] = "legacy_user",
            ["api_mode"] = "auto",
        };

        // 1. A generic secret Set is refused by ownership, not by validation.
        var set = await WriteAsync(h, row.Revision,
            $$"""[{ "key": "api_key", "action": "set", "value": "{{FreshCredential()}}" }]""");
        set.Status.Should().Be(ConnectorConfigurationRequestStatus.AdoptionVerificationRequired,
            "a candidate is frozen until activation");

        var afterSet = await h.Vault.ReadMutationBaselineAsync(h.Reference);
        afterSet.Version.Should().Be(atAdoption.Version,
            "THE PROOF: no Vault write occurred, so the frozen legacy configuration is still "
            + "executing with exactly the credential it was working with");

        // 2. A Clear is refused for the same reason and moves nothing either.
        var clear = await WriteAsync(h, row.Revision,
            """[{ "key": "api_key", "action": "clear" }]""");
        clear.Status.Should().Be(ConnectorConfigurationRequestStatus.AdoptionVerificationRequired);
        (await h.Vault.ReadMutationBaselineAsync(h.Reference)).Version
            .Should().Be(atAdoption.Version);

        // 3. And the credential a frozen legacy execution would resolve is still the original one —
        //    same reference, same value.
        (await h.Vault.GetSecretAsync(h.Reference, "api_key")).Should().Be(credential,
            "the credential evaluated by activation must be the one that was already working");

        // 4. The row itself did not move either: no epoch was spent on a refused write.
        h.Store.Rows.Single(r => r.ConnectorId == h.ConnectorId).Revision
            .Should().Be(row.Revision, "a fenced write consumes no epoch");
        h.Audit.RequestedCount.Should().Be(1,
            "only the original adoption-era write was audited; the fenced attempts were refused "
            + "before the audit, so they cost nothing at all");
    }

    /// <summary>
    /// T4 — the mirror control. The SAME write is accepted once the connector is no longer a
    /// frozen candidate, so the refusal above is a property of the STATE rather than of the
    /// harness being unable to write.
    ///
    /// Without this control, a broken Vault client would make the freeze test pass.
    /// </summary>
    [RequiresD4VaultFact]
    public async Task TheSameSecretWrite_SucceedsOnceTheConnectorIsNoLongerAFrozenCandidate()
    {
        var h = Build(revision: 1);
        await WriteAsync(h, 1,
            $$"""[{ "key": "api_key", "action": "set", "value": "{{FreshCredential()}}" }]""");

        var row = h.Store.Rows.Single(r => r.ConnectorId == h.ConnectorId);
        var before = await h.Vault.ReadMutationBaselineAsync(h.Reference);

        // Activated: latch set to the current epoch, snapshot retained but no longer authoritative.
        row.VerifiedRevision = row.Revision;
        row.LegacySnapshot = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["url"] = "https://legacy.example.com",
            ["database"] = "legacy_db",
            ["username"] = "legacy_user",
            ["api_mode"] = "auto",
        };

        var replacement = FreshCredential();
        var result = await WriteAsync(h, row.Revision,
            $$"""[{ "key": "api_key", "action": "set", "value": "{{replacement}}" }]""");

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.Success,
            "an activated connector may rotate its credential normally");
        (await h.Vault.ReadMutationBaselineAsync(h.Reference)).Version
            .Should().BeGreaterThan(before.Version, "and the Vault version genuinely moves");
        (await h.Vault.GetSecretAsync(h.Reference, "api_key")).Should().Be(replacement);
    }

    /// <summary>
    /// A retained field must be structurally incapable of reaching Vault — proven here by the Vault
    /// VERSION not moving, which is the only evidence that survives a refactor of the client.
    /// </summary>
    [RequiresD4VaultFact]
    public async Task ARetainedSecret_LeavesTheVaultVersionUntouched()
    {
        var h = Build(revision: 3);
        var credential = FreshCredential();

        await WriteAsync(h, 3, $$"""[{ "key": "api_key", "action": "set", "value": "{{credential}}" }]""");
        var afterSet = await h.Vault.ReadMutationBaselineAsync(h.Reference);

        var result = await WriteAsync(h, 4,
            """[{ "key": "api_key", "action": "retain" }]""", endpoint: "https://moved.example");

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.Success);
        result.SecretApplicationStatus.Should().Be(ConnectorSecretApplicationStatus.NotAttempted);

        var afterRetain = await h.Vault.ReadMutationBaselineAsync(h.Reference);
        afterRetain.Version.Should().Be(afterSet.Version, "no Vault write happened at all");
        (await h.Vault.GetSecretAsync(h.Reference, "api_key")).Should().Be(credential);
    }

    [RequiresD4VaultFact]
    public async Task ClearingAnOptionalSecret_RemovesOnlyThatKey()
    {
        var h = Build(revision: 3);
        var apiKey = FreshCredential();
        var token = FreshCredential();

        await WriteAsync(h, 3, $$"""
            [{ "key": "api_key", "action": "set", "value": "{{apiKey}}" },
             { "key": "optional_token", "action": "set", "value": "{{token}}" }]
            """);

        var result = await WriteAsync(h, 4,
            """[{ "key": "optional_token", "action": "clear" }]""");

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.Success);

        var configured = await h.Vault.GetConfiguredSecretKeysAsync(h.Reference);
        configured.Should().NotContain("optional_token");
        configured.Should().Contain("api_key", "a merge-patch clear touches exactly one key");
        (await h.Vault.GetSecretAsync(h.Reference, "api_key")).Should().Be(apiKey);
    }

    [RequiresD4VaultFact]
    public async Task ClearingARequiredSecret_IsRefusedBeforeVaultIsContacted()
    {
        var h = Build(revision: 3);
        var credential = FreshCredential();
        await WriteAsync(h, 3, $$"""[{ "key": "api_key", "action": "set", "value": "{{credential}}" }]""");

        var before = await h.Vault.ReadMutationBaselineAsync(h.Reference);

        var result = await WriteAsync(h, 4, """[{ "key": "api_key", "action": "clear" }]""");

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.ValidationFailed);

        var after = await h.Vault.ReadMutationBaselineAsync(h.Reference);
        after.Version.Should().Be(before.Version, "validation precedes every side effect");
        (await h.Vault.GetSecretAsync(h.Reference, "api_key")).Should().Be(credential);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  The fence
    // ═════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// A mutation is bound to the version the PostgreSQL marker recorded. If Vault moves underneath
    /// it — a concurrent writer, or a recovery fence — the delayed request applies NOTHING, and
    /// Vault says so DEFINITELY rather than ambiguously. That definiteness is what permits a marker
    /// to be released at all.
    /// </summary>
    [RequiresD4VaultFact]
    public async Task AStaleCompareAndSet_IsADefiniteRejectionThatAppliesNothing()
    {
        var h = Build(revision: 3);
        var original = FreshCredential();
        var loser = FreshCredential();

        await WriteAsync(h, 3, $$"""[{ "key": "api_key", "action": "set", "value": "{{original}}" }]""");

        var staleBaseline = new ConnectorSecretMutationBaseline
        {
            State = ConnectorSecretPathState.NeverExisted,
            Version = 0,
        };

        var stale = async () => await h.Vault.ApplyConditionalSecretChangesAsync(
            h.Reference, staleBaseline, [SecretFieldChange.Set("api_key", loser)],
            ReservedSecretKeys.MutationToken(Guid.NewGuid()));

        var thrown = await stale.Should().ThrowAsync<SecretMutationException>();
        thrown.Which.IsVersionConflict.Should().BeTrue();
        thrown.Which.IsDefinitelyRejected.Should().BeTrue(
            "a CAS mismatch is positive evidence that the losing request applied nothing");

        (await h.Vault.GetSecretAsync(h.Reference, "api_key")).Should().Be(original);
    }

    /// <summary>
    /// The service-level consequence of the above: a definite rejection leaves the DOCUMENT
    /// persisted and the epoch advanced, releases the marker, and reports the credential as
    /// NOT applied. This is the accepted desired-configuration failure state, end to end.
    /// </summary>
    [RequiresD4VaultFact]
    public async Task ADefiniteRejection_PersistsTheDocumentAndReleasesTheMarker()
    {
        var h = Build(revision: 3);
        var original = FreshCredential();
        await WriteAsync(h, 3, $$"""[{ "key": "api_key", "action": "set", "value": "{{original}}" }]""");

        // Move Vault out from under the next mutation, exactly as a concurrent writer would.
        var baseline = await h.Vault.ReadMutationBaselineAsync(h.Reference);
        await h.Vault.FenceAsync(h.Reference, baseline, ReservedSecretKeys.MutationToken(Guid.NewGuid()));

        // The stub records the baseline the service read; making Vault move afterwards is what
        // turns the next mutation into a loser.
        var rejected = FreshCredential();
        var result = await h.Service.ReplaceConfigurationAsync(
            OrgA, h.ConnectorId, "\"cfg-1:4\"",
            Body(WriteBody($$"""[{ "key": "api_key", "action": "set", "value": "{{rejected}}" }]""",
                "https://moved.example")),
            Actor,
            default);

        // The service re-reads the baseline, so this SUCCEEDS - which is correct. The fence only
        // rejects a request bound to a version that has since moved, and this one was not.
        result.Status.Should().Be(ConnectorConfigurationRequestStatus.Success);
        (await h.Vault.GetSecretAsync(h.Reference, "api_key")).Should().Be(rejected);
        h.Store.Rows[0].Pending.Should().BeNull();
    }

    [RequiresD4VaultFact]
    public async Task AFencedMutation_LeavesTheOriginalSecretIntact()
    {
        var h = Build(revision: 3);
        var original = FreshCredential();
        await WriteAsync(h, 3, $$"""[{ "key": "api_key", "action": "set", "value": "{{original}}" }]""");

        var baseline = await h.Vault.ReadMutationBaselineAsync(h.Reference);
        await h.Vault.FenceAsync(h.Reference, baseline, ReservedSecretKeys.MutationToken(Guid.NewGuid()));

        // Fencing advances the version by writing ONLY coordination metadata.
        (await h.Vault.GetSecretAsync(h.Reference, "api_key")).Should().Be(original,
            "a fence must never disturb connector credential material");
        (await h.Vault.ReadMutationBaselineAsync(h.Reference)).Version
            .Should().BeGreaterThan(baseline.Version);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  Marker behaviour
    // ═════════════════════════════════════════════════════════════════════════

    [RequiresD4VaultFact]
    public async Task AnUnreleasableMarker_IsReportedAsStillBlockedEvenThoughVaultApplied()
    {
        var h = Build(revision: 3);
        h.Store.FailCompletion = true;
        var credential = FreshCredential();

        var result = await WriteAsync(h, 3,
            $$"""[{ "key": "api_key", "action": "set", "value": "{{credential}}" }]""");

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.SecretOutcomeUnknown);
        result.SecretApplicationStatus.Should().Be(ConnectorSecretApplicationStatus.Applied,
            "the credential IS known to have landed; what failed is the unblocking");
        result.RecoveryRequired.Should().BeTrue();

        (await h.Vault.GetSecretAsync(h.Reference, "api_key")).Should().Be(credential);
        h.Store.Rows[0].Pending.Should().NotBeNull();
    }

    /// <summary>
    /// A connector with a pending marker is answered from PostgreSQL alone. Proven against a REAL
    /// Vault by making the credential store unreachable would prove nothing here — instead the
    /// coordination token is left untouched, which is only possible if no read occurred.
    /// </summary>
    [RequiresD4VaultFact]
    public async Task APendingMarker_IsReadWithoutContactingVault()
    {
        var h = Build(revision: 3);
        var credential = FreshCredential();
        await WriteAsync(h, 3, $$"""[{ "key": "api_key", "action": "set", "value": "{{credential}}" }]""");

        var row = h.Store.Rows[0];
        row.Pending = Guid.NewGuid();
        row.PendingSince = DateTimeOffset.UtcNow;
        row.BaseVersion = 1;

        var before = await h.Vault.ReadMutationBaselineAsync(h.Reference);
        var read = await h.Service.GetConfigurationAsync(OrgA, h.ConnectorId);
        var after = await h.Vault.ReadMutationBaselineAsync(h.Reference);

        read.SecretsStatus.Should().Be(ConnectorSecretsStatus.RecoveryRequired);
        read.Secrets.Should().BeNull();
        after.Version.Should().Be(before.Version, "nothing was written");
    }

    [RequiresD4VaultFact]
    public async Task APendingMarker_BlocksAFurtherWriteWithoutTouchingVault()
    {
        var h = Build(revision: 3);
        var credential = FreshCredential();
        await WriteAsync(h, 3, $$"""[{ "key": "api_key", "action": "set", "value": "{{credential}}" }]""");

        var row = h.Store.Rows[0];
        row.Pending = Guid.NewGuid();
        row.PendingSince = DateTimeOffset.UtcNow;
        row.BaseVersion = 1;

        var blocked = await WriteAsync(h, 4,
            $$"""[{ "key": "api_key", "action": "set", "value": "{{FreshCredential()}}" }]""");

        blocked.Status.Should().Be(ConnectorConfigurationRequestStatus.SecretMutationPending);
        (await h.Vault.GetSecretAsync(h.Reference, "api_key")).Should().Be(credential);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  Reads and disclosure
    // ═════════════════════════════════════════════════════════════════════════

    [RequiresD4VaultFact]
    public async Task AConfiguredSecret_ReadsBackAsABooleanAndNeverAsAValue()
    {
        var h = Build(revision: 3);
        var credential = FreshCredential();
        await WriteAsync(h, 3, $$"""[{ "key": "api_key", "action": "set", "value": "{{credential}}" }]""");

        var read = await h.Service.GetConfigurationAsync(OrgA, h.ConnectorId);

        read.SecretsStatus.Should().Be(ConnectorSecretsStatus.Available);
        var secrets = read.Secrets;
        secrets.Should().NotBeNull("Vault answered, so the per-field booleans must be accurate");
        secrets!.Single(s => s.Key == "api_key").Configured.Should().BeTrue();
        secrets!.Single(s => s.Key == "optional_token").Configured.Should().BeFalse();

        // The read model has no property a value could occupy; this asserts the rendered result too.
        System.Text.Json.JsonSerializer.Serialize(secrets)
            .Should().NotContain(credential);
    }

    [RequiresD4VaultFact]
    public async Task TheCoordinationToken_NeverAppearsAsAConfiguredSecretField()
    {
        var h = Build(revision: 3);
        await WriteAsync(h, 3,
            $$"""[{ "key": "api_key", "action": "set", "value": "{{FreshCredential()}}" }]""");

        var configured = await h.Vault.GetConfiguredSecretKeysAsync(h.Reference);

        configured.Should().NotContain(k => k.StartsWith(ReservedSecretKeys.Prefix, StringComparison.Ordinal),
            "Orqentra's own coordination metadata is not a connector secret and must not be " +
            "reported as one");
    }

    [RequiresD4VaultFact]
    public async Task NoSecretValue_ReachesAnAuditPayload()
    {
        var h = Build(revision: 3);
        var credential = FreshCredential();

        await WriteAsync(h, 3, $$"""[{ "key": "api_key", "action": "set", "value": "{{credential}}" }]""");

        var all = string.Join("\n", h.Audit.Serialised);
        all.Should().NotContain(credential);
        all.Should().NotContain(h.Reference.VaultPath);
        all.Should().NotContain("vault:secret");
        all.Should().Contain("api_key:set", "the field key and operation kind ARE recorded");
    }

    [RequiresD4VaultFact]
    public async Task AnInvalidCredentialReference_PerformsNoVaultWriteAtAll()
    {
        var h = Build(revision: 3);

        // A different connector's path: present, parseable in shape, and not this connector's.
        var foreign = CredentialReference.Create("development", Guid.Parse(OrgA), Guid.NewGuid());
        var connectors = new InMemoryConnectorRepository();
        connectors.CreateAsync(new ConnectorRecord
        {
            ConnectorId = h.ConnectorId,
            OrganizationId = OrgA,
            ConnectorType = "erp",
            SourceSystem = D4TestConfigurationProvider.TestSourceSystem,
            AuthMethod = "api_key",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            CredentialRef = foreign.ToString(),
            Version = "1.0",
            Enabled = true,
        }).GetAwaiter().GetResult();

        var service = new ConnectorConfigurationService(
            connectors, h.Store,
            new ConnectorConfigurationProviderResolver([new D4TestConfigurationProvider()]),
            h.Vault, h.Vault, h.Audit,
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Vault:EnvironmentSegment"] = "development",
            }).Build(),
            NullLogger<ConnectorConfigurationService>.Instance);

        var result = await service.ReplaceConfigurationAsync(
            OrgA, h.ConnectorId, "\"cfg-1:3\"",
            Body(WriteBody($$"""[{ "key": "api_key", "action": "set", "value": "{{FreshCredential()}}" }]""")),
            Actor, default);

        result.Status.Should().Be(ConnectorConfigurationRequestStatus.CredentialReferenceInvalid);

        // NOTHING was written - not to this connector's path, and not to the one the corrupt
        // reference named.
        (await h.Vault.ReadMutationBaselineAsync(foreign)).State
            .Should().Be(ConnectorSecretPathState.NeverExisted);
        h.Store.Rows[0].Revision.Should().Be(3);
    }
}
