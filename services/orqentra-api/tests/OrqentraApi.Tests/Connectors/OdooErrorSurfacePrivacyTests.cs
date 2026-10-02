using System.Net;
using System.Reflection;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Execution;
using OrqentraApi.Connectors.Odoo;
using OrqentraApi.Connectors.Odoo.Outbound;
using OrqentraApi.Secrets;
using OrqentraApi.Tests.Events;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O2c — THE ODOO ERROR SURFACE LEAKS NOTHING.
///
/// The rules these enforce are not new. <c>docs/08_SECURITY_RULES.md</c> already binds this connector by name:
/// "a refusal names a class, never a value — never the URL, host, port, resolved address, userinfo, redirect
/// target or vendor text", and "not a vendor's human-readable error text". <c>docs/03_BACKEND_RULES.md</c> adds
/// that "a service- or vendor-controlled string must never reach a run's error message, a log line or an
/// operator's screen". Odoo predates all three. O2c is its compliance slice, and this file is the proof.
///
/// EVERY SENTINEL IS FAKE. No real URL, credential, database, user or record appears anywhere here: the values
/// are deliberately absurd strings chosen so that a single substring match anywhere in a sink is conclusive.
///
/// THE ASSERTIONS INSPECT MORE THAN THE RENDERED MESSAGE. <see cref="CapturingLogger{T}"/> keeps the template,
/// the structured property VALUES, the scope values and the exception OBJECT, because
/// <c>LogError(exception, "safe template")</c> emits the exception's message, its stack and every inner
/// exception even when the template itself is spotless. A test that only reads the formatter's output would
/// pass while the worst leak in the file went straight to the log store.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class OdooErrorSurfacePrivacyTests
{
    // ── The sentinels ─────────────────────────────────────────────────────────

    private const string ApiKeySentinel   = "ORQ_SENTINEL_APIKEY_e3f1";
    private const string UrlSentinel      = "https://orq-sentinel-host.invalid:18069";
    private const string HostSentinel     = "orq-sentinel-host.invalid";
    private const string DbSentinel       = "ORQ_SENTINEL_DB_a71c";
    private const string UserSentinel     = "ORQ_SENTINEL_USER_b28d";
    private const string PiiSentinel      = "ORQ_SENTINEL_PII_c93e";
    private const string IngestBodySentinel = "ORQ_SENTINEL_INGESTBODY_d04f";
    private const string InternalIngestSentinel = "http://orq-sentinel-ingest.invalid:39115";

    /// <summary>
    /// A realistic Odoo fault: Odoo puts a full Python traceback in <c>faultString</c>, which is why this is the
    /// single richest leak in the connector. The markers below are all things an operator must never be shown
    /// and a log store must never keep.
    /// </summary>
    private const string VendorFaultSentinel =
        "ORQ_SENTINEL_VENDORFAULT_f15a Traceback (most recent call last): " +
        "File \"/usr/lib/python3/dist-packages/odoo/http.py\", line 1584, in _serve_db " +
        "psycopg2.errors.UndefinedTable: relation \"" + DbSentinel + "\" does not exist " +
        "AccessError: partner " + PiiSentinel;

    /// <summary>
    /// The same vendor prose with no embedded quotes, for fixtures that must stay VALID JSON. A malformed
    /// document would be classified as unreadable and the test would prove the wrong thing.
    /// </summary>
    private const string JsonSafeVendorFaultSentinel =
        "ORQ_SENTINEL_VENDORFAULT_f15a Traceback (most recent call last): " +
        "odoo/http.py line 1584 in _serve_db psycopg2.errors.UndefinedTable relation " + DbSentinel +
        " does not exist AccessError partner " + PiiSentinel;

    /// <summary>Every sentinel, so one helper can assert a sink is clean of all of them at once.</summary>
    private static readonly string[] AllSentinels =
    [
        ApiKeySentinel, UrlSentinel, HostSentinel, DbSentinel, UserSentinel, PiiSentinel,
        IngestBodySentinel, InternalIngestSentinel,
        "ORQ_SENTINEL_VENDORFAULT_f15a", "Traceback", "psycopg2", "dist-packages",
        // A credential REFERENCE is a Vault path shape, not Vault material — but it names the tenant, the
        // connector and the deployment environment, and no sink in this connector has a reason to carry it.
        "vault:secret/",
    ];

    private const string OrgId = "0c2c0000-0000-4000-8000-00000000000c";
    private static readonly Guid ConnectorId = Guid.Parse("0c2c0000-0000-4000-8000-0000000000c1");

    /// <summary>
    /// Every fixed sentence O2c can put in front of an operator or into a column, gathered by reflection so a
    /// newly added constant is covered the moment it exists rather than when somebody remembers this test.
    /// </summary>
    private static IEnumerable<(string Name, string Text)> AllCatalogSentences()
    {
        foreach (var type in new[]
                 {
                     OdooInternals.FailureMessages, typeof(OdooTransportMessages), typeof(OdooOutboundMessages),
                 })
            foreach (var field in type.GetFields(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
                if (field.IsLiteral && field.FieldType == typeof(string))
                    yield return ($"{type.Name}.{field.Name}", (string)field.GetRawConstantValue()!);
    }

    /// <summary>The production sentence for a catalog constant, read from the internal catalog itself.</summary>
    private static string Msg(string constantName) => OdooInternals.Message(constantName);

    private static void AssertClean(string what, params string?[] sinks)
    {
        foreach (var sink in sinks)
        {
            if (sink is null) continue;
            foreach (var sentinel in AllSentinels)
                sink.Should().NotContain(sentinel,
                    "{0} must not carry the {1} sentinel", what, sentinel);
        }
    }

    // ══════════════════════════════════════════════════════════════════════════
    // A. THE CATALOG ITSELF
    // ══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// A kind with no sentence would reach a sink as an empty message, which is worse than a leak: the operator
    /// learns nothing and nobody notices. The default arm makes that impossible to see by inspection, so it is
    /// asserted over the whole enum instead.
    /// </summary>
    [Fact]
    public void EveryFailureKind_HasANonEmptySentence()
    {
        OdooInternals.KindNames.Should().NotBeEmpty("this test is vacuous if it finds no kinds");

        foreach (var kind in OdooInternals.KindNames)
        {
            OdooInternals.MessageForKind(kind).Should().NotBeNullOrWhiteSpace(
                "kind {0} must resolve to a sentence", kind);

            var failure = OdooInternals.OfKind(kind);
            failure.Message.Should().Be(OdooInternals.MessageForKind(kind));
            failure.Kind.Should().Be(kind);
        }
    }

    /// <summary>
    /// THE CATALOG IS THE PUBLIC AND PERSISTED SURFACE, so it is scanned as text. A future contributor adding a
    /// helpful "at {url}" or naming the ingest service in a sentence fails here before any integration test
    /// gets the chance to be subtle about it.
    /// </summary>
    [Fact]
    public void NoFixedSentence_NamesAValueOrAnInternalService()
    {
        string[] forbidden =
        [
            "http://", "https://", "://", "Traceback", "psycopg2", "orqentra-ingest",
            "Kafka", "kafka", "Nest", "localhost", "127.0.0.1",
        ];

        foreach (var (name, text) in AllCatalogSentences())
            foreach (var token in forbidden)
                text.Should().NotContain(token,
                    "the fixed sentence {0} is shown to tenants and persisted; it must not contain {1}",
                    name, token);
    }

    /// <summary>
    /// "ingest" is Orqentra's own service name, and a tenant-facing failure must not become a topology oracle.
    /// The dispatch sentences are checked separately from the blanket scan above because the word is ordinary
    /// English and the point is the deliberate choice not to use it.
    /// </summary>
    [Fact]
    public void TheDispatchSentences_NameNoInternalService()
    {
        Msg("IngestNotAcknowledged").Should().NotContain("ingest");
        OdooTransportMessages.IngestTimedOut.Should().NotContain("ingest");

        // And they must not claim non-delivery, which O2b proved is never knowable from a received answer.
        foreach (var claim in new[] { "failed to send", "was not delivered", "rejected", "not enqueued" })
        {
            Msg("IngestNotAcknowledged").Should().NotContain(claim);
            OdooTransportMessages.IngestTimedOut.Should().NotContain(claim);
        }
    }

    /// <summary>
    /// O2b's transport constants are classified by IDENTITY. That is only safe while every constant maps to a
    /// real kind — a new bound landing silently in the default arm would report as Unclassified, and the fix
    /// would be invisible until somebody read a log. Reflection makes the set self-maintaining.
    /// </summary>
    [Fact]
    public void EveryTransportMessage_IsClassified()
    {
        var constants = typeof(OdooTransportMessages)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .ToList();

        constants.Should().NotBeEmpty("this test is vacuous if it finds no constants");

        foreach (var field in constants)
        {
            var value = (string)field.GetRawConstantValue()!;

            // DiscoveryBudgetExhausted is Orqentra's own limit, reported as a partial snapshot rather than as
            // an exchange failure; it never travels on an OdooTransportException.
            if (field.Name == nameof(OdooTransportMessages.DiscoveryBudgetExhausted)) continue;

            // THROUGH THE REAL OPERATION, not through the helper. The classifier is private, which is what
            // its single production caller needs; reaching it by widening it would widen the assembly's API
            // surface to make an assertion convenient.
            OdooInternals.Classify(new OdooTransportException(value)).Kind
                .Should().NotBe("Unclassified",
                    "the transport constant {0} must map to a kind", field.Name);
        }
    }

    /// <summary>
    /// STRUCTURAL: THERE IS NO WAY TO PUT A STRING INTO AN OdooFailure.
    ///
    /// This is the whole reason the type is a class and not a record, and the reason it has no Details
    /// property. If either ever changes, "raw detail is not collected" stops being a property of the type and
    /// goes back to being a convention somebody has to remember.
    /// </summary>
    [Fact]
    public void OdooFailure_HasNoCallerSuppliedTextAnywhere()
    {
        const BindingFlags AnyInstance =
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        const BindingFlags AnyStatic =
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        var failure = OdooInternals.Failure;

        failure.GetConstructors(AnyInstance)
            .Should().OnlyContain(c => c.IsPrivate,
                "the only way to make one is through a factory that picks from the catalog");

        failure.GetProperties(AnyInstance)
            .Should().OnlyContain(p => !p.CanWrite, "nothing on a classified failure may be reassigned");

        failure.GetProperties(AnyInstance).Select(p => p.Name)
            .Should().BeEquivalentTo(["Kind", "Message"],
                "a Details, InnerException or Metadata property would be the escape hatch");

        // A record would expose a compiler-generated clone method, which is how `with { Message = ... }` works.
        failure.GetMethod("<Clone>$", AnyInstance)
            .Should().BeNull("a record's with-expression could rewrite the sentence");

        foreach (var factory in failure.GetMethods(AnyStatic).Where(m => m.ReturnType == failure))
            factory.GetParameters().Should().NotContain(p => p.ParameterType == typeof(string),
                "the factory {0} must not accept text", factory.Name);
    }

    /// <summary>
    /// ITEM 11, O2c — THE CLASSIFICATION MODEL IS AN IMPLEMENTATION DETAIL, AND THE COMPILER ENFORCES IT.
    ///
    /// O2c's accepted guardrail is that the failure model is INTERNAL: it is never a DTO, never a framework
    /// contract, and never something another assembly can take a dependency on. The first implementation made
    /// two helpers `public` because the test project has no `InternalsVisibleTo`, which is a fact about the
    /// test project rather than a reason to widen a production assembly.
    ///
    /// This fails if anyone makes them public again.
    /// </summary>
    [Fact]
    public void TheFailureClassificationModel_IsNotVisibleOutsideTheApiAssembly()
    {
        foreach (var type in new[]
                 {
                     OdooInternals.FailureKind, OdooInternals.FailureMessages,
                     OdooInternals.Failure, OdooInternals.XmlRpcFaultClass,
                 })
            type.IsVisible.Should().BeFalse(
                "{0} is O2c classification and no assembly outside OrqentraApi consumes it", type.Name);
    }

    /// <summary>
    /// `OdooXmlRpcFaultException` was public BEFORE O2c and stays public: narrowing a type callers may already
    /// catch is a compatibility change beyond this slice. What O2c must not do is add public surface — so its
    /// constructor and its classification property are internal, and nothing outside the assembly can build one
    /// or read the closed fault class off it.
    /// </summary>
    [Fact]
    public void TheXmlRpcFaultException_KeepsItsTypeVisibility_AndExposesNoNewPublicSurface()
    {
        OdooInternals.XmlRpcFaultException.IsVisible.Should().BeTrue(
            "it was public before O2c and callers may catch it");

        OdooInternals.XmlRpcFaultException.GetConstructors(BindingFlags.Instance | BindingFlags.Public)
            .Should().BeEmpty("O2c must not add a public way to construct one");

        OdooInternals.XmlRpcFaultException
            .GetMembers(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public)
            .Should().NotContain(m => m.Name == "FaultClass",
                "the closed fault class must not be exposed through a public member");
    }

    /// <summary>
    /// THE GENERAL FORM, so leakage cannot appear somewhere nobody thought to check: no EXPORTED type in the
    /// whole assembly may mention one of the internal classification types in a public or protected signature.
    /// The compiler would already refuse most of these; this catches the shapes it would not, and states the
    /// rule where a reviewer can read it.
    /// </summary>
    [Fact]
    public void NoPublicSignatureInTheAssembly_MentionsAnInternalClassificationType()
    {
        var internals = new[]
        {
            OdooInternals.FailureKind, OdooInternals.FailureMessages,
            OdooInternals.Failure, OdooInternals.XmlRpcFaultClass,
        };

        var exported = OdooInternals.Failure.Assembly.GetExportedTypes();
        exported.Should().NotBeEmpty("this test is vacuous if the assembly exports nothing");

        var offenders = new List<string>();

        foreach (var type in exported)
        {
            foreach (var method in type.GetMethods(
                         BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                     .Where(m => m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly))
            {
                if (internals.Contains(method.ReturnType)
                    || method.GetParameters().Any(p => internals.Contains(p.ParameterType)))
                    offenders.Add($"{type.Name}.{method.Name}");
            }

            foreach (var property in type.GetProperties(
                         BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public))
                if (internals.Contains(property.PropertyType))
                    offenders.Add($"{type.Name}.{property.Name}");

            foreach (var field in type.GetFields(
                         BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public))
                if (internals.Contains(field.FieldType))
                    offenders.Add($"{type.Name}.{field.Name}");
        }

        offenders.Should().BeEmpty(
            "an internal classification type reached through a public signature is public in everything but "
            + "name");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // B. XML-RPC — the richest leak in the connector
    // ══════════════════════════════════════════════════════════════════════════

    /// <summary>The fault a hostile or merely broken Odoo can return, carrying a whole traceback.</summary>
    private static string FaultXml(string faultString) => $"""
        <?xml version="1.0"?>
        <methodResponse>
          <fault><value><struct>
            <member><name>faultCode</name><value><int>2</int></value></member>
            <member><name>faultString</name><value><string>{faultString}</string></value></member>
          </struct></value></fault>
        </methodResponse>
        """;

    [Fact]
    public async Task AnXmlRpcAuthFault_ReachesNoSinkWithItsTraceback()
    {
        var rig = new XmlRig(FaultXml(VendorFaultSentinel));
        var client = rig.Client();

        var result = await client.AuthenticateAsync(DbSentinel, UserSentinel, ApiKeySentinel);

        result.Success.Should().BeFalse();
        result.Error.Should().Be(Msg("AuthenticationRejected"));
        AssertClean("the auth result", result.Error);
    }

    [Fact]
    public async Task AnXmlRpcFetchFault_ReachesNoSinkWithItsTraceback()
    {
        var rig = new XmlRig(FaultXml(VendorFaultSentinel));

        var result = await rig.Client().FetchRecordsAsync(
            DbSentinel, 1, ApiKeySentinel, "sale.order", null, ["id"], 10,
            OdooSourceOrder.WriteDateAscIdAsc);

        result.Success.Should().BeFalse();
        AssertClean("the fetch result", result.Error);
    }

    [Fact]
    public async Task AnXmlRpcModelProbeFault_ReachesNoSinkWithItsTraceback()
    {
        var rig = new XmlRig(FaultXml(VendorFaultSentinel));

        var info = await rig.Client().DiscoverModelAsync(DbSentinel, 1, ApiKeySentinel, "res.partner");

        info.AccessError.Should().NotBeNullOrEmpty("the probe still reports that it failed");
        AssertClean("the model probe's access error", info.AccessError);
    }

    /// <summary>
    /// The fault CLASS survives; the fault STRING does not. Losing the classification to sanitize the text
    /// would trade one defect for another — an operator who cannot tell "no such model" from "no permission"
    /// cannot act on either.
    /// </summary>
    [Theory]
    [InlineData("KeyError: 'res.nonexistent'", false)]
    [InlineData("odoo.exceptions.AccessError: You are not allowed to access this document", true)]
    public async Task AModelProbeFault_KeepsItsMeaningWithoutItsWords(string faultString, bool expectAvailable)
    {
        var rig = new XmlRig(FaultXml(faultString));

        var info = await rig.Client().DiscoverModelAsync(DbSentinel, 1, ApiKeySentinel, "res.partner");

        info.Exists.Should().Be(expectAvailable);
        info.AccessError.Should().Be(expectAvailable
            ? Msg("ModelAccessDenied")
            : Msg("ModelNotAvailable"));
        info.AccessError.Should().NotContain("KeyError").And.NotContain("AccessError");
    }

    /// <summary>
    /// STRUCTURAL: the fault exception cannot be handed a faultString. Without this, a future contributor
    /// restoring "pass the message through for debugging" compiles cleanly.
    /// </summary>
    [Fact]
    public void TheXmlRpcFaultException_CannotCarryVendorText()
    {
        foreach (var ctor in OdooInternals.XmlRpcFaultException.GetConstructors(
                     BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            ctor.GetParameters().Should().NotContain(p => p.ParameterType == typeof(string),
                "there must be no constructor a faultString could be passed to");

        OdooInternals.XmlRpcFaultClassNames.Should().NotBeEmpty("this test is vacuous with no fault classes");

        foreach (var faultClass in OdooInternals.XmlRpcFaultClassNames)
            AssertClean("the fault exception message", OdooInternals.NewXmlRpcFault(faultClass).Message);
    }

    /// <summary>
    /// ITEM 11, O2c, §33 — THE XML-RPC REQUEST BODY CONTAINS THE API KEY.
    ///
    /// <c>authenticate(db, user, apiKey, {})</c> puts the credential in the request document, so any future
    /// "log the request when it fails" would be a catastrophic secret leak — far worse than anything O2c is
    /// fixing. The first assertion proves the fixture is REAL (the key genuinely is in the request); the rest
    /// prove that nothing which observes the failure ever sees it.
    /// </summary>
    [Fact]
    public async Task TheXmlRpcRequestBody_HoldsTheApiKey_AndNoFailureSinkEverShowsIt()
    {
        var rig = new XmlRig(FaultXml(VendorFaultSentinel));

        var result = await rig.Client().AuthenticateAsync(DbSentinel, UserSentinel, ApiKeySentinel);

        rig.CapturedRequests.Should().NotBeEmpty();
        rig.CapturedRequests[^1].Should().Contain(ApiKeySentinel,
            "if the key were NOT in the request, this whole test would be vacuous");

        result.Error.Should().NotContain(ApiKeySentinel);
        AssertClean("the auth result after a fault", result.Error);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // C. LEGACY JSON-RPC and JSON-2
    // ══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Legacy JSON-RPC used to lift <c>error.message</c> verbatim. O2c does not read it at all: the PRESENCE of
    /// the error member is the whole classification, so there is nothing to sanitize.
    /// </summary>
    [Fact]
    public async Task ALegacyJsonRpcErrorObject_IsNotReadAtAll()
    {
        var body =
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"code\":200,\"message\":\"" + JsonSafeVendorFaultSentinel +
            "\",\"data\":{\"debug\":\"" + JsonSafeVendorFaultSentinel +
            "\",\"name\":\"odoo.exceptions.AccessError\"}}}";
        var client = new OdooLegacyJsonRpcClient(
            UrlSentinel, new SingleResponseFactory(body, HttpStatusCode.OK, "application/json"),
            OdooHttpDeadlines.Default, OdooResponseLimits.Default);

        var result = await client.FetchRecordsAsync(
            DbSentinel, 1, ApiKeySentinel, "sale.order", null, ["id"], 10,
            OdooSourceOrder.WriteDateAscIdAsc);

        result.Success.Should().BeFalse();
        result.Error.Should().Be(Msg("SourceRequestRefused"));
        AssertClean("the legacy JSON-RPC result", result.Error);
    }

    [Fact]
    public async Task ALegacyJsonRpcModelProbeError_IsNotReadAtAll()
    {
        // TWO answers, because the probe makes two calls: fields_get succeeds so the model is known to EXIST,
        // and only then does the read check come back with an error object. A single canned answer would stop
        // at the first call and prove the wrong branch.
        var fields = "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{\"id\":{},\"name\":{}}}";
        var refused =
            "{\"jsonrpc\":\"2.0\",\"id\":1,\"error\":{\"message\":\"" + JsonSafeVendorFaultSentinel + "\"}}";
        var client = new OdooLegacyJsonRpcClient(
            UrlSentinel, new SequencedResponseFactory(fields, refused),
            OdooHttpDeadlines.Default, OdooResponseLimits.Default);

        var info = await client.DiscoverModelAsync(DbSentinel, 1, ApiKeySentinel, "res.partner");

        info.Exists.Should().BeTrue("fields_get answered, so the model is known to exist");
        info.Accessible.Should().BeFalse("the read check was refused");
        info.AccessError.Should().Be(Msg("ModelAccessDenied"));
        AssertClean("the legacy model probe", info.AccessError);
    }

    /// <summary>
    /// A framework exception is NOT safe because .NET produced it. A JsonException quotes the document it could
    /// not parse, which is the vendor's bytes.
    /// </summary>
    [Fact]
    public async Task AMalformedJsonAnswer_DoesNotQuoteTheDocument()
    {
        var client = new OdooJson2Client(
            UrlSentinel,
            new SingleResponseFactory("{\"broken\": \"" + VendorFaultSentinel + "\"", HttpStatusCode.OK, "application/json"),
            OdooHttpDeadlines.Default, OdooResponseLimits.Default);

        var result = await client.AuthenticateAsync(DbSentinel, UserSentinel, ApiKeySentinel);

        result.Success.Should().BeFalse();
        result.Error.Should().Be(OdooTransportMessages.SourceResponseUnreadable);
        AssertClean("the JSON-2 parser failure", result.Error);
    }

    [Fact]
    public async Task AJson2AuthRefusal_ReportsTheClassificationWithoutTheStatusOrTheBody()
    {
        var client = new OdooJson2Client(
            UrlSentinel,
            new SingleResponseFactory(VendorFaultSentinel, HttpStatusCode.Forbidden, "text/plain"),
            OdooHttpDeadlines.Default, OdooResponseLimits.Default);

        var result = await client.AuthenticateAsync(DbSentinel, UserSentinel, ApiKeySentinel);

        result.Success.Should().BeFalse();
        result.Error.Should().Be(Msg("AuthenticationRejected"));
        result.Error.Should().NotContain("403", "a status number is a log property, not a sentence");
        AssertClean("the JSON-2 auth refusal", result.Error);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // D. TEST CONNECTION — the widest-reaching leak, through the real tester
    // ══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// THE ONE THAT REACHED THREE SINKS AT ONCE. <c>BuildDiagnosticError</c> put the tenant's Odoo URL and two
    /// vendor strings into the Test Connection response, into <c>connectors.last_error</c> — which the
    /// dashboard renders in a tooltip — and, through the sync path's identical call, into
    /// <c>odoo_sync_runs.error_message</c>.
    /// </summary>
    [Fact]
    public async Task AFailedTestConnection_LeaksNothingToTheCallerOrToHealth()
    {
        var health = new InMemoryConnectorRepository();
        await health.CreateAsync(SeedRecord());
        var logs = new CapturingLogger<OdooConnectionTester>();

        var tester = new OdooConnectionTester(
            health,
            new SentinelSecretStore(),
            new FixedClientFactory(new SentinelFailingClient()),
            new NoopHintStore(),
            logs);

        var result = await tester.RunAsync(ConnectorId, OrgId, RuntimeConfig());

        result.Success.Should().BeFalse();
        result.Message.Should().Be(Msg("AuthenticationRejected"),
            "the more specific of the two dialects is chosen, never both concatenated");
        AssertClean("the test-connection message", result.Message);

        var stored = await health.FindAsync(ConnectorId, OrgId);
        AssertClean("connectors.last_error", stored!.Health.LastError?.Message);
        stored.Health.LastError!.Message.Should().Be(Msg("AuthenticationRejected"));

        logs.AssertNoSentinels(AllSentinels);
    }

    /// <summary>
    /// The chooser must keep the ACTIONABLE answer. If one dialect merely could not connect and the other says
    /// the credentials were refused, an operator needs the second.
    /// </summary>
    /// <summary>
    /// The chooser is `internal`, as its predecessor was, and stays that way: it has three production callers
    /// in one assembly and none outside it. These assertions reach it by REFLECTION rather than asking
    /// production to be more visible than production needs — the correction the pre-commit review required.
    /// </summary>
    private static string Choose(string? xmlRpcError, string? json2Error)
        => (string)typeof(OdooConnectionTester)
            .GetMethod("AuthFailureMessage", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [xmlRpcError, json2Error])!;

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    public void TheAuthFailureChooser_FallsBackToUnreachable_WhenNeitherDialectSaidAnything(string? a, string? b)
        => Choose(a, b).Should().Be(Msg("SourceUnreachable"));

    [Fact]
    public void TheAuthFailureChooser_PrefersTheSpecificAnswerOverTheGenericOne()
    {
        Choose(Msg("SourceUnreachable"), Msg("AuthenticationRejected"))
            .Should().Be(Msg("AuthenticationRejected"));

        Choose(Msg("AccessDenied"), Msg("SourceUnreachable"))
            .Should().Be(Msg("AccessDenied"));
    }

    /// <summary>
    /// STRUCTURAL: the chooser has no url parameter, so the removed leak is unexpressible rather than merely
    /// absent. <c>BuildDiagnosticError</c> is gone entirely.
    /// </summary>
    [Fact]
    public void TheAuthFailureChooser_CannotBeGivenAUrl()
    {
        typeof(OdooConnectionTester)
            .GetMethod("BuildDiagnosticError", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
            .Should().BeNull("the URL-bearing diagnostic must not exist at all");

        var chooser = typeof(OdooConnectionTester).GetMethod(
            "AuthFailureMessage", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)!;
        chooser.GetParameters().Should().HaveCount(2,
            "exactly the two dialect answers — nothing to hang a URL on");
        chooser.IsPublic.Should().BeFalse(
            "a production helper is not widened to make a test assertion convenient");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // E. DISCOVERY — snapshot error, per-model access_error, warnings
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AFailedDiscoveryAuth_PersistsNoVendorTextInTheSnapshot()
    {
        var snapshots = new InMemoryOdooDiscoveryRepository();
        var logs = new CapturingLogger<OdooDiscoveryExecutor>();

        var executor = new OdooDiscoveryExecutor(
            new SentinelSecretStore(),
            new FixedClientFactory(new SentinelFailingClient()),
            snapshots, logs);

        var snapshot = await executor.ExecuteAsync(
            ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId),
            RuntimeConfig(), default(OdooDiscoveryRequest), TestEventTypeFences.One);

        snapshot.Status.Should().Be("failed");
        AssertClean("the discovery snapshot error", snapshot.Error);
        logs.AssertNoSentinels(AllSentinels);
    }

    /// <summary>
    /// Per-model <c>access_error</c> is persisted inside the snapshot's sync_plan JSONB and rendered by the
    /// dashboard as a tooltip, and the WARNINGS array beside it is a second public sink that used to prefix the
    /// same vendor string. Both are checked, and so is the plan's whole serialized text.
    /// </summary>
    [Fact]
    public async Task APerModelDiscoveryFailure_LeaksNothingIntoTheSyncPlanOrItsWarnings()
    {
        var snapshots = new InMemoryOdooDiscoveryRepository();
        var logs = new CapturingLogger<OdooDiscoveryExecutor>();

        var executor = new OdooDiscoveryExecutor(
            new SentinelSecretStore(),
            new FixedClientFactory(new SentinelModelProbeClient()),
            snapshots, logs);

        var snapshot = await executor.ExecuteAsync(
            ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId),
            RuntimeConfig(), default(OdooDiscoveryRequest), TestEventTypeFences.One);

        var models = snapshot.SyncPlan!.Domains.SelectMany(d => d.Models).ToList();
        models.Should().NotBeEmpty("this test is vacuous if discovery produced no model rows");
        models.Should().Contain(m => m.AccessError != null,
            "the probe was made to fail, so at least one model must report an access error");

        foreach (var model in models)
        {
            AssertClean($"access_error for {model.Model}", model.AccessError);
            foreach (var warning in model.Warnings) AssertClean("a discovery warning", warning);
        }

        AssertClean("the serialized sync plan",
            System.Text.Json.JsonSerializer.Serialize(snapshot.SyncPlan));
        logs.AssertNoSentinels(AllSentinels);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // E2. THE DURABLE SYNC SINKS — asserted at the REPOSITORY WRITE BOUNDARY
    // ══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// ITEM 11, O2c — `odoo_sync_runs.error_message` IS A PERSISTED, TENANT-READABLE SINK.
    ///
    /// It survives the request, it is returned by `GET /v1/connectors/{connectorId}/sync-history`, and the
    /// dashboard renders it as "Failed: {error_message}". Before O2c it received `BuildDiagnosticError`'s
    /// output: the tenant's Odoo URL and two vendor strings.
    ///
    /// THE WHOLE CHAIN IS REAL, and that is the point of this test. A REAL `OdooXmlRpcClient` parses a REAL
    /// XML-RPC fault document carrying a traceback-shaped sentinel; the REAL `OdooSyncExecutor` resolves the
    /// client, fails to authenticate, and calls the history repository. The assertion reads the EXACT value
    /// that reached `FinishRunAsync` — not a client result, not a DTO, not something inferred from the
    /// executor's return value.
    /// </summary>
    [Fact]
    public async Task TheSyncRunErrorMessage_ReachesTheRepositoryAsAFixedSentence()
    {
        var history = new InMemoryOdooSyncHistoryRepository();
        var health  = new InMemoryConnectorRepository();
        await health.CreateAsync(SeedRecord());
        var logs = new CapturingLogger<OdooSyncExecutor>();

        var faulting = new FaultingClientFactory(FaultXml(VendorFaultSentinel));
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Odoo:IngestUrl"] = InternalIngestSentinel }).Build();

        var executor = new OdooSyncExecutor(
            new SentinelSecretStore(), faulting, history,
            new OdooModelSyncOrchestrator(
                history, new FixedDiscovery(null),
                OdooSyncDispatchHarness.Real(
                    new PoisonBodyIngest(HttpStatusCode.Accepted), InternalIngestSentinel),
                NullLogger<OdooModelSyncOrchestrator>.Instance),
            new InMemoryEventRepository(), new NoopHintStore(), health, logs);

        // H1b: the executor runs only a plan frozen at admission, so a direct caller freezes it first.
        var frozen = await executor.FreezePlanAsync(
            ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId),
            RuntimeConfig(),
            new OdooSyncExecution { Request = new ConnectorSyncRequest { Trigger = ConnectorSyncTrigger.Manual } });
        var result = await executor.ExecuteAsync(
            ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId),
            RuntimeConfig(),
            frozen.Request, TestEventTypeFences.One);

        result.Status.Should().Be("failed");

        // THE DURABLE WRITE ITSELF.
        var finished = history.FinishedRuns.Should().ContainSingle().Subject;
        finished.ErrorMessage.Should().Be(Msg("AuthenticationRejected"));
        AssertClean("odoo_sync_runs.error_message", finished.ErrorMessage);

        // And the two other sinks this same failure feeds.
        AssertClean("the sync result error", result.Error);
        var stored = await health.FindAsync(ConnectorId, OrgId);
        AssertClean("connectors.last_error after a failed sync", stored!.Health.LastError?.Message);
        logs.AssertNoSentinels(AllSentinels);
    }

    /// <summary>
    /// ITEM 11, O2c — `odoo_sync_run_models.error` IS THE SECOND PERSISTED, TENANT-READABLE SINK.
    ///
    /// A REAL `OdooXmlRpcClient` answers the model's cutoff probe with a fault carrying the traceback
    /// sentinel, the REAL orchestrator runs the model to completion, and the assertion reads the EXACT `Error`
    /// on the `OdooSyncRunModel` handed to `SaveModelRunsAsync`. Before O2c this column received
    /// `scanner.Error`, which was whatever .NET or Odoo happened to say.
    /// </summary>
    [Fact]
    public async Task TheSyncRunModelError_ReachesTheRepositoryAsAFixedSentence()
    {
        var history = new InMemoryOdooSyncHistoryRepository();
        var logs    = new CapturingLogger<OdooModelSyncOrchestrator>();

        var orchestrator = new OdooModelSyncOrchestrator(
            history,
            new FixedDiscovery(null),                       // no snapshot: the sale.order fallback path
            // nothing should ever be dispatched; the sentinel base proves no destination reaches a sink
            OdooSyncDispatchHarness.Real(
                new PoisonBodyIngest(HttpStatusCode.Accepted), InternalIngestSentinel),
            logs);

        var faulting = new FaultingClientFactory(FaultXml(VendorFaultSentinel));

        var outcome = await orchestrator.RunAsync(
            syncRunId: Guid.NewGuid(), connectorId: ConnectorId, organizationId: OrgId,
            apiClient: faulting.Create(UrlSentinel, OdooApiMode.XmlRpc),
            uid: 1, apiKey: ApiKeySentinel, db: DbSentinel,
            connectorTimezone: null, dateFormat: null, provenance: ConnectorRequestProvenance.System, TestEventTypeFences.One, ct: default);

        outcome.Models.Should().ContainSingle()
            .Which.Status.Should().Be("failed", "the source refused, so the model made no progress");

        // THE DURABLE WRITE ITSELF.
        var savedModel = history.SavedModelRuns.Should().ContainSingle().Subject;
        savedModel.Error.Should().NotBeNullOrEmpty("this test is vacuous if the model recorded no error");
        AssertClean("odoo_sync_run_models.error", savedModel.Error);
        savedModel.Error.Should().Be(Msg("AccessDenied"),
            "the fault classifies as an access refusal, and that classification survives sanitization");

        foreach (var warning in outcome.Warnings) AssertClean("a model warning", warning);
        logs.AssertNoSentinels(AllSentinels);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // F. BACKFILL — the mandated hotspot
    // ══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// THE STRONGEST FORM OF THE PROOF: the response body is not merely kept out of the message, it is NEVER
    /// READ. The ingest double answers with a stream that throws on the first byte, so any code that decodes the
    /// body — for a snippet, for a log, for anything — fails this test loudly instead of quietly leaking.
    ///
    /// It also pins the O2b semantics that must NOT move: a non-202 writes no republish state, so the record
    /// stays republishable, and exactly one POST is sent per record per execution.
    /// </summary>
    [Fact]
    public async Task ABackfillNonAcknowledgement_NeverReadsTheResponseBody()
    {
        var ingest = new PoisonBodyIngest(HttpStatusCode.BadGateway);
        var rig = new BackfillPrivacyRig { Ingest = ingest };

        var result = await rig.RunAsync();

        ingest.Calls.Should().Be(1, "exactly one dispatch was attempted");
        ingest.BodyWasRead.Should().BeFalse(
            "O2c leaves failureBodyMaxBytes at 0, so the transport returns the status and nothing else");

        var model = result.Models.Should().ContainSingle().Subject;
        model.Error.Should().Be(Msg("IngestNotAcknowledged"));
        AssertClean("the backfill model error", model.Error);
        model.Error.Should().NotContain("502").And.NotContain("HTTP");
        model.FailedRecords.Should().Be(1);

        result.TotalEventsRepublished.Should().Be(0,
            "a non-202 writes no republish state (O2b, unchanged)");
        rig.Logs.AssertNoSentinels(AllSentinels);
    }

    /// <summary>
    /// STRUCTURAL: backfill no longer even HOLDS the cap that used to bound the diagnostic body. The dependency
    /// is gone, so "it cannot surface an internal response body" is a property of the class, not of its flow.
    /// </summary>
    [Fact]
    public void TheBackfillExecutor_NoLongerDependsOnAResponseByteCap()
        => typeof(OdooBackfillExecutor).GetConstructors().Single()
            .GetParameters().Should().NotContain(p => p.ParameterType == typeof(OdooResponseLimits),
                "the only reason it ever held one was the failure-body snippet O2c removed");

    /// <summary>
    /// ITEM 11, O2c, §20 — THE CONFIRMED PATH INTO THE GLOBAL FILTER.
    ///
    /// GlobalExceptionFilter maps InvalidOperationException to 409 CONFLICT and returns its Message verbatim.
    /// The ROUTE SEMANTICS DO NOT MOVE — still that exception, still that status — and the message is now fixed.
    /// </summary>
    [Fact]
    public async Task ABackfillThatCannotAuthenticate_StillThrowsTheSame409_WithAFixedMessage()
    {
        var rig = new BackfillPrivacyRig { Client = new SentinelFailingClient() };

        var act = () => rig.RunAsync();

        var thrown = await act.Should().ThrowAsync<InvalidOperationException>(
            "the status semantics are preserved; only the message content is sanitized");

        // THE EXACT TYPE, not a subclass: GlobalExceptionFilter switches on it, and
        // GlobalExceptionFilterTests.Returns_CorrectStatusAndErrorCode already pins
        // InvalidOperationException -> 409 CONFLICT through the real filter over a real request. Together
        // those two assertions are the whole of "the route still answers 409, with a safe body".
        thrown.Which.GetType().Should().Be<InvalidOperationException>();
        thrown.Which.InnerException.Should().BeNull("an inner exception would travel with it into the filter");
        AssertClean("the exception that becomes a 409 body", thrown.Which.Message);
        thrown.Which.Message.Should().Be(Msg("AuthenticationRejected"));
        rig.Logs.AssertNoSentinels(AllSentinels);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // G. LOGGING — the exception object, not only the template
    // ══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// ITEM 11, O2c — ALL SEVEN exception-object log sites are gone.
    ///
    /// O2c first proposed keeping one: `OdooLegacyAdoptionService`'s narrowly-typed
    /// `catch (CredentialReferenceException)`, on the ground that every current throw of that type is fixed
    /// text or an approved environment segment. The pre-commit review rejected that proof, correctly: the TYPE
    /// exposes `(string)` and `(string, Exception)` constructors, so arbitrary text and an arbitrary inner
    /// exception are structurally possible and `ToString()` prints inners. "Every throw site is safe today" is
    /// a convention; "there is no exception object in the call" is a property.
    /// </summary>
    [Fact]
    public void NoOdooFileLogsAnExceptionObject()
    {
        var root = FindOdooSourceRoot();
        var offenders = Directory
            .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Select(path => (Path.GetFileName(path), Text: File.ReadAllText(path)))
            .Where(f => f.Text.Contains("logger.LogError(ex,", StringComparison.Ordinal)
                     || f.Text.Contains("logger.LogWarning(ex,", StringComparison.Ordinal)
                     || f.Text.Contains("logger.LogInformation(ex,", StringComparison.Ordinal)
                     || f.Text.Contains("logger.LogCritical(ex,", StringComparison.Ordinal))
            .Select(f => f.Item1)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        offenders.Should().BeEmpty(
            "an exception object carries its message, its stack and every inner exception into the log "
            + "however clean the template is, and no Odoo catch can prove what it will receive");
    }

    /// <summary>
    /// No Odoo log template may carry a raw error, a body, a URL, a database, a username or a credential
    /// reference. The properties are named in the template, so the template text is the contract.
    /// </summary>
    [Fact]
    public void NoOdooLogTemplate_NamesAForbiddenProperty()
    {
        string[] forbidden = ["{Error}", "{Body}", "{Url}", "{Uri}", "{Host}", "{Database}",
                              "{Username}", "{CredentialRef}", "{Response}", "{Configuration}", "{Key}"];

        foreach (var path in Directory.EnumerateFiles(FindOdooSourceRoot(), "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(path);
            foreach (var token in forbidden)
                text.Should().NotContain(token,
                    "{0} must not log {1}", Path.GetFileName(path), token);
        }
    }

    /// <summary>
    /// A record identifier belongs in an event payload and in an idempotency preimage, and never in an ordinary
    /// log line — <c>docs/08_SECURITY_RULES.md</c> says so, and the Odoo failure paths used to say otherwise.
    /// </summary>
    [Fact]
    public void NoOdooLogTemplate_CarriesARecordId()
    {
        foreach (var path in Directory.EnumerateFiles(FindOdooSourceRoot(), "*.cs", SearchOption.AllDirectories))
            File.ReadAllText(path).Should().NotContain("{RecordId}",
                "{0} must not put a source record id in a log line", Path.GetFileName(path));
    }

    private static string FindOdooSourceRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(
                dir.FullName, "services", "orqentra-api", "src", "OrqentraApi", "Connectors", "Odoo");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate the Odoo source tree from the test output path.");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // Fixtures
    // ══════════════════════════════════════════════════════════════════════════

    private static OdooRuntimeConfiguration RuntimeConfig() => new()
    {
        Scope    = OdooConfigurationScope.Generic,
        Url      = UrlSentinel,
        Database = DbSentinel,
        Username = UserSentinel,
        ApiMode  = OdooApiMode.Auto,
        CredentialReference = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId),
        ConfigurationRevision      = 1,
        ConfigurationSchemaVersion = OdooConfigurationProvider.CurrentSchemaVersion,
    };

    private static OrqentraApi.Connectors.Models.ConnectorRecord SeedRecord() => new()
    {
        ConnectorId    = ConnectorId,
        OrganizationId = OrgId,
        ConnectorType  = "odoo",
        SourceSystem   = OdooConnectorAdapter.OdooSourceSystem,
        CredentialRef  = CredentialReference.Create("development", Guid.Parse(OrgId), ConnectorId).ToString(),
        Enabled        = true,
    };

    /// <summary>
    /// Builds REAL <see cref="OdooXmlRpcClient"/> instances over a handler that always answers with the same
    /// fault document. Using the real client is deliberate: it makes the durable-boundary tests exercise fault
    /// parsing, classification, the failure catalog and the repository call as one chain, rather than asserting
    /// against a double that was told what to say.
    /// </summary>
    private sealed class FaultingClientFactory(string faultDocument) : IOdooApiClientFactory, IHttpClientFactory
    {
        public IOdooApiClient Create(string baseUrl, string apiMode) =>
            new OdooXmlRpcClient(baseUrl, this, OdooHttpDeadlines.Default, OdooResponseLimits.Default);

        public HttpClient CreateClient(string name) => new(new Handler(faultDocument));

        private sealed class Handler(string body) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage _, CancellationToken __)
                => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "text/xml"),
                });
        }
    }

    /// <summary>An XML-RPC client over a handler that answers one canned document and records every request.</summary>
    private sealed class XmlRig(string response)
    {
        public List<string> CapturedRequests { get; } = [];

        public OdooXmlRpcClient Client() =>
            new(UrlSentinel, new CapturingFactory(this, response), OdooHttpDeadlines.Default,
                OdooResponseLimits.Default);

        private sealed class CapturingFactory(XmlRig owner, string body) : IHttpClientFactory
        {
            public HttpClient CreateClient(string name) => new(new Handler(owner, body));
        }

        private sealed class Handler(XmlRig owner, string body) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken ct)
            {
                if (request.Content is not null)
                {
                    var captured = await request.Content.ReadAsStringAsync(ct);
                    lock (owner.CapturedRequests) owner.CapturedRequests.Add(captured);
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "text/xml"),
                };
            }
        }
    }

    /// <summary>Answers each call in turn, so a probe that makes two calls can be driven through both.</summary>
    private sealed class SequencedResponseFactory(params string[] bodies) : IHttpClientFactory
    {
        private int _index;

        public HttpClient CreateClient(string name)
        {
            var i = Interlocked.Increment(ref _index) - 1;
            return new HttpClient(new Handler(i < bodies.Length ? bodies[i] : bodies[^1]));
        }

        private sealed class Handler(string body) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage _, CancellationToken __)
                => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                });
        }
    }

    private sealed class SingleResponseFactory(string body, HttpStatusCode status, string mediaType)
        : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new Handler(body, status, mediaType));

        private sealed class Handler(string body, HttpStatusCode status, string mediaType) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage _, CancellationToken __)
                => Task.FromResult(new HttpResponseMessage(status)
                {
                    Content = new StringContent(body, Encoding.UTF8, mediaType),
                });
        }
    }

    /// <summary>An ingest answer whose body throws the moment anything tries to read it.</summary>
    private sealed class PoisonBodyIngest(HttpStatusCode status) : IHttpClientFactory
    {
        public int Calls { get; private set; }
        public bool BodyWasRead { get; private set; }

        public HttpClient CreateClient(string name) => new(new Handler(this, status), disposeHandler: false);

        private sealed class Handler(PoisonBodyIngest owner, HttpStatusCode status) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage _, CancellationToken __)
            {
                owner.Calls++;
                return Task.FromResult(new HttpResponseMessage(status)
                {
                    Content = new StreamContent(new PoisonStream(owner)),
                });
            }
        }

        private sealed class PoisonStream(PoisonBodyIngest owner) : Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => 0; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                owner.BodyWasRead = true;
                throw new InvalidOperationException(
                    "The unacknowledged dispatch's response body must never be read (Item 11, O2c).");
            }
        }
    }

    /// <summary>A secret store that hands back the API-key sentinel for any reference.</summary>
    private sealed class SentinelSecretStore : ISecretStore
    {
        public Task StoreSecretAsync(CredentialReference r, string n, string v, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<string?> GetSecretAsync(CredentialReference r, string n, CancellationToken ct = default)
            => Task.FromResult<string?>(ApiKeySentinel);
        public Task<bool> HasSecretAsync(CredentialReference r, string n, CancellationToken ct = default)
            => Task.FromResult(true);
        public Task ApplySecretChangesAsync(
            CredentialReference r, IReadOnlyList<SecretFieldChange> changes, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<IReadOnlySet<string>> GetConfiguredSecretKeysAsync(
            CredentialReference r, CancellationToken ct = default)
            => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal) { "api_key" });
    }

    /// <summary>
    /// A client whose every answer is a catalog sentence, exactly as the real clients now behave. The sentinels
    /// live in its CONFIGURATION, so a leak would have to come from the executor composing a message around it.
    /// </summary>
    private sealed class SentinelFailingClient : IOdooApiClient
    {
        public string ApiMode => OdooApiMode.XmlRpc;

        public Task<OdooAuthResult> AuthenticateAsync(string db, string u, string k, CancellationToken ct = default)
            => Task.FromResult(new OdooAuthResult(false, 0, null, Msg("AuthenticationRejected")));

        public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
            string db, int uid, string k, string model, CancellationToken ct = default)
            => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

        public Task<OdooFetchResult> FetchSaleOrdersAsync(
            string db, int uid, string k, IReadOnlyList<string> f, int limit = 20, CancellationToken ct = default)
            => Task.FromResult(new OdooFetchResult(false, null, Msg("SourceUnreachable")));

        public Task<ModelDiscoveryInfo> DiscoverModelAsync(
            string db, int uid, string k, string model, CancellationToken ct = default)
            => Task.FromResult(new ModelDiscoveryInfo(
                model, false, false, new HashSet<string>(StringComparer.Ordinal),
                Msg("ModelNotAvailable")));

        public Task<OdooContextInfo> GetContextInfoAsync(
            string db, int uid, string k, CancellationToken ct = default)
            => Task.FromResult(new OdooContextInfo(null, null, null));

        public Task<OdooFetchRecordsResult> FetchRecordsAsync(
            string db, int uid, string k, string model, IReadOnlyList<object[]>? d,
            IReadOnlyList<string> f, int limit, string order, CancellationToken ct = default)
            => Task.FromResult(new OdooFetchRecordsResult(false, [], Msg("SourceUnreachable")));
    }

    /// <summary>
    /// Authenticates, then fails every model probe — so discovery reaches its per-model path with a real
    /// snapshot to persist. The probe answer is a catalog sentence, as the real clients now produce.
    /// </summary>
    private sealed class SentinelModelProbeClient : IOdooApiClient
    {
        public string ApiMode => OdooApiMode.XmlRpc;

        public Task<OdooAuthResult> AuthenticateAsync(string db, string u, string k, CancellationToken ct = default)
            => Task.FromResult(new OdooAuthResult(true, 1, "17.0", null));

        public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
            string db, int uid, string k, string model, CancellationToken ct = default)
            => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

        public Task<OdooFetchResult> FetchSaleOrdersAsync(
            string db, int uid, string k, IReadOnlyList<string> f, int limit = 20, CancellationToken ct = default)
            => Task.FromResult(new OdooFetchResult(true, [], null));

        public Task<ModelDiscoveryInfo> DiscoverModelAsync(
            string db, int uid, string k, string model, CancellationToken ct = default)
            => Task.FromResult(new ModelDiscoveryInfo(
                model, true, false, new HashSet<string>(StringComparer.Ordinal),
                Msg("ModelAccessDenied")));

        public Task<OdooContextInfo> GetContextInfoAsync(
            string db, int uid, string k, CancellationToken ct = default)
            => Task.FromResult(new OdooContextInfo(null, null, null));

        public Task<OdooFetchRecordsResult> FetchRecordsAsync(
            string db, int uid, string k, string model, IReadOnlyList<object[]>? d,
            IReadOnlyList<string> f, int limit, string order, CancellationToken ct = default)
            => Task.FromResult(new OdooFetchRecordsResult(true, [], null));
    }

    private sealed class NoopHintStore : IOdooRuntimeHintStore
    {
        public Task<bool> SaveDetectedAsync(
            string organizationId, Guid connectorId, OdooRuntimeConfiguration runtime,
            string apiMode, string? odooVersion, CancellationToken ct = default)
            => Task.FromResult(true);
    }

    /// <summary>Drives the REAL backfill executor over doubles, with every sink captured.</summary>
    private sealed class BackfillPrivacyRig
    {
        public IOdooApiClient Client { get; init; } = new BackfillSourceClient();
        public IHttpClientFactory Ingest { get; init; } = new PoisonBodyIngest(HttpStatusCode.Accepted);
        public CapturingLogger<OdooBackfillExecutor> Logs { get; } = new();

        public async Task<OdooBackfillResult> RunAsync()
        {
            var executor = new OdooBackfillExecutor(
                new SentinelSecretStore(),
                new FixedClientFactory(Client),
                new InMemoryOdooSyncHistoryRepository(),
                new InMemoryEventRepository(),
                // ITEM 11, O3b. The internal destination sentinel moved from Backfill's own configuration
                // key to the generic dispatcher's validated one. The privacy property under test is
                // unchanged: this address must never reach a tenant-visible surface or a log.
                OdooBackfillDispatchHarness.Real(Ingest, ingestBaseUrl: InternalIngestSentinel),
                Logs);

            return await executor.ExecuteAsync(
                ConnectorExecutionContext.ForOrganization(OrgId, ConnectorId),
                RuntimeConfig(),
                new OdooBackfillExecution
                {
                    Mode   = ConnectorBackfillMode.ForceRepublish,
                    DryRun = false,
                    From   = new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero),
                    To     = new DateTimeOffset(2030, 1, 2, 0, 0, 0, TimeSpan.Zero),
                    Plan   = BackfillPlan(),
                }, TestEventTypeFences.One);
        }

        private static OdooBackfillPlan BackfillPlan() => new()
        {
            Models   = ["sale.order"],
            Warnings = [],
            AvailableFieldsByModel = new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
            {
                ["sale.order"] = new HashSet<string>(StringComparer.Ordinal)
                {
                    "id", "name", "state", "date_order", "write_date",
                    "partner_id", "amount_total", "create_date",
                },
            },
        };
    }

    /// <summary>One source record inside the backfill window, so a dispatch actually happens.</summary>
    private sealed class BackfillSourceClient : IOdooApiClient
    {
        public string ApiMode => OdooApiMode.XmlRpc;

        private static Dictionary<string, object?> Row() => new(StringComparer.Ordinal)
        {
            ["id"] = 1, ["name"] = "SO/PRIVACY/1", ["state"] = "sale",
            ["write_date"] = "2030-01-01 10:00:00", ["date_order"] = "2030-01-01 09:00:00",
            ["partner_id"] = new object[] { 10, "Fixture Partner" },
            ["amount_total"] = 10d, ["create_date"] = "2030-01-01 08:00:00",
        };

        public Task<OdooAuthResult> AuthenticateAsync(string db, string u, string k, CancellationToken ct = default)
            => Task.FromResult(new OdooAuthResult(true, 1, "17.0", null));

        public Task<IReadOnlySet<string>> GetAvailableFieldsAsync(
            string db, int uid, string k, string model, CancellationToken ct = default)
            => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));

        public Task<OdooFetchResult> FetchSaleOrdersAsync(
            string db, int uid, string k, IReadOnlyList<string> f, int limit = 20, CancellationToken ct = default)
            => Task.FromResult(new OdooFetchResult(true, [], null));

        public Task<ModelDiscoveryInfo> DiscoverModelAsync(
            string db, int uid, string k, string model, CancellationToken ct = default)
            => Task.FromResult(new ModelDiscoveryInfo(
                model, true, true, new HashSet<string>(StringComparer.Ordinal), null));

        public Task<OdooContextInfo> GetContextInfoAsync(
            string db, int uid, string k, CancellationToken ct = default)
            => Task.FromResult(new OdooContextInfo(null, null, null));

        public Task<OdooFetchRecordsResult> FetchRecordsAsync(
            string db, int uid, string k, string model, IReadOnlyList<object[]>? d,
            IReadOnlyList<string> f, int limit, string order, CancellationToken ct = default)
            => Task.FromResult(new OdooFetchRecordsResult(true, [Row()], null));
    }
}

