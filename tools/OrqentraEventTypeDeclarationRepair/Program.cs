using OrqentraTools.EventTypeDeclarationPreflight;

namespace OrqentraTools.EventTypeDeclarationRepair;

internal static class Program
{
    private static Task<int> Main(string[] args)
        => RepairCommand.RunAsync(args, Environment.GetEnvironmentVariable, Console.Out, Console.Error);
}

/// <summary>
/// The whole command, host-free so tests drive exactly what the executable runs.
///
///   orqentra-event-type-declaration-repair [dry-run] --org &lt;uuid&gt; --connector &lt;uuid&gt;
///       --event-types &lt;id,id,...&gt; [--expect-snapshot &lt;uuid|none&gt;]
///       [--expect-configuration-revision &lt;n&gt;] [--expect-declaration-sha256 &lt;hex&gt;]
///   orqentra-event-type-declaration-repair repair --yes --org ... --connector ... --event-types ...
///       --expect-snapshot ... --expect-configuration-revision ... --expect-declaration-sha256 ...
///       [--actor &lt;user-uuid&gt;]
///
/// The connection is the restricted API identity from ConnectionStrings__Postgres; it is never printed.
/// Identifiers are split on ',' only — never trimmed or case-folded.
///
/// EXIT CODES: 0 = dry run eligible, or repair applied; 1 = refused or not found (nothing written);
/// 2 = usage, configuration, identity, database or execution failure (nothing written).
/// </summary>
public static class RepairCommand
{
    public const string ConnectionVariable = "ConnectionStrings__Postgres";

    public const int ExitSuccess = 0;
    public const int ExitRefused = 1;
    public const int ExitFailure = 2;

