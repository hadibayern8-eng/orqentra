using FluentAssertions;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Reads;
using OrqentraApi.Connectors.Odoo;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Phase C+1-C1 — <see cref="OdooConnectorHistoryProvider"/>'s pagination ARITHMETIC (has_more,
/// cursor derivation, trimming to the requested limit) exercised against a fake
/// <see cref="IOdooSyncHistoryRepository"/> that returns canned rows.
///
/// This deliberately fakes only the DATA SOURCE, never the page result itself — the has_more/cursor
/// computation under test lives entirely inside the provider and runs for real here. The SQL
/// ordering/keyset predicate that produces those rows in production is proven separately against
/// real PostgreSQL (see RealRlsHarnessTests), since a fake repository cannot prove anything about
/// real SQL correctness.
///
/// All fixtures use distinct StartedAt values per row — the same-timestamp tiebreak is a SQL/real-
/// database concern (see InMemoryOdooSyncHistoryRepository.GetHistoryPageAsync's own doc comment on
/// why Guid comparison cannot stand in for PostgreSQL's byte-order UUID comparison here).
/// </summary>
public sealed class OdooConnectorHistoryProviderTests
{
    private static readonly Guid ConnectorId = new("11111111-0000-4000-8000-000000000001");
    private const string OrganizationId = "00000000-0000-0000-0000-000000000001";
    private static readonly DateTimeOffset Epoch = DateTimeOffset.Parse("2026-01-01T00:00:00Z");

    private static OdooSyncRun Run(int minutesBeforeEpoch, Guid syncRunId) => new(
        SyncRunId: syncRunId,
        ConnectorId: ConnectorId,
        OrganizationId: OrganizationId,
        Mode: "incremental",
        Trigger: "manual",
        StartedAt: Epoch.AddMinutes(-minutesBeforeEpoch),
        FinishedAt: Epoch.AddMinutes(-minutesBeforeEpoch).AddSeconds(30),
        Status: "success",
        RecordsFetched: 1,
        EventsDispatched: 1,
        DuplicatesSkipped: 0,
        FailedRecords: 0,
        ErrorMessage: null);

    private static (OdooConnectorHistoryProvider Provider, InMemoryOdooSyncHistoryRepository Repo) Build()
    {
        var repo = new InMemoryOdooSyncHistoryRepository();
        return (new OdooConnectorHistoryProvider(repo), repo);
    }

    private static ConnectorExecutionContext Context()
        => ConnectorExecutionContext.ForOrganization(OrganizationId, connectorId: ConnectorId);

    // ── SourceSystem identity ──────────────────────────────────────────────────

    [Fact]
    public void SourceSystem_IsExactlyTheOdooCanonicalIdentity()
    {
        var (provider, _) = Build();
        provider.SourceSystem.Should().Be(OdooConnectorAdapter.OdooSourceSystem);
        provider.SourceSystem.Should().Be("odoo");
    }

    // ── A. no history ──────────────────────────────────────────────────────────

    [Fact]
    public async Task NoHistory_ReturnsEmptyFirstPage()
    {
        var (provider, _) = Build();

        var page = await provider.GetHistoryAsync(
            Context(), new ConnectorHistoryQuery { Limit = 20 });

        page.Items.Should().BeEmpty();
        page.HasMore.Should().BeFalse();
        page.NextCursor.Should().BeNull();
    }

    // ── B. fewer than the requested limit ─────────────────────────────────────

    [Fact]
    public async Task FewerRowsThanLimit_HasMoreFalse_CursorNull()
    {
        var (provider, repo) = Build();
        for (var i = 0; i < 3; i++) repo.SeedRun(Run(i, Guid.NewGuid()));

        var page = await provider.GetHistoryAsync(
            Context(), new ConnectorHistoryQuery { Limit = 20 });

        page.Items.Should().HaveCount(3);
        page.HasMore.Should().BeFalse();
        page.NextCursor.Should().BeNull();
    }

    // ── C. exactly the requested limit ────────────────────────────────────────

