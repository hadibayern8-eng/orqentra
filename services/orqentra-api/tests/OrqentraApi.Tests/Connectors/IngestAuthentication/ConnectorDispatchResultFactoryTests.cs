using System.Reflection;
using FluentAssertions;
using OrqentraApi.Connectors.Framework.Dispatch;

namespace OrqentraApi.Tests.Connectors.IngestAuthentication;

/// <summary>
/// ITEM 12, S5a (frozen D5) — EVERY FACTORY PINS ONE VALID (OUTCOME, CERTAINTY) PAIR.
///
/// The only new factory is the narrow, parameterless <c>ProtocolFailedBeforeSend()</c>. There is no general
/// <c>ProtocolFailed(message, certainty)</c>, the existing <c>ProtocolFailed()</c> is unchanged, the enum
/// order is unchanged, and the <c>default(ConnectorDispatchResult)</c> debt is untouched and still visible.
/// </summary>
public sealed class ConnectorDispatchResultFactoryTests
{
    [Fact]
    public void TheFactorySet_IsExactlyTheReviewedOne()
    {
        typeof(ConnectorDispatchResult)
            .GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(m => m.ReturnType == typeof(ConnectorDispatchResult))
            .Select(m => $"{m.Name}({string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name))})")
            .Should().BeEquivalentTo(
                "Accepted()",
                "PermanentRejected()",
                "TransientFailed(ConnectorDeliveryCertainty)",
                "ProtocolFailed()",
                "ProtocolFailedBeforeSend()",
                // Runtime Event-Type H1c-F3: the ingest fence refusal, a fixed pair like every other factory.
                "FenceRejected()");
    }

    public static TheoryData<string, ConnectorDispatchResult, ConnectorDispatchOutcome, ConnectorDeliveryCertainty> Pairs => new()
    {
        { "Accepted", ConnectorDispatchResult.Accepted(), ConnectorDispatchOutcome.Accepted, ConnectorDeliveryCertainty.Acknowledged },
        { "PermanentRejected", ConnectorDispatchResult.PermanentRejected(), ConnectorDispatchOutcome.PermanentRejected, ConnectorDeliveryCertainty.PossiblyDelivered },
        { "TransientFailed()", ConnectorDispatchResult.TransientFailed(), ConnectorDispatchOutcome.TransientFailed, ConnectorDeliveryCertainty.PossiblyDelivered },
        { "TransientFailed(NotSent)", ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.DefinitelyNotSent), ConnectorDispatchOutcome.TransientFailed, ConnectorDeliveryCertainty.DefinitelyNotSent },
        { "ProtocolFailed", ConnectorDispatchResult.ProtocolFailed(), ConnectorDispatchOutcome.ProtocolFailed, ConnectorDeliveryCertainty.PossiblyDelivered },
        { "ProtocolFailedBeforeSend", ConnectorDispatchResult.ProtocolFailedBeforeSend(), ConnectorDispatchOutcome.ProtocolFailed, ConnectorDeliveryCertainty.DefinitelyNotSent },
        { "FenceRejected", ConnectorDispatchResult.FenceRejected(), ConnectorDispatchOutcome.FenceRejected, ConnectorDeliveryCertainty.DefinitelyNotSent },
    };

    [Theory]
    [MemberData(nameof(Pairs))]
    public void EachFactory_ProducesItsPinnedPair(
        string name, ConnectorDispatchResult result, ConnectorDispatchOutcome outcome, ConnectorDeliveryCertainty certainty)
    {
        result.Outcome.Should().Be(outcome, name);
        result.Certainty.Should().Be(certainty, name);
        result.Message.Should().NotBeNullOrEmpty(name);
    }

    [Fact]
    public void ProtocolFailedBeforeSend_SharesTheProtocolMessage_AndDiffersOnlyInCertainty()
    {
        var before = ConnectorDispatchResult.ProtocolFailedBeforeSend();
        var answered = ConnectorDispatchResult.ProtocolFailed();

        before.Message.Should().Be(ConnectorDispatchMessages.ProtocolFailed);
        answered.Message.Should().Be(ConnectorDispatchMessages.ProtocolFailed);
        before.Outcome.Should().Be(answered.Outcome);
        answered.Certainty.Should().Be(ConnectorDeliveryCertainty.PossiblyDelivered, "an HTTP answer stays conservative");
        before.Certainty.Should().Be(ConnectorDeliveryCertainty.DefinitelyNotSent);
    }

    [Fact]
    public void OnlyTwoFactories_CanProduceDefinitelyNotSent()
    {
        var notSent = new[]
        {
            ("Accepted", ConnectorDispatchResult.Accepted()),
            ("PermanentRejected", ConnectorDispatchResult.PermanentRejected()),
            ("TransientFailed()", ConnectorDispatchResult.TransientFailed()),
            ("TransientFailed(NotSent)", ConnectorDispatchResult.TransientFailed(ConnectorDeliveryCertainty.DefinitelyNotSent)),
            ("ProtocolFailed", ConnectorDispatchResult.ProtocolFailed()),
            ("ProtocolFailedBeforeSend", ConnectorDispatchResult.ProtocolFailedBeforeSend()),
        }.Where(p => p.Item2.Certainty == ConnectorDeliveryCertainty.DefinitelyNotSent).Select(p => p.Item1);

        notSent.Should().BeEquivalentTo("TransientFailed(NotSent)", "ProtocolFailedBeforeSend");
    }

    [Fact]
    public void TheEnums_AndTheDefaultDebt_AreUnchanged()
    {
        // H1c-F3 appended FenceRejected LAST: every existing value keeps its number, and Accepted stays the zero value.
        Enum.GetNames<ConnectorDispatchOutcome>().Should().Equal(
            "Accepted", "PermanentRejected", "TransientFailed", "ProtocolFailed", "FenceRejected");
        ((int)ConnectorDeliveryCertainty.PossiblyDelivered).Should().Be(0);
        ((int)ConnectorDeliveryCertainty.Acknowledged).Should().Be(1);
        ((int)ConnectorDeliveryCertainty.DefinitelyNotSent).Should().Be(2);

        var @default = default(ConnectorDispatchResult);
        @default.Outcome.Should().Be(ConnectorDispatchOutcome.Accepted, "the recorded default-result debt is unchanged");
        @default.Certainty.Should().Be(ConnectorDeliveryCertainty.PossiblyDelivered);
        @default.Message.Should().BeNull();
    }
}
