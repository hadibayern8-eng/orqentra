using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase D4 — the generic connector configuration HTTP surface.
///
/// The configuration SERVICE is real in every test here; only persistence, the credential store and
/// the audit writer are doubles. So the orchestration under test — the order of operations, the
/// failure taxonomy and the disclosure rules — is the production one.
///
/// FOUR PROPERTIES ARE BEING DEFENDED, AND EACH IS A WAY THIS SURFACE COULD HAVE BEEN DANGEROUS:
///
///   1. THE LEGACY FENCE. A real Odoo connector must be unable to have its configuration replaced
///      through this API, whatever the request says.
///   2. THE PRECONDITION. A write applies only to the state the caller read.
///   3. HONEST FAILURE. A secret-bearing write can fail AFTER the document was persisted, and the
///      response must say so rather than implying a rollback.
///   4. DISCLOSURE. No response, error or audit row carries a secret value, a credential reference,
///      or any Vault coordinate.
/// </summary>
public sealed class ConnectorConfigurationEndpointTests
{
    private const string OrgA = "a4000000-0000-4000-8000-000000000001";
    private const string OrgB = "b4000000-0000-4000-8000-000000000002";

    private static readonly Guid Generic = new("d4000001-0000-4000-8000-000000000001");
    private static readonly Guid Legacy = new("d4000002-0000-4000-8000-000000000002");
    private static readonly Guid NoSecret = new("d4000003-0000-4000-8000-000000000003");
    private static readonly Guid Unsupported = new("d4000004-0000-4000-8000-000000000004");
    private static readonly Guid Foreign = new("d4000005-0000-4000-8000-000000000005");
    private static readonly Guid Missing = new("d400ffff-0000-4000-8000-00000000ffff");

    private const string SecretValue = "d4-test-credential-not-a-real-key";

    private static string CredRef(Guid connectorId, string org = OrgA)
        => $"vault:secret/orqentra/development/organizations/{org}/connectors/{connectorId}";

    private static string SchemaRoute(Guid id) => $"/v1/connectors/{id}/configuration/schema";
    private static string ConfigRoute(Guid id) => $"/v1/connectors/{id}/configuration";

    // ── Harness ───────────────────────────────────────────────────────────────

    /// <summary>
    /// ONE host for the whole class, with per-test state reset.
    ///
    /// This suite has well over a hundred cases. Building a fresh WebApplicationFactory for each one
    /// starts a fresh Kafka AdminClient warm-up each time, and the NATIVE librdkafka handle does not
    /// survive that volume: the run aborts with an AccessViolationException inside
    /// rd_kafka_metadata, killing the test host mid-suite. That is test-infrastructure fragility,
    /// not a defect in the code under test, and the honest fix is to stop creating hosts nobody
    /// needs rather than to thin the coverage.
    ///
    /// Sharing is safe here because xUnit does not parallelise test methods WITHIN a class, and
    /// every test begins by resetting the stub state. The background services are also removed:
    /// this suite exercises HTTP request handling, and a Kafka warm-up or an Odoo poll contributes
    /// nothing to that while being the only thing in the host that touches native code.
    /// </summary>
    private sealed class Fixture : IDisposable
    {
        private static readonly Lazy<Fixture> Shared = new(BuildHost, isThreadSafe: true);

        public required ApiWebApplicationFactory Root { get; init; }
        public required WebApplicationFactory<Program> Factory { get; init; }
        public required StubConfigurationRepository Store { get; init; }
        public required StubCoordinationStore Vault { get; init; }
        public required StubConfigurationAudit Audit { get; init; }
        public required InMemorySecretStore Secrets { get; init; }
        public required InMemoryConnectorRepository Connectors { get; init; }

        public HttpClient Client(string org = OrgA, string role = "admin", string? platformRole = null)
            => Factory.CreateClientForOrg(org, role, platformRole);

        /// <summary>The host outlives every test; only the state is per-test.</summary>
        public void Dispose() { }

        /// <summary>Ties the ownership double to the connector records, so they cannot diverge.</summary>
        public Fixture AttachIdentity() { Store.Connectors = Connectors; return this; }

        public StubConfigurationRepository.Row RowFor(Guid id, string org = OrgA)
            => Store.Rows.Single(r => r.ConnectorId == id && r.OrganizationId == org);

        public static Fixture Build(Action<Fixture>? seed = null)
        {
            var fixture = Shared.Value;
            fixture.ResetState();
            SeedDefaults(fixture);
            seed?.Invoke(fixture);
            return fixture;
        }

        private void ResetState()
        {
            Store.Rows.Clear();
            Store.FailCompletion = false;
            Store.ResetCounters();

            Vault.ResetForReuse();

            Audit.Actions.Clear();
            Audit.Serialised.Clear();
            Audit.FailRequestedWith = null;
            Audit.FailCompletedWith = null;

            Secrets.ThrowOnConfiguredKeyRead = null;
            Secrets.Clear();
            Connectors.Clear();
        }

        private static Fixture BuildHost()
        {
            var store = new StubConfigurationRepository();
            var vault = new StubCoordinationStore();
            var audit = new StubConfigurationAudit();

            var root = new ApiWebApplicationFactory();
            var factory = root.WithWebHostBuilder(b =>
            {
                // The environment segment is read from configuration, never from client input, and
                // CredentialReference.Parse fails closed without it.
                b.UseSetting("Vault:EnvironmentSegment", "development");
                b.ConfigureServices(services =>
                {
                    // Only services the BASE factory leaves alone are replaced here. The base
                    // replaces IConnectorRepository and ISecretStore in its own CreateHost, which
                    // runs AFTER this delegate - so registering competing instances of those would
                    // silently lose, and the fixture would be seeding objects the host never uses.
                    // They are resolved from the built host instead, below.
                    services.RemoveAll<IConnectorConfigurationRepository>();
                    services.AddSingleton<IConnectorConfigurationRepository>(store);
                    services.RemoveAll<IConnectorSecretCoordinationStore>();
                    services.AddSingleton<IConnectorSecretCoordinationStore>(vault);
                    services.RemoveAll<IConnectorConfigurationAudit>();
                    services.AddSingleton<IConnectorConfigurationAudit>(audit);

                    // Test-only providers ADDED, never replacing Odoo's: the fence must stay
                    // provable against the real registration.
                    services.AddSingleton<IConnectorConfigurationProvider, D4TestConfigurationProvider>();
                    services.AddSingleton<IConnectorConfigurationProvider, D4NoSecretConfigurationProvider>();

                    // The shared ApiWebApplicationFactory already removes the two background
                    // services that matter (see its comment on the native librdkafka crash). Nothing
                    // further is removed here: RemoveAll<IHostedService>() would also take
                    // GenericWebHostService, which is what starts the server this suite talks to.
                });
            });

            return new Fixture
            {
                Root = root,
                Factory = factory,
                Store = store,
                Vault = vault,
                Audit = audit,
                Secrets = (InMemorySecretStore)factory.Services.GetRequiredService<ISecretStore>(),
                Connectors = (InMemoryConnectorRepository)
                    factory.Services.GetRequiredService<IConnectorRepository>(),
            }.AttachIdentity();
        }
    }

    private static void SeedDefaults(Fixture f)
    {
        Seed(f, Generic, OrgA, D4TestConfigurationProvider.TestSourceSystem);
        Seed(f, Legacy, OrgA, OdooConnectorAdapter.OdooSourceSystem);
        Seed(f, NoSecret, OrgA, D4NoSecretConfigurationProvider.TestSourceSystem);
        Seed(f, Unsupported, OrgA, "d4unregistered");
        Seed(f, Foreign, OrgB, D4TestConfigurationProvider.TestSourceSystem);
    }

    private static void Seed(
        Fixture f, Guid id, string org, string sourceSystem, string? credentialRef = null)
    {
        f.Connectors.CreateAsync(new ConnectorRecord
        {
            ConnectorId = id,
            OrganizationId = org,
            ConnectorType = "erp",
            SourceSystem = sourceSystem,
            AuthMethod = "api_key",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            CredentialRef = credentialRef ?? CredRef(id, org),
            Version = "1.0",
            Enabled = true,
        }).GetAwaiter().GetResult();

        // The ownership row carries the SAME identity written to the connector record above.
        // In production these are one row, and the service reads source_system and credential_ref
        // from the ownership read — so a rig that let them diverge would be testing a state
        // PostgreSQL cannot hold.
        f.Store.Rows.Add(new StubConfigurationRepository.Row
        {
            ConnectorId = id,
            OrganizationId = org,
            SourceSystem = sourceSystem,
            CredentialRef = credentialRef ?? CredRef(id, org),
        });
    }

