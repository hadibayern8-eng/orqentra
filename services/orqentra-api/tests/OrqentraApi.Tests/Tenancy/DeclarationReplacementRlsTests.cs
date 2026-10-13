using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;
using OrqentraApi.Connectors.Models;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Adapters;
using OrqentraApi.Tests.Connectors;
using OrqentraApi.Tests.Connectors.EventTypeCoverage;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// RUNTIME EVENT-TYPE H1c — THE DECLARATION REPLACEMENT GUARD ON REAL POSTGRESQL, as the restricted
/// <c>orqentra_api</c> role, against a DISPOSABLE V042 database (scripts/test-declaration-replacement-harness.ps1).
///
/// <para>
/// Everything here is a property of SQL and of V042's triggers, so none of it can be proven in memory: the one
/// transaction (lock → CAS → supplied-field UPDATE → V042 → generation verified → audit → COMMIT), widen / same-set /
/// no-op / narrow / mixed generation semantics and history, a refused under-cover writing nothing, an audit failure
/// rolling back the declaration, generation, history and updated_at, the stale-writer conflict (deterministic, and
/// through the real row lock), a concurrent health write never causing a false conflict and surviving, reserved
/// <c>ues_mapping</c> entries carried from the LOCKED row, tenant isolation, and discovery-snapshot persistence never
/// moving the fence.
/// </para>
///
/// <para>
/// Every test seeds its OWN connector id, so tests never share a row. Assertions about what was committed are read
/// back as the admin identity (the API role holds INSERT only on audit_log and nothing on the history table).
/// </para>
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class DeclarationReplacementRlsTests
{
    private const string OrgA = "0d1c0000-0000-4000-8000-0000000000a1";
    private const string OrgB = "0d1c0000-0000-4000-8000-0000000000b2";
    private const string MetadataCanary = "CANARY-H1C-DECLARATION-METADATA";
    private const string AuditAction = PostgresConnectorRepository.DeclarationUpdatedAuditAction;
    private const string History = "connector_event_type_declaration_generations";

    // The sale.order fallback plan (no discovery snapshot) — what every seeded connector's current plan emits.
    private static readonly DeclarableEventType[] Fallback =
        [OdooEventTypes.SaleOrderCreated, OdooEventTypes.SaleOrderConfirmed, OdooEventTypes.SaleOrderCancelled];

    // ── Posture ────────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task TheHarness_IsTheRestrictedApiRole_OnAV042Database_WithNoHistoryPrivilege()
    {
        await GenericPersistenceRlsFixture.AssertRestrictedRoleAsync();
        // V042 (the H1c harness pins -target=042), V043 (the SI-3 harness runs every Tenancy suite on the scheduler
        // policy's database) or V044 (the S13-6 entity API harness runs every Tenancy suite on the frozen entity schema):
        // all carry the V042 fence this suite proves; neither V043 nor V044 grants the API anything on the history table.
        (await AdminScalarAsync<string>("SELECT max(version) FROM flyway_schema_history WHERE success")).Should().BeOneOf("042", "043", "044", "045");
        (await AdminScalarAsync<bool>(
            $"SELECT has_table_privilege('orqentra_api', '{History}', 'SELECT, INSERT, UPDATE, DELETE, TRUNCATE')"))
            .Should().BeFalse("the API is never granted history access; V042's definer triggers own it");
        (await AdminScalarAsync<bool>("SELECT has_table_privilege('orqentra_api', 'audit_log', 'SELECT')"))
            .Should().BeFalse("the API writes audit rows; it does not read them");
    }

    // ── B. Widening ────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AWidening_KeepsTheGeneration_RewritesTheCurrentHistoryRow_AndAuditsTheAddedTypes()
    {
        var id = await SeedAsync();
        var before = await StateAsync(id);

        var outcome = await Service().ReplaceAsync(OrgA, id, Defs([.. Fallback, OdooEventTypes.InvoicePaid]),
            new ConnectorSuppliedFieldUpdate(), Actor("11111111-1111-4111-8111-111111111111", "req-widen"));

        outcome.Status.Should().Be(ConnectorDeclarationReplacementStatus.Replaced);
        var after = await StateAsync(id);
        after.Generation.Should().Be(1, "a usable superset keeps the generation");
        after.HistoryRows.Should().Be(1, "the current row is rewritten in place, no new generation opens");
        after.CurrentHistorySha.Should().Be(after.DeclarationSha).And.NotBe(before.DeclarationSha);
        after.Declaration.Should().Contain("invoice_paid");

        var audit = (await AuditsAsync(id)).Should().ContainSingle().Subject;
        audit.ActorUserId.Should().Be(Guid.Parse("11111111-1111-4111-8111-111111111111"));
        audit.Changes.GetProperty("old_fence_generation").GetInt64().Should().Be(1);
        audit.Changes.GetProperty("new_fence_generation").GetInt64().Should().Be(1);
        audit.Changes.GetProperty("old_declaration_sha256").GetString().Should().Be(before.DeclarationSha);
        audit.Changes.GetProperty("new_declaration_sha256").GetString().Should().Be(after.DeclarationSha);
        audit.Changes.GetProperty("old_event_type_count").GetInt32().Should().Be(3);
        audit.Changes.GetProperty("new_event_type_count").GetInt32().Should().Be(4);
        audit.Changes.GetProperty("added_count").GetInt32().Should().Be(1);
        audit.Changes.GetProperty("removed_count").GetInt32().Should().Be(0);
        Strings(audit.Changes.GetProperty("added_event_types")).Should().Equal("invoice_paid");
        audit.Changes.GetProperty("request_id").GetString().Should().Be("req-widen");
        audit.ResourceType.Should().Be("connector");
        audit.ResourceId.Should().Be(id.ToString());
    }

    // ── C. Same set, metadata or order only ────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ASameSetChange_KeepsTheGeneration_ChangesTheHash_AndAuditsZeroAddedAndRemoved_WithoutTheMetadata()
    {
        var id = await SeedAsync();
        var before = await StateAsync(id);

        var reordered = Defs([OdooEventTypes.SaleOrderCancelled, OdooEventTypes.SaleOrderCreated, OdooEventTypes.SaleOrderConfirmed]);
        reordered[0] = new EventTypeDefinition
        {
            EventType = reordered[0].EventType, DefaultCategory = MetadataCanary,
            DefaultSubcategory = reordered[0].DefaultSubcategory, DefaultSeverity = reordered[0].DefaultSeverity,
        };
        var outcome = await Service().ReplaceAsync(OrgA, id, reordered, new ConnectorSuppliedFieldUpdate(), Actor(null, "req-same"));

        outcome.Status.Should().Be(ConnectorDeclarationReplacementStatus.Replaced);
        var after = await StateAsync(id);
        after.Generation.Should().Be(1);
        after.HistoryRows.Should().Be(1);
        after.DeclarationSha.Should().NotBe(before.DeclarationSha);
        after.CurrentHistorySha.Should().Be(after.DeclarationSha, "history records the stored declaration's hash");

        var audit = (await AuditsAsync(id)).Should().ContainSingle().Subject;
        audit.Changes.GetProperty("added_count").GetInt32().Should().Be(0);
        audit.Changes.GetProperty("removed_count").GetInt32().Should().Be(0);
        audit.ActorUserId.Should().BeNull("no user subject was supplied");
        audit.Raw.Should().NotContain(MetadataCanary, "the audit carries no declaration JSON or default_* metadata")
            .And.NotContain("default_category").And.NotContain("vault:");
    }

    // ── Exact no-op ────────────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AnExactNoOp_ChangesNoGeneration_NoHistory_AndWritesNoAudit()
    {
        var id = await SeedAsync();
        var candidate = Defs(Fallback);
        await Service().ReplaceAsync(OrgA, id, candidate, new ConnectorSuppliedFieldUpdate(), Actor(null, "req-canon"));
        var before = await StateAsync(id);
        var auditsBefore = (await AuditsAsync(id)).Count;

        var outcome = await Service().ReplaceAsync(OrgA, id, candidate, new ConnectorSuppliedFieldUpdate(), Actor(null, "req-noop"));

        outcome.Status.Should().Be(ConnectorDeclarationReplacementStatus.DeclarationUnchanged);
        var after = await StateAsync(id);
        after.Generation.Should().Be(before.Generation);
        after.DeclarationSha.Should().Be(before.DeclarationSha);
        after.HistoryRows.Should().Be(before.HistoryRows);
        after.CurrentHistorySha.Should().Be(before.CurrentHistorySha);
        (await AuditsAsync(id)).Should().HaveCount(auditsBefore, "an exact no-op is not audited");
    }

    // ── D / E. Narrowing and mixed ─────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ANarrowing_AdvancesByExactlyOne_SupersedesTheOldHistory_AndTheNextOwnershipReadSeesIt()
    {
        var id = await SeedAsync();
        await Service().ReplaceAsync(OrgA, id, Defs([.. Fallback, OdooEventTypes.InvoicePaid, OdooEventTypes.InvoicePosted]),
            new ConnectorSuppliedFieldUpdate(), Actor(null, "req-wide"));

        // "Run A" was admitted here, at generation 1: its frozen fence is this ownership read.
        var admitted = await Repository().GetOwnershipRowAsync(OrgA, id);
        admitted!.EventTypeFenceGeneration.Should().Be(1);

        var outcome = await Service().ReplaceAsync(OrgA, id, Defs(Fallback), new ConnectorSuppliedFieldUpdate(), Actor(null, "req-narrow"));

        outcome.Status.Should().Be(ConnectorDeclarationReplacementStatus.Replaced);
        outcome.OldGeneration.Should().Be(1);
        outcome.NewGeneration.Should().Be(2);
        var after = await StateAsync(id);
        after.Generation.Should().Be(2);
        after.HistoryRows.Should().Be(2);
        after.CurrentHistoryGeneration.Should().Be(2);
        (await AdminScalarAsync<long>(
            $"SELECT count(*) FROM {History} WHERE connector_id = '{id}' AND fence_generation = 1 AND superseded_at IS NOT NULL"))
            .Should().Be(1, "generation 1's declaration is kept, superseded, for F5's judgement of events it already accepted");

        // The NEXT run reads generation 2; run A still holds 1, which ingest (F4) refuses on its next dispatch.
        (await Repository().GetOwnershipRowAsync(OrgA, id))!.EventTypeFenceGeneration.Should().Be(2);

        var audit = (await AuditsAsync(id)).Last();
        audit.Changes.GetProperty("old_fence_generation").GetInt64().Should().Be(1);
        audit.Changes.GetProperty("new_fence_generation").GetInt64().Should().Be(2);
        Strings(audit.Changes.GetProperty("removed_event_types")).Should().Equal("invoice_paid", "invoice_posted");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AMixedChange_AdvancesByExactlyOne()
    {
        var id = await SeedAsync();
        await Service().ReplaceAsync(OrgA, id, Defs([.. Fallback, OdooEventTypes.InvoicePaid]),
            new ConnectorSuppliedFieldUpdate(), Actor(null, "req-a"));

        await Service().ReplaceAsync(OrgA, id, Defs([.. Fallback, OdooEventTypes.InvoicePosted]),
            new ConnectorSuppliedFieldUpdate(), Actor(null, "req-mixed"));

        (await StateAsync(id)).Generation.Should().Be(2);
        var audit = (await AuditsAsync(id)).Last();
        Strings(audit.Changes.GetProperty("added_event_types")).Should().Equal("invoice_posted");
        Strings(audit.Changes.GetProperty("removed_event_types")).Should().Equal("invoice_paid");
    }

    // ── F. Under-cover refusal ─────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AnUnderCoveringReplacement_Is409_AndWritesNothingAtAll()
    {
        var id = await SeedAsync();
        var before = await StateAsync(id);

        var act = () => Service().ReplaceAsync(OrgA, id, Defs([OdooEventTypes.SaleOrderCreated, OdooEventTypes.InvoicePaid]),
            new ConnectorSuppliedFieldUpdate { Version = "99.0" }, Actor(null, "req-under"));

        var refusal = (await act.Should().ThrowAsync<ConnectorDeclarationCoverageIncompleteException>()).Which;
        refusal.Result.MissingEventTypes.Should().Equal("sale_order_cancelled", "sale_order_confirmed");
        (await StateAsync(id)).Should().Be(before, "no declaration, generation, history, updated_at or other-field write");
        (await AuditsAsync(id)).Should().BeEmpty();
        (await AdminScalarAsync<string>($"SELECT health_status FROM connectors WHERE id = '{id}'")).Should().Be("healthy");
    }

    // ── J. Audit failure rolls everything back ─────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AnAuditInsertFailure_RollsBackTheDeclaration_TheGeneration_TheHistory_AndUpdatedAt()
    {
        var id = await SeedAsync();
        await Service().ReplaceAsync(OrgA, id, Defs([.. Fallback, OdooEventTypes.InvoicePaid]),
            new ConnectorSuppliedFieldUpdate(), Actor(null, "req-pre"));
        var before = await StateAsync(id);
        var auditsBefore = (await AuditsAsync(id)).Count;

        var trigger = $"h1c_fail_audit_{id:N}";
        await AdminExecAsync($@"
            CREATE FUNCTION {trigger}() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.resource_id = '{id}' THEN RAISE EXCEPTION 'h1c injected audit failure'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER {trigger} BEFORE INSERT ON audit_log FOR EACH ROW EXECUTE FUNCTION {trigger}();");
        try
        {
            // A narrowing: V042 would advance 1 -> 2 and supersede history — all of it must roll back.
            var act = () => Service().ReplaceAsync(OrgA, id, Defs(Fallback),
                new ConnectorSuppliedFieldUpdate { PollingIntervalSec = 1234 }, Actor(null, "req-fail"));
            await act.Should().ThrowAsync<PostgresException>();
        }
        finally
        {
            await AdminExecAsync($"DROP TRIGGER {trigger} ON audit_log; DROP FUNCTION {trigger}();");
        }

        (await StateAsync(id)).Should().Be(before, "declaration, generation, history, polling interval and updated_at all rolled back");
        (await AuditsAsync(id)).Should().HaveCount(auditsBefore);
    }

    // ── K. Concurrent declaration writers ──────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task TwoWritersObservingTheSameState_TheSecondConflicts_NeverSilentlyOverwrites_AndARetrySucceeds()
    {
        var id = await SeedAsync();
        var observedByB = new FrozenOwnership(Repository());
        await observedByB.ObserveAsync(OrgA, id);   // B observes D1 / G1

        await Service().ReplaceAsync(OrgA, id, Defs([.. Fallback, OdooEventTypes.InvoicePaid]),
            new ConnectorSuppliedFieldUpdate(), Actor(null, "req-A"));   // A commits first
        var afterA = await StateAsync(id);

        var act = () => Service(observedByB).ReplaceAsync(OrgA, id, Defs([.. Fallback, OdooEventTypes.InvoicePosted]),
            new ConnectorSuppliedFieldUpdate { Version = "stale" }, Actor(null, "req-B"));

        var conflict = (await act.Should().ThrowAsync<ConnectorDeclarationConflictException>()).Which;
        conflict.Should().BeAssignableTo<InvalidOperationException>("it maps to the existing CONFLICT 409");
        (await StateAsync(id)).Should().Be(afterA, "the stale writer wrote nothing — not even its other fields");
        (await AuditsAsync(id)).Select(a => a.Changes.GetProperty("request_id").GetString()).Should().Equal("req-A");

        // A NEW request re-reads and is judged against the new state.
        var retry = await Service().ReplaceAsync(OrgA, id, Defs([.. Fallback, OdooEventTypes.InvoicePaid, OdooEventTypes.InvoicePosted]),
            new ConnectorSuppliedFieldUpdate(), Actor(null, "req-B2"));
        retry.Status.Should().Be(ConnectorDeclarationReplacementStatus.Replaced);
        (await StateAsync(id)).Declaration.Should().Contain("invoice_paid").And.Contain("invoice_posted");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AnABARevert_IsStillAConflict_BecauseTheGenerationIsPartOfTheCas()
    {
        var id = await SeedAsync();
        var wide = Defs([.. Fallback, OdooEventTypes.InvoicePaid]);
        await Service().ReplaceAsync(OrgA, id, wide, new ConnectorSuppliedFieldUpdate(), Actor(null, "req-wide"));
        var observed = new FrozenOwnership(Repository());
        await observed.ObserveAsync(OrgA, id);   // B observes (wide, G1)

        await Service().ReplaceAsync(OrgA, id, Defs(Fallback), new ConnectorSuppliedFieldUpdate(), Actor(null, "req-narrow"));
        await Service().ReplaceAsync(OrgA, id, wide, new ConnectorSuppliedFieldUpdate(), Actor(null, "req-back"));
        var reverted = await StateAsync(id);
        reverted.Generation.Should().Be(2, "the text is back, the generation is not");

        var act = () => Service(observed).ReplaceAsync(OrgA, id, Defs([.. Fallback, OdooEventTypes.InvoicePosted]),
            new ConnectorSuppliedFieldUpdate(), Actor(null, "req-B"));

        await act.Should().ThrowAsync<ConnectorDeclarationConflictException>(
            "identical declaration text under a newer generation is not the state B observed");
        (await StateAsync(id)).Should().Be(reverted);
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AWriterBlockedOnTheRowLock_SeesTheCommittedChange_AndConflicts()
    {
        var id = await SeedAsync();
        var observed = new FrozenOwnership(Repository());
        await observed.ObserveAsync(OrgA, id);

        await using var holder = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await holder.OpenAsync();
        await using var tx = await holder.BeginTransactionAsync();
        await using (var lockCmd = new NpgsqlCommand($"SELECT 1 FROM connectors WHERE id = '{id}' FOR UPDATE", holder, tx))
            await lockCmd.ExecuteNonQueryAsync();

        var blocked = Service(observed).ReplaceAsync(OrgA, id, Defs([.. Fallback, OdooEventTypes.InvoicePaid]),
            new ConnectorSuppliedFieldUpdate(), Actor(null, "req-blocked"));
        await Task.Delay(500);
        blocked.IsCompleted.Should().BeFalse("the replacement waits on the connector row lock");

        // The holder commits a narrowing to the same row while B waits.
        await using (var narrow = new NpgsqlCommand(
                         $"UPDATE connectors SET event_type_definitions = event_type_definitions - 2 WHERE id = '{id}'", holder, tx))
            await narrow.ExecuteNonQueryAsync();
        await tx.CommitAsync();

        await FluentActions.Awaiting(() => blocked).Should().ThrowAsync<ConnectorDeclarationConflictException>();
        var state = await StateAsync(id);
        state.Generation.Should().Be(2, "the holder's narrowing stands");
        state.Declaration.Should().NotContain("invoice_paid", "the blocked writer wrote nothing");
        (await AuditsAsync(id)).Should().BeEmpty();
    }

    // ── L. Health writes never cause a false conflict ──────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AConcurrentHealthWrite_IsNotAConflict_AndSurvivesTheDeclarationWrite()
    {
        var id = await SeedAsync();
        var observed = new FrozenOwnership(Repository());
        await observed.ObserveAsync(OrgA, id);
        var updatedAtBefore = (await StateAsync(id)).UpdatedAt;

        (await ((IConnectorHealthWriter)Repository()).RecordSourceUnreachableAsync(OrgA, id, "h1c source unreachable"))
            .Should().BeTrue();
        (await StateAsync(id)).UpdatedAt.Should().BeAfter(updatedAtBefore, "positive control: the health write moved updated_at");

        var outcome = await Service(observed).ReplaceAsync(OrgA, id, Defs([.. Fallback, OdooEventTypes.InvoicePaid]),
            new ConnectorSuppliedFieldUpdate { Version = "18.0" }, Actor(null, "req-after-health"));

        outcome.Status.Should().Be(ConnectorDeclarationReplacementStatus.Replaced, "health and updated_at are not part of the CAS");
        (await AdminScalarAsync<string>($"SELECT consecutive_failures || '|' || last_error || '|' || (last_error_occurred_at IS NOT NULL) || '|' || version FROM connectors WHERE id = '{id}'"))
            .Should().Be("1|h1c source unreachable|true|18.0", "the health write survived; the supplied field applied");
    }

    [RequiresBothRlsConnectionsFact]
    public async Task AStaleWholeRowWrite_CanNeverRevertACommittedDeclaration()
    {
        var id = await SeedAsync();
        await Service().ReplaceAsync(OrgA, id, Defs([.. Fallback, OdooEventTypes.InvoicePaid]),
            new ConnectorSuppliedFieldUpdate(), Actor(null, "req-wide"));
        var stale = await Repository().FindAsync(id, OrgA);   // a declaration-free PUT / enable / disable read this

        await Service().ReplaceAsync(OrgA, id, Defs(Fallback), new ConnectorSuppliedFieldUpdate(), Actor(null, "req-narrow"));
        var narrowed = await StateAsync(id);
        narrowed.Generation.Should().Be(2);

        stale!.Version = "stale-write";
        await Repository().UpdateAsync(stale);   // the whole-row write, carrying the WIDER declaration it read

        var after = await StateAsync(id);
        after.Version.Should().Be("stale-write", "positive control: the whole-row write did apply");
        after.Declaration.Should().Be(narrowed.Declaration, "the whole-row write never names event_type_definitions");
        after.Generation.Should().Be(2);
        after.DeclarationSha.Should().Be(after.CurrentHistorySha);
    }

    // ── Supplied fields and reserved metadata ──────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task SuppliedFieldsApply_UnsuppliedOnesStay_AndReservedMetadataIsCarriedFromTheLockedRow()
    {
        var id = await SeedAsync();
        await AdminExecAsync($@"UPDATE connectors SET ues_mapping = '{{""{ReservedConnectorMetadataKeys.OdooConfig}"":{{""url"":""https://reserved.example""}},""old"":{{""a"":""b""}}}}'::jsonb WHERE id = '{id}'");

        await Service().ReplaceAsync(OrgA, id, Defs([.. Fallback, OdooEventTypes.InvoicePaid]), new ConnectorSuppliedFieldUpdate
        {
            UesMapping = new() { ["custom"] = new() { ["k"] = "v" } },
            PollingIntervalSec = 900,
        }, Actor(null, "req-fields"));

        var mapping = JsonDocument.Parse((await AdminScalarAsync<string>($"SELECT ues_mapping::text FROM connectors WHERE id = '{id}'"))!).RootElement;
        mapping.GetProperty(ReservedConnectorMetadataKeys.OdooConfig).GetProperty("url").GetString().Should().Be("https://reserved.example");
        mapping.GetProperty("custom").GetProperty("k").GetString().Should().Be("v");
        mapping.TryGetProperty("old", out _).Should().BeFalse("the caller's map replaces the previous non-reserved entries");
        (await AdminScalarAsync<string>($"SELECT polling_interval_sec || '|' || version || '|' || transport_mode || '|' || enabled FROM connectors WHERE id = '{id}'"))
            .Should().Be("900|17.0|polling|true");
    }

    // ── Tenant isolation ───────────────────────────────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task AnotherTenant_Gets404_AndChangesNothing()
    {
        var id = await SeedAsync();
        var before = await StateAsync(id);

        var act = () => Service().ReplaceAsync(OrgB, id, Defs([.. Fallback, OdooEventTypes.InvoicePaid]),
            new ConnectorSuppliedFieldUpdate(), Actor(null, "req-foreign"));

        await act.Should().ThrowAsync<KeyNotFoundException>();

        // The store itself, handed a forged observation, still cannot reach the row under another tenant's context.
        var forged = await Repository().TryReplaceDeclarationAsync(new ConnectorDeclarationReplacementCommand
        {
            OrganizationId = OrgB, ConnectorId = id, ObservedDeclarationJson = before.Declaration, ObservedGeneration = 1,
            CandidateDeclarationJson = "[]", ExpectGenerationAdvance = true, OtherFields = new(),
            Audit = new() { OldEventTypeCount = 3, NewEventTypeCount = 0, AddedEventTypes = [], RemovedEventTypes = [], Actor = Actor(null, "x") },
        });
        forged.Status.Should().Be(ConnectorDeclarationReplacementStatus.NotFound);
        (await StateAsync(id)).Should().Be(before);
        (await AuditsAsync(id)).Should().BeEmpty();
    }

    /// <summary>
    /// DEFENCE IN DEPTH, PROVED WITHOUT RLS. Under orqentra_api, RLS hides a foreign row before the statement's own
    /// predicate matters, so the test above proves RLS. Here the store runs over the superuser (RLS-bypassing)
    /// connection: only the explicit <c>organization_id</c> predicate in the lock read can make a cross-tenant command
    /// NotFound — without it the row is found and the outcome changes.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheLockReadsOwnTenantPredicate_RefusesAForeignRow_EvenWithoutRls()
    {
        var id = await SeedAsync();
        var before = await StateAsync(id);
        var unrestricted = new PostgresConnectorRepository(new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = RlsHarnessEnvironment.AdminConnectionString,
            })
            .Build());

        var outcome = await unrestricted.TryReplaceDeclarationAsync(new ConnectorDeclarationReplacementCommand
        {
            OrganizationId = OrgB, ConnectorId = id, ObservedDeclarationJson = before.Declaration, ObservedGeneration = 1,
            CandidateDeclarationJson = before.Declaration, ExpectGenerationAdvance = false,
            OtherFields = new() { Version = "foreign" },
            Audit = new() { OldEventTypeCount = 3, NewEventTypeCount = 3, AddedEventTypes = [], RemovedEventTypes = [], Actor = Actor(null, "x") },
        });

        outcome.Status.Should().Be(ConnectorDeclarationReplacementStatus.NotFound);
        (await StateAsync(id)).Should().Be(before);
    }

    // ── Discovery persistence and the current plan ─────────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task PersistingADiscoverySnapshot_NeverMovesTheFence_ButItDefinesTheCurrentPlanAReplacementMustCover()
    {
        var id = await SeedAsync();
        await Service().ReplaceAsync(OrgA, id, Defs([.. Fallback, OdooEventTypes.ProductSnapshot]),
            new ConnectorSuppliedFieldUpdate(), Actor(null, "req-pre-discovery"));
        var before = await StateAsync(id);

        await new PostgresOdooDiscoveryRepository(ApiConfiguration()).SaveSnapshotAsync(new OdooDiscoverySnapshot
        {
            SnapshotId = Guid.NewGuid(),
            OrganizationId = OrgA,
            ConnectorId = id.ToString(),
            Status = "success",
            DiscoveredAt = DateTimeOffset.UtcNow,
            SyncPlan = new OdooSyncPlanResponse
            {
                Domains =
                [
                    new OdooDiscoveryDomain
                    {
                        Domain = ModelDomain.Sales,
                        Models = new[] { "sale.order", "product.product" }.Select(m => new OdooDiscoveryModelResult
                        {
                            Model = m, Available = true, Accessible = true, SyncEnabledRecommended = true,
                            AvailableFields = ["id", "name", "write_date"],
                        }).ToList(),
                    },
                ],
            },
        });

        (await StateAsync(id)).Should().Be(before, "snapshot persistence never touches the declaration or the fence");

        // The current plan is now sale.order + product.product: dropping product_snapshot under-covers it.
        var act = () => Service().ReplaceAsync(OrgA, id, Defs(Fallback), new ConnectorSuppliedFieldUpdate(), Actor(null, "req-drop"));
        var refusal = (await act.Should().ThrowAsync<ConnectorDeclarationCoverageIncompleteException>()).Which;
        refusal.Result.MissingEventTypes.Should().Contain("product_snapshot");
        (await StateAsync(id)).Should().Be(before);
    }

    // ── The PUT, end to end through ConnectorService ───────────────────────────────

    [RequiresBothRlsConnectionsFact]
    public async Task ThePut_RoutesASuppliedDeclarationThroughTheGuard_AndAnOmittedOneThroughTheOldPath()
    {
        var id = await SeedAsync();
        var repo = Repository();
        var svc = new ConnectorService(
            repo,
            new ConnectorAdapterResolver([
                new OdooConnectorAdapter(new RecordingOdooConnectorService(), new RecordingOdooDiscoveryService(),
                    new RecordingOdooBackfillService(), TestConnectionWiring.Unused()),
            ]),
            ApiConfiguration(),
            NullLogger<ConnectorService>.Instance,
            DeclarationReplacementTestWiring.ForPostgres(repo, ApiConfiguration()));

        await svc.UpdateAsync(id, OrgA, new UpdateConnectorRequest { Version = "17.1" });
        (await AuditsAsync(id)).Should().BeEmpty("an omitted declaration is the old path: no coverage, no audit");
        (await StateAsync(id)).Generation.Should().Be(1);

        var updated = await svc.UpdateAsync(id, OrgA, new UpdateConnectorRequest
        {
            EventTypeDefinitions = Defs([.. Fallback, OdooEventTypes.InvoicePaid]),
        }, Actor(null, "req-put"));

        updated.EventTypeDefinitions.Select(d => d.EventType).Should().Contain("invoice_paid");
        updated.Version.Should().Be("17.1");
        (await AuditsAsync(id)).Should().ContainSingle();

        var under = () => svc.UpdateAsync(id, OrgA, new UpdateConnectorRequest
        {
            EventTypeDefinitions = Defs([OdooEventTypes.SaleOrderCreated]),
        }, Actor(null, "req-put-under"));
        await under.Should().ThrowAsync<ConnectorDeclarationCoverageIncompleteException>();
        (await AuditsAsync(id)).Should().ContainSingle();
    }

    // ── Fixture ────────────────────────────────────────────────────────────────────

    private sealed record State(
        string Declaration, string DeclarationSha, long Generation, long HistoryRows, long CurrentHistoryGeneration,
        string CurrentHistorySha, int? PollingIntervalSec, string? Version, DateTimeOffset UpdatedAt);

    private sealed record AuditRow(Guid? ActorUserId, string ResourceType, string ResourceId, string Raw, JsonElement Changes);

    /// <summary>An ownership reader that observes ONCE and replays it — a writer whose observation has gone stale.</summary>
    private sealed class FrozenOwnership(PostgresConnectorRepository inner) : IConnectorConfigurationRepository
    {
        private ConnectorOwnershipRow? _row;

        public async Task ObserveAsync(string org, Guid id) => _row = await inner.GetOwnershipRowAsync(org, id);

        public Task<ConnectorOwnershipRow?> GetOwnershipRowAsync(string organizationId, Guid connectorId, CancellationToken ct = default)
            => Task.FromResult(_row);

        public Task<ConnectorConfigurationState?> GetConfigurationStateAsync(string organizationId, Guid connectorId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAsync(string organizationId, Guid connectorId, long expectedRevision, int schemaVersion, ConnectorConfigurationDocument document, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorConfigurationSnapshot?> GetConfigurationSnapshotAsync(string organizationId, Guid connectorId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorConfigurationWriteOutcome> TryReplaceConfigurationAndBeginSecretMutationAsync(string organizationId, Guid connectorId, long expectedRevision, int schemaVersion, ConnectorConfigurationDocument document, Guid? secretMutationOperationId, long? vaultBaseVersion, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorConfigurationWriteOutcome> TryBeginSecretMutationAsync(string organizationId, Guid connectorId, long expectedRevision, int expectedSchemaVersion, Guid operationId, long vaultBaseVersion, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorSecretMutationCompletionOutcome> TryCompleteSecretMutationAsync(string organizationId, Guid connectorId, long mutationRevision, Guid operationId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorSecretMutationState?> GetSecretMutationStateAsync(string organizationId, Guid connectorId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ConnectorVerificationWriteOutcome> TryMarkConfigurationVerifiedAsync(string organizationId, Guid connectorId, long expectedRevision, int expectedSchemaVersion, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TryPatchGenericRuntimeHintAsync(string organizationId, Guid connectorId, long testedRevision, IReadOnlyDictionary<string, string> hint, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> TryPatchLegacyRuntimeHintAsync(string organizationId, Guid connectorId, IReadOnlyDictionary<string, string> hint, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static IConfiguration ApiConfiguration() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = RlsHarnessEnvironment.ApiConnectionString,
            })
            .Build();

    private static PostgresConnectorRepository Repository() => new(ApiConfiguration());

    /// <summary>The REAL guard over the real store and the real plan sources, optionally with a stale observation.</summary>
    private static ConnectorDeclarationReplacementService Service(IConnectorConfigurationRepository? ownership = null)
    {
        var repo = Repository();
        return new ConnectorDeclarationReplacementService(
            ownership ?? repo,
            new ConnectorCurrentPlanCoverageSourceResolver(
            [
                new OdooCurrentPlanCoverageSource(new PostgresOdooDiscoveryRepository(ApiConfiguration())),
                new OrqentraApi.Connectors.Dynamics365BusinessCentral.BusinessCentralCurrentPlanCoverageSource(),
            ]),
            repo,
            NullLogger<ConnectorDeclarationReplacementService>.Instance);
    }

    private static ConnectorDeclarationActor Actor(string? userId, string requestId) => new(userId, requestId);

    private static List<EventTypeDefinition> Defs(DeclarableEventType[] types) => types.Select(e => new EventTypeDefinition
    {
        EventType = e.EventType,
        DefaultCategory = e.DefaultCategory,
        DefaultSubcategory = e.DefaultSubcategory,
        DefaultSeverity = e.DefaultSeverity,
        DefaultAiTags = e.DefaultAiTags,
    }).ToList();

    private static string[] Strings(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!).ToArray();

    /// <summary>Seeds a FRESH Odoo connector in org A (orgs created once), declaring exactly the fallback plan.</summary>
    private static async Task<Guid> SeedAsync()
    {
        var id = Guid.NewGuid();
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        foreach (var org in new[] { OrgA, OrgB })
        {
            await using var orgCmd = conn.CreateCommand();
            orgCmd.CommandText = @"
                INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
                SELECT @id, @name, @slug, 'UTC', 'us-east', p.id FROM tenant_plans p ORDER BY p.id LIMIT 1
                ON CONFLICT (id) DO NOTHING";
            orgCmd.Parameters.AddWithValue("id", Guid.Parse(org));
            orgCmd.Parameters.AddWithValue("name", $"Declaration Guard Org {org[^2..]}");
            orgCmd.Parameters.AddWithValue("slug", $"declaration-guard-{org[^2..]}");
            await orgCmd.ExecuteNonQueryAsync();
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO connectors
                (id, organization_id, connector_type, source_system, credential_ref,
                 auth_method, transport_mode, polling_interval_sec, event_type_definitions,
                 ues_mapping, retry_policy, rate_limit_policy, version, enabled)
            VALUES
                (@id, @org, 'erp', 'odoo', @cref,
                 'api_key', 'polling', 300, '[{""event_type"":""sale_order_created"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""},{""event_type"":""sale_order_confirmed"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""},{""event_type"":""sale_order_cancelled"",""default_category"":""commercial"",""default_subcategory"":""sales"",""default_severity"":""info""}]'::jsonb,
                 '{}'::jsonb, '{}'::jsonb, '{}'::jsonb, '17.0', true)";
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("org", Guid.Parse(OrgA));
        cmd.Parameters.AddWithValue("cref", $"vault:secret/orqentra/development/organizations/{OrgA}/connectors/{id}");
        await cmd.ExecuteNonQueryAsync();
        return id;
    }

    private static async Task<State> StateAsync(Guid id)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($@"
            SELECT c.event_type_definitions::text,
                   encode(sha256(convert_to(c.event_type_definitions::text, 'UTF8')), 'hex'),
                   c.event_type_fence_generation,
                   (SELECT count(*) FROM {History} h WHERE h.connector_id = c.id),
                   (SELECT h.fence_generation FROM {History} h WHERE h.connector_id = c.id AND h.superseded_at IS NULL),
                   (SELECT h.declaration_sha256 FROM {History} h WHERE h.connector_id = c.id AND h.superseded_at IS NULL),
                   c.polling_interval_sec, c.version, c.updated_at
              FROM connectors c WHERE c.id = @id", conn);
        cmd.Parameters.AddWithValue("id", id);
        await using var r = await cmd.ExecuteReaderAsync();
        (await r.ReadAsync()).Should().BeTrue();
        return new State(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetString(5),
            r.IsDBNull(6) ? null : r.GetInt32(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetFieldValue<DateTimeOffset>(8));
    }

    private static async Task<List<AuditRow>> AuditsAsync(Guid id)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(@"
            SELECT actor_user_id, resource_type, resource_id, changes::text, organization_id
              FROM audit_log WHERE action = @action AND resource_id = @rid ORDER BY created_at, id", conn);
        cmd.Parameters.AddWithValue("action", AuditAction);
        cmd.Parameters.AddWithValue("rid", id.ToString());
        var rows = new List<AuditRow>();
        await using var r = await cmd.ExecuteReaderAsync();
        while (await r.ReadAsync())
        {
            r.GetGuid(4).Should().Be(Guid.Parse(OrgA), "the audit row belongs to the connector's own tenant");
            var raw = r.GetString(3);
            rows.Add(new AuditRow(r.IsDBNull(0) ? null : r.GetGuid(0), r.GetString(1), r.GetString(2), raw,
                JsonDocument.Parse(raw).RootElement.Clone()));
        }
        return rows;
    }

    private static async Task<T?> AdminScalarAsync<T>(string sql)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        var value = await cmd.ExecuteScalarAsync();
        return value is null or DBNull ? default : (T)value;
    }

    private static async Task AdminExecAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
