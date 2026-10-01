using OrqentraApi.Connectors.Framework.EventTypeFence;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// RUNTIME EVENT-TYPE H1c-F3 - fences for tests that drive an executor or the dispatcher directly. Production builds a
/// fence only from the persisted ownership row; a test stands in for that row with an explicit generation.
/// </summary>
public static class TestEventTypeFences
{
    /// <summary>The epoch generation every V042-backfilled or newly inserted connector starts at.</summary>
    public static ConnectorEventTypeFence One { get; } = ConnectorEventTypeFence.FromPersisted(1);

    public static ConnectorEventTypeFence Of(long generation) => ConnectorEventTypeFence.FromPersisted(generation);
}
