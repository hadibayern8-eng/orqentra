using FluentAssertions;
using OrqentraApi.Connectors.Framework.Configuration;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase D2 — the durable representation and the state model, without a database.
///
/// These prove SHAPE: that a document survives a storage round trip unchanged, that stored JSON the
/// serializer could never have produced is refused rather than coerced, and that the derived state
/// properties say what they claim. They do NOT prove compare-and-set — no in-memory test can, since
/// the entire mechanism is a WHERE clause. ConnectorConfigurationCasRlsTests carries that burden
/// against real PostgreSQL.
/// </summary>
public sealed class ConnectorConfigurationPersistenceTests
{
    private static ConnectorConfigurationDocument Doc(
        params (string Key, ConnectorConfigurationValue Value)[] pairs)
        => ConnectorConfigurationDocument.Create(
            pairs.Select(p => new KeyValuePair<string, ConnectorConfigurationValue>(p.Key, p.Value)));

    // ── Canonical serialization ───────────────────────────────────────────────

    [Fact]
    public void EmptyDocument_SerializesToTheColumnDefault()
    {
        ConnectorConfigurationJson.Serialize(ConnectorConfigurationDocument.Empty)
            .Should().Be("{}",
                "the empty document and the connectors.configuration column default must be the " +
                "same value, or a freshly migrated row would not round-trip");
    }

    [Fact]
    public void Serialize_ProducesAFlatObjectOfPlainScalars()
    {
        var json = ConnectorConfigurationJson.Serialize(Doc(
            ("url", ConnectorConfigurationValue.FromString("https://odoo.example.com")),
            ("timeout_seconds", ConnectorConfigurationValue.FromInteger(30)),
            ("verify_tls", ConnectorConfigurationValue.FromBoolean(true))));

        // Keys ordinally ordered; values as bare JSON scalars with no wrapper of any kind.
        json.Should().Be(
            """{"timeout_seconds":30,"url":"https://odoo.example.com","verify_tls":true}""");
    }

    [Fact]
    public void Serialize_IsDeterministicRegardlessOfInsertionOrder()
    {
        var a = ConnectorConfigurationJson.Serialize(Doc(
            ("zebra", ConnectorConfigurationValue.FromString("z")),
            ("alpha", ConnectorConfigurationValue.FromString("a"))));

        var b = ConnectorConfigurationJson.Serialize(Doc(
            ("alpha", ConnectorConfigurationValue.FromString("a")),
            ("zebra", ConnectorConfigurationValue.FromString("z"))));

        a.Should().Be(b, "a stable byte representation is what makes digests and diffs meaningful");
    }

    [Fact]
    public void Serialize_CarriesNoClrTypeMetadata()
    {
        var json = ConnectorConfigurationJson.Serialize(Doc(
            ("api_mode", ConnectorConfigurationValue.FromString("auto"))));

        // The failure this guards against is reflection-based serialization of the value wrapper,
        // which would store {"api_mode":{"Kind":"String","StringValue":"auto",...}}.
        json.Should().NotContain("Kind").And.NotContain("StringValue")
            .And.NotContain("IntegerValue").And.NotContain("BooleanValue")
            .And.NotContain("$type").And.NotContain("OrqentraApi");
    }

    [Fact]
    public void RoundTrip_PreservesEveryValueKindExactly()
    {
        var original = Doc(
            ("name", ConnectorConfigurationValue.FromString("main")),
            ("port", ConnectorConfigurationValue.FromInteger(8069)),
            ("negative", ConnectorConfigurationValue.FromInteger(-5)),
            ("large", ConnectorConfigurationValue.FromInteger(long.MaxValue)),
            ("enabled", ConnectorConfigurationValue.FromBoolean(true)),
            ("disabled", ConnectorConfigurationValue.FromBoolean(false)));

        var restored = ConnectorConfigurationJson.Deserialize(
            ConnectorConfigurationJson.Serialize(original));

        restored.Values.Should().HaveCount(6);
        restored.Values["name"].Kind.Should().Be(ConnectorConfigurationValueKind.String);
        restored.Values["name"].StringValue.Should().Be("main");
        restored.Values["port"].Kind.Should().Be(ConnectorConfigurationValueKind.Integer);
        restored.Values["port"].IntegerValue.Should().Be(8069);
        restored.Values["negative"].IntegerValue.Should().Be(-5);
        restored.Values["large"].IntegerValue.Should().Be(long.MaxValue);
        restored.Values["enabled"].BooleanValue.Should().BeTrue();
        restored.Values["disabled"].BooleanValue.Should().BeFalse();
    }

