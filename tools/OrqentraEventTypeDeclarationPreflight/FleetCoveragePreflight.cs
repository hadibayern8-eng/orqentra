using Npgsql;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Framework.EventTypeCoverage;

namespace OrqentraTools.EventTypeDeclarationPreflight;

/// <summary>
/// RUNTIME EVENT-TYPE H1d — the FLEET COVERAGE PREFLIGHT: for every connector row, would a normal run admitted NOW be
/// covered by its stored declaration (<c>ProducibleEventTypes(current normal plan) ⊆ DeclaredEventTypes</c>)?
///
/// <para>
/// ONE SNAPSHOT, READ ONLY. One connection, one <c>REPEATABLE READ</c> transaction made <c>READ ONLY</c> by
/// <see cref="PostgresDeclarationReader.BeginReadOnlyTransactionAsync"/>. The connector rows AND every plan input
/// (each Odoo connector's latest discovery snapshot) are read inside it, so the declaration and the plan are one
/// database instant. Fleet identity only: a restricted, RLS-scoped identity is refused (it would see zero rows and
/// report a false pass).
/// </para>
///
/// <para>
/// NO SECOND AUTHORITY. The declaration status is the existing <see cref="DeclarationClassifier"/>; the plan is the
/// PRODUCTION <see cref="IConnectorCurrentPlanCoverageSource"/> for the persisted source system, bound to this
/// transaction (<see cref="ConnectorCurrentPlanReadOnlyScan"/>); coverage is <see cref="EventTypeCoverageAuthority"/>
/// over <see cref="StrictEventTypeDeclaration"/>. This file holds no event-type identifier and names no source system.
/// No Vault, vendor, discovery, run, dispatch or Kafka call exists on this path, and there is no repair.
/// </para>
/// </summary>
public static class FleetCoveragePreflight
{
    /// <summary>
    /// The coverage inputs and nothing else. credential_ref, ues_mapping, health, sync state and the fence are never
    /// selected. configuration is selected only because a plan source may derive the plan from it (Business Central
    /// stream toggles); it is never printed.
    /// </summary>
    public const string SelectCoverageInputsSql =
        "SELECT id, organization_id, source_system, enabled, event_type_definitions::text, configuration::text " +
        "FROM connectors ORDER BY organization_id, id";

    /// <summary>The production plan sources bound to the scan transaction. Tests may substitute.</summary>
    public delegate IConnectorCurrentPlanCoverageSourceResolver PlanSourceFactory(
        NpgsqlConnection connection, NpgsqlTransaction transaction);

    public static readonly PlanSourceFactory ProductionPlanSources = ConnectorCurrentPlanReadOnlyScan.Sources;

