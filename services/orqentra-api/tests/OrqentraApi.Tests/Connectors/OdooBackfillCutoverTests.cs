using OrqentraApi.Tests.Connectors.EventTypeCoverage;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Auth;
using OrqentraApi.Common;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Controllers;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Events;
using Xunit;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// THE BACKFILL CUTOVER, PROVEN WITHOUT A DATABASE — AND HONEST ABOUT WHERE THAT STOPS.
///
/// The <c>backfill_started</c> audit is written by inline PostgreSQL inside
/// <see cref="OdooBackfillService"/>, so no database-free test can get PAST it. That is not a gap to
/// paper over with a fake audit seam; it is a boundary to state. This suite therefore proves:
///
///   * everything BEFORE the audit, at the service — validation, the frozen plan, and that an audit
///     failure stops the request before the gate reads anything;
///   * everything AFTER the audit, at the orchestrator + executor — the real generic gate, the real
///     executor, the reset/rebuild branches and their side-effect profiles;
///   * both HTTP entry points' context and mode handling, and the generic/legacy status divergence.
///
/// What needs a SUCCESSFUL audit — the D-1 deletion race, blocked-with-audit, the real reset on real
/// rows — is proven against PostgreSQL in <c>Tenancy/BackfillCutoverLiveRlsTests</c>.
///
/// Every external seam COUNTS, so "the gate refused it" is measured as zero Vault reads, zero source
/// clients, zero ingest requests and an untouched dedup key — not inferred from a status.
/// </summary>
public sealed class OdooBackfillCutoverTests
{
    private const string OrgA = "0ba00000-0000-4000-8000-00000000000a";
    private const string OrgB = "0bb00000-0000-4000-8000-00000000000b";
    private const string ActorId = "0bf00000-0000-4000-8000-0000000000ff";
    private static readonly Guid ConnectorA = Guid.Parse("0bc00000-0000-4000-8000-0000000000a1");
    private static readonly Guid ConnectorB = Guid.Parse("0bc00000-0000-4000-8000-0000000000b2");

    private const int Schema = OdooConfigurationProvider.CurrentSchemaVersion;
    private const string LegacyUrl = "https://legacy.example.com";
    private const string SeededKey = "key-a-sale-order-1";

    // ── Eligible execution: the executor runs, and only through the gate ─────

    [Fact]
    public async Task AnEligibleRebuild_RunsTheExecutor_ThroughExactlyOneConnectorRead()
    {
        var rig = await Rig.BuildAsync(revision: 5, verified: 5);

        var run = await rig.RunAsync(ConnectorBackfillMode.RebuildMissing);

        run.Ran.Should().BeTrue();
        run.Result!.Mode.Should().Be(OdooBackfillModes.RebuildMissingEvents);
        rig.Secrets.HasSecretCallCount.Should().Be(1, "the approved credential was checked once");
        rig.Clients.CreateCalls.Should().BeGreaterThan(0, "the source was really reached");
        rig.Clients.FetchCalls.Should().Be(1, "one planned model, one fetch");

        // THE READ COUNT. The ownership read is the ONLY connector read below the controller: the
        // configuration double's ownership read goes through FindAsync, so a surviving service or
        // executor record read would make this two.
        rig.Configuration.OwnershipReads.Should().Be(1, "exactly one ownership read, no post-gate reread");
        rig.Repository.FindCalls.Should().Be(1, "no redundant ConnectorRecord read survives");
    }

    [Fact]
    public async Task AnEligibleForceRepublish_RunsTheExecutor()
    {
        var rig = await Rig.BuildAsync(revision: 5, verified: 5);

        var run = await rig.RunAsync(ConnectorBackfillMode.ForceRepublish);

        run.Ran.Should().BeTrue();
        run.Result!.Mode.Should().Be(OdooBackfillModes.ForceRepublish);
        rig.Clients.FetchCalls.Should().Be(1);
    }

    /// <summary>
    /// ELIGIBLE RESET CLEARS STATE AND TOUCHES NOTHING EXTERNAL. Being admitted is permission to act,
    /// not an obligation to dial out: the approved configuration arrives and is deliberately unused.
    /// </summary>
    [Fact]
    public async Task AnEligibleReset_ClearsDedupState_WithZeroVaultNetworkAndIngest()
    {
        var rig = await Rig.BuildAsync(revision: 5, verified: 5);

        var run = await rig.RunAsync(ConnectorBackfillMode.ResetSyncState);

        run.Ran.Should().BeTrue();
        rig.History.GetKeyStatus(SeededKey).Should().BeNull("the eligible reset cleared the dedup key");

        rig.Secrets.HasSecretCallCount.Should().Be(0, "a reset never reads Vault");
        rig.Clients.CreateCalls.Should().Be(0, "a reset never contacts Odoo");
        rig.Ingest.Requests.Should().Be(0, "a reset never publishes");

        // The existing result shape, INCLUDING reporting the cleared count as EventsRepublished.
        run.Result!.Mode.Should().Be(OdooBackfillModes.ResetSyncState);
        run.Result.Status.Should().Be("success");
        run.Result.TotalEventsRepublished.Should().Be(1);
        run.Result.Models.Should().ContainSingle().Which.Status.Should().Be("cleared");
    }