    [Fact]
    public async Task ExactlyLimitRows_HasMoreFalse_CursorNull()
    {
        var (provider, repo) = Build();
        for (var i = 0; i < 5; i++) repo.SeedRun(Run(i, Guid.NewGuid()));

        var page = await provider.GetHistoryAsync(
            Context(), new ConnectorHistoryQuery { Limit = 5 });

        page.Items.Should().HaveCount(5);
        page.HasMore.Should().BeFalse();
        page.NextCursor.Should().BeNull();
    }

    // ── D. limit + 1 rows ──────────────────────────────────────────────────────

    [Fact]
    public async Task LimitPlusOneRows_ReturnsExactlyLimit_HasMoreTrue_CursorNonNull()
    {
        var (provider, repo) = Build();
        for (var i = 0; i < 6; i++) repo.SeedRun(Run(i, Guid.NewGuid()));

        var page = await provider.GetHistoryAsync(
            Context(), new ConnectorHistoryQuery { Limit = 5 });

        page.Items.Should().HaveCount(5);
        page.HasMore.Should().BeTrue();
        page.NextCursor.Should().NotBeNull();
    }

    // ── E/F. second page begins strictly after the first page's final row; final page terminates ──

    [Fact]
    public async Task SecondPage_BeginsStrictlyAfterFirstPagesFinalRow_AndFinalPageTerminates()
    {
        var (provider, repo) = Build();
        var ids = Enumerable.Range(0, 7).Select(_ => Guid.NewGuid()).ToArray();
        for (var i = 0; i < 7; i++) repo.SeedRun(Run(i, ids[i]));

        var firstPage = await provider.GetHistoryAsync(
            Context(), new ConnectorHistoryQuery { Limit = 3 });

        firstPage.Items.Should().HaveCount(3);
        firstPage.HasMore.Should().BeTrue();
        // Newest first: minutesBeforeEpoch 0,1,2 (ids[0..2]).
        firstPage.Items.Select(i => i.SyncRunId).Should().Equal(ids[0], ids[1], ids[2]);

        var secondPage = await provider.GetHistoryAsync(
            Context(), new ConnectorHistoryQuery { Limit = 3, Cursor = firstPage.NextCursor });

        secondPage.Items.Should().HaveCount(3);
        secondPage.HasMore.Should().BeTrue();
        secondPage.Items.Select(i => i.SyncRunId).Should().Equal(ids[3], ids[4], ids[5]);

        var thirdPage = await provider.GetHistoryAsync(
            Context(), new ConnectorHistoryQuery { Limit = 3, Cursor = secondPage.NextCursor });

        thirdPage.Items.Should().HaveCount(1);
        thirdPage.Items.Select(i => i.SyncRunId).Should().Equal(ids[6]);
        thirdPage.HasMore.Should().BeFalse();
        thirdPage.NextCursor.Should().BeNull();

        // No row skipped, none duplicated, across all three pages combined.
        firstPage.Items.Concat(secondPage.Items).Concat(thirdPage.Items)
            .Select(i => i.SyncRunId).Should().BeEquivalentTo(ids, o => o.WithStrictOrdering());
    }

    // ── H/I. custom limits ─────────────────────────────────────────────────────

    [Fact]
    public async Task CustomLimit_One_ReturnsAtMostOneRow()
    {
        var (provider, repo) = Build();
        for (var i = 0; i < 3; i++) repo.SeedRun(Run(i, Guid.NewGuid()));

        var page = await provider.GetHistoryAsync(
            Context(), new ConnectorHistoryQuery { Limit = 1 });

        page.Items.Should().HaveCount(1);
        page.HasMore.Should().BeTrue();
    }

    [Fact]
    public async Task CustomLimit_OneHundred_IsHonoured()
    {
        var (provider, repo) = Build();
        for (var i = 0; i < 10; i++) repo.SeedRun(Run(i, Guid.NewGuid()));

        var page = await provider.GetHistoryAsync(
            Context(), new ConnectorHistoryQuery { Limit = 100 });

        page.Items.Should().HaveCount(10);
        page.HasMore.Should().BeFalse();
    }

