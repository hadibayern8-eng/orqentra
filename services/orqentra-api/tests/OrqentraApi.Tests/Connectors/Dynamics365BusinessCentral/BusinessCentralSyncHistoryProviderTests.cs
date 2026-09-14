using FluentAssertions;
using OrqentraApi.Connectors.Dynamics365BusinessCentral;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Persistence;
using OrqentraApi.Connectors.Framework.Reads;

namespace OrqentraApi.Tests.Connectors.Dynamics365BusinessCentral;

/// <summary>
/// Business Central S5 — the sync-history read provider.
///
/// It projects the GENERIC run store onto the generic wire contract. The legacy <c>mode</c> field is
/// supplied as a constant rather than stored on every row forever, and <c>configuration_revision</c>
/// stays behind: it is operator provenance, and S5 does not widen a public DTO.
/// </summary>
public sealed class BusinessCentralSyncHistoryProviderTests
{
    private const string Org = "0bcc0000-0000-4000-8000-0000000000a1";
    private static readonly Guid Connector = Guid.Parse("0bcc0000-0000-4000-8000-000000000001");

    private static ConnectorPersistedSyncRun Run(
        ConnectorRunStatus status = ConnectorRunStatus.Success,
        ConnectorSyncTrigger trigger = ConnectorSyncTrigger.Manual,
        int minutesAgo = 0)
        => new()
        {
            SyncRunId = Guid.NewGuid(),
            OrganizationId = Org,
            ConnectorId = Connector,
            Trigger = trigger,
            Status = status,
            StartedAt = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo),
            FinishedAt = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo).AddSeconds(30),
            Counters = new ConnectorRunCounters(7, 5, 1, 1),
            ErrorMessage = null,
            ConfigurationRevision = 11,
        };

    private static (BusinessCentralConnectorHistoryProvider Provider, RecordingSyncStateRepository Store) Build()
    {
        var store = new RecordingSyncStateRepository();
        return (new BusinessCentralConnectorHistoryProvider(store), store);
    }

    private static ConnectorExecutionContext Context(Guid? connectorId = null)
        => ConnectorExecutionContext.ForOrganization(Org, connectorId: connectorId ?? Connector);

    [Fact]
    public void TheProvider_ServesExactlyTheBusinessCentralIdentity()
        => Build().Provider.SourceSystem.Should().Be("dynamics365_business_central");

    [Fact]
    public async Task ARunProjectsOntoTheWireContract_WithModeRealAndNoConfigurationRevision()
    {
        var (provider, store) = Build();
        store.HistoryRows.Add(Run());

        var page = await provider.GetHistoryAsync(Context(), new ConnectorHistoryQuery { Limit = ConnectorHistoryQuery.DefaultLimit });

        var run = page.Items.Should().ContainSingle().Subject;
        run.Mode.Should().Be("real", "every generic run row was produced by real source execution");
        run.Trigger.Should().Be("manual");
        run.Status.Should().Be("success");
        run.RecordsFetched.Should().Be(7);
        run.EventsDispatched.Should().Be(5);
        run.DuplicatesSkipped.Should().Be(1);
        run.FailedRecords.Should().Be(1);

        System.Text.Json.JsonSerializer.Serialize(run).Should().NotContain("configuration_revision");
        typeof(ConnectorSyncRun).GetProperties().Select(p => p.Name)
            .Should().NotContain("ConfigurationRevision",
                "revision is operator provenance; S5 does not widen the public history contract");
    }

    [Theory]
    [InlineData(ConnectorRunStatus.Success, "success")]
    [InlineData(ConnectorRunStatus.PartiallySucceeded, "partial_success")]
    [InlineData(ConnectorRunStatus.Failed, "failed")]
    [InlineData(ConnectorRunStatus.Skipped, "skipped")]
    [InlineData(ConnectorRunStatus.Running, "running")]
    public async Task EveryPersistedStatus_ProjectsOntoItsWireLabel(ConnectorRunStatus status, string expected)
    {
        var (provider, store) = Build();
        store.HistoryRows.Add(Run(status));

        var page = await provider.GetHistoryAsync(Context(), new ConnectorHistoryQuery { Limit = ConnectorHistoryQuery.DefaultLimit });

        page.Items.Single().Status.Should().Be(expected);
    }

    [Fact]
    public async Task NoRuns_IsAnEmptyPage_NotAnError()
    {
        var (provider, _) = Build();

        var page = await provider.GetHistoryAsync(Context(), new ConnectorHistoryQuery { Limit = ConnectorHistoryQuery.DefaultLimit });

        page.Items.Should().BeEmpty();
        page.HasMore.Should().BeFalse();
        page.NextCursor.Should().BeNull();
    }

    [Fact]
    public async Task AFullPage_ReportsHasMore_AndACursorTakenFromTheLastRETURNEDRow()
    {
        var (provider, store) = Build();
        for (var i = 0; i < 5; i++) store.HistoryRows.Add(Run(minutesAgo: i));

        var page = await provider.GetHistoryAsync(Context(), new ConnectorHistoryQuery { Limit = 3 });

        page.Items.Should().HaveCount(3);
        page.HasMore.Should().BeTrue();
        page.NextCursor!.SyncRunId.Should().Be(page.Items[^1].SyncRunId);
        page.NextCursor.StartedAt.Should().Be(page.Items[^1].StartedAt);
    }

    [Fact]
    public async Task AContextWithoutAConnectorId_IsRefused_NeverInferred()
    {
        var (provider, _) = Build();

        var act = () => provider.GetHistoryAsync(
            ConnectorExecutionContext.ForOrganization(Org), new ConnectorHistoryQuery { Limit = ConnectorHistoryQuery.DefaultLimit });

        await act.Should().ThrowAsync<ArgumentException>();
    }
}