    [Fact]
    public async Task ADryRunReset_ChangesNothing()
    {
        var rig = await Rig.BuildAsync(revision: 5, verified: 5);

        var run = await rig.RunAsync(ConnectorBackfillMode.ResetSyncState, dryRun: true);

        run.Ran.Should().BeTrue();
        run.Result!.Status.Should().Be("dry_run");
        run.Result.TotalEventsRepublished.Should().Be(0);
        rig.History.GetKeyStatus(SeededKey).Should().Be("claimed", "a dry run deletes nothing");
    }

    // ── Blocked: every mode, every refused state ──────────────────────────────

    /// <summary>
    /// THE SAME GATE FOR EVERY MODE. reset_sync_state used to return before the only eligibility call
    /// existed; now it is refused exactly like rebuild and force. "Refused" is measured: the seeded
    /// dedup key survives, and Vault, the source and ingest are never touched.
    /// </summary>
    [Theory]
    [InlineData("GenericInitialUnverified", 7L, null, false, null, null, ConnectorExecutionBlockedReason.NotVerified)]
    [InlineData("GenericUnverifiedUpdate", 6L, 5L, false, null, null, ConnectorExecutionBlockedReason.NotVerified)]
    [InlineData("RecoveryRequired", 6L, 5L, true, null, null, ConnectorExecutionBlockedReason.RecoveryRequired)]
    [InlineData("SchemaUnsupported", 5L, 5L, false, 999, null, ConnectorExecutionBlockedReason.SchemaUnsupported)]
    [InlineData("CredentialInvalid", 5L, 5L, false, null, "not-a-canonical-reference", ConnectorExecutionBlockedReason.CredentialInvalid)]
    [InlineData("UnconfiguredGeneric", 0L, null, false, null, null, ConnectorExecutionBlockedReason.Unconfigured)]
    public async Task ABlockedConnector_IsRefusedForEveryMode_AndNothingIsTouched(
        string state, long revision, long? verified, bool pending, int? schema, string? credentialRef,
        ConnectorExecutionBlockedReason expected)
    {
        foreach (var mode in new[]
                 {
                     ConnectorBackfillMode.RebuildMissing,
                     ConnectorBackfillMode.ForceRepublish,
                     ConnectorBackfillMode.ResetSyncState,
                 })
        {
            var rig = await Rig.BuildAsync(revision, verified, pending, schema, credentialRef: credentialRef);

            var run = await rig.RunAsync(mode);

            run.Ran.Should().BeFalse("{0} must be refused for {1}", state, mode);
            run.BlockedReason.Should().Be(expected, "{0} / {1}", state, mode);
            rig.Secrets.HasSecretCallCount.Should().Be(0, "{0} / {1}: no Vault", state, mode);
            rig.Clients.CreateCalls.Should().Be(0, "{0} / {1}: no source", state, mode);
            rig.Ingest.Requests.Should().Be(0, "{0} / {1}: no ingest", state, mode);
            rig.History.GetKeyStatus(SeededKey).Should().Be("claimed",
                "{0} / {1}: no durable dedup mutation for a connector the gate refused", state, mode);
            rig.Configuration.OwnershipReads.Should().Be(1, "{0} / {1}", state, mode);
        }
    }

    // ── Not found: missing or another tenant's, indistinguishable ─────────────

