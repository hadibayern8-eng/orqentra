using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Common;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.Dispatch;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Filters;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Tests.Events;

namespace OrqentraApi.Tests.Connectors.EventTypeCoverage;

/// <summary>
/// RUNTIME EVENT-TYPE H1b â€” EXECUTION ADMISSION, END TO END, OVER THE REAL CHAIN.
///
/// <para>
/// The real eligibility service, the real generic orchestrator, the real <see cref="ConnectorEventTypeCoverageAdmission"/>
/// and the real Odoo sync / backfill executors and model-sync orchestrator, over in-memory doubles that COUNT: the
/// discovery read, the credential presence check and read, the source client, the history run rows, the dispatch.
/// A refusal must leave every source-side counter at zero; a covered run must execute the exact plan admission froze.
/// </para>
/// </summary>
public sealed class ExecutionAdmissionCoverageTests
{
    private const string OrgId = "0b1b0000-0000-4000-8000-0000000000a1";
    private static readonly Guid ConnectorId = Guid.Parse("0b1b0000-0000-4000-8000-0000000000c1");

    // Canaries planted where a leak would come from. None may appear in any refusal output.
    private const string UrlCanary = "https://canary-url-h1b.example.com";
    private const string SecretCanary = "CANARY-SECRET-H1B-NOT-A-CREDENTIAL";
    private const string ModelCanary = "x_canary_model_h1b";
    private const string FieldCanary = "x_canary_field_h1b";
    private const string DeclarationCanary = "CANARY-DECLARATION-CATEGORY-H1B";

    // â”€â”€ Odoo sync: covered â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    [Fact]
    public async Task ACoveredFallbackPlan_RunsTheExactFrozenPlan_WithOneDiscoveryReadAndOneAdmission()
    {
        var rig = await SyncRig.CreateAsync(CoverageTestSupport.SaleOrderFallbackDefinitions());
        for (var i = 1; i <= 3; i++) rig.Source.Put("sale.order", i, StatefulOdooSource.Utc("2026-01-01 10:00:00").AddMinutes(i));

        var run = await rig.RunAsync();

        run.Ran.Should().BeTrue();
        run.Result!.EventsDispatched.Should().Be(3);
        rig.Discovery.Reads.Should().Be(1, "the snapshot is read ONCE, at plan freeze â€” never re-read after coverage");
        rig.Admission.Calls.Should().Be(1, "coverage is decided once per run, never per record");
        rig.History.StartedRuns.Should().ContainSingle();
        rig.Health.Calls.Select(c => c.Kind).Should().NotContain("configuration_fault");
    }

    // â”€â”€ Odoo sync: refusals before any source work â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    public static IEnumerable<object[]> Refusals() =>
    [
        // under-covered: the fallback plan can also emit cancelled / confirmed
        ["missing_types", new[] { "sale_order_created" }, new[] { "sale_order_cancelled", "sale_order_confirmed" }],
        // unusable: there is no "empty = allow all"
        ["declaration_unusable", Array.Empty<string>(), Array.Empty<string>()],
    ];

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task ARefusedSync_IsA409Refusal_WithZeroSourceSideEffects(
        string reason, string[] declared, string[] missing)
    {
        var rig = await SyncRig.CreateAsync(declared.Select(Definition).ToList());
        rig.Source.Put("sale.order", 1, StatefulOdooSource.Utc("2026-01-01 10:00:00"));

        var act = () => rig.RunAsync();

        var refusal = (await act.Should().ThrowAsync<ConnectorEventTypeCoverageIncompleteException>()).Which;
        refusal.ErrorCode.Should().Be("CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE");
        refusal.Reason.Should().Be(reason);
        refusal.Result.MissingEventTypes.Should().Equal(missing);
        rig.AssertNoSourceWork();
        rig.Health.Calls.Select(c => c.Kind).Should().Equal(new[] { "configuration_fault" },
            "a coverage refusal is a configuration fault, never a reachability observation");
    }

