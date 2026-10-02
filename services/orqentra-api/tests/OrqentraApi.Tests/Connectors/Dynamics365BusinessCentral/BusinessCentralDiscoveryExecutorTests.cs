using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.WebUtilities;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Secrets;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralDiscoveryFixtures;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralS2Fixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S4 — the discovery executor, with the REAL token and API clients over a scripted
/// Microsoft and an in-memory snapshot store.
///
/// The contract under test: one secret read, one token, the company baseline, then both approved entities;
/// the first GLOBAL failure stops everything and persists nothing; entity 401/403/404 are durable facts that
/// still complete the discovery; the snapshot records the ADMITTED revision; nothing from a vendor payload
/// escapes; and discovery writes no health (the executor has no way to).
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class BusinessCentralDiscoveryExecutorTests
{
    private const string Org = "0bc80000-0000-4000-8000-0000000000a1";
    private static readonly Guid Connector = Guid.Parse("0bc80000-0000-4000-8000-000000000001");
    private const long AdmittedRevision = 7;

    private sealed record Rig(
        BusinessCentralDiscoveryExecutor Executor,
        RecordingHttpHandler Http,
        DiscoveryCountingSecretStore Secrets,
        RecordingDiscoverySnapshotRepository Snapshots,
        List<string> Logs)
    {
        public int TokenRequests => Http.Requests.Count(r => r.Method == HttpMethod.Post);
        public List<HttpRequestMessage> Gets => Http.Requests.Where(r => r.Method == HttpMethod.Get).ToList();
    }

    private static CredentialReference Reference()
        => CredentialReference.Create("development", Guid.Parse(Org), Connector);

    private static BusinessCentralRuntimeConfiguration Configuration(bool salesToggle = true, bool ledgerToggle = true) => new()
    {
        OrganizationId = Org,
        ConnectorId = Connector,
        EntraTenantId = TenantId,
        ClientId = BusinessCentralS2Fixtures.ClientId,
        EnvironmentName = BusinessCentralS2Fixtures.EnvironmentName,
        CompanyId = BusinessCentralS2Fixtures.CompanyId,
        SyncSalesOrders = salesToggle,
        SyncInventoryLedgerEntries = ledgerToggle,
        InitialLookbackDays = 30,
        CredentialReference = Reference(),
        ConfigurationRevision = AdmittedRevision,
    };

    private static Rig Build(
        bool withSecret = true, ISecretStore? store = null, BusinessCentralHttpDeadlines? deadlines = null)
    {
        var inner = new InMemorySecretStore();
        if (withSecret)
        {
            inner.StoreSecretAsync(Reference(), BusinessCentralConfigurationProvider.Keys.ClientSecret, ClientSecret)
                .GetAwaiter().GetResult();
        }

        var logs = new List<string>();
        var secrets = new DiscoveryCountingSecretStore(inner);
        var http = new RecordingHttpHandler();
        var factory = new BusinessCentralClientFactory(http);
        var snapshots = new RecordingDiscoverySnapshotRepository();
        var clockless = deadlines ?? BusinessCentralHttpDeadlines.Default;

        var executor = new BusinessCentralDiscoveryExecutor(
            store ?? secrets,
            new BusinessCentralTokenClient(factory, clockless, new DiscoveryCapturingLogger<BusinessCentralTokenClient>(logs)),
            new BusinessCentralApiClient(factory, clockless, new DiscoveryCapturingLogger<BusinessCentralApiClient>(logs)),
            snapshots,
            new DiscoveryCapturingLogger<BusinessCentralDiscoveryExecutor>(logs));

        return new Rig(executor, http, secrets, snapshots, logs);
    }

    private static ConnectorExecutionContext Context()
        => ConnectorExecutionContext.ForOrganization(Org, Connector);

    private static Task<ConnectorDiscoveryOutcome> RunAsync(
        Rig rig, BusinessCentralRuntimeConfiguration? configuration = null, CancellationToken ct = default)
        => rig.Executor.ExecuteAsync(Context(), configuration ?? Configuration(), default, TestEventTypeFences.One, ct);

    /// <summary>Token, company, then the two entity responses in order.</summary>
    private static void Script(RecordingHttpHandler http, (HttpStatusCode Status, string Body) sales, (HttpStatusCode Status, string Body) ledger)
        => http.Respond(HttpStatusCode.OK, TokenSuccessBody())
               .Respond(HttpStatusCode.OK, CompanyBody(CompanyId))
               .Respond(sales.Status, sales.Body)
               .Respond(ledger.Status, ledger.Body);

    private static readonly (HttpStatusCode, string) Ok1 = (HttpStatusCode.OK, OneRowBody());
    private static readonly (HttpStatusCode, string) Empty = (HttpStatusCode.OK, EmptyCollectionBody());

    // ── The happy path ────────────────────────────────────────────────────────

    [Fact]
    public async Task ASuccessfulDiscovery_ReadsOneSecret_OneToken_ThreeGets_AndAppendsOneSnapshot()
    {
        var rig = Build();
        Script(rig.Http, Ok1, Ok1);

        var outcome = await RunAsync(rig);

        outcome.Operation.Should().Be(ConnectorOperation.Discovery);
        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        outcome.Message.Should().Be(BusinessCentralSourceMessages.DiscoveryCompleted);
        outcome.Warnings.Should().BeEmpty();
        outcome.SourceVersion.Should().BeNull("API v2.0 is not a product version and none is fetched");
        outcome.EntitiesDiscovered.Should().Be(2);
        outcome.EntitiesRecommendedForSync.Should().Be(2);

        rig.Secrets.Reads.Should().Be(1);
        rig.Secrets.Probes.Should().Be(0, "one authoritative read, never Has-then-Get");
        rig.TokenRequests.Should().Be(1);
        rig.Gets.Should().HaveCount(3, "the company baseline and the two approved entities");
        rig.Http.CallCount.Should().Be(4);

        rig.Snapshots.Appends.Should().ContainSingle();
        var append = rig.Snapshots.Appends.Single();
        append.OrganizationId.Should().Be(Org);
        append.ConnectorId.Should().Be(Connector);
        append.SourceVersion.Should().BeNull();
        append.ConfigurationRevision.Should().Be(AdmittedRevision, "the snapshot records the admitted epoch");
        append.Entities.Should().BeEquivalentTo(outcome.Entities);
    }

    [Fact]
    public async Task TheCallsHappenInTheApprovedOrder_WithOneOperationLocalToken()
    {
        var rig = Build();
        Script(rig.Http, Ok1, Ok1);

        await RunAsync(rig);

        rig.Http.Requests.Select(r => (r.Method.Method, r.RequestUri!.AbsolutePath)).Should().Equal(
            ("POST", $"/{TenantId:D}/oauth2/v2.0/token"),
            ("GET", $"/v2.0/{EnvironmentName}/api/v2.0/companies"),
            ("GET", $"/v2.0/{EnvironmentName}/api/v2.0/companies({CompanyId:D})/salesOrders"),
            ("GET", $"/v2.0/{EnvironmentName}/api/v2.0/companies({CompanyId:D})/itemLedgerEntries"));

        rig.Gets.Should().OnlyContain(r => r.Headers.Authorization!.Parameter == AccessToken,
            "all three reads use the one token acquired by this operation");
    }

    [Fact]
    public async Task BothEntityProbes_AskForOneIdAndNothingElse()
    {
        var rig = Build();
        Script(rig.Http, Empty, Empty);

        await RunAsync(rig);

        var entityRequests = rig.Gets.Skip(1).ToList();
        entityRequests.Should().HaveCount(2);

        foreach (var request in entityRequests)
        {
            var query = QueryHelpers.ParseQuery(request.RequestUri!.Query);
            query.Keys.Should().BeEquivalentTo(["$top", "$select"]);
            query["$top"].ToString().Should().Be("1");
            query["$select"].ToString().Should().Be("id");
        }
    }

    [Fact]
    public async Task TwoIndependentDiscoveries_ReadTwoSecrets_AndRequestTwoTokens_ProvingNoCache()
    {
        var rig = Build();
        Script(rig.Http, Ok1, Ok1);
        Script(rig.Http, Ok1, Ok1);

        await RunAsync(rig);
        await RunAsync(rig);

        rig.Secrets.Reads.Should().Be(2);
        rig.TokenRequests.Should().Be(2, "a cached token would make this 1");
        rig.Gets.Should().HaveCount(6);
        rig.Snapshots.Appends.Should().HaveCount(2, "each successful discovery appends its own immutable row");
    }

    // ── Entity mapping and field_count ────────────────────────────────────────

    [Fact]
    public async Task AnAccessibleEntity_MapsToAvailableAccessibleRecommended_WithFieldCountOne()
    {
        var rig = Build();
        Script(rig.Http, Ok1, Empty);

        var outcome = await RunAsync(rig);

        outcome.Entities.Should().HaveCount(2);

        var sales = outcome.Entities[0];
        sales.Name.Should().Be("salesOrders");
        sales.Group.Should().Be("sales");
        sales.Available.Should().BeTrue();
        sales.Accessible.Should().BeTrue();
        sales.RecommendedForSync.Should().BeTrue();
        sales.FieldCount.Should().Be(1, "$select=id was evaluated successfully");
        sales.AccessError.Should().BeNull();
        sales.Warnings.Should().BeEmpty();

        var ledger = outcome.Entities[1];
        ledger.Name.Should().Be("itemLedgerEntries");
        ledger.Group.Should().Be("inventory");
        ledger.Available.Should().BeTrue();
        ledger.Accessible.Should().BeTrue();
        ledger.RecommendedForSync.Should().BeTrue();
        ledger.FieldCount.Should().Be(1,
            "an EMPTY collection still accepted $select=id, so the count never depends on whether a row exists");
        ledger.AccessError.Should().BeNull();
        ledger.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task BothCollectionsEmpty_IsASuccessfulDiscovery_WithBothEntitiesAccessible()
    {
        var rig = Build();
        Script(rig.Http, Empty, Empty);

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded);
        outcome.Entities.Should().OnlyContain(e =>
            e.Available && e.Accessible && e.RecommendedForSync && e.FieldCount == 1 && e.AccessError == null);
        rig.Snapshots.Appends.Should().ContainSingle();
    }

    public static TheoryData<HttpStatusCode, HttpStatusCode> MixedFacts => new()
    {
        { HttpStatusCode.OK, HttpStatusCode.Forbidden },
        { HttpStatusCode.Forbidden, HttpStatusCode.OK },
        { HttpStatusCode.OK, HttpStatusCode.NotFound },
        { HttpStatusCode.Forbidden, HttpStatusCode.Forbidden },
        { HttpStatusCode.Unauthorized, HttpStatusCode.NotFound },
        { HttpStatusCode.NotFound, HttpStatusCode.Unauthorized },
    };

    [Theory]
    [MemberData(nameof(MixedFacts))]
    public async Task EveryMixOfEntityFacts_IsASuccessfulDiscovery_WithTruthfulPerEntityState(
        HttpStatusCode salesStatus, HttpStatusCode ledgerStatus)
    {
        var rig = Build();
        Script(rig.Http,
            (salesStatus, salesStatus == HttpStatusCode.OK ? OneRowBody() : ErrorBody()),
            (ledgerStatus, ledgerStatus == HttpStatusCode.OK ? OneRowBody() : ErrorBody()));

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Succeeded,
            "discovery learned an accessibility fact for both entities; a limitation is not a partial failure");
        rig.Gets.Should().HaveCount(3, "an entity fact does not short-circuit the second entity");
        rig.Snapshots.Appends.Should().ContainSingle();

        AssertEntity(outcome.Entities[0], "salesOrders", "sales", salesStatus);
        AssertEntity(outcome.Entities[1], "itemLedgerEntries", "inventory", ledgerStatus);

        var expectedWarnings = outcome.Entities
            .Where(e => !e.Accessible)
            .Select(e => $"{e.Name}: {e.AccessError}")
            .ToList();
        outcome.Warnings.Should().Equal(expectedWarnings,
            "each inaccessible entity is named with fixed text, because the POST entity shape has no access_error");
        outcome.EntitiesRecommendedForSync.Should().Be(outcome.Entities.Count(e => e.Accessible));
        outcome.EntitiesDiscovered.Should().Be(2);
    }

    private static void AssertEntity(ConnectorDiscoveredEntity entity, string name, string group, HttpStatusCode status)
    {
        entity.Name.Should().Be(name);
        entity.Group.Should().Be(group);
        entity.Warnings.Should().BeEmpty();

        switch (status)
        {
            case HttpStatusCode.OK:
                entity.Available.Should().BeTrue();
                entity.Accessible.Should().BeTrue();
                entity.RecommendedForSync.Should().BeTrue();
                entity.FieldCount.Should().Be(1);
                entity.AccessError.Should().BeNull();
                break;

            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                entity.Available.Should().BeTrue("not reported absent by the endpoint");
                entity.Accessible.Should().BeFalse();
                entity.RecommendedForSync.Should().BeFalse();
                entity.FieldCount.Should().Be(0);
                entity.AccessError.Should().Be(BusinessCentralSourceMessages.EntityAccessDenied);
                break;

            case HttpStatusCode.NotFound:
                entity.Available.Should().BeFalse("the endpoint reported the entity absent");
                entity.Accessible.Should().BeFalse();
                entity.RecommendedForSync.Should().BeFalse();
                entity.FieldCount.Should().Be(0);
                entity.AccessError.Should().Be(BusinessCentralSourceMessages.EntityNotAvailable);
                break;
        }
    }

    [Fact]
    public async Task TheSyncToggles_DoNotAlterDiscovery()
    {
        var enabled = Build();
        Script(enabled.Http, Ok1, (HttpStatusCode.Forbidden, ErrorBody()));
        var withToggles = await RunAsync(enabled, Configuration(salesToggle: true, ledgerToggle: true));

        var disabled = Build();
        Script(disabled.Http, Ok1, (HttpStatusCode.Forbidden, ErrorBody()));
        var withoutSales = await RunAsync(disabled, Configuration(salesToggle: false, ledgerToggle: true));

        disabled.Gets.Should().HaveCount(3, "both approved entities are probed whatever the toggles say");
        withoutSales.Entities.Should().BeEquivalentTo(withToggles.Entities, o => o.WithStrictOrdering());
        withoutSales.Warnings.Should().Equal(withToggles.Warnings);
    }

    // ── Global failures: stop at once, persist nothing ────────────────────────

    [Fact]
    public async Task AMissingSecret_Fails_ContactsNothing_AndPersistsNothing()
    {
        var rig = Build(withSecret: false);

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        outcome.Message.Should().Be(BusinessCentralSourceMessages.MissingClientSecret);
        outcome.Entities.Should().BeEmpty();
        rig.Secrets.Reads.Should().Be(1);
        rig.Http.CallCount.Should().Be(0);
        rig.Snapshots.Appends.Should().BeEmpty();
    }

    [Fact]
    public async Task AVaultOutage_Propagates_WithOneAttemptedRead_NoTokenNoMicrosoftNoSnapshot()
    {
        var unavailable = new DiscoveryUnavailableSecretStore();
        var rig = Build(store: unavailable);

        var act = () => RunAsync(rig);

        await act.Should().ThrowAsync<VaultSecretStoreException>();
        unavailable.Reads.Should().Be(1);
        rig.Http.CallCount.Should().Be(0);
        rig.Snapshots.Appends.Should().BeEmpty();
    }

    [Fact]
    public async Task ATokenRefusal_Fails_BeforeAnyBusinessCentralCall()
    {
        var rig = Build();
        rig.Http.Respond(HttpStatusCode.BadRequest, TokenErrorBody("invalid_client"));

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        outcome.Message.Should().Be(BusinessCentralSourceMessages.CredentialsRejected);
        rig.Gets.Should().BeEmpty();
        rig.Snapshots.Appends.Should().BeEmpty();
    }

    public static TheoryData<Action<RecordingHttpHandler>, string> CompanyFailures => new()
    {
        { h => h.Respond(HttpStatusCode.Unauthorized, ErrorBody()), BusinessCentralSourceMessages.BusinessCentralRefused },
        { h => h.Respond(HttpStatusCode.Forbidden, ErrorBody()), BusinessCentralSourceMessages.BusinessCentralRefused },
        { h => h.Respond(HttpStatusCode.NotFound, ErrorBody()), BusinessCentralSourceMessages.CompanyNotResolved },
        { h => h.Respond(HttpStatusCode.TooManyRequests, ErrorBody()), BusinessCentralSourceMessages.BusinessCentralUnavailable },
        { h => h.Respond(HttpStatusCode.ServiceUnavailable, ErrorBody()), BusinessCentralSourceMessages.BusinessCentralUnavailable },
        { h => h.RespondTimeout(), BusinessCentralSourceMessages.BusinessCentralTimedOut },
        { h => h.Respond(HttpStatusCode.OK, "not json"), BusinessCentralSourceMessages.BusinessCentralResponseInvalid },
        { h => h.Respond(HttpStatusCode.OK, EmptyCompanyBody()), BusinessCentralSourceMessages.CompanyNotResolved },
        { h => h.RespondRedirect(HttpStatusCode.Found, "https://attacker.invalid/"), BusinessCentralSourceMessages.UnexpectedRedirect },
    };

    [Theory]
    [MemberData(nameof(CompanyFailures))]
    public async Task ACompanyBaselineFailure_IsGlobal_ZeroEntityProbes_ZeroSnapshots(
        Action<RecordingHttpHandler> scriptCompany, string expectedMessage)
    {
        var rig = Build();
        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody());
        scriptCompany(rig.Http);

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        outcome.Message.Should().Be(expectedMessage);
        outcome.Entities.Should().BeEmpty("a company failure is never two inaccessible entities");
        rig.Gets.Should().ContainSingle("no entity probe is sent after the baseline fails");
        rig.Snapshots.Appends.Should().BeEmpty();
    }

    [Fact]
    public async Task ACompanyOversizedResponse_IsGlobal()
    {
        var rig = Build();
        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                .Respond(HttpStatusCode.OK, EmptyCompanyBody() + new string(' ', BusinessCentralEndpointPolicy.ApiResponseMaxBytes));

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        rig.Gets.Should().ContainSingle();
        rig.Snapshots.Appends.Should().BeEmpty();
    }

    public static TheoryData<Action<RecordingHttpHandler>> EntityGlobalFailures => new()
    {
        h => h.Respond(HttpStatusCode.RequestTimeout, ErrorBody()),
        h => h.Respond(HttpStatusCode.TooManyRequests, ErrorBody()),
        h => h.Respond(HttpStatusCode.InternalServerError, ErrorBody()),
        h => h.Respond(HttpStatusCode.BadGateway, ErrorBody()),
        h => h.Respond(HttpStatusCode.ServiceUnavailable, ErrorBody()),
        h => h.Respond(HttpStatusCode.GatewayTimeout, ErrorBody()),
        h => h.Respond(HttpStatusCode.BadRequest, ErrorBody()),
        h => h.RespondTimeout(),
        h => h.RespondTransportFailure(),
        h => h.Respond(HttpStatusCode.OK, "not json"),
        h => h.Respond(HttpStatusCode.OK, TwoRowBody()),
        h => h.Respond(HttpStatusCode.OK, """{"value":[{"number":"x"}]}"""),
        h => h.RespondRedirect(HttpStatusCode.Found, "https://attacker.invalid/"),
    };

    [Theory]
    [MemberData(nameof(EntityGlobalFailures))]
    public async Task ATransientOrProtocolFailureOnTheFirstEntity_StopsBeforeTheSecond_AndPersistsNothing(
        Action<RecordingHttpHandler> scriptSales)
    {
        var rig = Build();
        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                .Respond(HttpStatusCode.OK, CompanyBody(CompanyId));
        scriptSales(rig.Http);

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        outcome.Entities.Should().BeEmpty("a transient failure must never be recorded as an inaccessible entity");
        rig.Gets.Should().HaveCount(2, "itemLedgerEntries is never probed after a global failure");
        rig.Snapshots.Appends.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(EntityGlobalFailures))]
    public async Task ATransientOrProtocolFailureOnTheSecondEntity_PersistsNothing_EvenAfterAFirstEntityFact(
        Action<RecordingHttpHandler> scriptLedger)
    {
        var rig = Build();
        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                .Respond(HttpStatusCode.OK, CompanyBody(CompanyId))
                .Respond(HttpStatusCode.OK, OneRowBody());
        scriptLedger(rig.Http);

        var outcome = await RunAsync(rig);

        outcome.Status.Should().Be(ConnectorOperationStatus.Failed);
        outcome.Entities.Should().BeEmpty();
        rig.Gets.Should().HaveCount(3);
        rig.Snapshots.Appends.Should().BeEmpty("an incomplete discovery is never persisted");
    }

    // ── Persistence failure ───────────────────────────────────────────────────

    [Fact]
    public async Task ASnapshotAppendFailure_Propagates_AndIsNotReportedAsAnyDiscoveryOutcome()
    {
        var rig = Build();
        Script(rig.Http, Ok1, Ok1);
        var databaseFailure = new InvalidOperationException("simulated database failure");
        rig.Snapshots.FailAppendWith = databaseFailure;

        var act = () => RunAsync(rig);

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .Which.Should().BeSameAs(databaseFailure,
                "a database failure is infrastructure, never a source failure or an entity fact");
        rig.Gets.Should().HaveCount(3, "the source genuinely answered before persistence failed");
    }

    // ── Cancellation ──────────────────────────────────────────────────────────

    [Fact]
    public async Task CancellationBetweenEntityProbes_Propagates_AndPersistsNothing()
    {
        var rig = Build();
        using var caller = new CancellationTokenSource();

        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                .Respond(HttpStatusCode.OK, CompanyBody(CompanyId))
                // The caller cancels while the FIRST entity is being answered.
                .RespondAfter(() => caller.Cancel(), HttpStatusCode.OK, OneRowBody())
                .Respond(HttpStatusCode.OK, OneRowBody());

        var act = () => RunAsync(rig, ct: caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        rig.Snapshots.Appends.Should().BeEmpty("a cancelled discovery persists no snapshot");
    }

    [Fact]
    public async Task CancellationAfterBothProbes_Propagates_BeforeTheAppend()
    {
        var rig = Build();
        using var caller = new CancellationTokenSource();

        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                .Respond(HttpStatusCode.OK, CompanyBody(CompanyId))
                .Respond(HttpStatusCode.OK, OneRowBody())
                .RespondAfter(() => caller.Cancel(), HttpStatusCode.OK, OneRowBody());

        var act = () => RunAsync(rig, ct: caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        rig.Snapshots.Appends.Should().BeEmpty();
    }

    [Fact]
    public async Task CancellationDuringAnEntityBodyRead_Propagates_AndPersistsNothing()
    {
        var rig = Build(deadlines: new BusinessCentralHttpDeadlines(TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30)));
        rig.Http.Respond(HttpStatusCode.OK, TokenSuccessBody())
                .Respond(HttpStatusCode.OK, CompanyBody(CompanyId))
                .RespondWithStalledBody();

        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var act = () => RunAsync(rig, ct: caller.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        rig.Gets.Should().HaveCount(2);
        rig.Snapshots.Appends.Should().BeEmpty();
    }

    // ── Nothing from a vendor payload escapes ─────────────────────────────────

    [Fact]
    public async Task NoVendorPayload_SecretTokenOrReturnedId_ReachesTheSnapshotTheOutcomeOrALog()
    {
        var runs = new List<Rig>();
        var outcomes = new List<ConnectorDiscoveryOutcome>();

        foreach (var (sales, ledger) in new[]
                 {
                     (Ok1, Ok1),
                     (Ok1, (HttpStatusCode.Forbidden, ErrorBody())),
                     ((HttpStatusCode.NotFound, ErrorBody()), (HttpStatusCode.Unauthorized, ErrorBody())),
                     (Ok1, (HttpStatusCode.ServiceUnavailable, ErrorBody())),
                     (Ok1, (HttpStatusCode.OK, """{"value":[{"number":"LEAK-CANARY-SO-1001"}]}""")),
                 })
        {
            var rig = Build();
            Script(rig.Http, sales, ledger);
            outcomes.Add(await RunAsync(rig));
            runs.Add(rig);
        }

        var surfaces = new List<string>();
        surfaces.AddRange(runs.SelectMany(r => r.Logs));
        surfaces.AddRange(runs.SelectMany(r => r.Snapshots.Appends.Select(a => a.EntitiesJson)));
        surfaces.AddRange(outcomes.Select(o => JsonSerializer.Serialize(o)));

        runs.SelectMany(r => r.Logs).Should().NotBeEmpty("anti-vacuity: log lines were captured");
        runs.SelectMany(r => r.Snapshots.Appends).Should().NotBeEmpty("anti-vacuity: snapshots were captured");

        foreach (var surface in surfaces)
        {
            foreach (var canary in Canaries)
                surface.Should().NotContain(canary);

            surface.Should().NotContain(ClientSecret).And.NotContain(AccessToken);
            surface.Should().NotContain(ReturnedRowId.ToString("D"), "a returned id is validated and discarded");
        }
    }

    [Fact]
    public async Task TheSnapshotEntities_CarryOnlyTheGenericDiscoveryShape()
    {
        var rig = Build();
        Script(rig.Http, Ok1, (HttpStatusCode.Forbidden, ErrorBody()));

        await RunAsync(rig);

        using var document = JsonDocument.Parse(rig.Snapshots.Appends.Single().EntitiesJson);
        foreach (var entity in document.RootElement.EnumerateArray())
        {
            entity.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(
                ["name", "available", "accessible", "recommended_for_sync", "group", "field_count", "warnings", "access_error"],
                "the snapshot stores generic discovered-entity metadata and no raw record");
        }
    }

    [Fact]
    public void TheExecutor_ServesExactlyTheBusinessCentralIdentity()
    {
        Build().Executor.SourceSystem.Should().Be(BusinessCentralSourceIdentity.SourceSystem);
    }
}