    [Fact]
    public void RoundTrip_KeepsUriAndEnumAsStringsAndDurationAsAnInteger()
    {
        // Six field types, three storage kinds. The field type governs validation and presentation;
        // storage only needs to know the scalar.
        var original = Doc(
            ("url", ConnectorConfigurationValue.FromString("https://odoo.example.com")),
            ("api_mode", ConnectorConfigurationValue.FromString("auto")),
            ("poll_interval", ConnectorConfigurationValue.FromInteger(300)));

        var json = ConnectorConfigurationJson.Serialize(original);
        json.Should().Contain("\"url\":\"https://odoo.example.com\"")
            .And.Contain("\"api_mode\":\"auto\"")
            .And.Contain("\"poll_interval\":300");

        var restored = ConnectorConfigurationJson.Deserialize(json);
        restored.Values["url"].Kind.Should().Be(ConnectorConfigurationValueKind.String);
        restored.Values["poll_interval"].Kind.Should().Be(ConnectorConfigurationValueKind.Integer);
    }

    // ── Deserializer strictness ───────────────────────────────────────────────

    [Theory]
    [InlineData("[]")]
    [InlineData("[1,2,3]")]
    [InlineData("\"a string\"")]
    [InlineData("42")]
    [InlineData("true")]
    [InlineData("null")]
    public void Deserialize_RejectsAnyRootThatIsNotAnObject(string json)
    {
        // Mirrors connectors_configuration_is_object. The database makes these unreachable for rows
        // this application wrote; the parser refuses them for rows it did not.
        var act = () => ConnectorConfigurationJson.Deserialize(json);
        act.Should().Throw<ConnectorConfigurationValidationException>()
            .WithMessage("*must be a JSON object*");
    }

    [Fact]
    public void Deserialize_RejectsANullValue()
    {
        var act = () => ConnectorConfigurationJson.Deserialize("""{"timezone":null}""");
        act.Should().Throw<ConnectorConfigurationValidationException>()
            .WithMessage("*omitting the key*",
                "an optional value is stored by absence; a null would need a meaning invented for it");
    }

    [Theory]
    [InlineData("""{"nested":{"a":1}}""")]
    [InlineData("""{"list":[1,2]}""")]
    public void Deserialize_RejectsContainerValues(string json)
    {
        var act = () => ConnectorConfigurationJson.Deserialize(json);
        act.Should().Throw<ConnectorConfigurationValidationException>()
            .WithMessage("*nested*");
    }

    [Theory]
    [InlineData("""{"n":30.7}""")]
    [InlineData("""{"n":1e400}""")]
    public void Deserialize_RefusesANumberThatIsNotA64BitInteger(string json)
    {
        // Truncating 30.7 to 30 would change a configured value without telling anybody.
        var act = () => ConnectorConfigurationJson.Deserialize(json);
        act.Should().Throw<ConnectorConfigurationValidationException>()
            .WithMessage("*64-bit integer*");
    }