    [Fact]
    public async Task AnUndeterminablePlan_IsRefusedAsCoverageUndeterminable_BeforeSourceWork()
    {
        // A snapshot that recommends a blank model name: not a plan execution can run, so coverage cannot be decided.
        var rig = await SyncRig.CreateAsync(CoverageTestSupport.SaleOrderFallbackDefinitions(), Snapshot("sale.order", " "));

        var act = () => rig.RunAsync();

        (await act.Should().ThrowAsync<ConnectorEventTypeCoverageIncompleteException>()).Which.Reason
            .Should().Be("coverage_undeterminable");
        rig.AssertNoSourceWork();
    }

    [Fact]
    public async Task AWiderDiscoveryPlan_IsRefusedUntilDeclared_AndAnAdapterlessModelNeedsNothing()
    {
        var rig = await SyncRig.CreateAsync(
            CoverageTestSupport.SaleOrderFallbackDefinitions(),
            Snapshot("sale.order", "helpdesk.ticket", "calendar.event"));

        var act = () => rig.RunAsync();

        (await act.Should().ThrowAsync<ConnectorEventTypeCoverageIncompleteException>()).Which.Result.MissingEventTypes
            .Should().Equal(new[] { "helpdesk_ticket_snapshot" },
                "the newly recommended helpdesk.ticket must be declared first; calendar.event has no adapter and emits nothing");
        rig.AssertNoSourceWork();
    }

    [Fact]
    public async Task AScheduledTriggerSync_IsCoverageCheckedExactlyLikeAManualOne()
    {
        // The scheduler (disabled today) reaches the same funnel with Trigger = Scheduled; nothing about the trigger
        // may relax admission.
        var rig = await SyncRig.CreateAsync([Definition("sale_order_created")]);

        var act = () => rig.RunAsync(ConnectorSyncTrigger.Scheduled);

        (await act.Should().ThrowAsync<ConnectorEventTypeCoverageIncompleteException>()).Which.Reason.Should().Be("missing_types");
        rig.AssertNoSourceWork();
    }

    // â”€â”€ transient failures are never coverage answers â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    [Fact]
    public async Task ASnapshotReadFailure_PropagatesTransiently_NeverAs409_AndDoesNoSourceWork()
    {
        var rig = await SyncRig.CreateAsync(CoverageTestSupport.SaleOrderFallbackDefinitions());
        rig.Discovery.Fault = new TimeoutException("snapshot store timed out");

        var act = () => rig.RunAsync();

        (await act.Should().ThrowAsync<TimeoutException>()).Which.Should()
            .NotBeOfType<ConnectorEventTypeCoverageIncompleteException>();
        rig.AssertNoSourceWork();
        rig.Health.Calls.Should().BeEmpty("an infrastructure failure writes no health at all");
    }

    // â”€â”€ the discovery race â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    [Fact]
    public async Task ASnapshotThatArrivesAfterFreeze_ChangesTheNextRun_NeverTheCurrentOne()
    {
        var rig = await SyncRig.CreateAsync(CoverageTestSupport.SaleOrderFallbackDefinitions(), Snapshot("sale.order"));
        rig.Source.Put("sale.order", 1, StatefulOdooSource.Utc("2026-01-01 10:00:00"));
        rig.Source.Put("helpdesk.ticket", 1, StatefulOdooSource.Utc("2026-01-01 10:00:00"));

        // Plan A is frozen by the first read; snapshot B (adding helpdesk.ticket) lands mid-run.
        rig.Discovery.AfterRead = () => rig.Discovery.Next = Snapshot("sale.order", "helpdesk.ticket");

        var first = await rig.RunAsync();

        first.Ran.Should().BeTrue("plan A is covered");
        rig.Source.RequestsFor("helpdesk.ticket").Should().BeEmpty("the current run executes plan A only");
        rig.Discovery.Reads.Should().Be(1);

        var next = () => rig.RunAsync();
        (await next.Should().ThrowAsync<ConnectorEventTypeCoverageIncompleteException>()).Which.Result.MissingEventTypes
            .Should().Equal(new[] { "helpdesk_ticket_snapshot" }, "the NEXT run freezes plan B, which is under-covered");
    }

    // â”€â”€ Odoo backfill: explicit entities, coverage before source work â”€â”€â”€â”€â”€â”€â”€â”€â”€

