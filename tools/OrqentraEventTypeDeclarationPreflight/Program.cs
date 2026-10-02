namespace OrqentraTools.EventTypeDeclarationPreflight;

internal static class Program
{
    private static Task<int> Main(string[] args)
        => PreflightCommand.RunAsync(args, Environment.GetEnvironmentVariable, Console.Out, Console.Error);
}

/// <summary>
/// The whole command, host-free so tests drive exactly what the executable runs.
///
///   orqentra-event-type-declaration-preflight --org &lt;organization-uuid&gt;
///       one tenant, as the restricted API identity from ConnectionStrings__Postgres
///   orqentra-event-type-declaration-preflight fleet
///       every tenant, as the operator identity from ORQENTRA_PREFLIGHT_DB_CONNSTRING
///   orqentra-event-type-declaration-preflight fleet-coverage
///       every tenant, same operator identity: is each connector's CURRENT NORMAL plan covered by its stored
///       declaration (Runtime Event-Type H1d)? A separate gate — `fleet` keeps its declaration-validity meaning.
///
/// EXIT CODES: 0 = the scan completed and every row passes the requested gate — VALID, or for fleet-coverage
/// COVERED (including zero rows); 1 = the scan completed and at least one row fails it; 2 = usage, configuration,
/// database or execution failure — no trustworthy scan exists.
///
/// There is no other mode. Connection strings are read from the environment and never printed.
/// </summary>
public static class PreflightCommand
{
    public const string TenantConnectionVariable = "ConnectionStrings__Postgres";
    public const string FleetConnectionVariable = "ORQENTRA_PREFLIGHT_DB_CONNSTRING";

    public const int ExitAllValid = 0;
    public const int ExitNonValidFound = 1;
    public const int ExitFailure = 2;

    private const string Usage =
        "usage: orqentra-event-type-declaration-preflight --org <organization-uuid> | fleet | fleet-coverage";

    public static async Task<int> RunAsync(
        string[] args, Func<string, string?> environment, TextWriter stdout, TextWriter stderr,
        CancellationToken ct = default)
    {
        if (args is ["fleet-coverage"])
            return await RunFleetCoverageAsync(environment, stdout, stderr, ct);

        Guid? organizationId = null;
        if (args is ["--org", var org])
        {
            if (!Guid.TryParse(org, out var parsed))
            {
                stderr.WriteLine("--org requires an organization UUID.");
                return ExitFailure;
            }
            organizationId = parsed;
        }
        else if (args is not ["fleet"])
        {
            stderr.WriteLine(Usage);
            return ExitFailure;
        }

        var variable = organizationId is null ? FleetConnectionVariable : TenantConnectionVariable;
        var connectionString = environment(variable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            stderr.WriteLine($"{variable} is not set. It is read from the environment and never printed.");
            return ExitFailure;
        }

        IReadOnlyList<PreflightRow> rows;
        try
        {
            var classifier = DeclarationClassifier.ForRegisteredAdapters();
            var stored = organizationId is { } tenant
                ? await PostgresDeclarationReader.ReadTenantAsync(connectionString, tenant, ct)
                : await PostgresDeclarationReader.ReadFleetAsync(connectionString, ct);

            rows = stored
                .Select(s => new PreflightRow(
                    s.ConnectorId, s.OrganizationId, s.SourceSystem, s.Enabled,
                    classifier.Classify(s.SourceSystem, s.EventTypeDefinitionsJson)))
                .ToList();
        }
        catch (PreflightConfigurationException ex)
        {
            stderr.WriteLine($"preflight refused: {ex.Message}");
            return ExitFailure;
        }
        catch (Exception ex)
        {
            // Type and SQLSTATE only: a driver message can carry host, database or role detail.
            var sqlState = ex is Npgsql.PostgresException pg ? $" (SQLSTATE {pg.SqlState})" : "";
            stderr.WriteLine($"preflight failed: {ex.GetType().Name}{sqlState}. No trustworthy scan was completed.");
            return ExitFailure;
        }

        WriteReport(stdout, organizationId is null ? "fleet" : "tenant", rows);
        return ExitCodeFor(rows);
    }

    /// <summary>
    /// H1d: one read-only REPEATABLE READ scan of every connector as the fleet operator identity, judged by the
    /// production plan sources and the H1a authority. Same refusal and failure reporting as the declaration modes.
    /// </summary>
    private static async Task<int> RunFleetCoverageAsync(
        Func<string, string?> environment, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var connectionString = environment(FleetConnectionVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            stderr.WriteLine($"{FleetConnectionVariable} is not set. It is read from the environment and never printed.");
            return ExitFailure;
        }

        IReadOnlyList<CoverageRow> rows;
        try
        {
            rows = await FleetCoveragePreflight.ScanFleetAsync(
                connectionString, DeclarationClassifier.ForRegisteredAdapters(),
                FleetCoveragePreflight.ProductionPlanSources, ct);
        }
        catch (PreflightConfigurationException ex)
        {
            stderr.WriteLine($"preflight refused: {ex.Message}");
            return ExitFailure;
        }
        catch (Exception ex)
        {
            var sqlState = ex is Npgsql.PostgresException pg ? $" (SQLSTATE {pg.SqlState})" : "";
            stderr.WriteLine($"preflight failed: {ex.GetType().Name}{sqlState}. No trustworthy scan was completed.");
            return ExitFailure;
        }

        FleetCoveragePreflight.WriteReport(stdout, rows);
        return FleetCoveragePreflight.ExitCodeFor(rows);
    }

    /// <summary>Any row that is not VALID fails the rollout criterion; zero rows do not.</summary>
    public static int ExitCodeFor(IReadOnlyCollection<PreflightRow> rows)
        => rows.All(r => r.Classification.Status == DeclarationStatus.Valid) ? ExitAllValid : ExitNonValidFound;

    /// <summary>The safe output schema: identifiers, flags, counts and a status. Nothing stored is echoed.</summary>
    public static void WriteReport(TextWriter stdout, string mode, IReadOnlyCollection<PreflightRow> rows)
    {
        stdout.WriteLine($"event-type declaration preflight (read only) mode={mode}");
        stdout.WriteLine(string.Join('\t',
            "connector_id", "organization_id", "source_system", "enabled", "json_type",
            "entries", "invalid_entries", "unknown_types", "missing_required", "status"));

        foreach (var row in rows)
        {
            var c = row.Classification;
            stdout.WriteLine(string.Join('\t',
                row.ConnectorId, row.OrganizationId, row.SourceSystem, row.Enabled ? "true" : "false", c.JsonType,
                Count(c.Entries), Count(c.InvalidEntries), Count(c.UnknownTypes), Count(c.MissingRequired),
                c.Status.ToWireName()));
        }

        var byStatus = Enum.GetValues<DeclarationStatus>()
            .Select(s => $"{s.ToWireName()}={rows.Count(r => r.Classification.Status == s)}");
        stdout.WriteLine($"summary rows={rows.Count} {string.Join(' ', byStatus)}");

        var nonValid = rows.Count(r => r.Classification.Status != DeclarationStatus.Valid);
        stdout.WriteLine(nonValid == 0
            ? "result: COMPATIBLE (every scanned row is VALID)"
            : $"result: NOT COMPATIBLE ({nonValid} non-VALID row(s))");
    }

    private static string Count(int? value) => value?.ToString() ?? "n/a";
}
