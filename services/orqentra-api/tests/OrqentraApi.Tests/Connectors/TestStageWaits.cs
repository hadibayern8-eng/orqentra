using System;
using System.Threading.Tasks;
using Xunit.Sdk;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// BOUNDED waits for a test that holds a run open at a specific stage (inside the source client, inside a dispatch).
///
/// <para>
/// WHY THIS EXISTS (Runtime Event-Type H1b). Contention tests used to <c>await entered.Task</c> with no bound. When
/// H1b began refusing an under-declared connector at admission, the run never reached the source, the stage signal
/// never fired, and the WHOLE test host hung — stalling the aggregate. A run that ends (or throws) before the stage,
/// or a stage that is never reached, must now FAIL the test with the reason, never wait forever.
/// </para>
///
/// The timeout is test safety only; it changes no production behaviour.
/// </summary>
public static class TestStageWaits
{
    /// <summary>The default bound: generous for a local in-memory rig, small enough not to stall an aggregate.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Returns once <paramref name="stage"/> completes. Fails — with the run's own exception when it has one — if
    /// <paramref name="run"/> finishes first, or if neither happens within <paramref name="timeout"/>.
    /// </summary>
    public static async Task ReachAsync(Task stage, Task run, string stageName, TimeSpan? timeout = null)
    {
        var bound = Task.Delay(timeout ?? DefaultTimeout);
        var first = await Task.WhenAny(stage, run, bound);

        if (first == stage)
        {
            await stage;
            return;
        }

        if (first == run)
        {
            var reason = run.IsFaulted
                ? $"it threw {run.Exception!.GetBaseException().GetType().Name}: {run.Exception.GetBaseException().Message}"
                : run.IsCanceled ? "it was cancelled" : "it completed";
            throw new XunitException(
                $"The run never reached '{stageName}': {reason} first. An early admission refusal (or any other early "
                + "exit) must fail this test, not hang it.");
        }

        throw new XunitException(
            $"The run did not reach '{stageName}' within {(timeout ?? DefaultTimeout).TotalSeconds:0.#}s and did not finish.");
    }
}
