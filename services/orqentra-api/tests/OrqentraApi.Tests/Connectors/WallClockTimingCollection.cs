namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// The test classes whose outcome rests on a real wall-clock race: they drive the PRODUCTION Business Central / Odoo
/// HTTP pipeline (real <c>CancelAfter</c> deadlines) against a scripted handler, or a bounded wait must end within a
/// fixed safety window.
///
/// <para>
/// WHY NON-PARALLEL. Run alone, each of these passes every time. In the parallel aggregate, the other
/// collections saturate the CPU and thread pool, so a 200 ms deadline's continuation — or a scripted handler's
/// reply — can be scheduled seconds late: the safety window then loses the race, or the "timed out" path wins
/// over the scripted response. That was the first H1 closeout's second blocker. xUnit runs a
/// <c>DisableParallelization</c> collection AFTER every parallel collection, by itself, so these timers are judged
/// against an unloaded scheduler — while every deadline, safety window and assertion stays exactly as written.
/// </para>
///
/// <para>
/// This is deliberately NOT the <c>EnvironmentSensitive</c> collection (which serializes process-environment
/// mutation) and deliberately NOT assembly-wide. Membership is DERIVED by <c>WallClockTimingCollectionGuardTests</c>:
/// exactly the test classes that construct a production Business Central or Odoo HTTP client or wait through
/// <c>TestStageWaits.ReachAsync</c>. A new real-timer class that forgets the attribute fails that guard.
/// </para>
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class WallClockTimingCollection
{
    public const string Name = "WallClockTiming";
}
