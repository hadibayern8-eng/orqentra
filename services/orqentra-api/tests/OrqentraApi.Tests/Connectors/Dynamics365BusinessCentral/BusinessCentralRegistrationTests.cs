using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Dto;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Models;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralTestData;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S1 — canonical identity and the GENERIC registration consistency invariant (G-5).
///
/// Every rule under test here lives in ConnectorService and is driven by the adapter descriptor. None
/// of them names a source system, which is exactly why the Odoo compatibility cases sit beside the
/// Business Central ones: the same rule is being proven against two descriptors.
/// </summary>
public sealed class BusinessCentralRegistrationTests(ApiWebApplicationFactory factory)
    : IClassFixture<ApiWebApplicationFactory>
{
    private const string OrgA = ApiWebApplicationFactory.DefaultOrgId;

    // ── Identity ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheExactIdentity_WithTruthfulS1Metadata_IsAccepted()
    {
        var svc = RegistrationService(out var repo);

        var record = await svc.RegisterAsync(OrgA, Registration());

        record.SourceSystem.Should().Be("dynamics365_business_central");
        record.ConnectorType.Should().Be("erp");
        record.AuthMethod.Should().Be("oauth2");
        record.TransportMode.Should().Be("polling");
        record.BackfillSupported.Should().BeFalse();
        record.IncrementalSyncSupported.Should().BeFalse();
        record.CredentialRef.Should().Be(CanonicalReference(OrgA, record.ConnectorId),
            "the credential reference is derived per INSTANCE, never supplied and never shared");
        repo.Count.Should().Be(1);
    }

    [Fact]
    public async Task UnsuppliedCapabilityBooleans_AreAccepted()
    {
        var svc = RegistrationService(out var repo);

        await svc.RegisterAsync(OrgA, Registration(backfill: null, incremental: null));

        repo.Count.Should().Be(1, "under-claiming (null) is always acceptable; only over-claiming is refused");
    }

    [Theory]
    [InlineData("dynamics365")]
    [InlineData("business_central")]
    [InlineData("Dynamics365BusinessCentral")]
    [InlineData("dynamics_365_business_central")]
    [InlineData("ms_dynamics")]
    [InlineData("Dynamics365_Business_Central")]
    [InlineData("DYNAMICS365_BUSINESS_CENTRAL")]
    [InlineData(" dynamics365_business_central")]
    [InlineData("dynamics365_business_central ")]
    [InlineData("dynamics365_business_central\n")]
    public async Task NonCanonicalIdentities_AreRejected_AndNothingIsPersisted(string sourceSystem)
    {
        var svc = RegistrationService(out var repo);

        var act = () => svc.RegisterAsync(OrgA, Registration(sourceSystem: sourceSystem));

        (await act.Should().ThrowAsync<ValidationException>())
            .Which.Message.Should().Contain("is not supported");
        repo.Count.Should().Be(0, "a rejected identity must never be repaired into the canonical one");
    }

    [Fact]
    public async Task TheRejection_NamesBothRegisteredIdentities()
    {
        var svc = RegistrationService(out _);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RegisterAsync(OrgA, Registration(sourceSystem: "ms_dynamics")));

        ex.Message.Should().Contain("dynamics365_business_central").And.Contain("odoo");
    }

    // ── G-5: registration consistency against the descriptor ──────────────────

    [Theory]
    [InlineData("collaboration")]
    [InlineData("it_infrastructure")]
    [InlineData("industrial")]
    public async Task AMismatchedConnectorType_IsRejected_AndNothingIsPersisted(string connectorType)
    {
        var svc = RegistrationService(out var repo);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RegisterAsync(OrgA, Registration(connectorType: connectorType)));

        ex.Message.Should().Contain("connector_type").And.Contain("'erp'");
        repo.Count.Should().Be(0);
    }

    [Theory]
    [InlineData("api_key")]
    [InlineData("basic")]
    [InlineData("mtls")]
    [InlineData("saml")]
    public async Task AnUnsupportedAuthMethod_IsRejected(string authMethod)
    {
        var svc = RegistrationService(out var repo);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RegisterAsync(OrgA, Registration(authMethod: authMethod)));

        ex.Message.Should().Contain("auth_method").And.Contain("oauth2");
        repo.Count.Should().Be(0);
    }

    [Theory]
    [InlineData("webhook")]
    [InlineData("grpc_stream")]
    public async Task AnUnsupportedTransportMode_IsRejected(string transportMode)
    {
        var svc = RegistrationService(out var repo);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RegisterAsync(OrgA, Registration(transportMode: transportMode)));

        ex.Message.Should().Contain("transport_mode").And.Contain("polling");
        repo.Count.Should().Be(0);
    }

    [Fact]
    public async Task OverclaimingBackfill_IsRejected()
    {
        var svc = RegistrationService(out var repo);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RegisterAsync(OrgA, Registration(backfill: true)));

        ex.Message.Should().Contain("backfill_supported");
        repo.Count.Should().Be(0);
    }

    [Fact]
    public async Task ClaimingIncrementalSync_IsNowAccepted_BecauseS5ImplementsIt()
    {
        var svc = RegistrationService(out var repo);

        var record = await svc.RegisterAsync(OrgA, Registration(incremental: true));

        record.IncrementalSyncSupported.Should().BeTrue(
            "the adapter declares the IncrementalSync capability, so the claim is truthful");
        repo.Count.Should().Be(1);
    }

    // ── G-5: required event types — the S5 contract gate ──────────────────────
    //
    // The adapter's execution will emit a FIXED pair of event families. Both downstream contract checks
    // (validate, classify) are permissive stubs today, so registration is the only place that can prove
    // the families a connector will emit were declared. The rule is descriptor-driven: ConnectorService
    // names no source system, which is why the Odoo cases below exercise the same code path.

    [Fact]
    public async Task ADeclarationCarryingBothRequiredEventTypes_IsAccepted()
    {
        var svc = RegistrationService(out var repo);

        var record = await svc.RegisterAsync(OrgA, Registration());

        record.EventTypeDefinitions.Select(d => d.EventType).Should().BeEquivalentTo(
            new[] { "sales_order_upserted", "inventory_ledger_entry_upserted" });
        repo.Count.Should().Be(1);
    }

    [Theory]
    // Exactly one of the required pair present.
    [InlineData("sales_order_upserted")]
    [InlineData("inventory_ledger_entry_upserted")]
    // Neither present.
    [InlineData("unrelated_event")]
    // Case is part of the identifier: matching is ordinal, never folded.
    [InlineData("Sales_Order_Upserted")]
    [InlineData("SALES_ORDER_UPSERTED")]
    // Neighbouring spellings that are different identifiers, not variants.
    [InlineData("sales_order_updated")]
    [InlineData(" sales_order_upserted")]
    public async Task ADeclarationMissingARequiredEventType_IsRejected_AndNothingIsPersisted(string declared)
    {
        var svc = RegistrationService(out var repo);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RegisterAsync(OrgA, Registration(eventTypes: [Declaration(declared)])));

        ex.Message.Should().Contain("event_type_definitions");
        repo.Count.Should().Be(0, "a refused registration must never be repaired into a compliant one");
    }

    [Fact]
    public async Task ADeclarationRepeatingOneRequiredTypeWhileOmittingTheOther_IsRejected()
    {
        var svc = RegistrationService(out var repo);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => svc.RegisterAsync(OrgA,
            Registration(eventTypes:
            [
                Declaration("sales_order_upserted"),
                Declaration("sales_order_upserted"),
            ])));

        ex.Message.Should().Contain("inventory_ledger_entry_upserted",
            "the refusal names what is MISSING, so a duplicate cannot masquerade as coverage");
        repo.Count.Should().Be(0);
    }

    [Fact]
    public async Task ADeclarationCarryingBothRequiredTypesInTheWrongCase_IsRejected()
    {
        var svc = RegistrationService(out var repo);

        // Both families are "declared" — but under identifiers the emitted events will never use.
        // Matching is ordinal, so covering the pair case-insensitively covers nothing.
        var ex = await Assert.ThrowsAsync<ValidationException>(() => svc.RegisterAsync(OrgA,
            Registration(eventTypes:
            [
                Declaration("Sales_Order_Upserted"),
                Declaration("INVENTORY_LEDGER_ENTRY_UPSERTED"),
            ])));

        ex.Message.Should().Contain("sales_order_upserted").And.Contain("inventory_ledger_entry_upserted");
        repo.Count.Should().Be(0);
    }

    [Fact]
    public async Task AnUpdateSupplyingBothRequiredTypesInTheWrongCase_IsRejected()
    {
        var (svc, repo, bc) = await RegisteredBusinessCentralAsync();

        await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateAsync(bc.ConnectorId, OrgA,
            new UpdateConnectorRequest
            {
                EventTypeDefinitions =
                [
                    Declaration("Sales_Order_Upserted"),
                    Declaration("INVENTORY_LEDGER_ENTRY_UPSERTED"),
                ],
            }));

        (await repo.FindAsync(bc.ConnectorId, OrgA))!
            .EventTypeDefinitions.Select(d => d.EventType).Should().BeEquivalentTo(
                new[] { "sales_order_upserted", "inventory_ledger_entry_upserted" });
    }

    [Fact]
    public async Task ADeclarationCarryingBothRequiredTypesPlusAnUndeclarableExtra_IsRejected()
    {
        var svc = RegistrationService(out var repo);

        // The required set is still a minimum, but an extra is only acceptable when it is ANOTHER member of
        // the adapter's declarable catalog - and Business Central's catalog is exactly the two required
        // families, so there is no third identifier it may declare.
        var ex = await Assert.ThrowsAsync<ValidationException>(() => svc.RegisterAsync(OrgA, Registration(eventTypes:
        [
            Declaration("sales_order_upserted"),
            Declaration("inventory_ledger_entry_upserted"),
            Declaration("unrelated_event"),
        ])));

        ex.Message.Should().Contain("event_type_definitions").And.Contain("1 event type(s)");
        ex.Message.Should().NotContain("unrelated_event", "a refusal never echoes submitted input");
        repo.Count.Should().Be(0);
    }

    [Fact]
    public async Task ADeclarationRepeatingARequiredType_KeepsTheExistingDuplicateSemantics()
    {
        var svc = RegistrationService(out var repo);

        var record = await svc.RegisterAsync(OrgA, Registration(eventTypes:
        [
            Declaration("sales_order_upserted"),
            Declaration("inventory_ledger_entry_upserted"),
            Declaration("sales_order_upserted"),
        ]));

        record.EventTypeDefinitions.Should().HaveCount(3,
            "duplicates of catalog members are accepted and stored as before; membership is a set test");
        repo.Count.Should().Be(1);
    }

    [Fact]
    public async Task AnEmptyDeclaration_StillFailsTheExistingGenericRule()
    {
        var svc = RegistrationService(out var repo);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RegisterAsync(OrgA, Registration(eventTypes: [])));

        ex.Message.Should().Contain("at least one event type",
            "the pre-existing shape rule runs first and its message is unchanged");
        repo.Count.Should().Be(0);
    }

    [Fact]
    public async Task TheRefusal_NamesTheFieldAndTheMissingTypes_AndEchoesNothingSubmitted()
    {
        var svc = RegistrationService(out _);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => svc.RegisterAsync(OrgA,
            Registration(eventTypes: [Declaration("attacker_supplied_<script>_value")])));

        ex.Message.Should().Contain("event_type_definitions")
            .And.Contain("sales_order_upserted")
            .And.Contain("inventory_ledger_entry_upserted");
        ex.Message.Should().NotContain("attacker_supplied",
            "the refusal names server-owned values only; submitted input is unconstrained caller text");
    }

    [Fact]
    public void TheDescriptor_RequiresExactlyTheTwoProductionEventTypes()
    {
        var descriptor = Adapter().Descriptor;

        descriptor.RequiredEventTypes.Should().BeEquivalentTo(
            new[] { "sales_order_upserted", "inventory_ledger_entry_upserted" },
            "the literals are pinned here independently of the production constants");

        descriptor.RequiredEventTypes.Should().BeSameAs(BusinessCentralEventTypes.Required,
            "the descriptor must read the production constants, never re-type the literals");

        BusinessCentralEventTypes.SalesOrderUpserted.Should().Be("sales_order_upserted");
        BusinessCentralEventTypes.InventoryLedgerEntryUpserted.Should().Be("inventory_ledger_entry_upserted");
    }

    // ── Update path: an explicit replacement may not drop a required type ──────

    [Fact]
    public async Task AnUpdateOmittingEventTypeDefinitions_IsAccepted_AndLeavesThemUntouched()
    {
        var (svc, repo, bc) = await RegisteredBusinessCentralAsync();

        await svc.UpdateAsync(bc.ConnectorId, OrgA, new UpdateConnectorRequest { Version = "2" });

        var stored = await repo.FindAsync(bc.ConnectorId, OrgA);
        stored!.Version.Should().Be("2");
        stored.EventTypeDefinitions.Select(d => d.EventType).Should().BeEquivalentTo(
            new[] { "sales_order_upserted", "inventory_ledger_entry_upserted" },
            "supplied-fields-only: an unrelated edit is never re-judged against the stored declarations");
    }

    [Fact]
    public async Task AnUpdateSupplyingBothRequiredEventTypes_IsAccepted()
    {
        var (svc, repo, bc) = await RegisteredBusinessCentralAsync();

        await svc.UpdateAsync(bc.ConnectorId, OrgA,
            new UpdateConnectorRequest { EventTypeDefinitions = RequiredDeclarations() });

        var stored = await repo.FindAsync(bc.ConnectorId, OrgA);
        stored!.EventTypeDefinitions.Should().HaveCount(2);
    }

    [Fact]
    public async Task AnUpdateSupplyingBothRequiredTypesPlusAnUndeclarableExtra_IsRejected_AndNothingChanges()
    {
        var (svc, repo, bc) = await RegisteredBusinessCentralAsync();

        var replacement = RequiredDeclarations();
        replacement.Add(Declaration("unrelated_event"));

        await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateAsync(bc.ConnectorId, OrgA,
            new UpdateConnectorRequest { EventTypeDefinitions = replacement }));

        var stored = await repo.FindAsync(bc.ConnectorId, OrgA);
        stored!.EventTypeDefinitions.Select(d => d.EventType).Should().BeEquivalentTo(
            new[] { "sales_order_upserted", "inventory_ledger_entry_upserted" });
    }

    [Theory]
    [InlineData("sales_order_upserted")]              // drops inventory_ledger_entry_upserted
    [InlineData("inventory_ledger_entry_upserted")]   // drops sales_order_upserted
    [InlineData("Sales_Order_Upserted")]              // wrong case satisfies nothing
    [InlineData("unrelated_event")]
    public async Task AnUpdateReplacingTheDeclarationWithoutARequiredType_IsRejected_AndNothingChanges(
        string declared)
    {
        var (svc, repo, bc) = await RegisteredBusinessCentralAsync();

        var ex = await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateAsync(
            bc.ConnectorId, OrgA,
            new UpdateConnectorRequest { EventTypeDefinitions = [Declaration(declared)] }));

        ex.Message.Should().Contain("event_type_definitions");

        var stored = await repo.FindAsync(bc.ConnectorId, OrgA);
        stored!.EventTypeDefinitions.Select(d => d.EventType).Should().BeEquivalentTo(
            new[] { "sales_order_upserted", "inventory_ledger_entry_upserted" },
            "a refused replacement must leave the stored declarations exactly as they were, " +
            "and the missing types are never merged in on the caller's behalf");
    }

    // ── The same generic rule, applied to Odoo ────────────────────────────────

    [Fact]
    public async Task Odoo_DeclaresNoRequiredEventTypes_SoAnySubsetOfItsCatalogIsAccepted()
    {
        var svc = RegistrationService(out var repo);

        OdooAdapter().Descriptor.RequiredEventTypes.Should().BeNull(
            "null means no minimum; which Odoo models emit is decided per connector by discovery");

        // Odoo's own fixture declares ONE catalog member and neither Business Central type.
        var odoo = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("odoo"));
        repo.Count.Should().Be(1);
        odoo.EventTypeDefinitions.Single().EventType.Should().Be("delivery_snapshot");

        await svc.UpdateAsync(odoo.ConnectorId, OrgA,
            new UpdateConnectorRequest { EventTypeDefinitions = [Declaration("invoice_paid")] });

        (await repo.FindAsync(odoo.ConnectorId, OrgA))!
            .EventTypeDefinitions.Single().EventType.Should().Be("invoice_paid");
    }

    [Fact]
    public async Task TheExistingOdooRegistration_IsStillAccepted_Unchanged()
    {
        var svc = RegistrationService(out var repo);

        await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("odoo"));

        repo.Count.Should().Be(1);
    }

    [Fact]
    public async Task Odoo_MayClaimBackfillAndIncrementalSync_BecauseItImplementsBoth()
    {
        var svc = RegistrationService(out var repo);

        await svc.RegisterAsync(OrgA, Registration(
            sourceSystem: "odoo", authMethod: "api_key", backfill: true, incremental: true,
            eventTypes: [Declaration("sale_order_created")]));

        repo.Count.Should().Be(1);
    }

    [Fact]
    public async Task Odoo_DeclaresNoRegistrationSets_SoItsAuthAndTransportStayUnchecked()
    {
        // NULL MEANS UNCHECKED. Odoo's descriptor leaves both sets null in S1, so the only values it
        // refuses are ones outside the contract vocabulary — exactly the pre-S1 behaviour.
        var svc = RegistrationService(out var repo);

        await svc.RegisterAsync(OrgA, Registration(
            sourceSystem: "odoo", authMethod: "basic", transportMode: "webhook",
            eventTypes: [Declaration("sale_order_created")]));

        repo.Count.Should().Be(1);
    }

    [Fact]
    public async Task Odoo_WithAMismatchedConnectorType_IsNowRefused_ByTheSameGenericRule()
    {
        var svc = RegistrationService(out var repo);

        await Assert.ThrowsAsync<ValidationException>(() => svc.RegisterAsync(OrgA,
            Registration(sourceSystem: "odoo", connectorType: "collaboration", authMethod: "api_key",
                eventTypes: [Declaration("sale_order_created")])));

        repo.Count.Should().Be(0);
    }

    // ── The declarable catalog — the SAME generic rule, proven against both descriptors ──
    //
    // A registration may declare only identifiers the adapter's declarable catalog permits (ordinal, no
    // normalization), and may declare a SUBSET. The required minimum is a separate rule. Odoo publishes a
    // 32-type catalog and no minimum; Business Central publishes a two-type catalog equal to its minimum.

    private static RegisterConnectorRequest OdooRegistration(params string[] eventTypes)
        => Registration(sourceSystem: "odoo", authMethod: "api_key",
            eventTypes: eventTypes.Select(t => Declaration(t)).ToList());

    [Fact]
    public async Task Odoo_ACatalogMember_IsAccepted()
    {
        var svc = RegistrationService(out var repo);

        var record = await svc.RegisterAsync(OrgA, OdooRegistration("sale_order_confirmed"));

        record.EventTypeDefinitions.Single().EventType.Should().Be("sale_order_confirmed");
        repo.Count.Should().Be(1);
    }

    [Fact]
    public async Task Odoo_ASubsetOfTheCatalog_IsAccepted()
    {
        var svc = RegistrationService(out var repo);

        await svc.RegisterAsync(OrgA,
            OdooRegistration("customer_snapshot", "invoice_overdue", "helpdesk_ticket_snapshot"));

        repo.Count.Should().Be(1, "no Odoo event type is required, so any subset of the catalog is truthful");
    }

    [Fact]
    public async Task Odoo_TheWholeCatalog_IsAccepted()
    {
        var svc = RegistrationService(out var repo);

        await svc.RegisterAsync(OrgA, OdooRegistration(
            "activity_created", "activity_done", "activity_overdue", "customer_snapshot", "delivery_done",
            "delivery_snapshot", "helpdesk_ticket_snapshot", "invoice_overdue", "invoice_paid", "invoice_posted",
            "invoice_snapshot", "journal_line_snapshot", "manufacturing_order_done", "manufacturing_order_snapshot",
            "opportunity_lost", "opportunity_snapshot", "partner_snapshot", "payment_received", "pos_order_paid",
            "pos_order_snapshot", "pricelist_item_snapshot", "pricelist_snapshot", "product_snapshot",
            "purchase_order_confirmed", "purchase_order_snapshot", "sale_order_cancelled", "sale_order_confirmed",
            "sale_order_created", "sale_order_line_snapshot", "stock_move_snapshot", "task_snapshot",
            "vendor_snapshot"));

        repo.Count.Should().Be(1);
    }

    [Theory]
    [InlineData("inventory_threshold")]          // a plausible-looking type Odoo never emits
    [InlineData("order_created")]
    [InlineData("sales_order_upserted")]         // another adapter's family is not Odoo's
    [InlineData("Sale_Order_Created")]           // case is part of the identifier
    [InlineData("SALE_ORDER_CREATED")]
    [InlineData(" sale_order_created")]          // never trimmed
    [InlineData("sale_order_created ")]
    [InlineData("sale_order_created\t")]
    [InlineData("sale‐order_created")]      // a Unicode hyphen look-alike is a different identifier
    public async Task Odoo_ADeclarationOutsideTheCatalog_IsRejected_AndNothingIsPersisted(string declared)
    {
        var svc = RegistrationService(out var repo);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RegisterAsync(OrgA, OdooRegistration("sale_order_created", declared)));

        ex.Message.Should().Contain("event_type_definitions").And.Contain("1 event type(s)")
            .And.Contain("sale_order_created", "the refusal names the server-owned permitted catalog");
        repo.Count.Should().Be(0, "a refused declaration is never repaired into a catalog member");
    }

    [Fact]
    public async Task Odoo_TheCatalogRefusal_EchoesNothingSubmitted()
    {
        var svc = RegistrationService(out _);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RegisterAsync(OrgA, OdooRegistration("attacker_supplied_<script>_value")));

        ex.Message.Should().NotContain("attacker_supplied");
        ex.Message.Should().NotContain("<script>");
    }

    [Fact]
    public async Task Odoo_AnEmptyDeclaration_KeepsTheExistingRule()
    {
        var svc = RegistrationService(out var repo);

        var ex = await Assert.ThrowsAsync<ValidationException>(() => svc.RegisterAsync(OrgA, OdooRegistration()));

        ex.Message.Should().Contain("at least one event type");
        repo.Count.Should().Be(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Odoo_ABlankEventType_KeepsTheExistingRule(string blank)
    {
        var svc = RegistrationService(out var repo);

        var ex = await Assert.ThrowsAsync<ValidationException>(() =>
            svc.RegisterAsync(OrgA, OdooRegistration("sale_order_created", blank)));

        ex.Message.Should().Contain("non-empty event_type",
            "the pre-existing shape rule runs before the catalog rule and its message is unchanged");
        repo.Count.Should().Be(0);
    }

    [Fact]
    public async Task Odoo_ADuplicatedCatalogMember_KeepsTheExistingDuplicateSemantics()
    {
        var svc = RegistrationService(out var repo);

        var record = await svc.RegisterAsync(OrgA, OdooRegistration("invoice_paid", "invoice_paid"));

        record.EventTypeDefinitions.Should().HaveCount(2);
        repo.Count.Should().Be(1);
    }

    [Fact]
    public async Task Odoo_CatalogMembership_ConstrainsOnlyTheEventType_NotTheDefaults()
    {
        var svc = RegistrationService(out var repo);

        // The caller's default_* metadata stays configurable: nothing requires it to equal the catalog's.
        await svc.RegisterAsync(OrgA, Registration(sourceSystem: "odoo", authMethod: "api_key",
            eventTypes: [Declaration("invoice_paid", category: "operational", subcategory: "anything")]));

        repo.Count.Should().Be(1);
    }

    [Fact]
    public async Task Odoo_AnUpdateOmittingDeclarations_LeavesThemUntouched()
    {
        var svc = RegistrationService(out var repo);
        var odoo = await svc.RegisterAsync(OrgA, OdooRegistration("sale_order_created"));

        await svc.UpdateAsync(odoo.ConnectorId, OrgA, new UpdateConnectorRequest { Version = "2" });

        (await repo.FindAsync(odoo.ConnectorId, OrgA))!
            .EventTypeDefinitions.Single().EventType.Should().Be("sale_order_created");
    }

    [Fact]
    public async Task Odoo_AnUpdateReplacingWithAnotherSubset_IsAccepted()
    {
        var svc = RegistrationService(out var repo);
        var odoo = await svc.RegisterAsync(OrgA, OdooRegistration("sale_order_created"));

        await svc.UpdateAsync(odoo.ConnectorId, OrgA, new UpdateConnectorRequest
        {
            EventTypeDefinitions = [Declaration("invoice_paid"), Declaration("payment_received")],
        });

        (await repo.FindAsync(odoo.ConnectorId, OrgA))!
            .EventTypeDefinitions.Select(d => d.EventType).Should().Equal("invoice_paid", "payment_received");
    }

    [Theory]
    [InlineData("still_anything")]
    [InlineData("Invoice_Paid")]
    [InlineData("invoice_paid ")]
    public async Task Odoo_AnUpdateReplacingWithAnUndeclarableType_IsRejected_AndNothingChanges(string declared)
    {
        var svc = RegistrationService(out var repo);
        var odoo = await svc.RegisterAsync(OrgA, OdooRegistration("sale_order_created"));

        await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateAsync(odoo.ConnectorId, OrgA,
            new UpdateConnectorRequest
            {
                Version = "2",
                EventTypeDefinitions = [Declaration("invoice_paid"), Declaration(declared)],
            }));

        var stored = await repo.FindAsync(odoo.ConnectorId, OrgA);
        stored!.EventTypeDefinitions.Single().EventType.Should().Be("sale_order_created");
        stored.Version.Should().NotBe("2", "a refused update writes nothing, including its other fields");
    }

    [Fact]
    public void TheDescriptors_PublishTheirDeclarableCatalogs()
    {
        OdooAdapter().Descriptor.DeclarableEventTypes.Should().HaveCount(32);
        OdooAdapter().Descriptor.RequiredEventTypes.Should().BeNull();

        Adapter().Descriptor.DeclarableEventTypes!.Select(d => d.EventType).Should().BeEquivalentTo(
            new[] { "sales_order_upserted", "inventory_ledger_entry_upserted" },
            "literals pinned independently of the production catalog");
        Adapter().Descriptor.RequiredEventTypes.Should().BeEquivalentTo(
            new[] { "sales_order_upserted", "inventory_ledger_entry_upserted" });
    }

    // ── Update path: supplied fields only ─────────────────────────────────────

    private static async Task<(ConnectorService Svc, InMemoryConnectorRepository Repo, ConnectorRecord Bc)>
        RegisteredBusinessCentralAsync()
    {
        var svc = RegistrationService(out var repo);
        var bc = await svc.RegisterAsync(OrgA, Registration());
        return (svc, repo, bc);
    }

    [Theory]
    [InlineData("api_key")]
    [InlineData("basic")]
    public async Task UpdatingToAnUnsupportedAuthMethod_IsRejected_AndNothingChanges(string authMethod)
    {
        var (svc, repo, bc) = await RegisteredBusinessCentralAsync();

        await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateAsync(
            bc.ConnectorId, OrgA, new UpdateConnectorRequest { AuthMethod = authMethod, Version = "2" }));

        var stored = await repo.FindAsync(bc.ConnectorId, OrgA);
        stored!.AuthMethod.Should().Be("oauth2");
        stored.Version.Should().Be("1", "a refused update writes nothing, including its other fields");
    }

    [Fact]
    public async Task UpdatingAuthMethodToTheSupportedValue_Succeeds()
    {
        var (svc, _, bc) = await RegisteredBusinessCentralAsync();

        var updated = await svc.UpdateAsync(
            bc.ConnectorId, OrgA, new UpdateConnectorRequest { AuthMethod = "oauth2" });

        updated.AuthMethod.Should().Be("oauth2");
    }

    [Theory]
    [InlineData("webhook")]
    [InlineData("grpc_stream")]
    public async Task UpdatingToAnUnsupportedTransportMode_IsRejected(string transportMode)
    {
        var (svc, repo, bc) = await RegisteredBusinessCentralAsync();

        await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateAsync(
            bc.ConnectorId, OrgA, new UpdateConnectorRequest { TransportMode = transportMode }));

        (await repo.FindAsync(bc.ConnectorId, OrgA))!.TransportMode.Should().Be("polling");
    }

    [Fact]
    public async Task UpdatingCapabilityBooleansToTrue_IsRejected_WhileFalseIsAccepted()
    {
        var (svc, repo, bc) = await RegisteredBusinessCentralAsync();

        await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateAsync(
            bc.ConnectorId, OrgA, new UpdateConnectorRequest { BackfillSupported = true }));
        // IncrementalSync is now implemented, so claiming it on update is truthful and accepted.
        await svc.UpdateAsync(bc.ConnectorId, OrgA,
            new UpdateConnectorRequest { IncrementalSyncSupported = true });

        await svc.UpdateAsync(bc.ConnectorId, OrgA,
            new UpdateConnectorRequest { BackfillSupported = false, IncrementalSyncSupported = false });

        var stored = await repo.FindAsync(bc.ConnectorId, OrgA);
        stored!.BackfillSupported.Should().BeFalse();
        stored.IncrementalSyncSupported.Should().BeFalse();
    }

    [Theory]
    [InlineData("banana")]
    [InlineData("POLLING")]
    [InlineData("")]
    public async Task AnUnknownTransportMode_IsRejectedByTheContractVocabulary_ForOdooToo(string transportMode)
    {
        var svc = RegistrationService(out var repo);
        var odoo = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("odoo"));

        var ex = await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateAsync(
            odoo.ConnectorId, OrgA, new UpdateConnectorRequest { TransportMode = transportMode }));

        ex.Message.Should().Contain("transport_mode must be one of");
        (await repo.FindAsync(odoo.ConnectorId, OrgA))!.TransportMode.Should().Be("polling");
    }

    [Theory]
    [InlineData("banana")]
    [InlineData("OAuth2")]
    [InlineData("")]
    public async Task AnUnknownAuthMethod_IsRejectedByTheContractVocabulary_ForOdooToo(string authMethod)
    {
        var svc = RegistrationService(out var repo);
        var odoo = await svc.RegisterAsync(OrgA, ConnectorTestData.ValidPollingRequest("odoo"));

        var ex = await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateAsync(
            odoo.ConnectorId, OrgA, new UpdateConnectorRequest { AuthMethod = authMethod }));

        ex.Message.Should().Contain("auth_method must be one of");
        (await repo.FindAsync(odoo.ConnectorId, OrgA))!.AuthMethod.Should().Be("api_key");
    }

    [Fact]
    public async Task UntouchedLegacyValues_AreNotRejudged_OnAnUnrelatedUpdate()
    {
        // A row carrying metadata the new rules would refuse — seeded directly, as a row written
        // before them would be. An update that does not SUPPLY those fields must still succeed.
        var svc = RegistrationService(out var repo);
        var legacy = Record(OrgA, Guid.NewGuid(), authMethod: "basic", transportMode: "webhook");
        await repo.CreateAsync(legacy);

        var updated = await svc.UpdateAsync(
            legacy.ConnectorId, OrgA, new UpdateConnectorRequest { Version = "2" });

        updated.Version.Should().Be("2");
        updated.AuthMethod.Should().Be("basic", "an unsupplied field is never re-judged or rewritten");
        updated.TransportMode.Should().Be("webhook");
    }

    [Fact]
    public async Task ARowWhoseSourceHasNoAdapter_IsCheckedOnlyAgainstTheContract()
    {
        var svc = RegistrationService(out var repo);
        var orphan = Record(OrgA, Guid.NewGuid(), sourceSystem: "retired_source", authMethod: "api_key");
        await repo.CreateAsync(orphan);

        (await svc.UpdateAsync(orphan.ConnectorId, OrgA, new UpdateConnectorRequest { AuthMethod = "oauth2" }))
            .AuthMethod.Should().Be("oauth2");

        await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateAsync(
            orphan.ConnectorId, OrgA, new UpdateConnectorRequest { AuthMethod = "banana" }));
    }

    [Fact]
    public async Task UpdateValidationMessages_NeverEchoTheSuppliedValue()
    {
        var (svc, _, bc) = await RegisteredBusinessCentralAsync();
        const string injected = "zz-injected-transport-value";

        var ex = await Assert.ThrowsAsync<ValidationException>(() => svc.UpdateAsync(
            bc.ConnectorId, OrgA, new UpdateConnectorRequest { TransportMode = injected }));

        ex.Message.Should().NotContain(injected);
    }

    // ── Through the public API ────────────────────────────────────────────────

    [Fact]
    public async Task Register_ViaApi_Returns201_ForTheTruthfulS1Payload()
    {
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsJsonAsync("/v1/connectors", Registration());

        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("data").GetProperty("source_system").GetString()
            .Should().Be(BusinessCentralSourceIdentity.SourceSystem);
    }

    [Theory]
    [InlineData("ms_dynamics", "erp")]
    [InlineData("dynamics365_business_central", "collaboration")]
    public async Task Register_ViaApi_RejectsInconsistentMetadata_With422ValidationError(
        string sourceSystem, string connectorType)
    {
        var client = factory.CreateClientForOrg(OrgA);

        var resp = await client.PostAsJsonAsync("/v1/connectors",
            Registration(sourceSystem: sourceSystem, connectorType: connectorType));

        resp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await FirstErrorCodeAsync(resp)).Should().Be("VALIDATION_ERROR");
    }

    [Fact]
    public async Task Update_ViaApi_AnUnknownTransportMode_Is422_NotAServerError()
    {
        var client = factory.CreateClientForOrg(OrgA);
        var id = await RegisterViaApiAsync(client);

        var resp = await client.PutAsJsonAsync($"/v1/connectors/{id}", new { transport_mode = "banana" });

        resp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity,
            "before S1 this reached the database CHECK and surfaced as a 500");
        (await FirstErrorCodeAsync(resp)).Should().Be("VALIDATION_ERROR");
    }

    [Fact]
    public async Task Capabilities_ReportsTheDescriptor_WithExactlyTheFourLiveCapabilities()
    {
        var client = factory.CreateClientForOrg(OrgA);
        var id = await RegisterViaApiAsync(client);

        var resp = await client.GetAsync($"/v1/connectors/{id}/capabilities");

        resp.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        data.GetProperty("source_system").GetString().Should().Be(BusinessCentralSourceIdentity.SourceSystem);
        data.GetProperty("connector_type").GetString().Should().Be("erp");
        data.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString())
            .Should().Equal(
                ["discovery", "incremental_sync", "sync", "test_connection"],
                "S2 implements Test Connection and S4 implements Discovery; sync, incremental_sync, " +
                "backfill, polling, webhook and grpc_streaming are still undeclared");
    }

    /// <summary>
    /// S2 implemented Test Connection and S4 implemented Discovery, so neither route is in this list any
    /// more — each is covered by its own tester/executor, orchestration and real-RLS suites. Every OTHER
    /// operation is still undeclared and must still be refused.
    /// </summary>
    [Theory]
    [InlineData("backfill")]
    public async Task EveryUnimplementedExecutionRoute_RefusesTheConnector(string route)
    {
        var client = factory.CreateClientForOrg(OrgA);
        var id = await RegisterViaApiAsync(client);

        var resp = await client.PostAsJsonAsync($"/v1/connectors/{id}/{route}", new { });

        resp.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await FirstErrorCodeAsync(resp)).Should().Be("CONNECTOR_OPERATION_NOT_SUPPORTED");
    }

    private static async Task<Guid> RegisterViaApiAsync(HttpClient client)
    {
        var resp = await client.PostAsJsonAsync("/v1/connectors", Registration());
        resp.StatusCode.Should().Be(HttpStatusCode.Created);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").GetProperty("connector_id").GetGuid();
    }

    private static async Task<string?> FirstErrorCodeAsync(HttpResponseMessage resp)
    {
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("errors")[0].GetProperty("code").GetString();
    }
}