    [Fact]
    public async Task AnExplicitBackfill_IsCoverageCheckedAsSupplied_AndRefusedBeforeSourceWork()
    {
        var rig = await SyncRig.CreateAsync(CoverageTestSupport.SaleOrderFallbackDefinitions());

        var act = () => rig.BackfillAsync(ConnectorBackfillMode.RebuildMissing, "sale.order", "crm.lead");

        (await act.Should().ThrowAsync<ConnectorEventTypeCoverageIncompleteException>()).Which.Result.MissingEventTypes
            .Should().Equal(new[] { "opportunity_lost", "opportunity_snapshot" },
                "D-H1-4: explicit entities are honoured as requested â€” and checked, never filtered by discovery");
        rig.AssertNoSourceWork();
    }

    [Fact]
    public async Task ACoveredExplicitBackfill_WithAnUnsupportedEntity_Runs()
    {
        var rig = await SyncRig.CreateAsync(CoverageTestSupport.SaleOrderFallbackDefinitions());

        var run = await rig.BackfillAsync(ConnectorBackfillMode.RebuildMissing, "sale.order", ModelCanary);

        run.Ran.Should().BeTrue("sale.order is covered and an adapterless entity is skipped, exactly as before H1b");
        rig.Secrets.HasSecretCallCount.Should().BeGreaterThan(0, "a covered backfill proceeds to its normal source work");
    }

    [Fact]
    public async Task ResetSyncState_IsExempt_BecauseItEmitsNothing()
    {
        // An UNUSABLE declaration would refuse any emitting run; reset_sync_state only clears dedup state.
        var rig = await SyncRig.CreateAsync([]);

        var run = await rig.BackfillAsync(ConnectorBackfillMode.ResetSyncState, "sale.order");

        run.Ran.Should().BeTrue("reset_sync_state is non-emitting, so coverage does not apply to it");
        rig.Admission.Calls.Should().Be(0);
        rig.Clients.CreateCalls.Should().Be(0, "and it never contacts the source");
        rig.Secrets.HasSecretCallCount.Should().Be(0, "nor Vault");
        rig.Dispatcher.Events.Should().BeEmpty("nor dispatches");
    }

    // â”€â”€ D-SI-1: a disabled connector cannot begin a new EMITTING execution â”€â”€â”€â”€

    [Theory]
    [InlineData(ConnectorSyncTrigger.Manual)]
    [InlineData(ConnectorSyncTrigger.Scheduled)]
    public async Task ADisabledConnector_SyncIsRefusedAtAdmission_BeforeCoverageVaultRunRowSourceAndDispatch(ConnectorSyncTrigger trigger)
    {
        var rig = await SyncRig.CreateAsync(CoverageTestSupport.SaleOrderFallbackDefinitions());
        rig.Source.Put("sale.order", 1, StatefulOdooSource.Utc("2026-01-01 10:00:00"));
        await rig.SetEnabledAsync(false);

        var act = () => rig.RunAsync(trigger);

        var refusal = (await act.Should().ThrowAsync<ConnectorDisabledException>()).Which;
        refusal.ErrorCode.Should().Be("CONNECTOR_DISABLED");
        refusal.Message.Should().Be("This connector is disabled. Enable it before running a sync or backfill.");
        rig.Admission.Calls.Should().Be(0, "disabled is decided BEFORE coverage");
        rig.AssertNoSourceWork();
        rig.Health.Calls.Should().BeEmpty("an operator decision is not a source observation: no health at all");
        rig.Configuration.OwnershipReads.Should().Be(1, "enabled came from the ONE ownership read");
    }