    public static async Task<IReadOnlyList<CoverageRow>> ScanFleetAsync(
        string connectionString, DeclarationClassifier classifier, PlanSourceFactory planSources,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(classifier);
        ArgumentNullException.ThrowIfNull(planSources);

        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await PostgresDeclarationReader.BeginReadOnlyTransactionAsync(connection, ct);

        if (!await PostgresDeclarationReader.IsPrivilegedAsync(connection, transaction, ct))
        {
            throw new PreflightConfigurationException(
                "Fleet coverage mode requires an operator identity that bypasses Row-Level Security. A restricted " +
                "identity would see no rows and report a false all-COVERED result.");
        }

        var inputs = new List<StoredCoverageInput>();
        await using (var cmd = new NpgsqlCommand(SelectCoverageInputsSql, connection, transaction))
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                inputs.Add(new StoredCoverageInput(
                    reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetBoolean(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5)));
            }
        }

        var sources = planSources(connection, transaction);
        var rows = new List<CoverageRow>(inputs.Count);
        foreach (var input in inputs)
            rows.Add(await EvaluateAsync(input, classifier, sources, ct));

        // Nothing was written; ending the read-only transaction explicitly keeps the snapshot's lifetime obvious.
        await transaction.RollbackAsync(ct);
        return rows;
    }

    /// <summary>
    /// One row. Precedence, frozen: UnknownAdapter, DeclarationUnusable, PlanUndeterminable, CoverageIncomplete, Covered.
    /// A declaration that is not VALID is never evaluated — and so never COVERED.
    /// </summary>
    public static async Task<CoverageRow> EvaluateAsync(
        StoredCoverageInput input, DeclarationClassifier classifier,
        IConnectorCurrentPlanCoverageSourceResolver planSources, CancellationToken ct = default)
    {
        var declaration = classifier.Classify(input.SourceSystem, input.EventTypeDefinitionsJson);

        CoverageRow Row(CoverageStatus status, int? producible = null, IReadOnlyList<string>? missing = null) => new(
            input.ConnectorId, input.OrganizationId, input.SourceSystem, input.Enabled,
            declaration.Status, declaration.Entries, status, producible, missing ?? []);

        if (declaration.Status == DeclarationStatus.UnknownAdapter)
            return Row(CoverageStatus.UnknownAdapter);
        if (declaration.Status != DeclarationStatus.Valid)
            return Row(CoverageStatus.DeclarationUnusable);

        // A registered adapter without a plan source has no derivable plan. The composition guard makes this
        // unreachable in production; if it ever happens it fails the gate rather than passing silently.
        if (!planSources.TryResolve(input.SourceSystem, out var source) || source is null)
            return Row(CoverageStatus.PlanUndeterminable);

        ConnectorConfigurationDocument configuration;
        try
        {
            configuration = ConnectorConfigurationJson.Deserialize(input.ConfigurationJson);
        }
        catch (ConnectorConfigurationValidationException)
        {
            // Unreadable stored configuration: no plan can be derived from it (and no run could be admitted on it).
            return Row(CoverageStatus.PlanUndeterminable);
        }

        var plan = await source.ObserveCurrentNormalPlanAsync(new ConnectorCurrentPlanFacts
        {
            OrganizationId = input.OrganizationId.ToString(),
            ConnectorId = input.ConnectorId,
            SourceSystem = input.SourceSystem,
            Configuration = configuration,
        }, ct);

        var result = EventTypeCoverageAuthority.Evaluate(
            StrictEventTypeDeclaration.Parse(input.EventTypeDefinitionsJson), plan.Producible);
        var producibleCount = plan.Producible.EventTypes?.Count;

        return result.Outcome switch
        {
            EventTypeCoverageOutcome.Covered => Row(CoverageStatus.Covered, producibleCount),
            EventTypeCoverageOutcome.MissingDeclarationTypes => Row(CoverageStatus.CoverageIncomplete, producibleCount,
                result.MissingEventTypes.Order(StringComparer.Ordinal).ToArray()),
            EventTypeCoverageOutcome.UnusableDeclaration => Row(CoverageStatus.DeclarationUnusable),
            EventTypeCoverageOutcome.UnableToDetermineCoverage => Row(CoverageStatus.PlanUndeterminable),
            _ => throw new ArgumentOutOfRangeException(nameof(result), result.Outcome, null),
        };
    }

    /// <summary>Only COVERED passes; zero rows pass (the tool's existing policy).</summary>
    public static int ExitCodeFor(IReadOnlyCollection<CoverageRow> rows)
        => rows.All(r => r.CoverageStatus == CoverageStatus.Covered)
            ? PreflightCommand.ExitAllValid
            : PreflightCommand.ExitNonValidFound;

    /// <summary>The safe output schema: identifiers, flags, statuses, counts and missing catalog identifiers.</summary>
    public static void WriteReport(TextWriter stdout, IReadOnlyCollection<CoverageRow> rows)
    {
        stdout.WriteLine("event-type coverage preflight (read only) mode=fleet-coverage");
        stdout.WriteLine(string.Join('\t',
            "connector_id", "organization_id", "source_system", "enabled", "declaration_status", "coverage_status",
            "declared_entry_count", "producible_event_type_count", "missing_event_type_count", "missing_event_types"));

        foreach (var row in rows)
        {
            var incomplete = row.CoverageStatus == CoverageStatus.CoverageIncomplete;
            stdout.WriteLine(string.Join('\t',
                row.ConnectorId, row.OrganizationId, row.SourceSystem, row.Enabled ? "true" : "false",
                row.DeclarationStatus.ToWireName(), row.CoverageStatus.ToWireName(),
                Count(row.DeclaredEntryCount), Count(row.ProducibleEventTypeCount),
                row.CoverageStatus is CoverageStatus.Covered or CoverageStatus.CoverageIncomplete
                    ? row.MissingEventTypes.Count.ToString()
                    : "n/a",
                incomplete ? string.Join(',', row.MissingEventTypes) : "n/a"));
        }

        var byStatus = Enum.GetValues<CoverageStatus>()
            .Select(s => $"{s.ToWireName()}={rows.Count(r => r.CoverageStatus == s)}");
        stdout.WriteLine($"summary rows_examined={rows.Count} {string.Join(' ', byStatus)}");

        var failing = rows.Count(r => r.CoverageStatus != CoverageStatus.Covered);
        stdout.WriteLine(failing == 0
            ? "result: COVERED (every scanned row's current normal plan is covered by its declaration)"
            : $"result: NOT COVERED ({failing} row(s) not COVERED)");
    }

    private static string Count(int? value) => value?.ToString() ?? "n/a";
}