    [Fact]
    public void Deserialize_RejectsMalformedJson()
    {
        var act = () => ConnectorConfigurationJson.Deserialize("{not json");
        act.Should().Throw<ConnectorConfigurationValidationException>()
            .WithMessage("*not valid JSON*");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Deserialize_TreatsNothingAsTheEmptyDocument(string? json)
        => ConnectorConfigurationJson.Deserialize(json).Values.Should().BeEmpty();

    [Fact]
    public void DeserializerErrors_NameOnlyTheKeyNeverTheValue()
    {
        // Validation output is logged and returned; a message that echoed the value would be the
        // one place a mis-typed credential could surface in a log.
        var act = () => ConnectorConfigurationJson.Deserialize("""{"secretish":{"inner":"s3cr3t-value"}}""");

        act.Should().Throw<ConnectorConfigurationValidationException>()
            .Which.Message.Should().Contain("secretish").And.NotContain("s3cr3t-value");
    }

    // ── State model ───────────────────────────────────────────────────────────

    private static ConnectorConfigurationState State(
        long revision, int? schema, long? verified, ConnectorConfigurationDocument? doc = null)
        => new()
        {
            Configuration = doc ?? ConnectorConfigurationDocument.Empty,
            SchemaVersion = schema,
            Revision = revision,
            VerifiedRevision = verified,
        };

    [Fact]
    public void LegacyState_HasNoGenericConfigurationAndIsNotVerified()
    {
        var legacy = State(revision: 0, schema: null, verified: null);

        legacy.HasGenericConfiguration.Should().BeFalse();
        legacy.IsCurrentRevisionVerified.Should().BeFalse();
    }

    [Fact]
    public void AnEmptyButAdoptedConfiguration_IsDistinguishableFromLegacy()
    {
        // The §32 distinction, and the reason HasGenericConfiguration reads the revision rather than
        // the document: both of these hold {}, and only one of them has adopted the generic model.
        var legacy  = State(revision: 0, schema: null, verified: null);
        var adopted = State(revision: 1, schema: 1, verified: null);

        legacy.Configuration.Values.Should().BeEmpty();
        adopted.Configuration.Values.Should().BeEmpty();

        legacy.HasGenericConfiguration.Should().BeFalse();
        adopted.HasGenericConfiguration.Should().BeTrue(
            "an adapter whose fields are all secret or all optional is fully configured with {}");
    }

    [Fact]
    public void CurrentRevisionVerified_RequiresAnExactMatch()
    {
        State(revision: 10, schema: 1, verified: 10).IsCurrentRevisionVerified.Should().BeTrue();
        State(revision: 11, schema: 1, verified: 10).IsCurrentRevisionVerified.Should().BeFalse(
            "a configuration change makes prior verification stale by derivation, not by erasure");
        State(revision: 11, schema: 1, verified: null).IsCurrentRevisionVerified.Should().BeFalse();
    }

    [Fact]
    public void RevisionZero_IsNeverReportedAsVerified()
    {
        // 0 == 0 is true in every other context; here it must not be, because revision 0 means
        // generic persistence is not authoritative and there is nothing to have verified.
        State(revision: 0, schema: null, verified: null).IsCurrentRevisionVerified.Should().BeFalse();
    }

    // ── Outcome semantics ─────────────────────────────────────────────────────

    [Fact]
    public void WriteOutcomes_CarryTheRevisionsTheirStatusJustifies()
    {
        var success = ConnectorConfigurationWriteOutcome.Succeeded(previousRevision: 7, newRevision: 8);
        success.IsSuccess.Should().BeTrue();
        success.PreviousRevision.Should().Be(7);
        success.NewRevision.Should().Be(8);

        var conflict = ConnectorConfigurationWriteOutcome.Conflict(observedRevision: 9);
        conflict.IsSuccess.Should().BeFalse();
        conflict.Status.Should().Be(ConnectorConfigurationWriteStatus.RevisionConflict);
        conflict.NewRevision.Should().BeNull("a conflicted write applied nothing");
        conflict.ObservedRevision.Should().Be(9);

        var notFound = ConnectorConfigurationWriteOutcome.NotFound();
        notFound.ObservedRevision.Should().BeNull(
            "NotFound covers cross-tenant access; revealing a revision there would leak state");
    }

    [Fact]
    public void VerificationOutcome_IsADistinctTypeFromWriteConflict()
    {
        // Both arise from a zero-row UPDATE and demand opposite responses: re-apply versus discard.
        // Sharing one status enum is how the second silently becomes the first.
        var stale = ConnectorVerificationWriteOutcome.Stale(observedRevision: 8);
        stale.Status.Should().Be(ConnectorVerificationWriteStatus.VerificationStale);
        stale.VerifiedRevision.Should().BeNull();

        Enum.GetNames<ConnectorVerificationWriteStatus>()
            .Should().NotContain("RevisionConflict");
        Enum.GetNames<ConnectorConfigurationWriteStatus>()
            .Should().NotContain("VerificationStale");
    }
}
