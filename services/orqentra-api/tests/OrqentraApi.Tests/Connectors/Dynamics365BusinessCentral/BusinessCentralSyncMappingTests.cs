using System.Text.Json;
using FluentAssertions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using static OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral.BusinessCentralSyncFixtures;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S5 — typed parsing, the payload fingerprint, the idempotency key and the raw event.
///
/// These are the determinism proofs. The claim key must identify a SOURCE VERSION exactly: the same
/// version must always produce the same key, a changed selected value must produce a different one, and
/// two wire spellings of one instant or one decimal must not be able to disagree. The dispatched bytes
/// must be stable for the same reason — the ingest boundary hashes them.
/// </summary>
public sealed class BusinessCentralSyncMappingTests
{
    private const string Org = "0bca0000-0000-4000-8000-0000000000a1";
    private static readonly Guid Connector = Guid.Parse("0bca0000-0000-4000-8000-000000000001");
    private static readonly Guid OtherConnector = Guid.Parse("0bca0000-0000-4000-8000-000000000002");

    private static BusinessCentralSourceRow Row(
        BusinessCentralSyncStream stream = BusinessCentralSyncStream.SalesOrders,
        string body = "")
    {
        var text = body.Length > 0
            ? body
            : stream == BusinessCentralSyncStream.SalesOrders ? SalesOrderBody() : LedgerBody();

        var parsed = BusinessCentralSyncRowParser.Parse(stream, text);
        parsed.Succeeded.Should().BeTrue();
        return parsed.Page!.Rows.Single();
    }

    private static string Key(BusinessCentralSourceRow row, Guid? connector = null)
        => BusinessCentralEventMapper.IdempotencyKey(Org, connector ?? Connector, row);

    // ── The key identifies a source VERSION ───────────────────────────────────

    [Fact]
    public void TheKey_IsLowercaseSha256Hex()
        => Key(Row()).Should().MatchRegex("^[0-9a-f]{64}$");

    [Fact]
    public void TheSameSourceVersion_AlwaysProducesTheSameKey()
        => Key(Row()).Should().Be(Key(Row()));

    [Fact]
    public void AChangedSelectedValue_ProducesADifferentKey_EvenAtTheSameMillisecond()
    {
        var first = Row(body: SalesOrderBody(total: "1250.50"));
        var second = Row(body: SalesOrderBody(total: "1300.00"));

        first.LastModifiedDateTime.Should().Be(second.LastModifiedDateTime, "the timestamp is identical");
        Key(first).Should().NotBe(Key(second),
            "id + timestamp alone would collapse two genuinely different versions into one claim");
    }

    [Fact]
    public void ANewTimestamp_ProducesADifferentKey()
        => Key(Row(body: SalesOrderBody(stamp: "2026-03-01T10:00:00.5Z")))
            .Should().NotBe(Key(Row(body: SalesOrderBody(stamp: "2026-03-01T10:00:01.5Z"))));

    [Fact]
    public void ADifferentConnectorInstance_ProducesADifferentKey()
        => Key(Row()).Should().NotBe(Key(Row(), OtherConnector));

    [Fact]
    public void ADifferentStreamAndEventType_ProduceDifferentKeys()
        => Key(Row(BusinessCentralSyncStream.SalesOrders))
            .Should().NotBe(Key(Row(BusinessCentralSyncStream.ItemLedgerEntries)));

    [Theory]
    [InlineData("2026-03-01T10:00:00.5Z", "2026-03-01T10:00:00.500Z")]
    [InlineData("2026-03-01T10:00:00Z", "2026-03-01T10:00:00.000Z")]
    [InlineData("2026-03-01T10:00:00.73Z", "2026-03-01T10:00:00.730Z")]
    public void TwoWireSpellingsOfOneInstant_CanonicalizeToOneKey(string a, string b)
        => Key(Row(body: SalesOrderBody(stamp: a))).Should().Be(Key(Row(body: SalesOrderBody(stamp: b))));

    [Theory]
    [InlineData("1", "1.0")]
    [InlineData("1.0", "1.00")]
    [InlineData("1250.50", "1250.5000")]
    public void TwoWireSpellingsOfOneDecimal_ProduceOneKey_AndOneDispatchedRepresentation(string a, string b)
    {
        var first = Row(body: SalesOrderBody(total: a));
        var second = Row(body: SalesOrderBody(total: b));

        Key(first).Should().Be(Key(second));

        var firstBytes = BusinessCentralEventMapper.ToRawEvent(Org, Connector, first).Payload.ToJsonString();
        var secondBytes = BusinessCentralEventMapper.ToRawEvent(Org, Connector, second).Payload.ToJsonString();
        firstBytes.Should().Be(secondBytes,
            "the ingest boundary hashes the serialized payload, so semantic equality must be byte equality");
    }

