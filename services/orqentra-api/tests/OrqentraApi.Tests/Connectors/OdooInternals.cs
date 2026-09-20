using System.Reflection;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O2c — REACHING THE INTERNAL FAILURE MODEL WITHOUT ASKING PRODUCTION TO BE MORE VISIBLE.
///
/// `OdooFailureKind`, `OdooFailureMessages`, `OdooFailure` and `OdooXmlRpcFaultClass` are INTERNAL to
/// `OrqentraApi`: no assembly outside it consumes them, and a namespace is not an accessibility boundary, so
/// nothing about being used from `Connectors.Odoo.Outbound` and `Connectors.Odoo` ever needed `public`.
///
/// This repository has NO `InternalsVisibleTo` and O2c does not add one. "The test project cannot see it" is a
/// fact about the test project, not a reason to widen a production assembly's API surface — a public member is
/// a promise to every future consumer, and a test is not a consumer worth making promises to.
///
/// So the assertions that genuinely need the catalog — "the sink holds exactly the sentence production would
/// have produced", "every kind resolves to a sentence", "no constant names a value" — read it by REFLECTION.
/// That keeps them comparing against the REAL production constants rather than against copies pasted into the
/// test, which would pass while production drifted. Assertions that do not need the catalog go through the
/// ordinary public operations instead.
/// </summary>
internal static class OdooInternals
{
    private static readonly Assembly Api = typeof(OdooConnectionTester).Assembly;

    private const BindingFlags AnyStatic   = BindingFlags.Static   | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static Type Resolve(string fullName) =>
        Api.GetType(fullName, throwOnError: true)!;

    internal static readonly Type FailureKind =
        Resolve("OrqentraApi.Connectors.Odoo.Outbound.OdooFailureKind");

    internal static readonly Type FailureMessages =
        Resolve("OrqentraApi.Connectors.Odoo.Outbound.OdooFailureMessages");

    internal static readonly Type Failure =
        Resolve("OrqentraApi.Connectors.Odoo.Outbound.OdooFailure");

    internal static readonly Type XmlRpcFaultClass =
        Resolve("OrqentraApi.Connectors.Odoo.OdooXmlRpcFaultClass");

    internal static readonly Type XmlRpcFaultException =
        Resolve("OrqentraApi.Connectors.Odoo.OdooXmlRpcFaultException");

    /// <summary>The EXACT production sentence behind a named catalog constant.</summary>
    internal static string Message(string constantName)
    {
        var field = FailureMessages.GetField(constantName, AnyStatic)
            ?? throw new InvalidOperationException(
                $"OdooFailureMessages has no constant named '{constantName}'.");
        return (string)field.GetRawConstantValue()!;
    }

    /// <summary>Every failure kind, by name — so a new one is covered the moment it exists.</summary>
    internal static IReadOnlyList<string> KindNames => Enum.GetNames(FailureKind);

    internal static string MessageForKind(string kindName) =>
        (string)FailureMessages.GetMethod("For", AnyStatic)!
            .Invoke(null, [Enum.Parse(FailureKind, kindName)])!;

    /// <summary>The kind NAME and sentence production's own classifier produces for an exception.</summary>
    internal static (string Kind, string Message) Classify(Exception exception)
    {
        var failure = Failure.GetMethod("FromException", AnyStatic)!.Invoke(null, [exception])!;
        return (KindNameOf(failure), MessageOf(failure));
    }

    internal static (string Kind, string Message) OfKind(string kindName)
    {
        var failure = Failure.GetMethod("Of", AnyStatic)!
            .Invoke(null, [Enum.Parse(FailureKind, kindName)])!;
        return (KindNameOf(failure), MessageOf(failure));
    }

    private static string KindNameOf(object failure) =>
        Failure.GetProperty("Kind", AnyInstance)!.GetValue(failure)!.ToString()!;

    private static string MessageOf(object failure) =>
        (string)Failure.GetProperty("Message", AnyInstance)!.GetValue(failure)!;

    /// <summary>Constructs the fault exception through its INTERNAL constructor, as production does.</summary>
    internal static Exception NewXmlRpcFault(string faultClassName) =>
        (Exception)Activator.CreateInstance(
            XmlRpcFaultException,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
            binder: null,
            args: [Enum.Parse(XmlRpcFaultClass, faultClassName)],
            culture: null)!;

    internal static IReadOnlyList<string> XmlRpcFaultClassNames => Enum.GetNames(XmlRpcFaultClass);
}