    [Fact]
    public async Task AMissingConnector_IsNotFound_AndNothingRuns()
    {
        var rig = await Rig.BuildAsync(revision: 5, verified: 5);

        var run = await rig.Orchestrator.RunAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, Guid.NewGuid()),
            Execution(ConnectorBackfillMode.ResetSyncState));

        run.Eligibility.Should().Be(ConnectorExecutionEligibility.NotFound);
        rig.History.GetKeyStatus(SeededKey).Should().Be("claimed");
        rig.Clients.CreateCalls.Should().Be(0);
    }

    [Fact]
    public async Task AnotherTenantsConnector_IsNotFound_AndNothingRuns()
    {
        var rig = await Rig.BuildAsync(revision: 5, verified: 5);

        var run = await rig.Orchestrator.RunAsync(
            ConnectorExecutionContext.ForOrganization(OrgB, ConnectorA),
            Execution(ConnectorBackfillMode.ResetSyncState));

        run.Eligibility.Should().Be(ConnectorExecutionEligibility.NotFound,
            "a cross-tenant id must be indistinguishable from a missing one");
        rig.History.GetKeyStatus(SeededKey).Should().Be("claimed");
        rig.Secrets.HasSecretCallCount.Should().Be(0);
    }

    // ── Source-managed fallbacks run through the SAME gate ───────────────────

    [Theory]
    [InlineData("LegacyManaged", 0L)]
    [InlineData("LegacyAdoptionCandidate", 1L)]
    public async Task ALegacyFallbackConnector_RunsThroughTheGenericGate(string state, long revision)
    {
        var rig = await Rig.BuildAsync(revision, verified: null, legacySnapshot: true);

        var run = await rig.RunAsync(ConnectorBackfillMode.RebuildMissing);

        run.Ran.Should().BeTrue("{0} is operationally eligible on the frozen snapshot", state);
        rig.Clients.LastBaseUrl.Should().Be(LegacyUrl,
            "{0} must run on the store its ownership state selects", state);
    }

    // ── Source identity ──────────────────────────────────────────────────────

    /// <summary>
    /// ORDINAL, AND LOUD. A persisted source differing only by case is a different source; the gate
    /// throws a composition fault rather than inventing a blocked reason, and no side effect happens.
    /// </summary>
    [Fact]
    public async Task APersistedSourceMismatch_FailsLoudly_BeforeAnySideEffect()
    {
        var rig = await Rig.BuildAsync(revision: 5, verified: 5, sourceSystem: "Odoo");

        var act = () => rig.RunAsync(ConnectorBackfillMode.ResetSyncState);

        await act.Should().ThrowAsync<InvalidOperationException>();
        rig.History.GetKeyStatus(SeededKey).Should().Be("claimed");
        rig.Secrets.HasSecretCallCount.Should().Be(0);
        rig.Clients.CreateCalls.Should().Be(0);
    }

    // ── Existing executor semantics, preserved through the move ───────────────

    [Fact]
    public async Task AnEligibleRebuild_WithTheSecretAbsent_FailsClosedBeforeTheSource()
    {
        var rig = await Rig.BuildAsync(revision: 5, verified: 5, hasSecret: false);

        var act = () => rig.RunAsync(ConnectorBackfillMode.RebuildMissing);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*not configured with credentials*");
        rig.Clients.CreateCalls.Should().Be(0, "no source contact without a credential");
    }

    [Fact]
    public async Task AnEligibleRebuild_ThatCannotAuthenticate_FailsAsBefore()
    {
        var rig = await Rig.BuildAsync(revision: 5, verified: 5, authenticates: false);

        var act = () => rig.RunAsync(ConnectorBackfillMode.RebuildMissing);

        // THE TYPE AND THE ROUTE SEMANTICS ARE THE POINT, AND THEY DID NOT MOVE (Item 11, O2c). It is still
        // an InvalidOperationException, so GlobalExceptionFilter still answers 409 CONFLICT. What changed is
        // the message: it no longer prefixes and interpolates the resolve error, which carried the tenant's
        // Odoo URL and two vendor strings into an HTTP response body.
        var thrown = await act.Should().ThrowAsync<InvalidOperationException>();
        thrown.Which.Message.Should().NotContain("Could not authenticate with Odoo");
        thrown.Which.Message.Should().NotContain("http").And.NotContain("Cannot connect to Odoo at");
        rig.Ingest.Requests.Should().Be(0);
    }

    // ── The frozen plan ───────────────────────────────────────────────────────

    /// <summary>
    /// THE EXECUTOR USES THE PLAN IT WAS HANDED. The field list sent to Odoo is exactly what the
    /// model's adapter builds from the FROZEN plan's field set — and the executor holds no discovery
    /// repository at all (pinned structurally), so there is nothing else it could have used.
    /// </summary>
    [Fact]
    public async Task TheExecutor_FetchesWithTheFrozenPlansFields()
    {
        var rig = await Rig.BuildAsync(revision: 5, verified: 5);
        var plan = Plan("sale.order");
        // One source record, so the paged read actually reaches a main page after its cutoff probe (O1b).
        rig.Clients.Records.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = 1, ["name"] = "SO/1", ["state"] = "sale", ["write_date"] = "2026-01-15 10:00:00",
            ["date_order"] = "2026-01-15 09:00:00", ["partner_id"] = new object[] { 10, "Partner" },
            ["amount_total"] = 10d, ["create_date"] = "2026-01-10 08:00:00",
        });

        var run = await rig.Orchestrator.RunAsync(
            rig.Context(), Execution(ConnectorBackfillMode.RebuildMissing, plan: plan));

        run.Ran.Should().BeTrue();
        OdooAdapterRegistry.TryGet("sale.order", out var adapter).Should().BeTrue();

        rig.Clients.LastFetchModel.Should().Be("sale.order");
        var pages = rig.Clients.Fetches.Where(f => f.Order == OdooSourceOrder.WriteDateAscIdAsc).ToList();
        pages.Should().NotBeEmpty("the record is read through a main page");
        pages.Should().OnlyContain(
            f => f.Fields.SequenceEqual(adapter.BuildFieldList(plan.FieldsFor("sale.order"))),
            "the fields executed are the fields the audited plan was frozen with");
    }

    // ── The service boundary: validation, plan and audit BEFORE the gate ────

    /// <summary>
    /// AN AUDIT FAILURE STOPS EVERYTHING — AND PROVES THE ORDER. The plan is read (once), then the
    /// audit fails, and the gate is never consulted: no ownership read, no connector read, no Vault,
    /// no source, no ingest, and the dedup key survives.
    /// </summary>
    [Fact]
    public async Task AnAuditFailure_StopsBeforeTheGate_AndTouchesNothing()
    {
        var rig = await Rig.BuildAsync(revision: 5, verified: 5);
        var (service, discovery) = rig.Service();

        var act = () => service.RunBackfillAsync(
            rig.Context(), new ConnectorBackfillRequest { Mode = ConnectorBackfillMode.ResetSyncState });

        await act.Should().ThrowAsync<AuditLogWriteException>(
            "this rig has no PostgreSQL connection, so the fail-closed audit refuses");

        discovery.Reads.Should().Be(1, "the plan is frozen BEFORE the audit");
        rig.Configuration.OwnershipReads.Should().Be(0, "the gate is never reached after an audit failure");
        rig.Repository.FindCalls.Should().Be(0, "the service reads no connector row at all");
        rig.Secrets.HasSecretCallCount.Should().Be(0);
        rig.Clients.CreateCalls.Should().Be(0);
        rig.Ingest.Requests.Should().Be(0);
        rig.History.GetKeyStatus(SeededKey).Should().Be("claimed", "no mutation without an audit");
    }

    /// <summary>
    /// ONE SNAPSHOT READ, WHATEVER THE REQUEST SHAPE. Before the cutover a request naming models read
    /// discovery zero times before the audit and once after it, so the audited plan and the executed
    /// field sets came from two different reads. It is now exactly one, before the audit.
    /// </summary>
    [Fact]
    public async Task ThePlan_IsReadExactlyOnce_EvenWhenModelsAreNamedExplicitly()
    {
        var rig = await Rig.BuildAsync(revision: 5, verified: 5);
        var (service, discovery) = rig.Service();

        var act = () => service.RunBackfillAsync(
            rig.Context(),
            new ConnectorBackfillRequest
            {
                Mode = ConnectorBackfillMode.RebuildMissing,
                Entities = ["sale.order"],
            });

        await act.Should().ThrowAsync<AuditLogWriteException>();
        discovery.Reads.Should().Be(1);
    }

    [Fact]
    public async Task ForceRepublish_WithoutConfirmation_IsRefusedBeforePlanAuditOrGate()
    {
        var rig = await Rig.BuildAsync(revision: 5, verified: 5);
        var (service, discovery) = rig.Service();

        var act = () => service.RunBackfillAsync(
            rig.Context(),
            new ConnectorBackfillRequest
            {
                Mode = ConnectorBackfillMode.ForceRepublish,
                ConfirmForceRepublish = false,
            });

        await act.Should().ThrowAsync<ArgumentException>().WithMessage("*confirm_force_republish*");
        discovery.Reads.Should().Be(0, "an inadmissible request is not planned");
        rig.Configuration.OwnershipReads.Should().Be(0);
    }

    [Fact]
    public async Task AContextWithoutAConnectorId_IsRefused_NeverInferred()
    {
        var rig = await Rig.BuildAsync(revision: 5, verified: 5);
        var (service, discovery) = rig.Service();

        var act = () => service.RunBackfillAsync(
            ConnectorExecutionContext.ForOrganization(OrgA),
            new ConnectorBackfillRequest { Mode = ConnectorBackfillMode.ResetSyncState });

        await act.Should().ThrowAsync<ArgumentException>();
        discovery.Reads.Should().Be(0);
        rig.Configuration.OwnershipReads.Should().Be(0);
    }

    // ── The generic HTTP path: exact context, closed mode, Odoo's date component ──

    [Fact]
    public async Task TheAdapter_PassesTheExactContextInstance_AndTheClosedMode()
    {
        var backfill = new RecordingOdooBackfillService();
        var adapter = new OdooConnectorAdapter(null!, null!, backfill, null!);
        var context = ConnectorExecutionContext.ForOrganization(
            OrgA, ConnectorA, ActorId, new ConnectorRequestProvenance("req-generic-bf", "203.0.113.7"));

        await adapter.BackfillAsync(
            context, new ConnectorBackfillRequest { Mode = ConnectorBackfillMode.ResetSyncState });

        backfill.Contexts.Should().ContainSingle().Which.Should().BeSameAs(context,
            "a ConnectorManage operation must not lose the actor or provenance on its way in");
        backfill.Calls.Single().Request.Mode.Should().Be(ConnectorBackfillMode.ResetSyncState);
    }

    /// <summary>
    /// THE REGRESSION THIS SLICE CAUGHT IN ITSELF. The generic route has always handed Odoo only the
    /// DATE component of From/To. An instant with a time of day must still arrive as that date.
    /// </summary>
    [Fact]
    public async Task TheAdapter_HandsOdooOnlyTheDateComponent_AsBeforeTheCutover()
    {
        var backfill = new RecordingOdooBackfillService();
        var adapter = new OdooConnectorAdapter(null!, null!, backfill, null!);

        await adapter.BackfillAsync(
            ConnectorExecutionContext.ForOrganization(OrgA, ConnectorA),
            new ConnectorBackfillRequest
            {
                Mode = ConnectorBackfillMode.RebuildMissing,
                From = new DateTimeOffset(2026, 1, 15, 18, 30, 0, TimeSpan.Zero),
                To = new DateTimeOffset(2026, 6, 1, 23, 59, 0, TimeSpan.Zero),
            });

        var request = backfill.Calls.Single().Request;
        request.From.Should().Be(DateTimeOffset.Parse("2026-01-15"));
        request.To.Should().Be(DateTimeOffset.Parse("2026-06-01"));
    }

    // ── The legacy HTTP path: full trusted context, one mode conversion ──────

    [Fact]
    public async Task TheLegacyRoute_BuildsTheFullTrustedContext_AndConvertsTheModeOnce()
    {
        var backfill = new RecordingOdooBackfillService();
        var controller = LegacyController(backfill, requestId: "req-legacy-bf",
            remote: IPAddress.Parse("10.0.0.1").MapToIPv6());

        await controller.Backfill(new OdooBackfillRequest
        {
            Mode = "reset_sync_state",
            From = "2026-02-01",
            DryRun = true,
        });

        var context = backfill.Contexts.Should().ContainSingle().Subject;
        context.OrganizationId.Should().Be(OrgA, "the validated org claim");
        context.ConnectorId.Should().Be(ConnectorA, "the exact resolved sole instance");
        context.ActorUserId.Should().Be(ActorId, "the authenticated sub claim");
        context.Provenance.RequestId.Should().Be("req-legacy-bf");
        context.Provenance.IpAddress.Should().Be("10.0.0.1");
        context.Provenance.Should().NotBe(ConnectorRequestProvenance.System);

        var request = backfill.Calls.Single().Request;
        request.Mode.Should().Be(ConnectorBackfillMode.ResetSyncState,
            "the legacy wire string converts exactly once, at the controller");
        request.From.Should().Be(DateTimeOffset.Parse("2026-02-01"));
        request.DryRun.Should().BeTrue();
    }

    [Fact]
    public async Task TheLegacyRoute_RefusesAnUnknownModeWithTheSameMessageAsBefore()
    {
        var controller = LegacyController(new RecordingOdooBackfillService(), "req-bad-mode", null);

        var result = await controller.Backfill(new OdooBackfillRequest { Mode = "delete_everything" });

        var objectResult = result.Should().BeAssignableTo<Microsoft.AspNetCore.Mvc.ObjectResult>().Subject;
        objectResult.StatusCode.Should().Be(400);
        JsonSerializer.Serialize(objectResult.Value).Should().Contain("INVALID_MODE")
            .And.Contain("Allowed: rebuild_missing_events, force_republish, reset_sync_state.");
    }

    // ── Fixtures ──────────────────────────────────────────────────────────────

    // ── The defect the real database found ────────────────────────────────────

    /// <summary>
    /// AN ARRAY PARAMETER MUST NAME ITS ELEMENT TYPE.
    ///
    /// reset_sync_state's two DELETEs bound their model list as a bare array flag, which Npgsql 8
    /// refuses outright — so a real reset had never succeeded against PostgreSQL. It surfaced as a 400
    /// carrying the driver's own message. No in-memory double can see a driver's parameter rules, so the
    /// fix is proven against PostgreSQL in the live suite AND pinned here structurally, across all of
    /// production, so the same mistake cannot return anywhere.
    /// </summary>
    [Fact]
    public void EveryNpgsqlArrayParameter_NamesItsElementType()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "OrqentraApi")))
            dir = dir.Parent;
        dir.Should().NotBeNull("the orqentra-api project root must be locatable");

        var files = Directory
            .EnumerateFiles(Path.Combine(dir!.FullName, "src/OrqentraApi"), "*.cs", SearchOption.AllDirectories)
            .Select(f => (Name: Path.GetFileName(f), Code: System.Text.RegularExpressions.Regex.Replace(
                File.ReadAllText(f), @"//.*?$", "", System.Text.RegularExpressions.RegexOptions.Multiline)))
            .ToList();

        // Anti-vacuity: the repository that binds the reset's model list must be among the files swept.
        files.Should().Contain(f => f.Name == "PostgresOdooSyncHistoryRepository.cs"
            && f.Code.Contains("NpgsqlDbType.Array", StringComparison.Ordinal));

        files
            // Either operand order names the element type: Array | Text and Text | Array are both legal.
            .Where(f => System.Text.RegularExpressions.Regex.IsMatch(
                f.Code, @"(?<!\|\s*)NpgsqlDbType\.Array(?!\s*\|)"))
            .Select(f => f.Name)
            .Should().BeEmpty("an array parameter bound without its element type is refused by Npgsql");
    }

    private static OdooBackfillPlan Plan(params string[] models) => new()
    {
        Models = models,
        Warnings = [],
        AvailableFieldsByModel = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["sale.order"] = new HashSet<string>(
                ["id", "name", "state", "date_order", "write_date", "partner_id", "amount_total"],
                StringComparer.Ordinal),
        },
    };

    private static OdooBackfillExecution Execution(
        ConnectorBackfillMode mode, bool dryRun = false, OdooBackfillPlan? plan = null) => new()
    {
        Mode = mode,
        DryRun = dryRun,
        Plan = plan ?? Plan("sale.order"),
    };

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

    private static ConnectorRecord Record(Guid id, string sourceSystem, string credentialRef) => new()
    {
        ConnectorId = id,
        OrganizationId = OrgA,
        ConnectorType = "erp",
        SourceSystem = sourceSystem,
        CredentialRef = credentialRef,
        AuthMethod = "api_key",
        TransportMode = "polling",
        PollingIntervalSec = 300,
        Version = "17.0",
        Enabled = true,
        // H1b: every rig backfill plan here is ["sale.order"] (explicit, or the no-snapshot fallback), so the smallest
        // truthful declaration is exactly that adapter's three types.
        EventTypeDefinitions = CoverageTestSupport.SaleOrderFallbackDefinitions(),
        CreatedAt = DateTimeOffset.UtcNow,
        UpdatedAt = DateTimeOffset.UtcNow,
    };

    private sealed class Rig
    {
        public required InMemoryConnectorRepository Repository { get; init; }
        public required LegacyBackedConfigurationRepository Configuration { get; init; }
        public required InMemorySecretStore Secrets { get; init; }
        public required CountingBackfillClientFactory Clients { get; init; }
        public required InMemoryOdooSyncHistoryRepository History { get; init; }
        public required CountingIngestFactory Ingest { get; init; }
        public required InMemoryEventRepository Events { get; init; }
        public required IConnectorOperationOrchestrator<
            OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult> Orchestrator { get; init; }

        public ConnectorExecutionContext Context() => ConnectorExecutionContext.ForOrganization(OrgA, ConnectorA);

        public Task<ConnectorOperationalRun<OdooBackfillResult>> RunAsync(
            ConnectorBackfillMode mode, bool dryRun = false)
            => Orchestrator.RunAsync(Context(), Execution(mode, dryRun));

        /// <summary>The real service over the same chain. No Postgres here, so its audit fails closed.</summary>
        public (OdooBackfillService Service, CountingDiscoveryRepository Discovery) Service()
        {
            var discovery = new CountingDiscoveryRepository();
            var service = D5TestWiring.BuildBackfillService(
                Repository, Secrets, Clients, discovery, History, Events, Ingest,
                OrqentraApi.Tests.Secrets.TestVaultConfig.Build(), Configuration);
            return (service, discovery);
        }

        public static async Task<Rig> BuildAsync(
            long revision, long? verified, bool pending = false, int? schema = null,
            bool legacySnapshot = false, string? credentialRef = null, string sourceSystem = "odoo",
            bool hasSecret = true, bool authenticates = true)
        {
            var repository = new InMemoryConnectorRepository();
            var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
            var secrets = new InMemorySecretStore();
            var reference = CredentialReference.Create("development", Guid.Parse(OrgA), ConnectorA);

            var record = Record(ConnectorA, sourceSystem, credentialRef ?? reference.ToString());
            if (legacySnapshot)
            {
                record.UesMapping[ReservedConnectorMetadataKeys.OdooConfig] =
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["url"] = LegacyUrl,
                        ["database"] = "legacy_db",
                        ["username"] = "legacy_user",
                        ["api_mode"] = "auto",
                    };
            }
            await repository.CreateAsync(record);

            // A same-org sibling, so a gate that addressed the wrong row would have one to find.
            await repository.CreateAsync(Record(ConnectorB, "odoo",
                CredentialReference.Create("development", Guid.Parse(OrgA), ConnectorB).ToString()));

            if (hasSecret)
                await secrets.StoreSecretAsync(reference, "api_key", "fixture-not-a-real-credential");

            var (_, configuration) = D5TestWiring.BuildResolver(repository, cfg);
            configuration.SetColumns(
                ConnectorA, revision,
                schemaVersion: revision > 0 ? schema ?? Schema : null,
                verifiedRevision: verified,
                pending: pending ? Guid.NewGuid() : null,
                document: revision > 0 ? GenericDocument() : null);

            var history = new InMemoryOdooSyncHistoryRepository();
            (await history.AcquireSyncedRecordClaimAsync(
                    OrgA, ConnectorA, "sale.order", "1", SeededKey, Guid.NewGuid(), OdooClaimLease.Duration))
                .IsAcquired.Should().BeTrue("the fixture must actually seed dedup state, or every assertion is vacuous");

            var clients = new CountingBackfillClientFactory(authenticates);
            var ingest = new CountingIngestFactory();
            var events = new InMemoryEventRepository();

            return new Rig
            {
                Repository = repository,
                Configuration = configuration,
                Secrets = secrets,
                Clients = clients,
                History = history,
                Ingest = ingest,
                Events = events,
                Orchestrator = D5TestWiring.BuildBackfillOrchestrator(
                    configuration, cfg, secrets, clients, history, events, ingest),
            };
        }
    }

    private static OdooConnectorController LegacyController(
        IOdooBackfillService backfill, string? requestId, IPAddress? remote)
    {
        var connectors = new RecordingOdooConnectorService
        {
            Connector = Record(ConnectorA, OdooConnectorAdapter.OdooSourceSystem,
                CredentialReference.Create("development", Guid.Parse(OrgA), ConnectorA).ToString()),
        };

        var controller = new OdooConnectorController(
            connectors, new NoDiscovery(), backfill, NullLogger<OdooConnectorController>.Instance);

        var services = new ServiceCollection();
        services.AddSingleton<TenantOrganizationResolver>();

        var http = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("org", OrgA), new Claim("sub", ActorId)],
                authenticationType: "TestBearer")),
        };
        if (requestId is not null)
            http.Items[RequestIdMiddlewareKeys.RequestId] = requestId;
        http.Connection.RemoteIpAddress = remote;

        controller.ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = http };
        return controller;
    }

    private sealed class NoDiscovery : IOdooDiscoveryService
    {
        public Task<OdooDiscoverySnapshot> RunDiscoveryAsync(
            ConnectorExecutionContext context, CancellationToken ct = default)
            => throw new NotSupportedException("backfill never runs discovery");
    }

    /// <summary>Counts snapshot reads — the frozen plan must read exactly once, before the audit.</summary>
    private sealed class CountingDiscoveryRepository : IOdooDiscoveryRepository
    {
        public int Reads { get; private set; }

        public Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot snapshot, CancellationToken ct = default)
            => throw new NotSupportedException("backfill never writes a discovery snapshot");

        public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
            string organizationId, Guid connectorId, CancellationToken ct = default)
        {
            Reads++;
            return Task.FromResult<OdooDiscoverySnapshot?>(null);
        }
    }

    /// <summary>The Odoo network seam. Counting, and recording what a fetch actually asked for.</summary>
    private sealed class CountingBackfillClientFactory(bool authenticates) : IOdooApiClientFactory
    {
        public int CreateCalls { get; private set; }
        public int FetchCalls { get; private set; }
        public string? LastBaseUrl { get; private set; }
        public string? LastFetchModel { get; private set; }
        public IReadOnlyList<string>? LastFetchFields { get; private set; }

        /// <summary>Records the source holds; empty unless a test adds some. Queries honour search_read semantics.</summary>
        public List<IReadOnlyDictionary<string, object?>> Records { get; } = [];

        /// <summary>Every fetch, in order: its search order and requested fields.</summary>
        public List<(string Order, IReadOnlyList<string> Fields)> Fetches { get; } = [];

        public IOdooApiClient Create(string baseUrl, string apiMode)
        {
            CreateCalls++;
            LastBaseUrl = baseUrl;
            return new Client(this, authenticates);
        }

        private sealed class Client(CountingBackfillClientFactory owner, bool authenticates) : IOdooApiClient
        {
            public string ApiMode => OdooApiMode.XmlRpc;

            public Task<OdooAuthResult> AuthenticateAsync(
                string db, string username, string apiKey, CancellationToken ct = default)
                => Task.FromResult(authenticates
                    ? new OdooAuthResult(true, 7, "17.0", null)
                    : new OdooAuthResult(false, 0, null, "fixture refusal"));

            public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
                string db, int uid, string apiKey, string model, CancellationToken ct = default)
                => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

            public Task<OdooFetchResult> FetchSaleOrdersAsync(
                string db, int uid, string apiKey, IReadOnlyList<string> fields,
                int limit = 20, CancellationToken ct = default)
                => Task.FromResult(new OdooFetchResult(true, [], null));

            public Task<ModelDiscoveryInfo> DiscoverModelAsync(
                string db, int uid, string apiKey, string model, CancellationToken ct = default)
                => throw new NotSupportedException("backfill never discovers");

            public Task<OdooContextInfo> GetContextInfoAsync(
                string db, int uid, string apiKey, CancellationToken ct = default)
                => Task.FromResult(new OdooContextInfo("UTC", "en_US", "Fixture"));

            public Task<OdooFetchRecordsResult> FetchRecordsAsync(
                string db, int uid, string apiKey, string model,
                IReadOnlyList<object[]>? domain, IReadOnlyList<string> fields,
                int limit, string order, CancellationToken ct = default)
            {
                owner.FetchCalls++;
                owner.LastFetchModel = model;
                owner.LastFetchFields = fields.ToList();
                owner.Fetches.Add((order, fields.ToList()));
                return Task.FromResult(OdooFakeSearch.Apply(owner.Records, domain, limit, order));
            }
        }
    }

    /// <summary>The ingest seam: counts REQUESTS, because creating a client is not publishing.</summary>
    private sealed class CountingIngestFactory : IHttpClientFactory
    {
        private readonly Handler _handler = new();
        public int Requests => _handler.Requests;
        public HttpClient CreateClient(string name) => new(_handler, disposeHandler: false);

        private sealed class Handler : HttpMessageHandler
        {
            public int Requests { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
            }
        }
    }
}