    [Fact]
    public void TheFingerprintExcludesIdentity_SoOnlySelectedBusinessValuesMoveIt()
    {
        var row = Row();
        var fingerprint = row.SelectedPayloadFingerprint();

        fingerprint.Should().MatchRegex("^[0-9a-f]{64}$");
        row.BusinessFields.Select(f => f.Name).Should().NotContain(["id", "lastModifiedDateTime"]);
    }

    [Fact]
    public void TheIdempotencyNamespace_IsV1_AndIsPartOfThePreimage()
        => BusinessCentralEventMapper.IdempotencyNamespace.Should().Be("v1",
            "dispatch claims are permanent, so a mapper-semantic change must bump this deliberately");

    // ── The raw event ─────────────────────────────────────────────────────────

    [Fact]
    public void TheRawEvent_CarriesOnlyTheCurrentIngestContract()
    {
        var raw = BusinessCentralEventMapper.ToRawEvent(Org, Connector, Row());

        raw.OrganizationId.Should().Be(Org);
        raw.ConnectorId.Should().Be(Connector);
        raw.SourceCategory.Should().Be("erp");
        raw.SourceSystem.Should().Be("dynamics365_business_central");
        raw.SourceRaw.Should().Be($"salesOrders/{SalesOrderId:D}");
        raw.EventTime.Should().Be(Recent, "an upserted event's occurrence IS its modification instant");

        var payload = JsonDocument.Parse(raw.Payload.ToJsonString()).RootElement;
        payload.EnumerateObject().Select(p => p.Name).Should().Equal(
            "_source_event_type", "_source_record_id", "_source_record_model",
            "_category", "_subcategory", "_preliminary_severity", "_payload");

        foreach (var generated in new[] { "event_id", "source_idempotency_key", "processing_time", "arrival_lag_sec" })
            raw.Payload.ContainsKey(generated).Should().BeFalse($"{generated} is generated by the platform");
    }

    [Theory]
    [InlineData(BusinessCentralSyncStream.SalesOrders, "sales_order_upserted", "salesOrders", "commercial", "sales_order")]
    [InlineData(BusinessCentralSyncStream.ItemLedgerEntries, "inventory_ledger_entry_upserted", "itemLedgerEntries",
        "inventory", "item_ledger_entry")]
    public void TheClassificationHints_MatchTheDeclaredRegistrationVocabulary(
        BusinessCentralSyncStream stream, string eventType, string model, string category, string subcategory)
    {
        var payload = BusinessCentralEventMapper.ToRawEvent(Org, Connector, Row(stream)).Payload;

        payload["_source_event_type"]!.GetValue<string>().Should().Be(eventType);
        payload["_source_record_model"]!.GetValue<string>().Should().Be(model);
        payload["_category"]!.GetValue<string>().Should().Be(category);
        payload["_subcategory"]!.GetValue<string>().Should().Be(subcategory);
        payload["_preliminary_severity"]!.GetValue<string>().Should().Be("info");
    }

    [Fact]
    public void TheEmittedEventTypes_AreTheProductionConstants_NotReTypedLiterals()
    {
        BusinessCentralEventMapper.EventTypeFor(BusinessCentralSyncStream.SalesOrders)
            .Should().BeSameAs(BusinessCentralEventTypes.SalesOrderUpserted);
        BusinessCentralEventMapper.EventTypeFor(BusinessCentralSyncStream.ItemLedgerEntries)
            .Should().BeSameAs(BusinessCentralEventTypes.InventoryLedgerEntryUpserted);
    }

    [Fact]
    public void TheDispatchedPayload_CarriesExactlyTheAllowlistedFields_AndNoPii()
    {
        var payload = BusinessCentralEventMapper.ToRawEvent(Org, Connector, Row()).Payload["_payload"]!.AsObject();

        payload.Select(p => p.Key).Should().Equal(
            "id", "lastModifiedDateTime", "number", "orderDate", "postingDate", "requestedDeliveryDate",
            "customerId", "customerNumber", "currencyCode", "totalAmountExcludingTax", "totalTaxAmount",
            "totalAmountIncludingTax", "fullyShipped", "status");

        var serialized = payload.ToJsonString();
        foreach (var canary in PiiCanaries)
            serialized.Should().NotContain(canary, "the vendor body carried it and the allowlist dropped it");
    }