    [Theory]
    [InlineData(ConnectorBackfillMode.RebuildMissing, false)]
    [InlineData(ConnectorBackfillMode.RebuildMissing, true)]
    [InlineData(ConnectorBackfillMode.ForceRepublish, false)]
    [InlineData(ConnectorBackfillMode.ForceRepublish, true)]
    public async Task ADisabledConnector_EmittingBackfillIsRefused_DryRunIncluded(ConnectorBackfillMode mode, bool dryRun)
    {
        var rig = await SyncRig.CreateAsync(CoverageTestSupport.SaleOrderFallbackDefinitions());
        await rig.SetEnabledAsync(false);

        var act = () => rig.BackfillAsync(mode, dryRun, "sale.order");

        await act.Should().ThrowAsync<ConnectorDisabledException>();
        rig.Admission.Calls.Should().Be(0);
        rig.AssertNoSourceWork();
        rig.Health.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ADisabledConnector_ResetSyncState_IsStillAllowed_BecauseItEmitsNothing()
    {
        var rig = await SyncRig.CreateAsync(CoverageTestSupport.SaleOrderFallbackDefinitions());
        await rig.SetEnabledAsync(false);

        var run = await rig.BackfillAsync(ConnectorBackfillMode.ResetSyncState, "sale.order");

        run.Ran.Should().BeTrue("D-SI-1 refuses only EMITTING plans; reset_sync_state's frozen plan emits nothing");
        rig.Secrets.HasSecretCallCount.Should().Be(0);
        rig.Clients.CreateCalls.Should().Be(0);
        rig.Dispatcher.Events.Should().BeEmpty();
    }

    [Fact]
    public async Task DisabledAndUnderDeclared_IsDisabled_NotACoverageRefusal()
    {
        var rig = await SyncRig.CreateAsync([Definition("sale_order_created")]);
        await rig.SetEnabledAsync(false);

        await rig.Invoking(r => r.RunAsync()).Should().ThrowAsync<ConnectorDisabledException>(
            "precedence: disabled is refused before coverage is evaluated");
        rig.Health.Calls.Should().BeEmpty("no configuration_fault either: coverage never ran");
    }

    [Fact]
    public async Task DisabledAndUnverified_GetsTheExistingEarlierStateRefusal()
    {
        var rig = await SyncRig.CreateAsync(CoverageTestSupport.SaleOrderFallbackDefinitions());
        await rig.SetEnabledAsync(false);
        rig.Configuration.SetColumns(ConnectorId, 6, schemaVersion: OdooConfigurationProvider.CurrentSchemaVersion,
            verifiedRevision: 5, pending: null);

        var run = await rig.RunAsync();

        run.Ran.Should().BeFalse();
        run.BlockedReason.Should().Be(ConnectorExecutionBlockedReason.NotVerified,
            "the gate's state refusals precede the disabled check, in their existing order");
        rig.AssertNoSourceWork();
    }

    [Fact]
    public async Task DisabledWithAPendingSecretMutation_GetsRecoveryRequired()
    {
        var rig = await SyncRig.CreateAsync(CoverageTestSupport.SaleOrderFallbackDefinitions());
        await rig.SetEnabledAsync(false);
        rig.Configuration.SetColumns(ConnectorId, 5, schemaVersion: OdooConfigurationProvider.CurrentSchemaVersion,
            verifiedRevision: 5, pending: Guid.NewGuid());

        (await rig.RunAsync()).BlockedReason.Should().Be(ConnectorExecutionBlockedReason.RecoveryRequired);
        rig.AssertNoSourceWork();
    }

    [Fact]
    public async Task ReEnabled_TheNextAdmissionProceedsNormally()
    {
        var rig = await SyncRig.CreateAsync(CoverageTestSupport.SaleOrderFallbackDefinitions());
        rig.Source.Put("sale.order", 1, StatefulOdooSource.Utc("2026-01-01 10:00:00"));
        await rig.SetEnabledAsync(false);
        await rig.Invoking(r => r.RunAsync()).Should().ThrowAsync<ConnectorDisabledException>();

        await rig.SetEnabledAsync(true);
        var run = await rig.RunAsync();

        run.Ran.Should().BeTrue();
        rig.Admission.Calls.Should().Be(1);
        rig.Secrets.HasSecretCallCount.Should().BeGreaterThan(0, "an enabled connector proceeds to its normal source work");
    }

    [Fact]
    public void TheDisabledRefusal_Is409ConnectorDisabled_ThroughTheGlobalFilter()
    {
        var filter = new GlobalExceptionFilter(NullLogger<GlobalExceptionFilter>.Instance);
        var context = new ExceptionContext(
            new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()), [])
        { Exception = new ConnectorDisabledException() };
        filter.OnException(context);

        var result = context.Result.Should().BeOfType<ObjectResult>().Subject;
        result.StatusCode.Should().Be(409);
        var error = result.Value.Should().BeOfType<ApiResponse<object>>().Subject.Errors!.Should().ContainSingle().Subject;
        error.Code.Should().Be("CONNECTOR_DISABLED").And.NotBe("CONFLICT");
        error.Message.Should().Be("This connector is disabled. Enable it before running a sync or backfill.");
    }