    private const string Usage =
        "usage: orqentra-event-type-declaration-repair [dry-run|repair --yes] --org <uuid> --connector <uuid> " +
        "--event-types <id,id,...> [--expect-snapshot <uuid|none>] [--expect-configuration-revision <n>] " +
        "[--expect-declaration-sha256 <hex>] [--actor <user-uuid>]";

    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal)
    {
        "--org", "--connector", "--event-types", "--expect-snapshot",
        "--expect-configuration-revision", "--expect-declaration-sha256", "--actor",
    };

    public static async Task<int> RunAsync(
        string[] args, Func<string, string?> environment, TextWriter stdout, TextWriter stderr,
        CancellationToken ct = default)
    {
        var request = Parse(args, out var usageError);
        if (request is null)
        {
            stderr.WriteLine(usageError);
            stderr.WriteLine(Usage);
            return ExitFailure;
        }

        var connectionString = environment(ConnectionVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            stderr.WriteLine($"{ConnectionVariable} is not set. It is read from the environment and never printed.");
            return ExitFailure;
        }

        RepairResult result;
        try
        {
            var repairer = new DeclarationRepairer(
                connectionString, DeclarationClassifier.ForRegisteredAdapters(), RepairPlanner.RegisteredProviders());
            result = await repairer.RunAsync(request, ct);
        }
        catch (RepairConfigurationException ex)
        {
            stderr.WriteLine($"repair refused: {ex.Message}");
            return ExitFailure;
        }
        catch (Exception ex)
        {
            // Type and SQLSTATE only: a driver message can carry host, database or role detail.
            var sqlState = ex is Npgsql.PostgresException pg ? $" (SQLSTATE {pg.SqlState})" : "";
            stderr.WriteLine($"repair failed: {ex.GetType().Name}{sqlState}. Nothing was written.");
            return ExitFailure;
        }

        WriteReport(stdout, request.Mode, result);
        return ExitCodeFor(result);
    }

    public static int ExitCodeFor(RepairResult result) => result.Outcome switch
    {
        RepairOutcome.Eligible or RepairOutcome.Repaired => ExitSuccess,
        _ => ExitRefused,
    };

    /// <summary>Returns null (with a message) for any invocation that is not exactly well-formed.</summary>
    public static RepairRequest? Parse(string[] args, out string error)
    {
        error = "";
        var index = 0;
        var mode = RepairMode.DryRun;
        if (args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal))
        {
            switch (args[0])
            {
                case "dry-run": mode = RepairMode.DryRun; break;
                case "repair": mode = RepairMode.Repair; break;
                default: error = "Unknown mode; use dry-run (the default) or repair --yes."; return null;
            }
            index = 1;
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var yes = false;
        for (; index < args.Length; index++)
        {
            var arg = args[index];
            if (arg == "--yes")
            {
                if (yes) { error = "--yes was given twice."; return null; }
                yes = true;
                continue;
            }
            if (!ValueOptions.Contains(arg) || index + 1 >= args.Length)
            {
                error = "Unknown option, or an option without a value.";
                return null;
            }
            if (!values.TryAdd(arg, args[++index]))
            {
                error = "An option was given twice.";
                return null;
            }
        }

        if (mode == RepairMode.Repair && !yes)
        {
            error = "Refusing to repair without the explicit --yes guard. Run the dry run first.";
            return null;
        }
        if (mode == RepairMode.DryRun && yes)
        {
            error = "--yes applies only to the repair mode.";
            return null;
        }

        if (!values.TryGetValue("--org", out var org) || !Guid.TryParse(org, out var organizationId)
            || !values.TryGetValue("--connector", out var connector) || !Guid.TryParse(connector, out var connectorId))
        {
            error = "Both --org <uuid> and --connector <uuid> are required; the repair acts on ONE exact connector.";
            return null;
        }
        if (!values.TryGetValue("--event-types", out var eventTypes))
        {
            error = "--event-types is required: the operator-approved identifiers, comma-separated.";
            return null;
        }

        var snapshotSupplied = values.TryGetValue("--expect-snapshot", out var snapshotText);
        Guid? snapshot = null;
        if (snapshotSupplied && snapshotText != "none")
        {
            if (!Guid.TryParse(snapshotText, out var parsedSnapshot)) { error = "--expect-snapshot takes a uuid or none."; return null; }
            snapshot = parsedSnapshot;
        }

        long? revision = null;
        if (values.TryGetValue("--expect-configuration-revision", out var revisionText))
        {
            if (!long.TryParse(revisionText, System.Globalization.NumberStyles.None, null, out var parsedRevision))
            { error = "--expect-configuration-revision takes a non-negative integer."; return null; }
            revision = parsedRevision;
        }

        string? sha = null;
        if (values.TryGetValue("--expect-declaration-sha256", out var shaText))
        {
            if (shaText.Length != 64 || !shaText.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
            { error = "--expect-declaration-sha256 takes 64 lower-case hex characters."; return null; }
            sha = shaText;
        }

        Guid? actor = null;
        if (values.TryGetValue("--actor", out var actorText))
        {
            if (!Guid.TryParse(actorText, out var parsedActor)) { error = "--actor takes a user uuid."; return null; }
            actor = parsedActor;
        }

        var expected = new ExpectedState(snapshotSupplied, snapshot, revision, sha);
        if (mode == RepairMode.Repair && !expected.IsComplete)
        {
            error = "A repair requires --expect-snapshot, --expect-configuration-revision and " +
                    "--expect-declaration-sha256, taken from a fresh dry run.";
            return null;
        }

        // Split only. No trim, no case folding: " x" and "X" are different identifiers and are refused.
        var identifiers = eventTypes.Length == 0 ? Array.Empty<string>() : eventTypes.Split(',');
        return new RepairRequest(mode, organizationId, connectorId, identifiers, expected, actor);
    }

    /// <summary>Safe facts only — see <see cref="RepairResult"/>.</summary>
    public static void WriteReport(TextWriter stdout, RepairMode mode, RepairResult r)
    {
        static string Or(object? value) => value?.ToString() ?? "n/a";
        static string Fence(FenceResult f) => f switch
        {
            FenceResult.Match => "match",
            FenceResult.Mismatch => "MISMATCH",
            _ => "not supplied",
        };

        stdout.WriteLine($"event-type declaration repair mode={(mode == RepairMode.DryRun ? "dry-run" : "repair")}");
        stdout.WriteLine($"connector_id: {r.ConnectorId}");
        stdout.WriteLine($"organization_id: {r.OrganizationId}");
        stdout.WriteLine($"source_system: {Or(r.SourceSystem)}");
        stdout.WriteLine($"current_status: {Or(r.CurrentStatus)}");
        stdout.WriteLine($"current_declaration_sha256: {Or(r.CurrentDeclarationSha256)}");
        stdout.WriteLine(r.RequestedEventTypes is { } ids
            ? $"requested_event_types: {string.Join(',', ids)}"
            : $"requested_event_types: withheld ({r.RequestedCount} supplied, not all catalog members)");
        stdout.WriteLine($"catalog_validation: {(r.CatalogValidationPassed is { } passed ? (passed ? "passed" : "REFUSED") : "n/a")}");
        stdout.WriteLine($"ownership_state: {Or(r.OwnershipState)}");
        stdout.WriteLine($"configuration_revision: {Or(r.ConfigurationRevision)}");
        stdout.WriteLine($"verified_configuration_revision: {Or(r.VerifiedConfigurationRevision)}");
        stdout.WriteLine($"pending_secret_mutation: {(r.PendingSecretMutation is { } pending ? (pending ? "true" : "false") : "n/a")}");
        stdout.WriteLine($"latest_discovery_snapshot: {Or(r.LatestDiscoverySnapshot)}");
        stdout.WriteLine($"fence.discovery_snapshot: {Fence(r.SnapshotFence)}");
        stdout.WriteLine($"fence.configuration_revision: {Fence(r.ConfigurationRevisionFence)}");
        stdout.WriteLine($"fence.declaration_sha256: {Fence(r.DeclarationFence)}");
        stdout.WriteLine($"outcome: {r.Outcome switch
        {
            RepairOutcome.Eligible => "ELIGIBLE",
            RepairOutcome.Repaired => "REPAIRED",
            RepairOutcome.NotFound => "NOT_FOUND",
            _ => "REFUSED",
        }}");
        stdout.WriteLine($"reason: {r.Reason}");
    }
}