    [Fact]
    public void TheLedgerPayload_CarriesNoFreeTextDescription()
    {
        var payload = BusinessCentralEventMapper
            .ToRawEvent(Org, Connector, Row(BusinessCentralSyncStream.ItemLedgerEntries))
            .Payload["_payload"]!.AsObject();

        payload.Should().NotContainKey("description");
        payload["entryType"]!.GetValue<string>().Should().Be("Positive_x0020_Adjmt_x002E_",
            "vendor enum spellings pass through verbatim; decoding them would invent semantics");
    }

    // ── Parsing ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("""{ "number": "X", "lastModifiedDateTime": "2026-03-01T10:00:00Z" }""")]
    [InlineData("""{ "id": "not-a-guid", "lastModifiedDateTime": "2026-03-01T10:00:00Z" }""")]
    [InlineData("""{ "id": "00000000-0000-0000-0000-000000000000", "lastModifiedDateTime": "2026-03-01T10:00:00Z" }""")]
    [InlineData("""{ "id": "0bc50000-0000-4000-8000-0000000005a1" }""")]
    [InlineData("""{ "id": "0bc50000-0000-4000-8000-0000000005a1", "lastModifiedDateTime": "yesterday" }""")]
    public void ARecordWithoutUsableIdentity_IsAProtocolFailure(string row)
    {
        var parsed = BusinessCentralSyncRowParser.Parse(BusinessCentralSyncStream.SalesOrders, Body(row));

        parsed.Succeeded.Should().BeFalse();
        parsed.Message.Should().Be(BusinessCentralSourceMessages.SourceRecordIdentityInvalid);
    }

    [Fact]
    public void AMalformedOptionalValue_BecomesNull_AndRaisesOneWarningWithoutEchoingIt()
    {
        var parsed = BusinessCentralSyncRowParser.Parse(BusinessCentralSyncStream.SalesOrders, Body(
            $$"""
              {
                "id": "{{SalesOrderId:D}}",
                "lastModifiedDateTime": "2026-03-01T10:00:00.5Z",
                "totalAmountExcludingTax": "CANARY-NOT-A-NUMBER",
                "orderDate": "CANARY-NOT-A-DATE"
              }
              """));

        parsed.Succeeded.Should().BeTrue("one odd optional value must not block a stream forever");
        parsed.Page!.HadDegradedValues.Should().BeTrue();

        var payload = BusinessCentralEventMapper
            .ToRawEvent(Org, Connector, parsed.Page.Rows.Single()).Payload.ToJsonString();
        payload.Should().NotContain("CANARY-NOT-A", "a malformed value is dropped, never echoed");
    }

    [Fact]
    public void AnAbsentOptionalValue_IsNotDegraded_AndSerializesAsNull()
    {
        var parsed = BusinessCentralSyncRowParser.Parse(BusinessCentralSyncStream.SalesOrders, Body(
            $$"""{ "id": "{{SalesOrderId:D}}", "lastModifiedDateTime": "2026-03-01T10:00:00.5Z" }"""));

        parsed.Page!.HadDegradedValues.Should().BeFalse("the source may legitimately omit an optional field");
        parsed.Page.Rows.Single().BusinessFields.Should().OnlyContain(
            f => f.Value.Kind == BusinessCentralValueKind.Null);
    }

    [Fact]
    public void UnknownVendorProperties_AreIgnored_NeverCopiedIntoThePayload()
    {
        var parsed = BusinessCentralSyncRowParser.Parse(BusinessCentralSyncStream.SalesOrders, Body(
            $$"""
              {
                "id": "{{SalesOrderId:D}}",
                "lastModifiedDateTime": "2026-03-01T10:00:00.5Z",
                "acme_customExtensionField": "CANARY-EXTENSION-VALUE"
              }
              """));

        BusinessCentralEventMapper.ToRawEvent(Org, Connector, parsed.Page!.Rows.Single())
            .Payload.ToJsonString().Should().NotContain("CANARY-EXTENSION-VALUE",
                "table extensions must not silently widen what leaves a tenant");
    }

    [Fact]
    public void ANonStringContinuationLink_IsAProtocolFailure()
    {
        var parsed = BusinessCentralSyncRowParser.Parse(
            BusinessCentralSyncStream.SalesOrders,
            """{ "value": [], "@odata.nextLink": 42 }""");

        parsed.Succeeded.Should().BeFalse();
    }
}
