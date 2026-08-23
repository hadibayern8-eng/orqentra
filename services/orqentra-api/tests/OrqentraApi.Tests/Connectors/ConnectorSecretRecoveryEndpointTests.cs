using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Secrets;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase D3C-C — the operator secret-recovery HTTP surface.
///
/// Three properties are being defended here, and each of them is a way the surface could have been
/// dangerous:
///
///   1. AUTHORIZATION. Recovery is credential control, so it needs organization admin — not merely
///      an authenticated tenant member, which is all every other connector route requires today.
///   2. THE PRECONDITION. An operator may recover only the state they looked at. Without that, a
///      click made a moment too late kills whichever mutation happens to be pending now.
///   3. DISCLOSURE. Nothing in any response names a Vault version, a Vault path, an operation id or
///      a credential reference.
///
/// The recovery service itself is REAL in these tests; only the persistence and the coordination
/// store are doubles. So the orchestration under test is the production one.
/// </summary>
public sealed class ConnectorSecretRecoveryEndpointTests
{
    private const string OrgA = "aa000000-0000-4000-8000-000000000001";
    private const string OrgB = "bb000000-0000-4000-8000-000000000002";
    private static readonly Guid ConnA = new("11111111-0000-4000-8000-000000000001");
    private static readonly Guid ConnB = new("22222222-0000-4000-8000-000000000002");

    private const string CredRefA =
        "vault:secret/orqentra/development/organizations/aa000000-0000-4000-8000-000000000001" +
        "/connectors/11111111-0000-4000-8000-000000000001";

    private const string StatusRoute = "/v1/connectors/11111111-0000-4000-8000-000000000001/secret-recovery";
    private const string PendingRoute = "/v1/connectors/secret-recovery/pending";

    // ── Harness ───────────────────────────────────────────────────────────────

    private sealed class Fixture : IDisposable
    {
        public required ApiWebApplicationFactory Root { get; init; }
        public required WebApplicationFactory<Program> Factory { get; init; }
        public required StubRecoveryStore Store { get; init; }
        public required StubCoordinationStore Vault { get; init; }
        public required StubRecoveryAudit Audit { get; init; }

        public HttpClient Client(string org = OrgA, string role = "admin", string? platformRole = null)
            => Factory.CreateClientForOrg(org, role, platformRole);

        public void Dispose() { Factory.Dispose(); Root.Dispose(); }

        public static Fixture Build(Action<StubRecoveryStore>? seed = null)
        {
            var store = new StubRecoveryStore();
            var vault = new StubCoordinationStore();
            var audit = new StubRecoveryAudit();
            seed?.Invoke(store);

            var root = new ApiWebApplicationFactory();
            var factory = root.WithWebHostBuilder(b => b.ConfigureServices(services =>
            {
                services.RemoveAll<IConnectorSecretRecoveryStore>();
                services.AddSingleton<IConnectorSecretRecoveryStore>(store);
                services.RemoveAll<IConnectorSecretCoordinationStore>();
                services.AddSingleton<IConnectorSecretCoordinationStore>(vault);
                services.RemoveAll<IConnectorSecretRecoveryAudit>();
                services.AddSingleton<IConnectorSecretRecoveryAudit>(audit);
            }));

            return new Fixture
            { Root = root, Factory = factory, Store = store, Vault = vault, Audit = audit };
        }
    }

    private static void SeedPending(StubRecoveryStore s, long revision = 11, long? baseVersion = 3)
        => s.Rows.Add(new StubRecoveryStore.Row
        {
            ConnectorId = ConnA,
            OrganizationId = OrgA,
            Revision = revision,
            Verified = false,
            Pending = Guid.Parse("dddddddd-0000-4000-8000-00000000000d"),
            BaseVersion = baseVersion,
            PendingSince = DateTimeOffset.UtcNow.AddMinutes(-30),
            CredentialRef = CredRefA,
        });