    // ── P. total is always null ────────────────────────────────────────────────
    // (ConnectorHistoryPage carries no Total field at all — the absence itself is the proof; see
    // ConnectorHistoryContracts.cs. The controller-level pagination.total assertion lives in
    // ConnectorReadControllerTests.)

    // ── Mapping fidelity ───────────────────────────────────────────────────────

    [Fact]
    public async Task ReturnedItems_AreFieldForFieldTheSourceOdooSyncRun()
    {
        var (provider, repo) = Build();
        var runId = Guid.NewGuid();
        var seeded = Run(0, runId) with { ErrorMessage = "boom", Status = "failed", FailedRecords = 2 };
        repo.SeedRun(seeded);

        var page = await provider.GetHistoryAsync(
            Context(), new ConnectorHistoryQuery { Limit = 20 });

        var item = page.Items.Should().ContainSingle().Subject;
        item.SyncRunId.Should().Be(seeded.SyncRunId);
        item.ConnectorId.Should().Be(seeded.ConnectorId);
        item.OrganizationId.Should().Be(seeded.OrganizationId);
        item.Mode.Should().Be(seeded.Mode);
        item.Trigger.Should().Be(seeded.Trigger);
        item.StartedAt.Should().Be(seeded.StartedAt);
        item.FinishedAt.Should().Be(seeded.FinishedAt);
        item.Status.Should().Be(seeded.Status);
        item.RecordsFetched.Should().Be(seeded.RecordsFetched);
        item.EventsDispatched.Should().Be(seeded.EventsDispatched);
        item.DuplicatesSkipped.Should().Be(seeded.DuplicatesSkipped);
        item.FailedRecords.Should().Be(seeded.FailedRecords);
        item.ErrorMessage.Should().Be(seeded.ErrorMessage);
    }

    // ── Multi-instance isolation at the provider level ────────────────────────

    [Fact]
    public async Task DifferentConnectorId_InTheSameOrganization_NeverSeesAnotherInstancesHistory()
    {
        var repo = new InMemoryOdooSyncHistoryRepository();
        var connector1 = ConnectorId;
        var connector2 = new Guid("22222222-0000-4000-8000-000000000002");

        repo.SeedRun(Run(0, Guid.NewGuid()) with { ConnectorId = connector1 });
        repo.SeedRun(Run(0, Guid.NewGuid()) with { ConnectorId = connector2 });

        var provider = new OdooConnectorHistoryProvider(repo);

        var page1 = await provider.GetHistoryAsync(
            ConnectorExecutionContext.ForOrganization(OrganizationId, connectorId: connector1),
            new ConnectorHistoryQuery { Limit = 20 });
        var page2 = await provider.GetHistoryAsync(
            ConnectorExecutionContext.ForOrganization(OrganizationId, connectorId: connector2),
            new ConnectorHistoryQuery { Limit = 20 });

        page1.Items.Should().ContainSingle().Which.ConnectorId.Should().Be(connector1);
        page2.Items.Should().ContainSingle().Which.ConnectorId.Should().Be(connector2);
    }

    // ── Precondition guard ─────────────────────────────────────────────────────

    [Fact]
    public async Task NullConnectorIdOnContext_ThrowsRatherThanInferringASoleInstance()
    {
        var (provider, _) = Build();
        var contextWithNoConnector = ConnectorExecutionContext.ForOrganization(OrganizationId);

        var act = async () => await provider.GetHistoryAsync(
            contextWithNoConnector, new ConnectorHistoryQuery { Limit = 20 });

        await act.Should().ThrowAsync<ArgumentException>();
    }

    // ── No external system contact ─────────────────────────────────────────────

    [Fact]
    public void Provider_DeclaresNoDependencyOnVaultOdooApiOrIngest()
    {
        // Structural proof: the only constructor dependency is the history repository interface —
        // there is no IOdooApiClientFactory, ISecretStore, or event/Kafka dependency to even call.
        var ctor = typeof(OdooConnectorHistoryProvider).GetConstructors().Should().ContainSingle().Subject;
        var paramTypes = ctor.GetParameters().Select(p => p.ParameterType.Name).ToArray();

        paramTypes.Should().Equal("IOdooSyncHistoryRepository");
    }
}