/// <summary>
/// ITEM 11, O2c — A LOG SINK THAT KEEPS EVERYTHING A LOG SINK WOULD KEEP.
///
/// Adapted from the shape Business Central's discovery tests already use, deliberately WITHOUT promoting it to
/// a shared framework abstraction: O2c is Odoo-local, and a helper that two connectors share is a design
/// decision that belongs to Item 12, not a convenience to reach for here.
///
/// It records the TEMPLATE, the rendered message, every structured property VALUE, every scope value and the
/// EXCEPTION OBJECT — because `LogError(exception, "safe template")` emits the exception's message, stack and
/// inner exceptions no matter how clean the template is.
/// </summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    internal sealed record Entry(
        LogLevel Level, string Template, string Rendered,
        IReadOnlyList<string> PropertyValues, Exception? Exception, IReadOnlyList<string> Scopes);

    private readonly List<Entry> _entries = [];
    private readonly List<string> _scopes = [];

    public IReadOnlyList<Entry> Entries { get { lock (_entries) return [.. _entries]; } }

    public IDisposable BeginScope<TState>(TState state) where TState : notnull
    {
        lock (_scopes) _scopes.Add(state.ToString() ?? string.Empty);
        return new ScopePop(this);
    }

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel level, EventId id, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var template = string.Empty;
        var values = new List<string>();

        if (state is IReadOnlyList<KeyValuePair<string, object?>> pairs)
        {
            foreach (var pair in pairs)
            {
                if (pair.Key == "{OriginalFormat}") template = pair.Value?.ToString() ?? string.Empty;
                else values.Add(pair.Value?.ToString() ?? string.Empty);
            }
        }

        List<string> scopes;
        lock (_scopes) scopes = [.. _scopes];

        lock (_entries)
            _entries.Add(new Entry(
                level, template, formatter(state, exception), values, exception, scopes));
    }

    /// <summary>
    /// Every channel a log record actually carries. A test that checked only the formatter's output would miss
    /// the exception object, which is where the worst leak would be.
    /// </summary>
    public void AssertNoSentinels(IReadOnlyList<string> sentinels)
    {
        foreach (var entry in Entries)
        {
            var surfaces = new List<string> { entry.Template, entry.Rendered };
            surfaces.AddRange(entry.PropertyValues);
            surfaces.AddRange(entry.Scopes);
            if (entry.Exception is { } ex)
            {
                surfaces.Add(ex.Message);
                surfaces.Add(ex.ToString());
                for (var inner = ex.InnerException; inner is not null; inner = inner.InnerException)
                    surfaces.Add(inner.Message);
            }

            foreach (var surface in surfaces)
                foreach (var sentinel in sentinels)
                    surface.Should().NotContain(sentinel,
                        "a log record must not carry the {0} sentinel (template: {1})", sentinel, entry.Template);
        }
    }

    private sealed class ScopePop(CapturingLogger<T> owner) : IDisposable
    {
        public void Dispose()
        {
            lock (owner._scopes)
                if (owner._scopes.Count > 0) owner._scopes.RemoveAt(owner._scopes.Count - 1);
        }
    }
}