    // â”€â”€ the API contract â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    [Fact]
    public async Task TheRefusal_Is409WithTheCoverageCode_AndLeaksNoCanary()
    {
        var logs = new CapturingLoggerProvider();
        var health = new CoverageHealthRecorder();
        var admission = new ConnectorEventTypeCoverageAdmission(health, logs.CreateLogger<ConnectorEventTypeCoverageAdmission>());
        var declaration = StrictEventTypeDeclaration.Parse(
            $$"""[{"event_type":"sale_order_created","default_category":"{{DeclarationCanary}}"}]""");
        var producible = OdooProducibleEventTypes.ForFrozenPlan(["sale.order", ModelCanary]).Producible;

        var act = () => admission.AdmitAsync(ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId), declaration, producible);
        var refusal = (await act.Should().ThrowAsync<ConnectorEventTypeCoverageIncompleteException>()).Which;

        var filter = new GlobalExceptionFilter(NullLogger<GlobalExceptionFilter>.Instance);
        var context = new ExceptionContext(
            new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor()), [])
        { Exception = refusal };
        filter.OnException(context);

        var result = context.Result.Should().BeOfType<ObjectResult>().Subject;
        result.StatusCode.Should().Be(409);
        var envelope = result.Value.Should().BeOfType<ApiResponse<object>>().Subject;
        var error = envelope.Errors!.Should().ContainSingle().Subject;
        error.Code.Should().Be("CONNECTOR_EVENT_TYPE_COVERAGE_INCOMPLETE").And.NotBe("CONNECTOR_UNKNOWN_EVENT_TYPE");
        error.Message.Should().Contain("sale_order_cancelled").And.Contain("sale_order_confirmed").And.Contain("missing_types");

        var outputs = new[] { error.Message, refusal.Message }
            .Concat(health.Calls.Select(c => c.Message))
            .Concat(logs.Messages)
            .ToList();
        foreach (var canary in new[] { UrlCanary, SecretCanary, ModelCanary, FieldCanary, DeclarationCanary })
            outputs.Should().NotContain(o => o.Contains(canary, StringComparison.Ordinal), "{0} must never leak", canary);
    }

    [Fact]
    public async Task TheSyncRigRefusal_LeaksNoConfigurationSecretModelOrFieldCanary()
    {
        var rig = await SyncRig.CreateAsync([Definition("sale_order_created")], Snapshot("sale.order", ModelCanary));

        var act = () => rig.RunAsync();
        var refusal = (await act.Should().ThrowAsync<ConnectorEventTypeCoverageIncompleteException>()).Which;

        var outputs = new[] { refusal.Message }.Concat(rig.Health.Calls.Select(c => c.Message)).ToList();
        foreach (var canary in new[] { UrlCanary, SecretCanary, ModelCanary, FieldCanary })
            outputs.Should().NotContain(o => o.Contains(canary, StringComparison.Ordinal), "{0} must never leak", canary);
    }

    // â”€â”€ helpers â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

    private static EventTypeDefinition Definition(string eventType) => new()
    {
        EventType = eventType, DefaultCategory = "commercial", DefaultSubcategory = "sales", DefaultSeverity = "info",
    };

    private static OdooDiscoverySnapshot Snapshot(params string[] models) => new()
    {
        SnapshotId = Guid.NewGuid(),
        OrganizationId = OrgId,
        ConnectorId = ConnectorId.ToString(),
        Status = "success",
        DiscoveredAt = DateTimeOffset.UtcNow,
        SyncPlan = new OdooSyncPlanResponse
        {
            Domains =
            [
                new OdooDiscoveryDomain
                {
                    Domain = ModelDomain.Sales,
                    Models = models.Select(m => new OdooDiscoveryModelResult
                    {
                        Model = m, Available = true, Accessible = true, SyncEnabledRecommended = true,
                        AvailableFields = ["id", "name", "state", "write_date", "date_order", FieldCanary],
                    }).ToList(),
                },
            ],
        },
    };

    private sealed class SyncRig
    {
        public required StatefulOdooSource Source { get; init; }
        public required CountingClientFactory Clients { get; init; }
        public required InMemorySecretStore Secrets { get; init; }
        public required InMemoryOdooSyncHistoryRepository History { get; init; }
        public required ScriptedDiscovery Discovery { get; init; }
        public required RecordingRawEventDispatcher Dispatcher { get; init; }
        public required CoverageHealthRecorder Health { get; init; }
        public required CountingAdmission Admission { get; init; }
        public required InMemoryConnectorRepository Connectors { get; init; }
        public required LegacyBackedConfigurationRepository Configuration { get; init; }

        /// <summary>D-SI-1: flips the connector's `enabled`, which the ONE ownership read reports.</summary>
        public async Task SetEnabledAsync(bool enabled)
        {
            var record = (await Connectors.FindAsync(ConnectorId, OrgId))!;
            record.Enabled = enabled;
            await Connectors.UpdateAsync(record);
        }
        public required IConnectorOperationOrchestrator<OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult> Sync { get; init; }
        public required IConnectorOperationOrchestrator<OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult> Backfill { get; init; }

        private static ConnectorExecutionContext Context() => ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId);

        public Task<ConnectorOperationalRun<OdooSyncResult>> RunAsync(ConnectorSyncTrigger trigger = ConnectorSyncTrigger.Manual)
            => Sync.RunAsync(Context(), new OdooSyncExecution { Request = new ConnectorSyncRequest { Trigger = trigger } });

        public Task<ConnectorOperationalRun<OdooBackfillResult>> BackfillAsync(ConnectorBackfillMode mode, params string[] models)
            => BackfillAsync(mode, dryRun: false, models);

        public Task<ConnectorOperationalRun<OdooBackfillResult>> BackfillAsync(ConnectorBackfillMode mode, bool dryRun, params string[] models)
            => Backfill.RunAsync(Context(), new OdooBackfillExecution
            {
                Mode = mode,
                DryRun = dryRun,
                Plan = new OdooBackfillPlan
                {
                    Models = models,
                    Warnings = [],
                    AvailableFieldsByModel = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal),
                },
            });

        /// <summary>Zero Vault, zero source client, zero run row, zero claim, zero dispatch.</summary>
        public void AssertNoSourceWork()
        {
            Secrets.HasSecretCallCount.Should().Be(0, "no credential presence check");
            Secrets.GetSecretCallCount.Should().Be(0, "no credential read");
            Clients.CreateCalls.Should().Be(0, "no source client, so no vendor contact");
            Source.Requests.Should().BeEmpty("no source request");
            History.StartedRuns.Should().BeEmpty("no run row");
            History.RunCount.Should().Be(0);
            History.ClaimedKeyCount().Should().Be(0, "no claim, so no cursor or dedup state");
            Dispatcher.Events.Should().BeEmpty("no raw event â€” so no validate DLQ record and no pipeline traffic");
        }

        public static async Task<SyncRig> CreateAsync(List<EventTypeDefinition> declaration, OdooDiscoverySnapshot? snapshot = null)
        {
            var connectors = new InMemoryConnectorRepository();
            var cfg = OrqentraApi.Tests.Secrets.TestVaultConfig.Build();
            var secrets = new InMemorySecretStore();
            var reference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId);

            await connectors.CreateAsync(new ConnectorRecord
            {
                ConnectorId = ConnectorId, OrganizationId = OrgId, ConnectorType = "erp", SourceSystem = "odoo",
                CredentialRef = reference.ToString(), AuthMethod = "api_key", TransportMode = "polling",
                PollingIntervalSec = 300, Version = "17.0", Enabled = true,
                EventTypeDefinitions = declaration,
                CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            });
            await secrets.StoreSecretAsync(reference, "api_key", SecretCanary);

            var (_, configuration) = D5TestWiring.BuildResolver(connectors, cfg);
            configuration.SetColumns(
                ConnectorId, 5,
                schemaVersion: OdooConfigurationProvider.CurrentSchemaVersion,
                verifiedRevision: 5,
                pending: null,
                document: ConnectorConfigurationDocument.Create(
                [
                    new(OdooConfigurationProvider.Keys.Url, ConnectorConfigurationValue.FromString(UrlCanary)),
                    new(OdooConfigurationProvider.Keys.Database, ConnectorConfigurationValue.FromString("db")),
                    new(OdooConfigurationProvider.Keys.Username, ConnectorConfigurationValue.FromString("user")),
                    new(OdooConfigurationProvider.Keys.ApiMode, ConnectorConfigurationValue.FromString(OdooApiMode.XmlRpc)),
                ]));

            var source = new StatefulOdooSource();
            var clients = new CountingClientFactory(source);
            var history = new InMemoryOdooSyncHistoryRepository();
            var discovery = new ScriptedDiscovery { Next = snapshot };
            var dispatcher = new RecordingRawEventDispatcher();
            var health = new CoverageHealthRecorder();
            var admission = new CountingAdmission(CoverageTestSupport.Admission(health));
            var events = new InMemoryEventRepository();
            var eligibility = new ConnectorExecutionEligibilityService<OdooRuntimeConfiguration>(
                configuration, D5TestWiring.Providers, cfg, new OdooRuntimeConfigurationBuilder());

            var modelSync = new OdooModelSyncOrchestrator(
                history, discovery, dispatcher, NullLogger<OdooModelSyncOrchestrator>.Instance);
            var syncExecutor = new OdooSyncExecutor(
                secrets, clients, history, modelSync, events, D5TestWiring.Hints(configuration), health,
                NullLogger<OdooSyncExecutor>.Instance);
            var backfillExecutor = new OdooBackfillExecutor(
                secrets, clients, history, events, dispatcher, NullLogger<OdooBackfillExecutor>.Instance);

            return new SyncRig
            {
                Source = source, Clients = clients, Secrets = secrets, History = history, Discovery = discovery,
                Dispatcher = dispatcher, Health = health, Admission = admission,
                Connectors = connectors, Configuration = configuration,
                Sync = new ConnectorOperationOrchestrator<OdooRuntimeConfiguration, OdooSyncExecution, OdooSyncResult>(
                    eligibility, syncExecutor, admission),
                Backfill = new ConnectorOperationOrchestrator<OdooRuntimeConfiguration, OdooBackfillExecution, OdooBackfillResult>(
                    eligibility, backfillExecutor, admission),
            };
        }
    }

    private sealed class CountingAdmission(IConnectorEventTypeCoverageAdmission inner) : IConnectorEventTypeCoverageAdmission
    {
        public int Calls { get; private set; }

        public Task AdmitAsync(ConnectorExecutionContext context, StrictEventTypeDeclaration declaration,
            ProducibleEventTypes producible, CancellationToken ct = default)
        {
            Calls++;
            return inner.AdmitAsync(context, declaration, producible, ct);
        }
    }

    private sealed class CountingClientFactory(IOdooApiClient client) : IOdooApiClientFactory
    {
        public int CreateCalls { get; private set; }

        public IOdooApiClient Create(string baseUrl, string apiMode)
        {
            CreateCalls++;
            return client;
        }
    }

    private sealed class ScriptedDiscovery : IOdooDiscoveryRepository
    {
        public OdooDiscoverySnapshot? Next { get; set; }
        public Exception? Fault { get; set; }
        public Action? AfterRead { get; set; }
        public int Reads { get; private set; }

        public Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot snapshot, CancellationToken ct = default)
            => throw new NotSupportedException("sync never writes a discovery snapshot");

        public Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(string organizationId, Guid connectorId, CancellationToken ct = default)
        {
            Reads++;
            if (Fault is not null) throw Fault;
            var current = Next;
            AfterRead?.Invoke();
            AfterRead = null;
            return Task.FromResult(current);
        }
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger<T> CreateLogger<T>() => new Logger<T>(new LoggerFactory([this]));
        public ILogger CreateLogger(string categoryName) => new Capturing(Messages);
        public void Dispose() { }

        private sealed class Capturing(ConcurrentQueue<string> sink) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;
            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter) => sink.Enqueue(formatter(state, exception));
        }
    }
}