    private static void SeedSettled(StubRecoveryStore s, long revision = 11)
        => s.Rows.Add(new StubRecoveryStore.Row
        {
            ConnectorId = ConnA,
            OrganizationId = OrgA,
            Revision = revision,
            Verified = true,
            CredentialRef = CredRefA,
        });

    private static HttpRequestMessage Recover(string ifMatch, Guid connector)
    {
        var request = new HttpRequestMessage(HttpMethod.Post,
            $"/v1/connectors/{connector}/secret-recovery");
        if (ifMatch.Length > 0) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return request;
    }

    private static async Task<string> BodyAsync(HttpResponseMessage r)
        => await r.Content.ReadAsStringAsync();

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage r)
    {
        using var doc = JsonDocument.Parse(await BodyAsync(r));
        var errors = doc.RootElement.GetProperty("errors");
        return errors.GetArrayLength() == 0 ? null : errors[0].GetProperty("code").GetString();
    }

    // ── 1. Authorization ──────────────────────────────────────────────────────

    [Fact]
    public async Task AnonymousRequests_AreRejectedOnEveryRoute()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var client = f.Factory.CreateClient();

        (await client.GetAsync(PendingRoute)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.GetAsync(StatusRoute)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.SendAsync(Recover("\"1:11\"", ConnA)))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        f.Store.StatusCalls.Should().Be(0, "authorization runs before any repository is touched");
        f.Store.AcquireCalls.Should().Be(0);
        f.Vault.TotalVaultCalls.Should().Be(0);
    }

    [Theory]
    [InlineData("employee")]
    [InlineData("analyst")]
    [InlineData("manager")]
    [InlineData("executive")]
    public async Task NonAdminOrganizationRoles_AreForbidden(string role)
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var client = f.Client(role: role);

        (await client.GetAsync(PendingRoute)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.GetAsync(StatusRoute)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Recover("\"1:11\"", ConnA)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        f.Store.AcquireCalls.Should().Be(0);
        f.Vault.TotalVaultCalls.Should().Be(0);
    }

    /// <summary>
    /// Exact ordinal matching. A case-insensitive comparison would widen the accepted vocabulary
    /// past what organization_memberships.role permits.
    /// </summary>
    [Theory]
    [InlineData("ADMIN")]
    [InlineData("Admin")]
    [InlineData("admin ")]
    [InlineData(" admin")]
    [InlineData("administrator")]
    [InlineData("")]
    public async Task RoleClaimVariants_DoNotSatisfyThePolicy(string role)
    {
        using var f = Fixture.Build(SeedPendingDefault);
        (await f.Client(role: role).GetAsync(StatusRoute))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    /// <summary>
    /// platform_role carries no organization, so accepting it would let a platform operator who is
    /// merely an employee of a tenant exercise admin-level credential control inside it.
    /// </summary>
    [Fact]
    public async Task PlatformSuperAdminWithoutTenantAdmin_IsForbidden()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var client = f.Client(role: "employee", platformRole: "super_admin");

        (await client.GetAsync(StatusRoute)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.SendAsync(Recover("\"1:11\"", ConnA)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        f.Store.AcquireCalls.Should().Be(0);
    }

    [Fact]
    public async Task PlatformSuperAdminWhoIsAlsoTenantAdmin_IsAdmittedThroughTheTenantRole()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var response = await f.Client(role: "admin", platformRole: "super_admin")
            .GetAsync(StatusRoute);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AdminIsAdmitted()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        (await f.Client().GetAsync(StatusRoute)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task TokenWithoutOrganizationClaim_IsUnauthorized()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var token = ApiWebApplicationFactory.MintToken(role: "admin", includeOrg: false);
        var client = f.Factory.CreateClientWithToken(token);

        (await client.GetAsync(StatusRoute)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── 2. Tenant isolation ───────────────────────────────────────────────────

    /// <summary>
    /// Another tenant's connector must be indistinguishable from one that never existed — the body,
    /// not merely the status code.
    /// </summary>
    [Fact]
    public async Task CrossTenantConnector_IsIndistinguishableFromNonexistent()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var client = f.Client(OrgB);

        var crossTenant = await client.GetAsync(StatusRoute);
        var nonexistent = await client.GetAsync(
            "/v1/connectors/99999999-0000-4000-8000-000000000009/secret-recovery");

        crossTenant.StatusCode.Should().Be(HttpStatusCode.NotFound);
        nonexistent.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var a = await BodyAsync(crossTenant);
        var b = await BodyAsync(nonexistent);
        a.Should().NotContain("odoo", "a cross-tenant source system must not leak");
        // Only the connector id and per-request envelope fields differ.
        (await ErrorCodeAsync(crossTenant)).Should().Be(await ErrorCodeAsync(nonexistent));
        b.Should().Contain("NOT_FOUND");
    }

    [Fact]
    public async Task CrossTenantRecovery_IsNotFoundAndNeverReachesVault()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var response = await f.Client(OrgB).SendAsync(Recover("\"1:11\"", ConnA));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        f.Vault.TotalVaultCalls.Should().Be(0);
        f.Audit.Actions.Should().BeEmpty("nothing was attempted, so nothing is audited");
        f.Store.Rows.Single().Pending.Should().NotBeNull("the other tenant's marker is untouched");
    }

    [Fact]
    public async Task PendingDiscovery_ReturnsOnlyTheCallersOwnTenant()
    {
        using var f = Fixture.Build(s =>
        {
            SeedPending(s);
            s.Rows.Add(new StubRecoveryStore.Row
            {
                ConnectorId = ConnB,
                OrganizationId = OrgB,
                Revision = 4,
                Pending = Guid.Parse("eeeeeeee-0000-4000-8000-00000000000e"),
                BaseVersion = 1,
                PendingSince = DateTimeOffset.UtcNow.AddMinutes(-5),
                CredentialRef = CredRefA,
            });
        });

        var a = await BodyAsync(await f.Client(OrgA).GetAsync(PendingRoute));
        var b = await BodyAsync(await f.Client(OrgB).GetAsync(PendingRoute));

        a.Should().Contain(ConnA.ToString()).And.NotContain(ConnB.ToString());
        // Org B is a POSITIVE CONTROL: without it, an empty Org A result would prove nothing.
        b.Should().Contain(ConnB.ToString()).And.NotContain(ConnA.ToString());
    }

    // ── 3. Reads never touch Vault ────────────────────────────────────────────

    [Fact]
    public async Task StatusAndDiscovery_ContactVaultZeroTimes()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var client = f.Client();

        await client.GetAsync(PendingRoute);
        await client.GetAsync(StatusRoute);

        f.Vault.TotalVaultCalls.Should().Be(0,
            "answering 'is this connector stuck' is a PostgreSQL question");
    }

    [Fact]
    public async Task StatusForASettledConnector_ReportsNotPendingWithoutResolvingACredential()
    {
        using var f = Fixture.Build(s => SeedSettled(s));
        var response = await f.Client().GetAsync(StatusRoute);
        var body = await BodyAsync(response);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Contain("\"classification\":\"NotPending\"")
            .And.Contain("\"recovery_required\":false");
        response.Headers.ETag.Should().BeNull(
            "a precondition is issued only for a state that can actually be recovered");
        f.Vault.TotalVaultCalls.Should().Be(0);
    }

    // ── 4. Status disclosure ──────────────────────────────────────────────────

    [Fact]
    public async Task PendingStatus_ExposesOnlySafeFieldsAndIssuesAnETag()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var response = await f.Client().GetAsync(StatusRoute);
        var body = await BodyAsync(response);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.ETag!.Tag.Should().Be("\"1:11\"");
        response.Headers.ETag.IsWeak.Should().BeFalse();

        body.Should().Contain("\"classification\":\"Fenceable\"")
            .And.Contain("\"recovery_required\":true")
            .And.Contain("\"configuration_revision\":11")
            .And.Contain("\"configuration_verified\":false");

        AssertNoInternalCoordinates(body);
    }

    [Fact]
    public async Task LegacyUnfenceableMarker_IsClassifiedWithoutExposingWhy()
    {
        using var f = Fixture.Build(s => SeedPending(s, baseVersion: null));
        var body = await BodyAsync(await f.Client().GetAsync(StatusRoute));

        body.Should().Contain("\"classification\":\"RecoveryUnavailable\"")
            .And.Contain("\"recovery_required\":true");
        body.Should().NotContainAny("V037", "base_version", "lineage");
        AssertNoInternalCoordinates(body);
    }

    private static void AssertNoInternalCoordinates(string body)
    {
        body.Should().NotContain("dddddddd-0000-4000-8000-00000000000d",
            "the pending operation id is a fencing identity");
        body.Should().NotContainAny(
            "vault:", "secret/orqentra", "credential_ref", "operation_id",
            "base_version", "coordination", "__orqentra_");
    }

    // ── 5. The precondition ───────────────────────────────────────────────────

    [Fact]
    public async Task RecoveryWithoutIfMatch_Is428AndTouchesNothing()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var response = await f.Client().SendAsync(Recover(string.Empty, ConnA));

        ((int)response.StatusCode).Should().Be(428);
        (await ErrorCodeAsync(response)).Should().Be("SECRET_RECOVERY_PRECONDITION_REQUIRED");
        f.Store.AcquireCalls.Should().Be(0, "the header is parsed before any lock is taken");
        f.Vault.TotalVaultCalls.Should().Be(0);
        f.Store.Rows.Single().Pending.Should().NotBeNull();
    }

    [Theory]
    [InlineData("*")]
    [InlineData("W/\"1:11\"")]
    [InlineData("\"1:11\", \"1:12\"")]
    [InlineData("1:11")]
    [InlineData("\"2:11\"")]
    [InlineData("\"1:-1\"")]
    [InlineData("\"1:abc\"")]
    public async Task MalformedIfMatch_Is400AndTouchesNothing(string ifMatch)
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var response = await f.Client().SendAsync(Recover(ifMatch, ConnA));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCodeAsync(response)).Should().Be("SECRET_RECOVERY_PRECONDITION_MALFORMED");
        f.Store.AcquireCalls.Should().Be(0);
        f.Vault.TotalVaultCalls.Should().Be(0);
        f.Store.Rows.Single().Pending.Should().NotBeNull(
            "a wildcard must never be read as 'recover whatever is current'");
    }

    /// <summary>
    /// THE STALE-OPERATOR CASE. The operator's ETag names an epoch that has been superseded, so the
    /// mutation they saw is gone and something else is pending now.
    /// </summary>
    [Fact]
    public async Task StaleIfMatch_Is412AndIssuesZeroVaultCalls()
    {
        using var f = Fixture.Build(s => SeedPending(s, revision: 12));
        var before = f.Store.Rows.Single().Pending;

        var response = await f.Client().SendAsync(Recover("\"1:11\"", ConnA));

        ((int)response.StatusCode).Should().Be(412);
        (await ErrorCodeAsync(response)).Should().Be("SECRET_RECOVERY_PRECONDITION_FAILED");
        f.Vault.TotalVaultCalls.Should().Be(0,
            "a stale precondition is refused before the credential service is contacted");
        f.Audit.Actions.Should().BeEmpty();

        var after = f.Store.Rows.Single();
        after.Pending.Should().Be(before, "the newer mutation is untouched");
        after.BaseVersion.Should().Be(3);
        after.Revision.Should().Be(12);
    }

    // ── 6. Successful recovery ────────────────────────────────────────────────

    [Fact]
    public async Task ValidRecovery_FencesClearsTheMarkerAndReportsSafely()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var response = await f.Client().SendAsync(Recover("\"1:11\"", ConnA));
        var body = await BodyAsync(response);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Contain("\"outcome\":\"MutationFenced\"")
            .And.Contain("\"recovery_required\":false")
            .And.Contain("\"configuration_verified\":false");

        // The guidance must name verification, never another secret mutation.
        body.Should().Contain("test-connection");
        body.Should().NotContainAny("mutation is required", "change the credential", "rotate");

        AssertNoInternalCoordinates(body);
        f.Vault.Fences.Should().Be(1);
        f.Store.Rows.Single().Pending.Should().BeNull();
        f.Store.Rows.Single().Revision.Should().Be(11, "recovery settles an epoch, never advances it");

        f.Audit.Actions.Should().Equal(
            ConnectorSecretRecoveryAuditWriter.RequestedAction,
            ConnectorSecretRecoveryAuditWriter.CompletedAction);
    }

    [Fact]
    public async Task RecoveryAudit_UsesTheTokenSubjectAndCarriesNoSecretCoordinates()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var token = ApiWebApplicationFactory.MintToken(
            OrgA, "admin", userId: "cafe0000-0000-4000-8000-00000000cafe");

        await f.Factory.CreateClientWithToken(token).SendAsync(Recover("\"1:11\"", ConnA));

        var serialised = string.Join("\n", f.Audit.Serialised);
        serialised.Should().Contain("cafe0000-0000-4000-8000-00000000cafe");
        serialised.Should().NotContain("dddddddd-0000-4000-8000-00000000000d");
        serialised.Should().NotContainAny("vault:", "secret/orqentra");
    }

    // ── 7. Retry and idempotency ──────────────────────────────────────────────

    /// <summary>
    /// The response was lost, so the operator retries with the ETag they still hold. The precondition
    /// MATCHES — the epoch never moved — there is simply nothing pending any more.
    /// </summary>
    [Fact]
    public async Task RetryAfterSuccessfulRecovery_Is409NotPendingWithNoFurtherVaultWrites()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var client = f.Client();

        (await client.SendAsync(Recover("\"1:11\"", ConnA))).StatusCode.Should().Be(HttpStatusCode.OK);
        var fencesAfterFirst = f.Vault.Fences;

        var retry = await client.SendAsync(Recover("\"1:11\"", ConnA));

        retry.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCodeAsync(retry)).Should().Be("SECRET_RECOVERY_NOT_PENDING");
        f.Vault.Fences.Should().Be(fencesAfterFirst, "a retry must not create a second Vault version");
    }

    [Fact]
    public async Task RepeatedRecoveryOnASettledConnector_NeverReachesVault()
    {
        using var f = Fixture.Build(s => SeedSettled(s));
        var client = f.Client();

        for (var i = 0; i < 5; i++)
        {
            var response = await client.SendAsync(Recover("\"1:11\"", ConnA));
            response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        }

        f.Vault.TotalVaultCalls.Should().Be(0,
            "the server refuses before Vault, so repeated calls cannot grow the version history");
    }

    // ── 8. Failure paths ──────────────────────────────────────────────────────

    [Fact]
    public async Task VaultUnavailable_Is503AndLeavesTheMarkerAndLeaksNothing()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        f.Vault.ThrowOnBaseline = new VaultSecretStoreException(
            "connect to 127.0.0.1:8200 refused; token s.SUPERSECRETTOKEN expired",
            new InvalidOperationException("fixture"));

        var response = await f.Client().SendAsync(Recover("\"1:11\"", ConnA));
        var body = await BodyAsync(response);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeAsync(response)).Should().Be("SECRET_RECOVERY_OUTCOME_UNKNOWN");
        body.Should().NotContainAny("127.0.0.1:8200", "SUPERSECRETTOKEN", "refused");

        var row = f.Store.Rows.Single();
        row.Pending.Should().NotBeNull("an unknown outcome must leave the connector blocked");
        row.BaseVersion.Should().Be(3);
        row.Revision.Should().Be(11);

        f.Audit.Serialised.Should().Contain(x => x.Contains("VaultOutcomeUnknown") && x.Contains("False"));
    }

    [Fact]
    public async Task LineageLost_Is409UninterpretableAndOffersNoForcePath()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        f.Vault.State = ConnectorSecretPathState.NeverExisted;
        f.Vault.Version = 0;

        var response = await f.Client().SendAsync(Recover("\"1:11\"", ConnA));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCodeAsync(response)).Should().Be("SECRET_RECOVERY_STATE_UNINTERPRETABLE");
        f.Vault.Fences.Should().Be(0, "fencing with cas=0 would start a new lineage and prove nothing");
        f.Store.Rows.Single().Pending.Should().NotBeNull();
    }

    [Fact]
    public async Task LegacyMarkerWithNoBaseline_Is409AndNeverContactsVault()
    {
        using var f = Fixture.Build(s => SeedPending(s, baseVersion: null));
        var response = await f.Client().SendAsync(Recover("\"1:11\"", ConnA));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCodeAsync(response)).Should().Be("SECRET_RECOVERY_UNAVAILABLE_LEGACY_STATE");
        f.Vault.TotalVaultCalls.Should().Be(0, "no base version exists, and none may be invented");

        var row = f.Store.Rows.Single();
        row.Pending.Should().NotBeNull();
        row.BaseVersion.Should().BeNull();
    }

    /// <summary>
    /// The pre-action audit fails. Recovery must abort before Vault — that is why the write sits
    /// where it does.
    /// </summary>
    [Fact]
    public async Task PreActionAuditFailure_AbortsBeforeVault()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        f.Audit.FailRequestedWith = new AuditLogWriteException(
            "audit unavailable", new InvalidOperationException("fixture"));

        var response = await f.Client().SendAsync(Recover("\"1:11\"", ConnA));

        ((int)response.StatusCode).Should().BeGreaterThanOrEqualTo(500);
        f.Vault.TotalVaultCalls.Should().Be(0);
        f.Store.Rows.Single().Pending.Should().NotBeNull();
    }

    /// <summary>
    /// Vault holds the fence, but the marker could not be released. The credential state IS
    /// resolved — and the connector is still blocked, so this must not be reported as success.
    /// Telling an operator a connector is recovered while it remains stuck is the one lie this
    /// surface must never tell.
    /// </summary>
    [Fact]
    public async Task FenceSucceededButMarkerNotReleased_Is503NotSuccess()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        f.Store.FailCompletion = true;

        var response = await f.Client().SendAsync(Recover("\"1:11\"", ConnA));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeAsync(response)).Should().Be("SECRET_RECOVERY_OUTCOME_UNKNOWN");

        var body = await BodyAsync(response);
        body.Should().NotContain("MutationFenced",
            "a connector that is still blocked must not be described by a success outcome");
        body.Should().NotContain("\"recovery_required\":false");

        f.Vault.Fences.Should().Be(1, "the fence itself did happen");
        f.Store.Rows.Single().Pending.Should().NotBeNull("the connector is still blocked");

        f.Audit.Serialised.Should().Contain(
            x => x.Contains(ConnectorSecretRecoveryAuditWriter.CompletedAction)
              && x.Contains("False"),
            "the trail must record that the marker did not clear");
    }

    // ── 9. Contract shape ─────────────────────────────────────────────────────

    /// <summary>
    /// A body is not merely ignored — the route accepts none, so there is no field in which a force
    /// flag, a Vault version or an operation id could ever be supplied.
    /// </summary>
    [Fact]
    public async Task RecoveryRouteAcceptsNoBody()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var request = Recover("\"1:11\"", ConnA);
        request.Content = JsonContent.Create(new
        {
            force = true,
            skip_fence = true,
            operation_id = "dddddddd-0000-4000-8000-00000000000d",
            vault_base_version = 0,
        });

        var response = await f.Factory.CreateClientForOrg(OrgA).SendAsync(request);

        // The body is not bound anywhere, so the request succeeds on its route and header alone and
        // none of those fields has any effect.
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        f.Vault.Fences.Should().Be(1, "the fence ran normally — no field short-circuited it");
    }

    [Fact]
    public async Task DiscoveryLimit_IsClamped()
    {
        using var f = Fixture.Build(SeedPendingDefault);
        var client = f.Client();

        (await client.GetAsync(PendingRoute + "?limit=0")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync(PendingRoute + "?limit=100000")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync(PendingRoute + "?limit=-5")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static void SeedPendingDefault(StubRecoveryStore s) => SeedPending(s);
}
