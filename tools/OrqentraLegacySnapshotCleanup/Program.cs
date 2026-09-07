using Microsoft.Extensions.Logging;

namespace OrqentraTools.LegacySnapshotCleanup;

/// <summary>
/// D6 one-time operator utility: closes the D5-C rollback window by removing the frozen
/// <c>ues_mapping['_odoo_config']</c> snapshot from ONE exact connector.
///
/// Modes:
///   preflight            — READ-ONLY. Reports the connector's ownership state and what a cleanup
///                          would decide. Writes nothing. The default.
///   cleanup --yes        — IRREVERSIBLE. Same gate, under a row lock, then removes the snapshot
///                          and records it. Refuses without the explicit --yes guard.
///
/// Required arguments: --org &lt;uuid&gt; --connector &lt;uuid&gt;
/// Optional:           --actor &lt;user uuid&gt;  (recorded in the audit row)
///
/// Connection string comes from ORQENTRA_CLEANUP_CONNSTRING. It is never echoed.
///
/// This tool contacts Vault ZERO times and reads no credential. It is a metadata cleanup.
/// </summary>
internal static class Program
{
    private const string ConnStringVar = "ORQENTRA_CLEANUP_CONNSTRING";

    private static async Task<int> Main(string[] args)
    {
        using var loggerFactory = LoggerFactory.Create(b => b.AddSimpleConsole(o =>
        {
            o.SingleLine = true;
            o.TimestampFormat = "HH:mm:ss ";
        }));
        var logger = loggerFactory.CreateLogger("legacy-snapshot-cleanup");

        var mode      = args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal)
            ? args[0].Trim().ToLowerInvariant()
            : "preflight";
        var confirmed = args.Any(a => a.Equals("--yes", StringComparison.OrdinalIgnoreCase));

        var org       = ArgValue(args, "--org");
        var connector = ArgValue(args, "--connector");
        var actor     = ArgValue(args, "--actor");

        var connString = Environment.GetEnvironmentVariable(ConnStringVar);
        if (string.IsNullOrWhiteSpace(connString))
        {
            logger.LogError("{Var} is not set. It is read from the environment and never logged.",
                ConnStringVar);
            return 2;
        }

        if (!Guid.TryParse(org, out var orgId) || !Guid.TryParse(connector, out var connectorId))
        {
            logger.LogError("Both --org <uuid> and --connector <uuid> are required. " +
                            "This tool acts on ONE exact connector instance and never on a source system.");
            return 2;
        }

        var cleaner = new LegacySnapshotCleaner(connString, logger);

        try
        {
            switch (mode)
            {
                case "preflight":
                {
                    var result = await cleaner.PreflightAsync(orgId, connectorId);
                    Print("PREFLIGHT (read-only)", result);
                    return result.Outcome switch
                    {
                        LegacySnapshotCleanupOutcome.Removed      => 0,
                        LegacySnapshotCleanupOutcome.AlreadyClean => 0,
                        _                                         => 1,
                    };
                }

                case "cleanup":
                {
                    if (!confirmed)
                    {
                        logger.LogError(
                            "Refusing to remove the snapshot without the explicit --yes guard. " +
                            "Removal is IRREVERSIBLE rollback material. Run 'preflight' first.");
                        return 2;
                    }

                    var requestId = Guid.NewGuid().ToString();
                    var result = await cleaner.CleanAsync(orgId, connectorId, actor, requestId);
                    Print("CLEANUP RESULT", result);
                    return result.Outcome is LegacySnapshotCleanupOutcome.Removed
                                           or LegacySnapshotCleanupOutcome.AlreadyClean ? 0 : 1;
                }

                default:
                    logger.LogError("Unknown mode '{Mode}'. Use 'preflight' or 'cleanup --yes'.", mode);
                    return 2;
            }
        }
        catch (Exception ex)
        {
            // The message may carry a connection detail, so only the type is surfaced.
            logger.LogError("Cleanup failed: {Type}", ex.GetType().Name);
            return 3;
        }
    }

    private static string? ArgValue(string[] args, string name)
    {
        var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    private static void Print(string header, LegacySnapshotCleanupResult r)
    {
        Console.WriteLine($"── legacy snapshot {header} ──");
        Console.WriteLine($"outcome                        : {r.Outcome}");
        Console.WriteLine($"ownership_state                : {r.Ownership?.ToString() ?? "-"}");
        Console.WriteLine($"configuration_revision         : {r.ConfigurationRevision?.ToString() ?? "-"}");
        Console.WriteLine($"verified_configuration_revision: {r.VerifiedConfigurationRevision?.ToString() ?? "-"}");
        Console.WriteLine($"configuration_schema_version   : {r.ConfigurationSchemaVersion?.ToString() ?? "-"}");
        Console.WriteLine($"pending_secret_mutation        : {r.PendingSecretMutation}");
        Console.WriteLine($"snapshot_present_before        : {r.HadSnapshot}");
        Console.WriteLine($"remaining_ues_mapping_keys     : {(r.RemainingMappingKeys.Count == 0 ? "(none)" : string.Join(", ", r.RemainingMappingKeys))}");
        Console.WriteLine($"reason                         : {r.Reason}");
    }
}
