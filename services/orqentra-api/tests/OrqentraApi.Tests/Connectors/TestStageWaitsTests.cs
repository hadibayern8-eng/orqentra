using System;
using System.Threading.Tasks;
using FluentAssertions;
using Xunit.Sdk;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// RUNTIME EVENT-TYPE H1b HANG REGRESSION. A contention test that waits for a run to reach a stage must FAIL — fast,
/// with the reason — when the run is refused early (an admission refusal never reaches the source) or never makes
/// progress. Each case is itself bounded, so a regression to an unbounded wait fails this test instead of hanging the
/// test host.
/// </summary>
[Collection(OrqentraApi.Tests.Connectors.WallClockTimingCollection.Name)]
public sealed class TestStageWaitsTests
{
    private static readonly TimeSpan Guard = TimeSpan.FromSeconds(5);

    [Fact]
    public async Task AnEarlyRefusal_FailsTheWaitWithItsReason_InsteadOfHanging()
    {
        var neverReached = new TaskCompletionSource();
        var refused = Task.FromException(new InvalidOperationException("refused at admission"));

        var wait = TestStageWaits.ReachAsync(neverReached.Task, refused, "inside the executor");
        (await Task.WhenAny(wait, Task.Delay(Guard))).Should().BeSameAs(wait, "the wait must end, not hang");

        var act = () => wait;
        (await act.Should().ThrowAsync<XunitException>()).Which.Message
            .Should().Contain("never reached 'inside the executor'").And.Contain("refused at admission");
    }

    [Fact]
    public async Task ARunThatNeverProgresses_TimesOut_InsteadOfHanging()
    {
        var neverReached = new TaskCompletionSource();
        var neverEnds = new TaskCompletionSource();

        var wait = TestStageWaits.ReachAsync(neverReached.Task, neverEnds.Task, "inside the executor", TimeSpan.FromMilliseconds(200));
        (await Task.WhenAny(wait, Task.Delay(Guard))).Should().BeSameAs(wait, "the bound must fire");

        var act = () => wait;
        (await act.Should().ThrowAsync<XunitException>()).Which.Message.Should().Contain("did not reach");
    }

    [Fact]
    public async Task AReachedStage_Returns()
    {
        var reached = Task.CompletedTask;
        var running = new TaskCompletionSource();

        await TestStageWaits.ReachAsync(reached, running.Task, "inside the executor");
    }
}
