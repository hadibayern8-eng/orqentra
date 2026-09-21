using System.Reflection;
using OrqentraApi.Connectors.Framework.Dispatch;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// ITEM 11, O3a — REACHING THE INTERNAL DISPATCH MEMBERS WITHOUT ASKING PRODUCTION TO BE MORE VISIBLE.
///
/// <c>ConnectorRawEvent.EventTimeWire</c>, <c>ConnectorDispatchCanceledException</c> and
/// <c>ConnectorEventTimeWire</c> are INTERNAL to <c>OrqentraApi</c>. No assembly outside it consumes them:
/// the connectors that will use them in O3b/O3c live in the same assembly, and an external caller of
/// <c>DispatchAsync</c> keeps catching the public <see cref="OperationCanceledException"/> base exactly as
/// before.
///
/// THIS REPOSITORY HAS NO <c>InternalsVisibleTo</c> AND O3a DOES NOT ADD ONE — the same rule O2c settled for
/// the Odoo failure catalog (see <c>OdooInternals</c>). "The test project cannot see it" is a fact about the
/// test project, not a reason to widen a production assembly's API surface: a public member is a promise to
/// every future consumer, and a test is not a consumer worth making one to.
///
/// So the assertions that genuinely need these members reach them by REFLECTION, which also keeps them
/// comparing against the REAL production members rather than against copies that would pass while production
/// drifted. Everything else — outcomes, certainty on a result, messages — is public contract and is asserted
/// directly.
/// </summary>
internal static class ConnectorDispatchInternals
{
    private static readonly Assembly Api = typeof(ConnectorRawEventDispatcher).Assembly;

    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags AnyStatic   = BindingFlags.Static   | BindingFlags.Public | BindingFlags.NonPublic;

    internal static readonly Type CanceledException =
        Api.GetType("OrqentraApi.Connectors.Framework.Dispatch.ConnectorDispatchCanceledException", true)!;

    internal static readonly Type EventTimeWireValidator =
        Api.GetType("OrqentraApi.Connectors.Framework.Dispatch.ConnectorEventTimeWire", true)!;

    /// <summary>
    /// Sets the internal <c>EventTimeWire</c> on an already-constructed event. The property is init-only,
    /// which reflection may still set — the modreq that stops the C# compiler is not a runtime barrier.
    /// </summary>
    internal static ConnectorRawEvent WithWire(this ConnectorRawEvent rawEvent, string? wire)
    {
        typeof(ConnectorRawEvent)
            .GetProperty("EventTimeWire", AnyInstance)!
            .SetValue(rawEvent, wire);

        return rawEvent;
    }

    /// <summary>True when the thrown cancellation is the dispatcher's own certainty-carrying type.</summary>
    internal static bool IsDispatchCancellation(this Exception exception)
        => CanceledException.IsInstanceOfType(exception);

    /// <summary>The delivery certainty carried by a dispatch cancellation.</summary>
    internal static ConnectorDeliveryCertainty CertaintyOf(this Exception exception)
        => (ConnectorDeliveryCertainty)CanceledException
            .GetProperty("Certainty", AnyInstance)!
            .GetValue(exception)!;

    /// <summary>
    /// Invokes the real wire validator, unwrapping the reflection wrapper so a test asserts the production
    /// exception rather than <see cref="TargetInvocationException"/>.
    /// </summary>
    internal static string ValidateWire(string wire, DateTimeOffset eventTime)
    {
        try
        {
            return (string)EventTimeWireValidator
                .GetMethod("Validate", AnyStatic)!
                .Invoke(null, [wire, eventTime])!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            throw ex.InnerException;
        }
    }
}