    /// <summary>Brings a connector to an adopted, fully-configured state without going through HTTP.</summary>
    private static void Adopt(Fixture f, Guid id, long revision = 5, string org = OrgA)
    {
        var row = f.RowFor(id, org);
        row.Revision = revision;
        row.SchemaVersion = D4TestConfigurationProvider.CurrentSchemaVersion;
        row.Document = Document(
            (D4TestConfigurationProvider.Keys.Endpoint, "https://one.example"),
            (D4TestConfigurationProvider.Keys.Database, "main"),
            (D4TestConfigurationProvider.Keys.Region, "eu"));
    }

    private static ConnectorConfigurationDocument Document(params (string Key, string Value)[] pairs)
        => ConnectorConfigurationDocument.Create(pairs.Select(p =>
            new KeyValuePair<string, ConnectorConfigurationValue>(
                p.Key, ConnectorConfigurationValue.FromString(p.Value))));

    // ── Request helpers ───────────────────────────────────────────────────────

    private static HttpRequestMessage Put(Guid id, string? ifMatch, string json)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, ConfigRoute(id))
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (ifMatch is not null)
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return request;
    }

    private static string ValidBody(int schemaVersion = D4TestConfigurationProvider.CurrentSchemaVersion,
        string? secrets = null, string endpoint = "https://two.example")
        => $$"""
            {
              "schema_version": {{schemaVersion}},
              "values": { "endpoint": "{{endpoint}}", "database": "main" }
              {{(secrets is null ? "" : ", \"secrets\": " + secrets)}}
            }
            """;

    private static string SetApiKey => $$"""[{ "key": "api_key", "action": "set", "value": "{{SecretValue}}" }]""";

    private static async Task<JsonElement> BodyOf(HttpResponseMessage response)
        => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static string? ErrorCode(JsonElement body)
        => body.GetProperty("errors").EnumerateArray().FirstOrDefault().TryGetProperty("code", out var c)
            ? c.GetString()
            : null;

    // ═════════════════════════════════════════════════════════════════════════
    //  SCHEMA
    // ═════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Schema_DescribesEveryDeclaredField()
    {
        using var f = Fixture.Build();

        var response = await f.Client().GetAsync(SchemaRoute(Generic));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var data = (await BodyOf(response)).GetProperty("data");
        data.GetProperty("source_system").GetString()
            .Should().Be(D4TestConfigurationProvider.TestSourceSystem);
        data.GetProperty("schema_version").GetInt32()
            .Should().Be(D4TestConfigurationProvider.CurrentSchemaVersion);

        var fields = data.GetProperty("fields").EnumerateArray().ToList();
        fields.Should().HaveCount(7);
        fields.Select(x => x.GetProperty("key").GetString())
            .Should().Contain(["endpoint", "database", "region", "api_key", "optional_token"]);
    }

    [Fact]
    public async Task Schema_NeverCarriesADefaultForASecretField()
    {
        using var f = Fixture.Build();

        var data = (await BodyOf(await f.Client().GetAsync(SchemaRoute(Generic)))).GetProperty("data");

        foreach (var field in data.GetProperty("fields").EnumerateArray()
                     .Where(x => x.GetProperty("secret").GetBoolean()))
        {
            field.GetProperty("default").ValueKind.Should().Be(JsonValueKind.Null,
                "a secret default would be a plaintext credential inside metadata that is safe to " +
                "publish");
        }
    }

    [Fact]
    public async Task Schema_CarriesTheServerOwnedDefaultForANonSecretField()
    {
        using var f = Fixture.Build();

        var region = (await BodyOf(await f.Client().GetAsync(SchemaRoute(Generic))))
            .GetProperty("data").GetProperty("fields").EnumerateArray()
            .Single(x => x.GetProperty("key").GetString() == "region");

        region.GetProperty("default").GetString().Should().Be("eu");
        region.GetProperty("allowed_values").EnumerateArray()
            .Select(v => v.GetString()).Should().BeEquivalentTo(["eu", "us"]);
    }

    /// <summary>The schema is metadata about a TYPE and discloses nothing about the tenant.</summary>
    [Theory]
    [InlineData("employee")]
    [InlineData("analyst")]
    [InlineData("manager")]
    [InlineData("executive")]
    [InlineData("admin")]
    public async Task Schema_IsReadableByEveryOrganizationRole(string role)
    {
        using var f = Fixture.Build();

        (await f.Client(role: role).GetAsync(SchemaRoute(Generic)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Schema_IsReadableForALegacyManagedConnector()
    {
        using var f = Fixture.Build();

        // Reads stay open even though writes are fenced: an operator must be able to see what the
        // connector will need before the D5 cutover.
        (await f.Client().GetAsync(SchemaRoute(Legacy)))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Schema_ForASourceWithNoProvider_Is409()
    {
        using var f = Fixture.Build();

        var response = await f.Client().GetAsync(SchemaRoute(Unsupported));
        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        ErrorCode(await BodyOf(response)).Should().Be("CONFIGURATION_SOURCE_UNSUPPORTED");
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  READ
    // ═════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task UnadoptedRead_ReportsUnadoptedAndIssuesTheZeroETag()
    {
        using var f = Fixture.Build();

        var response = await f.Client().GetAsync(ConfigRoute(Generic));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        // The tag the FIRST write must present. Without it, creation would not be a compare-and-set.
        response.Headers.ETag!.ToString().Should().Be("\"cfg-1:0\"");

        var data = (await BodyOf(response)).GetProperty("data");
        data.GetProperty("adoption_state").GetString().Should().Be(ConnectorAdoptionState.Unconfigured);
        data.GetProperty("configuration_revision").GetInt64().Should().Be(0);
        data.GetProperty("configuration_schema_version").ValueKind.Should().Be(JsonValueKind.Null);
        data.GetProperty("configuration_verified").GetBoolean().Should().BeFalse();
        data.GetProperty("values").EnumerateObject().Should().BeEmpty();
    }

    [Fact]
    public async Task OwnershipState_IsReportedFromTheRowRatherThanTheSourceSystem()
    {
        // SUPERSEDES LegacyManagedRead_SaysSo, which asserted that EVERY Odoo connector reads as
        // legacy_managed. That was true of D4's source-wide fence and is now wrong: ownership is a
        // property of the connector's own row, so two Odoo connectors can legitimately report
        // different states.
        using var f = Fixture.Build(x => MakeLegacy(x, Legacy, revision: 0));

        var legacy = (await BodyOf(await f.Client().GetAsync(ConfigRoute(Legacy)))).GetProperty("data");
        legacy.GetProperty("adoption_state").GetString()
            .Should().Be(ConnectorAdoptionState.LegacyManaged,
                "this one still has a frozen legacy snapshot and has never been adopted");

        // Same source system, no snapshot, nothing configured — and a different answer.
        var generic = (await BodyOf(await f.Client().GetAsync(ConfigRoute(Generic)))).GetProperty("data");
        generic.GetProperty("adoption_state").GetString()
            .Should().Be(ConnectorAdoptionState.Unconfigured,
                "source_system no longer decides ownership; the row does");
    }

    [Fact]
    public async Task AdoptedRead_ReturnsTheStoredValuesAndTheMatchingETag()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic, revision: 7));

        var response = await f.Client().GetAsync(ConfigRoute(Generic));
        response.Headers.ETag!.ToString().Should().Be("\"cfg-1:7\"");

        var data = (await BodyOf(response)).GetProperty("data");
        data.GetProperty("adoption_state").GetString().Should().Be(ConnectorAdoptionState.GenericInitialUnverified);
        data.GetProperty("configuration_revision").GetInt64().Should().Be(7);
        data.GetProperty("values").GetProperty("endpoint").GetString().Should().Be("https://one.example");
        data.GetProperty("values").GetProperty("database").GetString().Should().Be("main");
    }

    [Fact]
    public async Task ConfiguredButEmptyDocument_ReadsAsAnEmptyObjectNotNull()
    {
        using var f = Fixture.Build(x =>
        {
            var row = x.RowFor(Generic);
            row.Revision = 3;
            row.SchemaVersion = D4TestConfigurationProvider.CurrentSchemaVersion;
            row.Document = ConnectorConfigurationDocument.Empty;
        });

        var data = (await BodyOf(await f.Client().GetAsync(ConfigRoute(Generic)))).GetProperty("data");

        data.GetProperty("values").ValueKind.Should().Be(JsonValueKind.Object);
        data.GetProperty("values").EnumerateObject().Should().BeEmpty();
        data.GetProperty("adoption_state").GetString().Should().Be(ConnectorAdoptionState.GenericInitialUnverified);
    }

    [Fact]
    public async Task ConfigurationVerified_IsTrueOnlyWhenTheVerifiedEpochIsTheCurrentOne()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 9);
            x.RowFor(Generic).VerifiedRevision = 9;
        });

        var data = (await BodyOf(await f.Client().GetAsync(ConfigRoute(Generic)))).GetProperty("data");
        data.GetProperty("configuration_verified").GetBoolean().Should().BeTrue();
        data.GetProperty("verified_configuration_revision").GetInt64().Should().Be(9);
    }

    [Fact]
    public async Task AStaleVerification_ReportsUnverifiedWhileStillShowingWhichEpochWasProven()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 9);
            x.RowFor(Generic).VerifiedRevision = 8;
        });

        var data = (await BodyOf(await f.Client().GetAsync(ConfigRoute(Generic)))).GetProperty("data");

        data.GetProperty("configuration_verified").GetBoolean().Should().BeFalse();
        data.GetProperty("verified_configuration_revision").GetInt64().Should().Be(8,
            "the record of what was last proven good survives and is useful");
    }

    [Fact]
    public async Task StoredSchemaOlderThanTheProvider_IsStillReadable()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic);
            x.RowFor(Generic).SchemaVersion = 1;   // provider is 2
        });

        var response = await f.Client().GetAsync(ConfigRoute(Generic));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var data = (await BodyOf(response)).GetProperty("data");
        data.GetProperty("configuration_schema_version").GetInt32().Should().Be(1);
        data.GetProperty("provider_schema_version").GetInt32()
            .Should().Be(D4TestConfigurationProvider.CurrentSchemaVersion,
                "both versions are exposed so a client can SEE an upgrade is pending rather than " +
                "discovering it when a write is refused");
    }

    [Fact]
    public async Task StoredSchemaNewerThanTheProvider_IsRefusedRatherThanMisrendered()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic);
            x.RowFor(Generic).SchemaVersion = 99;
        });

        var response = await f.Client().GetAsync(ConfigRoute(Generic));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        ErrorCode(await BodyOf(response)).Should().Be("CONFIGURATION_SCHEMA_UNSUPPORTED");
    }

    // ── Secret status contract ────────────────────────────────────────────────

    [Fact]
    public async Task NoCredentialReference_ReportsEveryDeclaredSecretAsNotConfigured()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic);
            x.Connectors.FindAsync(Generic, OrgA).GetAwaiter().GetResult()!.CredentialRef = "";
        });

        var data = (await BodyOf(await f.Client().GetAsync(ConfigRoute(Generic)))).GetProperty("data");

        data.GetProperty("secrets_status").GetString().Should().Be(ConnectorSecretsStatus.NotConfigured);

        // An EMPTY list would say "this connector has no secrets", which is a different and false
        // statement.
        var secrets = data.GetProperty("secrets").EnumerateArray().ToList();
        secrets.Should().HaveCount(2);
        secrets.Should().OnlyContain(s => s.GetProperty("configured").GetBoolean() == false);
    }

    [Fact]
    public async Task ACanonicalReferenceWithNothingStored_StillReadsAsNotConfigured()
    {
        // THE §21 RE-DERIVATION, and the reason it was needed.
        //
        // Since registration DERIVES a canonical credential reference, every connector has one from
        // birth — so the old "reference is null -> not_configured" arm now only ever fires for rows
        // created before that change. Without re-deriving, two connectors in IDENTICAL states would
        // report differently depending on WHEN they were registered: an old one not_configured, a
        // new one available-with-everything-false.
        //
        // Vault answering with none of the declared keys present IS "nothing is stored", which is
        // exactly what not_configured has always meant. Deriving it from the ANSWER rather than
        // from the reference makes the vocabulary independent of registration date.
        using var f = Fixture.Build(x => Adopt(x, Generic));

        var data = (await BodyOf(await f.Client().GetAsync(ConfigRoute(Generic)))).GetProperty("data");

        data.GetProperty("secrets_status").GetString()
            .Should().Be(ConnectorSecretsStatus.NotConfigured,
                "a canonical reference is a PATH, not evidence that a credential was ever written");

        data.GetProperty("secrets").EnumerateArray()
            .Should().OnlyContain(e => e.GetProperty("configured").GetBoolean() == false);
    }

    [Fact]
    public async Task AStoredSecret_ReportsConfiguredTrueWithoutRevealingIt()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic);
            x.Secrets.StoreSecretAsync(
                CredentialReference.Parse(CredRef(Generic), "development", Guid.Parse(OrgA), Generic),
                "api_key", SecretValue).GetAwaiter().GetResult();
        });

        var raw = await (await f.Client().GetAsync(ConfigRoute(Generic))).Content.ReadAsStringAsync();
        raw.Should().NotContain(SecretValue);

        var data = JsonDocument.Parse(raw).RootElement.GetProperty("data");
        data.GetProperty("secrets_status").GetString().Should().Be(ConnectorSecretsStatus.Available);
        data.GetProperty("secrets").EnumerateArray()
            .Single(s => s.GetProperty("key").GetString() == "api_key")
            .GetProperty("configured").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task AnUnreachableCredentialStore_Is200WithUnavailable_NotAFalseNotConfigured()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic);
            x.Secrets.ThrowOnConfiguredKeyRead =
                new VaultSecretStoreException("credential service unreachable");
        });

        var response = await f.Client().GetAsync(ConfigRoute(Generic));

        // The CONFIGURATION was read successfully; only one field of the answer is unavailable.
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var data = (await BodyOf(response)).GetProperty("data");
        data.GetProperty("secrets_status").GetString().Should().Be(ConnectorSecretsStatus.Unavailable);
        data.GetProperty("secrets").ValueKind.Should().Be(JsonValueKind.Null,
            "null means we do not know; an empty list would mean there are none");
    }

    [Fact]
    public async Task ACorruptCredentialReference_IsReportedAsInvalid_NotAsNotConfigured()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic);
            // Present, and unusable: a real fault an operator must investigate rather than a
            // connector nobody has set up yet.
            x.Connectors.FindAsync(Generic, OrgA).GetAwaiter().GetResult()!.CredentialRef =
                "vault:secret/orqentra/development/organizations/" + OrgB + "/connectors/" + Generic;
        });

        var response = await f.Client().GetAsync(ConfigRoute(Generic));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var data = (await BodyOf(response)).GetProperty("data");
        data.GetProperty("secrets_status").GetString()
            .Should().Be(ConnectorSecretsStatus.CredentialReferenceInvalid);
        data.GetProperty("secrets").ValueKind.Should().Be(JsonValueKind.Null);

        (await response.Content.ReadAsStringAsync()).Should().NotContain("vault:secret",
            "the reference itself is never returned in any state");
    }

    [Fact]
    public async Task APendingMutation_IsAnsweredWithZeroCredentialStoreCalls()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic);
            var row = x.RowFor(Generic);
            row.Pending = Guid.NewGuid();
            row.PendingSince = DateTimeOffset.UtcNow.AddMinutes(-5);
            row.BaseVersion = 3;
        });

        var response = await f.Client().GetAsync(ConfigRoute(Generic));
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var data = (await BodyOf(response)).GetProperty("data");
        data.GetProperty("recovery_required").GetBoolean().Should().BeTrue();
        data.GetProperty("secrets_status").GetString().Should().Be(ConnectorSecretsStatus.RecoveryRequired);
        data.GetProperty("secrets").ValueKind.Should().Be(JsonValueKind.Null);

        // THE POINT OF THE TEST. Mid-mutation the stored state is legitimately ambiguous, so a
        // configured true/false computed then would be a fact about a moment with no meaning.
        f.Vault.TotalVaultCalls.Should().Be(0);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  WRITE — the fence
    // ═════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// T16 — THE COMPLETE SEVEN-STATE GENERIC-PUT FENCE.
    ///
    /// This REPLACES the D4 source-wide Odoo fence, which refused every generic write to every Odoo
    /// connector unconditionally. That rule was correct for a RACE reason, not a policy one: the
    /// legacy configure route could create an _odoo_config between a check and a write, having no
    /// epoch, no marker and no compare-and-set to coordinate with. Both of that rule's premises are
    /// gone — the route is a tombstone that writes nothing, and detection output moved to its own
    /// reserved key — so the fence is now a property of the connector's OWNERSHIP STATE.
    ///
    /// Every state is named explicitly, including the ones that ALLOW the write. A table listing
    /// only refusals would silently permit any state added later, and "which states may be written"
    /// is precisely the question this phase exists to answer.
    /// </summary>
    [Theory]
    // state 6: configuration still lives in the frozen snapshot and has never been projected.
    // An ordinary write must not perform that ownership transition.
    [InlineData(0L, null, false, true,  HttpStatusCode.Conflict, "ODOO_LEGACY_ADOPTION_REQUIRED")]
    // state 4: adopted, never verified, FROZEN. Legacy fallback and generic configuration share one
    // credential, so a write here would move the credential underneath the configuration that is
    // still executing.
    [InlineData(1L, null, false, true,  HttpStatusCode.Conflict, "ODOO_ADOPTION_VERIFICATION_REQUIRED")]
    // state 7: never legacy, nothing configured - freely writable.
    [InlineData(0L, null, false, false, HttpStatusCode.OK,       null)]
    // state 5: never legacy, configured, unverified. Identical columns to state 4 and its opposite:
    // there is no frozen legacy state to protect, so editing is allowed.
    [InlineData(1L, null, false, false, HttpStatusCode.OK,       null)]
    // state 3: activated previously, configuration since changed.
    [InlineData(5L, 4L,   false, false, HttpStatusCode.OK,       null)]
    // state 2: activated and current.
    [InlineData(5L, 5L,   false, false, HttpStatusCode.OK,       null)]
    // state 1: a secret mutation owns the marker. Left to the D3 compare-and-set, which names the
    // condition precisely and points at the recovery surface.
    [InlineData(5L, 5L,   true,  false, HttpStatusCode.Conflict, "CONFIGURATION_SECRET_MUTATION_PENDING")]
    public async Task TheGenericPutFence_AnswersFromOwnershipState(
        long revision, long? verified, bool pending, bool legacySnapshot,
        HttpStatusCode expectedStatus, string? expectedCode)
    {
        using var f = Fixture.Build(x =>
        {
            var row = x.RowFor(Generic);
            row.Revision = revision;
            row.VerifiedRevision = verified;
            row.Pending = pending ? Guid.NewGuid() : null;
            row.PendingSince = pending ? DateTimeOffset.UtcNow : null;
            row.LegacySnapshot = legacySnapshot
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["url"] = "https://odoo.example.com",
                    ["database"] = "db",
                    ["username"] = "admin",
                    ["api_mode"] = "auto",
                }
                : null;
            if (revision > 0)
            {
                row.SchemaVersion = D4TestConfigurationProvider.CurrentSchemaVersion;
                row.Document = Document(
                    (D4TestConfigurationProvider.Keys.Endpoint, "https://one.example"),
                    (D4TestConfigurationProvider.Keys.Database, "main"),
                    (D4TestConfigurationProvider.Keys.Region, "eu"));
            }
        });

        // At epoch 0 the write is a CREATE, so every required secret must be supplied; above it,
        // an omitted secret means Retain. Sending the right shape for each keeps this test about
        // the FENCE rather than about validation.
        var body = revision == 0 ? ValidBody(secrets: SetApiKey) : ValidBody();

        var response = await f.Client().SendAsync(
            Put(Generic, $"\"cfg-1:{revision}\"", body));

        response.StatusCode.Should().Be(expectedStatus);
        if (expectedCode is not null)
            ErrorCode(await BodyOf(response)).Should().Be(expectedCode);
    }

    /// <summary>
    /// A refused state changes NOTHING and reaches no audit — the fence precedes both.
    /// </summary>
    [Theory]
    [InlineData(0L, "ODOO_LEGACY_ADOPTION_REQUIRED")]         // state 6
    [InlineData(1L, "ODOO_ADOPTION_VERIFICATION_REQUIRED")]   // state 4
    public async Task AFencedWrite_ChangesNothingAndIsNeverAudited(long revision, string expectedCode)
    {
        using var f = Fixture.Build(x => MakeLegacy(x, Generic, revision));

        var response = await f.Client().SendAsync(
            Put(Generic, $"\"cfg-1:{revision}\"", ValidBody()));

        ErrorCode(await BodyOf(response)).Should().Be(expectedCode);
        f.RowFor(Generic).Revision.Should().Be(revision, "the epoch must not move");
        f.RowFor(Generic).VerifiedRevision.Should().BeNull();
        f.Audit.RequestedCount.Should().Be(0,
            "the fence precedes the audit, so nothing was even attempted");
    }

    /// <summary>
    /// The fence is a property of the TARGET, so it answers identically however malformed the
    /// request is. Anything else would leak that a differently-shaped request might have worked.
    /// </summary>
    [Theory]
    [InlineData(null, "{}")]
    [InlineData("\"cfg-1:99\"", "{}")]
    public async Task TheOwnershipFence_AnswersTheSameRegardlessOfTheRequest(string? ifMatch, string body)
    {
        using var f = Fixture.Build(x => MakeLegacy(x, Generic, revision: 0));

        var response = await f.Client().SendAsync(Put(Generic, ifMatch, body));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        ErrorCode(await BodyOf(response)).Should().Be("ODOO_LEGACY_ADOPTION_REQUIRED");
        f.RowFor(Generic).Revision.Should().Be(0);
    }

    /// <summary>
    /// MODEL BINDING IS THE ONE BOUNDARY THE FENCE CANNOT PRECEDE, and that is worth stating
    /// rather than hiding.
    ///
    /// A body that is not JSON at all is rejected by ASP.NET before any action code runs, so a
    /// fenced connector answers 400/422 instead of 409. That leaks nothing about the connector —
    /// the same answer comes back for every id, real or invented, and no state is touched.
    /// </summary>
    [Fact]
    public async Task AnUnparseableBody_IsRefusedBeforeTheFenceIsEvenReached()
    {
        using var f = Fixture.Build(x => MakeLegacy(x, Generic, revision: 0));

        var response = await f.Client().SendAsync(Put(Generic, "garbage", "not json at all"));

        response.StatusCode.Should().BeOneOf(
            HttpStatusCode.BadRequest, HttpStatusCode.UnsupportedMediaType,
            HttpStatusCode.UnprocessableEntity);
        f.RowFor(Generic).Revision.Should().Be(0, "nothing was touched either way");
        f.Audit.RequestedCount.Should().Be(0);
    }

    /// <summary>Puts a connector into a legacy-owned state (6 at epoch 0, 4 above it).</summary>
    private static void MakeLegacy(Fixture f, Guid id, long revision)
    {
        var row = f.RowFor(id);
        row.Revision = revision;
        row.VerifiedRevision = null;
        row.LegacySnapshot = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["url"] = "https://odoo.example.com",
            ["database"] = "db",
            ["username"] = "admin",
            ["api_mode"] = "auto",
        };
        if (revision > 0)
        {
            row.SchemaVersion = D4TestConfigurationProvider.CurrentSchemaVersion;
            row.Document = Document(
                (D4TestConfigurationProvider.Keys.Endpoint, "https://one.example"),
                (D4TestConfigurationProvider.Keys.Database, "main"),
                (D4TestConfigurationProvider.Keys.Region, "eu"));
        }
    }

    [Fact]
    public async Task ASourceWithNoProvider_CannotBeConfigured()
    {
        using var f = Fixture.Build();

        var response = await f.Client().SendAsync(Put(Unsupported, "\"cfg-1:0\"", ValidBody()));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        ErrorCode(await BodyOf(response)).Should().Be("CONFIGURATION_SOURCE_UNSUPPORTED");
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  WRITE — the precondition
    // ═════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AMissingIfMatch_Is428_NotAPermissiveDefault()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic));

        var response = await f.Client().SendAsync(Put(Generic, null, ValidBody()));

        response.StatusCode.Should().Be(HttpStatusCode.PreconditionRequired);
        ErrorCode(await BodyOf(response)).Should().Be("CONFIGURATION_PRECONDITION_REQUIRED");
        f.RowFor(Generic).Revision.Should().Be(5);
    }

    [Theory]
    [InlineData("*")]
    [InlineData("W/\"cfg-1:5\"")]
    [InlineData("\"cfg-1:5\", \"cfg-1:6\"")]
    [InlineData("cfg-1:5")]
    [InlineData("\"cfg-2:5\"")]
    [InlineData("\"cfg-1:-1\"")]
    public async Task AMalformedIfMatch_Is400(string ifMatch)
    {
        using var f = Fixture.Build(x => Adopt(x, Generic));

        var response = await f.Client().SendAsync(Put(Generic, ifMatch, ValidBody()));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        ErrorCode(await BodyOf(response)).Should().Be("CONFIGURATION_PRECONDITION_MALFORMED");
    }

    /// <summary>
    /// A RECOVERY ETag is well-formed, addresses the same connector, and even carries the right
    /// number — and it is still refused, because it proves the caller looked at a different
    /// resource.
    /// </summary>
    [Fact]
    public async Task ARecoveryETag_IsNotSpendableOnAConfigurationWrite()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic));

        var response = await f.Client().SendAsync(
            Put(Generic, ConnectorRecoveryETag.Format(5), ValidBody()));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        ErrorCode(await BodyOf(response)).Should().Be("CONFIGURATION_PRECONDITION_MALFORMED");
        f.RowFor(Generic).Revision.Should().Be(5);
    }

    [Fact]
    public async Task AStaleIfMatch_Is412AndChangesNothing()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic, revision: 5));

        var response = await f.Client().SendAsync(Put(Generic, "\"cfg-1:4\"", ValidBody()));

        response.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        var body = await BodyOf(response);
        ErrorCode(body).Should().Be("CONFIGURATION_PRECONDITION_FAILED");
        body.GetProperty("data").GetProperty("configuration_applied").GetBoolean().Should().BeFalse();
        f.RowFor(Generic).Revision.Should().Be(5);
    }

    [Fact]
    public async Task NoFailureResponse_CarriesAnETag()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic));
        var client = f.Client();

        var failures = new[]
        {
            await client.SendAsync(Put(Generic, null, ValidBody())),                    // 428
            await client.SendAsync(Put(Generic, "*", ValidBody())),                     // 400
            await client.SendAsync(Put(Generic, "\"cfg-1:4\"", ValidBody())),           // 412
            await client.SendAsync(Put(Generic, "\"cfg-1:5\"", ValidBody(schemaVersion: 1))), // 409
            await client.SendAsync(Put(Missing, "\"cfg-1:0\"", ValidBody())),           // 404
        };

        foreach (var response in failures)
        {
            response.IsSuccessStatusCode.Should().BeFalse();
            response.Headers.ETag.Should().BeNull(
                "an ETag on a failed response is the strongest possible signal that the request " +
                "succeeded, and a client caching it would send a matching If-Match and believe it " +
                "was in sync");
        }
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  WRITE — schema version
    // ═════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ARequestDeclaringTheWrongSchemaVersion_Is409()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic));

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:5\"", ValidBody(schemaVersion: 1)));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        ErrorCode(await BodyOf(response)).Should().Be("CONFIGURATION_SCHEMA_VERSION_MISMATCH");
    }

    [Fact]
    public async Task AStoredSchemaOlderThanTheProvider_RefusesTheWriteRatherThanMigrating()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic);
            x.RowFor(Generic).SchemaVersion = 1;
        });

        var response = await f.Client().SendAsync(Put(Generic, "\"cfg-1:5\"", ValidBody()));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        ErrorCode(await BodyOf(response)).Should().Be("CONFIGURATION_SCHEMA_UPGRADE_REQUIRED");
        f.RowFor(Generic).SchemaVersion.Should().Be(1, "nothing is migrated automatically");
    }

    [Fact]
    public async Task AStoredSchemaNewerThanTheProvider_RefusesTheWrite()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic);
            x.RowFor(Generic).SchemaVersion = 99;
        });

        var response = await f.Client().SendAsync(Put(Generic, "\"cfg-1:5\"", ValidBody()));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        ErrorCode(await BodyOf(response)).Should().Be("CONFIGURATION_SCHEMA_UNSUPPORTED");
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  WRITE — validation
    // ═════════════════════════════════════════════════════════════════════════

    [Theory]
    // Unknown field.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m","nope":"x"}}""")]
    // Wrong scalar type for a Uri field.
    [InlineData("""{"schema_version":2,"values":{"endpoint":42,"database":"m"}}""")]
    // A secret arriving through the non-secret document - the path that gets PERSISTED.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m","api_key":"x"}}""")]
    // Nested value: the bounded model has three scalar kinds and no container kind.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":{"x":1}}}""")]
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":["m"]}}""")]
    // Null is not a value; omitting the key is how a value is left unset.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":null}}""")]
    // Required field missing.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example"}}""")]
    // Constraint violations.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"not-a-uri","database":"m"}}""")]
    [InlineData("""{"schema_version":2,"values":{"endpoint":"ftp://a.example","database":"m"}}""")]
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m","region":"antarctica"}}""")]
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m","timeout_seconds":9999}}""")]
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m","timeout_seconds":1.5}}""")]
    // A non-secret field routed through the secret path.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"secrets":[{"key":"database","action":"set","value":"x"}]}""")]
    // Unknown secret field.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"secrets":[{"key":"nope","action":"set","value":"x"}]}""")]
    // An empty string is NEVER a clear.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"secrets":[{"key":"api_key","action":"set","value":""}]}""")]
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"secrets":[{"key":"api_key","action":"set","value":"   "}]}""")]
    // Set with no value at all.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"secrets":[{"key":"api_key","action":"set"}]}""")]
    // Retain and Clear must not carry a value property - INCLUDING a null one.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"secrets":[{"key":"api_key","action":"retain","value":null}]}""")]
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"secrets":[{"key":"api_key","action":"retain","value":"x"}]}""")]
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"secrets":[{"key":"optional_token","action":"clear","value":null}]}""")]
    // A required secret cannot be cleared.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"secrets":[{"key":"api_key","action":"clear"}]}""")]
    // Duplicate secret keys make the request ambiguous.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"secrets":[{"key":"api_key","action":"retain"},{"key":"api_key","action":"clear"}]}""")]
    // Unknown request and entry properties.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"force":true}""")]
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"secrets":[{"key":"api_key","action":"retain","extra":1}]}""")]
    // schema_version is mandatory and must be an integer.
    [InlineData("""{"values":{"endpoint":"https://a.example","database":"m"}}""")]
    [InlineData("""{"schema_version":"2","values":{"endpoint":"https://a.example","database":"m"}}""")]
    // values is mandatory.
    [InlineData("""{"schema_version":2}""")]
    [InlineData("""{"schema_version":2,"values":[]}""")]
    // secrets must be an array of objects.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"secrets":{}}""")]
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"secrets":["api_key"]}""")]
    // An unknown action.
    [InlineData("""{"schema_version":2,"values":{"endpoint":"https://a.example","database":"m"},"secrets":[{"key":"api_key","action":"delete"}]}""")]
    public async Task AnInvalidRequest_Is422AndReachesNeitherStore(string body)
    {
        using var f = Fixture.Build(x => Adopt(x, Generic));

        var response = await f.Client().SendAsync(Put(Generic, "\"cfg-1:5\"", body));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        f.RowFor(Generic).Revision.Should().Be(5, "validation precedes every side effect");
        f.Vault.TotalVaultCalls.Should().Be(0);
        f.Audit.RequestedCount.Should().Be(0);
    }

    [Fact]
    public async Task ValidationErrors_NameFieldKeysAndNeverValues()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic));

        var response = await f.Client().SendAsync(Put(Generic, "\"cfg-1:5\"", $$"""
            {
              "schema_version": 2,
              "values": { "endpoint": "https://a.example", "database": "m" },
              "secrets": [{ "key": "api_key", "action": "retain", "value": "{{SecretValue}}" }]
            }
            """));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        var raw = await response.Content.ReadAsStringAsync();
        raw.Should().Contain("api_key", "the field key is schema-level information");
        raw.Should().NotContain(SecretValue, "a rejected request must not echo the credential back");
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  WRITE — the happy paths
    // ═════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AFirstConfigurationWithNoSecrets_AdoptsWithoutTouchingTheCredentialStore()
    {
        using var f = Fixture.Build();

        var response = await f.Client().SendAsync(Put(NoSecret, "\"cfg-1:0\"", """
            { "schema_version": 1, "values": { "endpoint": "https://new.example" } }
            """));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag!.ToString().Should().Be("\"cfg-1:1\"");

        var row = f.RowFor(NoSecret);
        row.Revision.Should().Be(1);
        row.SchemaVersion.Should().Be(1);
        row.Pending.Should().BeNull();

        f.Vault.TotalVaultCalls.Should().Be(0);
        f.Store.CombinedWrites.Should().Be(1, "one request must produce exactly one statement");
    }

    /// <summary>
    /// THE CASE THE COMBINED PRIMITIVE EXISTS FOR. Adoption and the first credential in one request:
    /// revision 0 -> 1, with the marker claimed in the same row image. The D3 begin primitive cannot
    /// express this, because its predicate reads the OLD epoch, which is 0.
    /// </summary>
    [Fact]
    public async Task AFirstConfigurationWithASecret_GoesFromZeroToOneInOneEpoch()
    {
        using var f = Fixture.Build();

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:0\"", ValidBody(secrets: SetApiKey)));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag!.ToString().Should().Be("\"cfg-1:1\"");

        var row = f.RowFor(Generic);
        row.Revision.Should().Be(1, "NEVER 0 -> 2");
        row.Pending.Should().BeNull("the marker was released after the credential store confirmed");

        f.Store.CombinedWrites.Should().Be(1);
        f.Vault.Applies.Should().Be(1, "one request, one credential-store mutation");

        var data = (await BodyOf(response)).GetProperty("data");
        data.GetProperty("configuration_applied").GetBoolean().Should().BeTrue();
        data.GetProperty("secret_application_status").GetString()
            .Should().Be(ConnectorSecretApplicationStatus.Applied);
        data.GetProperty("recovery_required").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task AMixedWrite_AdvancesTheEpochExactlyOnce()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic, revision: 5));

        var response = await f.Client().SendAsync(Put(Generic, "\"cfg-1:5\"",
            ValidBody(secrets: SetApiKey, endpoint: "https://moved.example")));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag!.ToString().Should().Be("\"cfg-1:6\"");

        var row = f.RowFor(Generic);
        row.Revision.Should().Be(6, "N -> N+1, never N -> N+2");
        row.Document.Values["endpoint"].StringValue.Should().Be("https://moved.example");
        f.Store.CombinedWrites.Should().Be(1);
    }

    [Fact]
    public async Task ANonSecretOnlyWrite_AdvancesTheEpochAndContactsNoCredentialStore()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic, revision: 5));

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:5\"", ValidBody(endpoint: "https://moved.example")));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        f.RowFor(Generic).Revision.Should().Be(6);
        f.Vault.TotalVaultCalls.Should().Be(0);

        (await BodyOf(response)).GetProperty("data").GetProperty("secret_application_status")
            .GetString().Should().Be(ConnectorSecretApplicationStatus.NotAttempted);
    }

    [Fact]
    public async Task AnOmittedSecret_IsRetainedAndNeverReachesTheCredentialStore()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic, revision: 5));

        // Editing an endpoint must never require re-typing a credential the caller may not possess.
        await f.Client().SendAsync(Put(Generic, "\"cfg-1:5\"", ValidBody(endpoint: "https://moved.example")));

        f.Vault.AppliedChanges.Should().BeEmpty();
    }

    [Fact]
    public async Task AnExplicitRetain_IsAlsoDroppedAtTheBoundary()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic, revision: 5));

        var response = await f.Client().SendAsync(Put(Generic, "\"cfg-1:5\"", ValidBody(
            secrets: """[{ "key": "api_key", "action": "retain" }]""",
            endpoint: "https://moved.example")));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        f.Vault.TotalVaultCalls.Should().Be(0, "a retained field structurally cannot reach the store");
        f.RowFor(Generic).Revision.Should().Be(6);
    }

    [Fact]
    public async Task ClearingAnOptionalSecret_ReachesTheCredentialStoreAsAClear()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic, revision: 5));

        var response = await f.Client().SendAsync(Put(Generic, "\"cfg-1:5\"", ValidBody(
            secrets: """[{ "key": "optional_token", "action": "clear" }]""")));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        f.Vault.AppliedChanges.Should().ContainSingle()
            .Which.Kind.Should().Be(SecretFieldChangeKind.Clear);
    }

    /// <summary>
    /// AN EMPTY STRING IS NEVER A CLEAR, and this has to be proven on an OPTIONAL secret.
    ///
    /// On a REQUIRED secret the request is refused anyway, because clearing a required credential
    /// is separately forbidden — so a bug that silently reinterpreted "" as a clear would still
    /// produce 422 there, hiding behind the right answer for the wrong reason. Only an optional
    /// field, where a clear WOULD be legitimate, can tell the two apart.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AnEmptyValueOnAnOptionalSecret_IsRejectedAndNeverTreatedAsAClear(string value)
    {
        using var f = Fixture.Build(x => Adopt(x, Generic, revision: 5));

        var response = await f.Client().SendAsync(Put(Generic, "\"cfg-1:5\"", ValidBody(
            secrets: $$"""[{ "key": "optional_token", "action": "set", "value": "{{value}}" }]""")));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity,
            "a blanked form field must not be able to delete a working credential");

        f.Vault.TotalVaultCalls.Should().Be(0);
        f.Vault.AppliedChanges.Should().BeEmpty("no clear may reach the credential store");
        f.RowFor(Generic).Revision.Should().Be(5);

        (await response.Content.ReadAsStringAsync())
            .Should().Contain("optional_token", "the error must name the field the caller must fix");
    }

    [Fact]
    public async Task ClearingARequiredSecret_IsRefusedBeforeAnyCredentialStoreContact()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic, revision: 5));

        var response = await f.Client().SendAsync(Put(Generic, "\"cfg-1:5\"", ValidBody(
            secrets: """[{ "key": "api_key", "action": "clear" }]""")));

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        f.Vault.TotalVaultCalls.Should().Be(0);
        f.RowFor(Generic).Revision.Should().Be(5);
    }

    [Fact]
    public async Task ValuesAreACompleteReplacement_SoAnOmittedKeyIsRemoved()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            x.RowFor(Generic).Document = Document(
                ("endpoint", "https://one.example"), ("database", "main"), ("region", "us"));
        });

        // region is omitted, so it falls back to its server-owned default rather than persisting.
        await f.Client().SendAsync(Put(Generic, "\"cfg-1:5\"", ValidBody()));

        f.RowFor(Generic).Document.Values["region"].StringValue.Should().Be("eu");
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  WRITE — no-op
    // ═════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ATrueNoOp_Returns200WithoutAdvancingTheEpochOrAuditing()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            x.RowFor(Generic).Document = Document(
                ("endpoint", "https://one.example"), ("database", "main"), ("region", "eu"));
        });

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:5\"", ValidBody(endpoint: "https://one.example")));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag!.ToString().Should().Be("\"cfg-1:5\"", "the epoch did not move");

        f.RowFor(Generic).Revision.Should().Be(5);
        f.Vault.TotalVaultCalls.Should().Be(0);
        f.Audit.RequestedCount.Should().Be(0,
            "a no-op changes nothing, and auditing it would fill an append-only trail with records " +
            "of nothing that a polling client could generate indefinitely");

        (await BodyOf(response)).GetProperty("data").GetProperty("configuration_applied")
            .GetBoolean().Should().BeFalse();
    }

    /// <summary>
    /// A STALE precondition must not become 200 merely because the body happens to equal current
    /// state. The caller acted on a view of the world that has since moved, and telling them it
    /// worked hides that.
    /// </summary>
    [Fact]
    public async Task AStaleIfMatch_IsNotRescuedByTheBodyMatchingCurrentState()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            x.RowFor(Generic).Document = Document(
                ("endpoint", "https://one.example"), ("database", "main"), ("region", "eu"));
        });

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:4\"", ValidBody(endpoint: "https://one.example")));

        response.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
    }

    [Fact]
    public async Task AdoptionIsNeverANoOp()
    {
        using var f = Fixture.Build();

        // Empty document, empty stored document, no secrets - and yet a real change, because the
        // connector is not adopted. Reporting 200 without adopting would claim success for nothing.
        var response = await f.Client().SendAsync(Put(NoSecret, "\"cfg-1:0\"", """
            { "schema_version": 1, "values": { "endpoint": "https://new.example" } }
            """));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        f.RowFor(NoSecret).Revision.Should().Be(1);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  WRITE — pending mutation
    // ═════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task APendingMutation_BlocksTheWriteWithNoOverride()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            var row = x.RowFor(Generic);
            row.Pending = Guid.NewGuid();
            row.PendingSince = DateTimeOffset.UtcNow;
            row.BaseVersion = 3;
        });

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:5\"", ValidBody(secrets: SetApiKey)));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var body = await BodyOf(response);
        ErrorCode(body).Should().Be("CONFIGURATION_SECRET_MUTATION_PENDING");
        body.GetProperty("data").GetProperty("recovery_required").GetBoolean().Should().BeTrue();

        f.RowFor(Generic).Revision.Should().Be(5);
        f.Vault.TotalVaultCalls.Should().Be(0);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  WRITE — credential reference integrity
    // ═════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ASecretWriteWithNoCredentialReference_Is409AndCreatesNoPath()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            x.Connectors.FindAsync(Generic, OrgA).GetAwaiter().GetResult()!.CredentialRef = "";
        });

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:5\"", ValidBody(secrets: SetApiKey)));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        ErrorCode(await BodyOf(response)).Should().Be("CONNECTOR_CREDENTIAL_REFERENCE_MISSING");
        f.Vault.TotalVaultCalls.Should().Be(0,
            "a credential must never be written to a location the connector's row does not name");
        f.RowFor(Generic).Revision.Should().Be(5);
    }

    [Fact]
    public async Task ASecretWriteWithACorruptCredentialReference_Is409BeforeAnyEpochIsSpent()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            x.Connectors.FindAsync(Generic, OrgA).GetAwaiter().GetResult()!.CredentialRef =
                "vault:secret/orqentra/development/organizations/" + OrgB + "/connectors/" + Generic;
        });

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:5\"", ValidBody(secrets: SetApiKey)));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        ErrorCode(await BodyOf(response)).Should().Be("CONNECTOR_CREDENTIAL_CONFIGURATION_INVALID");
        f.RowFor(Generic).Revision.Should().Be(5);
        f.Vault.TotalVaultCalls.Should().Be(0);
    }

    /// <summary>A corrupt reference must not block a write that changes no secret material.</summary>
    [Fact]
    public async Task ACorruptCredentialReference_DoesNotBlockANonSecretWrite()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            x.Connectors.FindAsync(Generic, OrgA).GetAwaiter().GetResult()!.CredentialRef = "nonsense";
        });

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:5\"", ValidBody(endpoint: "https://moved.example")));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        f.RowFor(Generic).Revision.Should().Be(6);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  WRITE — the credential-store failure taxonomy
    // ═════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// CASE A. The baseline read fails BEFORE the epoch is spent, so "nothing changed" is provable
    /// by POSITION in the sequence rather than by classifying an exception.
    /// </summary>
    [Fact]
    public async Task CaseA_BaselineUnreadable_ChangesNothingAtAll()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            x.Vault.ThrowOnBaseline = new VaultSecretStoreException("unreachable");
        });

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:5\"", ValidBody(secrets: SetApiKey)));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var body = await BodyOf(response);
        ErrorCode(body).Should().Be("CONFIGURATION_SECRET_STORE_UNAVAILABLE");

        var data = body.GetProperty("data");
        data.GetProperty("configuration_applied").GetBoolean().Should().BeFalse();
        data.GetProperty("secret_application_status").GetString()
            .Should().Be(ConnectorSecretApplicationStatus.NotAttempted);
        data.GetProperty("recovery_required").GetBoolean().Should().BeFalse();

        var row = f.RowFor(Generic);
        row.Revision.Should().Be(5, "no epoch was consumed");
        row.Pending.Should().BeNull("no marker was left");
        f.Vault.Applies.Should().Be(0);
    }

    /// <summary>
    /// CASE C. The credential store provably applied nothing — but the DOCUMENT was persisted and
    /// the epoch advanced. This is the accepted desired-configuration failure state, and the
    /// response must say exactly that rather than implying a rollback.
    /// </summary>
    [Fact]
    public async Task CaseC_DefiniteRejection_PersistsTheDocumentAndSaysTheCredentialDidNotChange()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            x.Vault.ThrowOnApply = new SecretMutationException(
                SecretMutationFailureKind.DefinitelyRejected, "refused before any write");
        });

        var response = await f.Client().SendAsync(Put(Generic, "\"cfg-1:5\"",
            ValidBody(secrets: SetApiKey, endpoint: "https://moved.example")));

        response.StatusCode.Should().Be(HttpStatusCode.BadGateway);
        response.Headers.ETag.Should().BeNull();

        var body = await BodyOf(response);
        ErrorCode(body).Should().Be("CONFIGURATION_SECRET_REJECTED");

        var data = body.GetProperty("data");
        data.GetProperty("configuration_revision").GetInt64().Should().Be(6);
        data.GetProperty("configuration_applied").GetBoolean().Should().BeTrue(
            "an HTTP failure here does NOT mean no PostgreSQL state changed");
        data.GetProperty("secret_application_status").GetString()
            .Should().Be(ConnectorSecretApplicationStatus.NotApplied);
        data.GetProperty("recovery_required").GetBoolean().Should().BeFalse(
            "a definite rejection is positive evidence, so the marker may be released");

        var row = f.RowFor(Generic);
        row.Revision.Should().Be(6);
        row.Document.Values["endpoint"].StringValue.Should().Be("https://moved.example");
        row.Pending.Should().BeNull();
        row.VerifiedRevision.Should().BeNull("verification goes stale by itself");
    }

    /// <summary>
    /// CASE B. Genuinely unknown. The marker STAYS SET: a timeout or a 5xx is not evidence that the
    /// server did not apply the write, and clearing on that basis is how a connector gets unblocked
    /// with credential material nobody can account for.
    /// </summary>
    [Fact]
    public async Task CaseB_UnknownOutcome_RetainsTheMarkerAndDemandsRecovery()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            x.Vault.ThrowOnApply = new SecretMutationException(
                SecretMutationFailureKind.OutcomeUnknown, "no usable answer");
        });

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:5\"", ValidBody(secrets: SetApiKey)));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var body = await BodyOf(response);
        ErrorCode(body).Should().Be("CONFIGURATION_SECRET_OUTCOME_UNKNOWN");

        var data = body.GetProperty("data");
        data.GetProperty("configuration_applied").GetBoolean().Should().BeTrue();
        data.GetProperty("secret_application_status").GetString()
            .Should().Be(ConnectorSecretApplicationStatus.Unknown,
                "never described as failed OR applied");
        data.GetProperty("recovery_required").GetBoolean().Should().BeTrue();

        var row = f.RowFor(Generic);
        row.Revision.Should().Be(6);
        row.Pending.Should().NotBeNull("the marker is deliberately retained");
        row.BaseVersion.Should().NotBeNull("and it stays fenceable");
    }

    /// <summary>
    /// A transport failure carries no status at all, so it is unknown by default. This is the
    /// conservative branch, and it must not be reachable only through an explicitly-typed exception.
    /// </summary>
    [Fact]
    public async Task AnUntypedTransportFailure_IsTreatedAsUnknown()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            x.Vault.ThrowOnApply = new HttpRequestException("connection reset");
        });

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:5\"", ValidBody(secrets: SetApiKey)));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        ErrorCode(await BodyOf(response)).Should().Be("CONFIGURATION_SECRET_OUTCOME_UNKNOWN");
        f.RowFor(Generic).Pending.Should().NotBeNull();
    }

    /// <summary>
    /// The credential landed and the marker would not release. Success must NOT be reported: a
    /// connector that is still blocked has not been successfully configured. The secret status is
    /// still honestly "applied", because that part IS known.
    /// </summary>
    [Fact]
    public async Task AnUnreleasableMarker_IsNotReportedAsSuccess()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            x.Store.FailCompletion = true;
        });

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:5\"", ValidBody(secrets: SetApiKey)));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var data = (await BodyOf(response)).GetProperty("data");
        data.GetProperty("secret_application_status").GetString()
            .Should().Be(ConnectorSecretApplicationStatus.Applied);
        data.GetProperty("recovery_required").GetBoolean().Should().BeTrue();
        f.RowFor(Generic).Pending.Should().NotBeNull();
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  AUDIT
    // ═════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task TheRequestAudit_IsWrittenBeforeAnyCredentialStoreContact()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            // If the audit came AFTER the baseline read, this would produce a Vault call.
            x.Audit.FailRequestedWith = new AuditLogWriteException("audit unavailable", new Exception());
        });

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:5\"", ValidBody(secrets: SetApiKey)));

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        ErrorCode(await BodyOf(response)).Should().Be("CONFIGURATION_AUDIT_UNAVAILABLE");

        f.Vault.TotalVaultCalls.Should().Be(0,
            "a configuration write that cannot be recorded does not happen");
        f.RowFor(Generic).Revision.Should().Be(5);
    }

    [Theory]
    // Every terminal outcome AFTER the request record exists must still attempt the completion
    // record. Without it a routine failed attempt is indistinguishable in the trail from an
    // operation that crashed mid-flight - and only one of those needs an operator.
    [InlineData("baseline")]
    [InlineData("rejected")]
    [InlineData("unknown")]
    [InlineData("success")]
    public async Task EveryTerminalOutcome_AlsoWritesACompletionRecord(string mode)
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            x.Vault.ThrowOnBaseline = mode == "baseline"
                ? new VaultSecretStoreException("unreachable") : null;
            x.Vault.ThrowOnApply = mode switch
            {
                "rejected" => new SecretMutationException(
                    SecretMutationFailureKind.DefinitelyRejected, "refused"),
                "unknown" => new SecretMutationException(
                    SecretMutationFailureKind.OutcomeUnknown, "no answer"),
                _ => null,
            };
        });

        await f.Client().SendAsync(Put(Generic, "\"cfg-1:5\"", ValidBody(secrets: SetApiKey)));

        f.Audit.RequestedCount.Should().Be(1);
        f.Audit.CompletedCount.Should().Be(1, $"the {mode} outcome must be recorded too");
    }

    [Fact]
    public async Task ACompletionAuditFailure_DoesNotTurnAppliedWorkIntoAClientFailure()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            x.Audit.FailCompletedWith = new Exception("audit database down");
        });

        var response = await f.Client().SendAsync(
            Put(Generic, "\"cfg-1:5\"", ValidBody(secrets: SetApiKey)));

        // Reporting failure here would push a client to REPLAY a credential change that already
        // applied, on the strength of an audit-database problem.
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        f.RowFor(Generic).Revision.Should().Be(6);
    }

    [Fact]
    public async Task AuditPayloads_CarryFieldNamesButNeverValuesOrCoordinates()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic, revision: 5));

        await f.Client().SendAsync(Put(Generic, "\"cfg-1:5\"",
            ValidBody(secrets: SetApiKey, endpoint: "https://audited.example")));

        var all = string.Join("\n", f.Audit.Serialised);

        all.Should().Contain("api_key:set", "the field key and operation kind are schema-level");
        all.Should().Contain("endpoint", "a changed non-secret key must be recorded");

        all.Should().NotContain(SecretValue);
        all.Should().NotContain("https://audited.example",
            "a changed VALUE is tenant data with no business in an audit row");
        all.Should().NotContain("vault:secret");
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  TENANCY AND AUTHORIZATION
    // ═════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData("employee")]
    [InlineData("analyst")]
    [InlineData("manager")]
    [InlineData("executive")]
    public async Task ReadingTheConfigurationValues_IsRefusedToEveryRoleBelowAdmin(string role)
    {
        using var f = Fixture.Build(x => Adopt(x, Generic));

        (await f.Client(role: role).GetAsync(ConfigRoute(Generic)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("employee")]
    [InlineData("analyst")]
    [InlineData("manager")]
    [InlineData("executive")]
    public async Task WritingTheConfiguration_IsRefusedToEveryRoleBelowAdmin(string role)
    {
        using var f = Fixture.Build(x => Adopt(x, Generic));

        var response = await f.Client(role: role).SendAsync(Put(Generic, "\"cfg-1:5\"", ValidBody()));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        f.RowFor(Generic).Revision.Should().Be(5);
    }

    /// <summary>
    /// A platform role is not a tenant role. A super_admin who is an employee in this organization
    /// gets an employee's answer.
    /// </summary>
    [Fact]
    public async Task APlatformSuperAdminWithoutAnAdminTenantRole_GetsNoEscalation()
    {
        using var f = Fixture.Build(x => Adopt(x, Generic));

        (await f.Client(role: "employee", platformRole: "super_admin").GetAsync(ConfigRoute(Generic)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await f.Client(role: "employee", platformRole: "super_admin")
                .SendAsync(Put(Generic, "\"cfg-1:5\"", ValidBody())))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task AnUnauthenticatedCaller_Is401OnEveryRoute()
    {
        using var f = Fixture.Build();
        var client = f.Factory.CreateClient();

        (await client.GetAsync(SchemaRoute(Generic))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.GetAsync(ConfigRoute(Generic))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.SendAsync(Put(Generic, "\"cfg-1:0\"", ValidBody())))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    /// <summary>
    /// A connector belonging to another organization is indistinguishable from one that does not
    /// exist. Both are 404, on every route, and the bodies must not differ.
    /// </summary>
    [Fact]
    public async Task AForeignConnectorAndAMissingOne_AreIndistinguishable()
    {
        using var f = Fixture.Build();
        var client = f.Client();

        foreach (var (route, name) in new[]
                 {
                     (SchemaRoute(Foreign), "schema"),
                     (ConfigRoute(Foreign), "configuration"),
                 })
        {
            var foreign = await client.GetAsync(route);
            var missing = await client.GetAsync(route.Replace(Foreign.ToString(), Missing.ToString()));

            foreign.StatusCode.Should().Be(HttpStatusCode.NotFound, name);
            missing.StatusCode.Should().Be(HttpStatusCode.NotFound, name);

            ErrorCode(await BodyOf(foreign)).Should().Be(ErrorCode(await BodyOf(missing)));
        }

        (await client.SendAsync(Put(Foreign, "\"cfg-1:0\"", ValidBody())))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.SendAsync(Put(Missing, "\"cfg-1:0\"", ValidBody())))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AWriteAimedAtAnotherTenantsConnector_ChangesNothing()
    {
        using var f = Fixture.Build(x => Adopt(x, Foreign, org: OrgB));

        await f.Client().SendAsync(Put(Foreign, "\"cfg-1:5\"", ValidBody()));

        f.RowFor(Foreign, OrgB).Revision.Should().Be(5);
        f.Audit.RequestedCount.Should().Be(0);
    }

    // ═════════════════════════════════════════════════════════════════════════
    //  DISCLOSURE
    // ═════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task NoResponseBody_EverContainsASecretOrACoordinate()
    {
        using var f = Fixture.Build(x =>
        {
            Adopt(x, Generic, revision: 5);
            x.RowFor(Generic).BaseVersion = 4242;
        });

        var client = f.Client();
        var bodies = new List<string>();

        foreach (var response in new[]
                 {
                     await client.GetAsync(SchemaRoute(Generic)),
                     await client.GetAsync(ConfigRoute(Generic)),
                     await client.SendAsync(Put(Generic, "\"cfg-1:5\"", ValidBody(secrets: SetApiKey))),
                     await client.SendAsync(Put(Generic, null, ValidBody())),
                     await client.SendAsync(Put(Generic, "\"cfg-1:1\"", ValidBody())),
                     await client.SendAsync(Put(Legacy, "\"cfg-1:0\"", ValidBody())),
                     await client.GetAsync(ConfigRoute(Missing)),
                 })
        {
            bodies.Add(await response.Content.ReadAsStringAsync());
        }

        var all = string.Join("\n", bodies);
        all.Should().NotContain(SecretValue);
        all.Should().NotContain("vault:secret");
        all.Should().NotContain("credential_ref");
        all.Should().NotContain("pending_secret_mutation_id");
        all.Should().NotContain("vault_base_version");
        all.Should().NotContain("4242", "the Vault base version is a fencing coordinate");
        all.Should().NotContain("orqentra/development/organizations");
    }
}