/// <summary>
/// THE GENERIC/LEGACY BLOCKED-STATUS DIVERGENCE, PINNED SO A LATER CLEANUP CANNOT MOVE IT SILENTLY.
///
/// A connector refused by the operational gate surfaces as an <c>InvalidOperationException</c>. On the
/// generic route <c>GlobalExceptionFilter</c> maps that to 409 CONFLICT. The legacy route catches it
/// FIRST and answers 400 BACKFILL_FAILED. The divergence is pre-existing, approved to remain, and
/// documented; aligning it is a separate decision, not something a refactor gets to make by accident.
/// reset_sync_state inherits it the moment it became gated.
/// </summary>
public sealed class BackfillBlockedStatusCompatibilityTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private const string BlockedReason = "The configuration has never been verified.";

    [Fact]
    public async Task AGenericBlockedBackfill_Is409Conflict()
    {
        var connector = new ConnectorRecord
        {
            ConnectorId = Guid.NewGuid(),
            OrganizationId = ApiWebApplicationFactory.DefaultOrgId,
            ConnectorType = "erp",
            SourceSystem = "odoo",
            AuthMethod = "api_key",
            CredentialRef = "vault:secret/orqentra/compat/connectors/blocked",
            TransportMode = "polling",
            PollingIntervalSec = 300,
            Enabled = true,
        };
        await factory.Services.GetRequiredService<IConnectorRepository>().CreateAsync(connector);
        factory.BackfillService.NextException = new InvalidOperationException(BlockedReason);

        var response = await factory.CreateClientForOrg(ApiWebApplicationFactory.DefaultOrgId)
            .PostAsJsonAsync($"/v1/connectors/{connector.ConnectorId}/backfill",
                new { mode = "reset_sync_state" });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await ErrorCodeOf(response)).Should().Be("CONFLICT");
        (await response.Content.ReadAsStringAsync()).Should().Contain(BlockedReason);
    }

    [Fact]
    public async Task ALegacyBlockedBackfill_Is400BackfillFailed()
    {
        factory.BackfillService.NextException = new InvalidOperationException(BlockedReason);

        var response = await factory.CreateClientForOrg($"{Guid.NewGuid()}").PostAsync(
            "/v1/connectors/odoo/backfill",
            new StringContent(
                JsonSerializer.Serialize(new OdooBackfillRequest { Mode = "reset_sync_state" }),
                Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "the legacy route maps a blocked backfill to 400 BACKFILL_FAILED, and still does");
        (await ErrorCodeOf(response)).Should().Be("BACKFILL_FAILED");
    }

    private static async Task<string?> ErrorCodeOf(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("errors")[0].GetProperty("code").GetString();
    }
}
