using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Connectors;
using OrqentraApi.Connectors.Framework;
using OrqentraApi.Connectors.Framework.Configuration;
using OrqentraApi.Connectors.Models;
using OrqentraTools.EventTypeDeclarationPreflight;

namespace OrqentraTools.EventTypeDeclarationRepair;

/// <summary>
/// The decision, with no database: identity posture, catalog validation, legacy-state and ownership
/// gates, and the operator's expected-state fence. Pure, so every rule is provable in isolation; the
/// executor below repeats the state rules as WRITE predicates under a row lock.
///
/// AUTHORITY. The adapter comes from the real <see cref="ConnectorAdapterResolver"/> (through the
/// preflight's <see cref="DeclarationClassifier"/>); membership, the required minimum and every
/// definition's metadata come from that adapter's own <see cref="ConnectorAdapterDescriptor"/>; the
/// schema version comes from the real configuration provider; ownership and eligibility come from
/// <see cref="ConnectorOwnershipRow"/>. This file holds no event-type identifier and no metadata.
///
/// EXACT, NEVER NORMALIZED. Identifiers are compared ordinally: no trim, no case folding, no Unicode
/// normalization, no aliasing. The operator supplies identifiers only; metadata is never accepted.
/// </summary>
public static class RepairPlanner
{
    public const string RequiredRole = "orqentra_api";

    /// <summary>The restricted API identity, logged in as itself: nothing else may write.</summary>
    public static string? IdentityRefusal(
        string sessionUser, string currentUser,
        bool sessionSuper, bool sessionBypassRls, bool currentSuper, bool currentBypassRls)
    {
        if (!string.Equals(sessionUser, currentUser, StringComparison.Ordinal))
            return "The session changed role (SET ROLE); the repair runs only as a direct login of the restricted API identity.";
        if (sessionSuper || currentSuper)
            return "The identity is a superuser, which is not subject to Row-Level Security.";
        if (sessionBypassRls || currentBypassRls)
            return "The identity has BYPASSRLS, which is not subject to Row-Level Security.";
        if (!string.Equals(currentUser, RequiredRole, StringComparison.Ordinal))
            return $"The repair runs only as the restricted '{RequiredRole}' identity.";
        return null;
    }

    public static string Sha256Of(string? declarationJson)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(declarationJson ?? "null"))).ToLowerInvariant();

    public sealed record Decision(RepairResult Result, string? NewDeclarationJson, int SchemaVersion);

    public static Decision Evaluate(
        RepairRequest request,
        ConnectorRepairState state,
        DeclarationClassifier classifier,
        IConnectorConfigurationProviderResolver providers)
    {
        var observedSha = Sha256Of(state.DeclarationJson);
        var current = classifier.Classify(state.SourceSystem, state.DeclarationJson);
        var row = OwnershipRowOf(request, state);

        var result = new RepairResult
        {
            Outcome = RepairOutcome.Refused,
            Reason = "",
            ConnectorId = request.ConnectorId,
            OrganizationId = request.OrganizationId,
            SourceSystem = state.SourceSystem,
            CurrentStatus = current.Status.ToWireName(),
            CurrentDeclarationSha256 = observedSha,
            RequestedCount = request.EventTypes.Count,
            OwnershipState = row.Ownership.ToString(),
            ConfigurationRevision = state.ConfigurationRevision,
            VerifiedConfigurationRevision = state.VerifiedConfigurationRevision,
            PendingSecretMutation = state.PendingSecretMutationId is not null,
            LatestDiscoverySnapshot = state.LatestDiscoverySnapshotId?.ToString() ?? "none",
            SnapshotFence = !request.Expected.SnapshotSupplied ? FenceResult.NotSupplied
                : request.Expected.DiscoverySnapshotId == state.LatestDiscoverySnapshotId ? FenceResult.Match : FenceResult.Mismatch,
            ConfigurationRevisionFence = request.Expected.ConfigurationRevision is not { } rev ? FenceResult.NotSupplied
                : rev == state.ConfigurationRevision ? FenceResult.Match : FenceResult.Mismatch,
            DeclarationFence = request.Expected.DeclarationSha256 is not { } sha ? FenceResult.NotSupplied
                : string.Equals(sha, observedSha, StringComparison.Ordinal) ? FenceResult.Match : FenceResult.Mismatch,
        };
        Decision Refuse(string reason, RepairResult? r = null) => new((r ?? result) with { Reason = reason }, null, 0);

        // 1. The adapter and its catalog — the only vocabulary a declaration may use.
        if (!classifier.Adapters.TryResolve(state.SourceSystem, out var adapter) || adapter is null)
            return Refuse("source_system resolves to no registered adapter (UNKNOWN_ADAPTER); there is no catalog to repair against.");
        var descriptor = adapter.Descriptor;
        if (descriptor.DeclarableEventTypes is not { } catalog)
            return Refuse("The adapter publishes no declarable catalog, so a declaration cannot be built from it.");

        // 2. The requested identifiers, exactly as supplied.
        var requested = request.EventTypes;
        var invalidList = requested.Count == 0 ? "No event types were requested."
            : requested.Any(string.IsNullOrWhiteSpace) ? "A requested event type is blank."
            : requested.Distinct(StringComparer.Ordinal).Count() != requested.Count ? "A requested event type is duplicated; a repair declares a set."
            : descriptor.CountUndeclarableEventTypes(requested) is > 0 and var outside
                ? $"{outside} requested event type(s) are not exact members of the '{state.SourceSystem}' catalog (matching is ordinal and never normalized)."
            : descriptor.MissingRequiredEventTypes(requested) is { Count: > 0 } missing
                ? $"The request omits {missing.Count} event type(s) the adapter requires."
            : null;
        if (invalidList is not null)
            return Refuse(invalidList, result with { CatalogValidationPassed = false });
        result = result with { CatalogValidationPassed = true, RequestedEventTypes = requested.ToList() };

        // 3. Only a legacy declaration is repaired; replacing a VALID one is registration's job.
        if (current.Status == DeclarationStatus.Valid)
            return Refuse("The current declaration is already VALID; nothing to repair.");

        // 4. Ownership and execution eligibility, by the framework's own derivation.
        if (!providers.TryResolve(state.SourceSystem, out var provider) || provider is null)
            return Refuse("No configuration provider is registered for this source system.");
        var schemaVersion = provider.Definition.SchemaVersion;
        if (row.Ownership != ConnectorOwnershipState.GenericActive || !row.IsOperationallyEligible(schemaVersion))
            return Refuse($"Ownership is {row.Ownership}; only a GenericActive, operationally eligible connector (verified current revision, no pending secret mutation, current schema version) may be repaired.");

        // 5. The expected-state fence. A dry run reports it; a repair requires all of it to match.
        if (result.SnapshotFence == FenceResult.Mismatch)
            return Refuse("The latest discovery snapshot is not the expected one; discovery changed, so the approved declaration must be re-audited.");
        if (result.ConfigurationRevisionFence == FenceResult.Mismatch)
            return Refuse("The configuration revision is not the expected one; re-audit the declaration.");
        if (result.DeclarationFence == FenceResult.Mismatch)
            return Refuse("The stored declaration is not the expected one; re-audit the declaration.");
        if (request.Mode == RepairMode.Repair && !request.Expected.IsComplete)
            return Refuse("A repair requires the full expected-state fence (snapshot, configuration revision, declaration hash).");

        var declaration = BuildDeclaration(catalog, requested);
        return new Decision(
            result with
            {
                Outcome = RepairOutcome.Eligible,
                Reason = request.Mode == RepairMode.DryRun
                    ? "Eligible. Every check and every supplied fence passed; nothing was written."
                    : "Eligible.",
            },
            declaration,
            schemaVersion);
    }

    /// <summary>
    /// One definition per requested identifier, in CATALOG order (so the stored value is canonical
    /// whatever order the operator typed), with the catalog entry's own metadata.
    /// </summary>
    public static string BuildDeclaration(IReadOnlyList<DeclarableEventType> catalog, IReadOnlyCollection<string> requested)
    {
        var wanted = requested.ToHashSet(StringComparer.Ordinal);
        var definitions = catalog
            .Where(entry => wanted.Contains(entry.EventType))
            .Select(entry => new EventTypeDefinition
            {
                EventType = entry.EventType,
                DefaultCategory = entry.DefaultCategory,
                DefaultSubcategory = entry.DefaultSubcategory,
                DefaultSeverity = entry.DefaultSeverity,
                DefaultAiTags = entry.DefaultAiTags.ToList(),
            })
            .ToList();
        return JsonSerializer.Serialize(definitions);
    }

    public static ConnectorOwnershipRow OwnershipRowOf(RepairRequest request, ConnectorRepairState state) => new()
    {
        ConnectorId = request.ConnectorId,
        OrganizationId = request.OrganizationId.ToString(),
        SourceSystem = state.SourceSystem,
        // Never read: ownership derives from the durable numbers, the marker and the snapshot's
        // PRESENCE, not from credentials or configuration values.
        CredentialRef = null,
        Configuration = ConnectorConfigurationDocument.Empty,
        ConfigurationSchemaVersion = state.ConfigurationSchemaVersion,
        ConfigurationRevision = state.ConfigurationRevision,
        VerifiedConfigurationRevision = state.VerifiedConfigurationRevision,
        PendingSecretMutationId = state.PendingSecretMutationId,
        PendingSecretMutationStartedAt = null,
        LegacySnapshot = state.HasLegacySnapshot ? new Dictionary<string, string>(StringComparer.Ordinal) : null,
        LegacyRuntimeHint = null,
        GenericRuntimeHint = null,
    };

    /// <summary>
    /// Every configuration provider the API assembly defines, held by the real
    /// <see cref="ConnectorConfigurationProviderResolver"/> (which refuses duplicate or empty identities).
    /// Providers are immutable metadata with no dependencies; a permanent test pins this set to the one
    /// the API host registers.
    /// </summary>
    public static IConnectorConfigurationProviderResolver RegisteredProviders()
    {
        var providers = typeof(IConnectorConfigurationProvider).Assembly.GetTypes()
            .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IConnectorConfigurationProvider).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .Select(t => (IConnectorConfigurationProvider)(Activator.CreateInstance(t)
                ?? throw new RepairConfigurationException($"Configuration provider {t.Name} could not be constructed.")))
            .ToList();
        return new ConnectorConfigurationProviderResolver(providers);
    }
}

/// <summary>
/// Runs one repair decision against PostgreSQL, as the restricted API identity, inside ONE transaction.
///
/// DRY RUN: the transaction is READ ONLY (verified), nothing is locked, nothing is written.
/// REPAIR: transaction-local tenant context; the row is read FOR UPDATE and re-decided under the lock;
/// the UPDATE sets ONLY event_type_definitions and repeats every gate as a write predicate — including a
/// compare-and-set on the observed declaration and the latest-discovery-snapshot fence — so a state that
/// moved is refused rather than overwritten; exactly one row must change; the written declaration must
/// classify VALID; and exactly one audit row must be written, or everything rolls back.
/// </summary>
public sealed class DeclarationRepairer(
    string connectionString, DeclarationClassifier classifier, IConnectorConfigurationProviderResolver providers)
{
    public const string AuditAction = "connector.event_type_definitions.repaired";

    public async Task<RepairResult> RunAsync(RepairRequest request, CancellationToken ct = default)
    {
        await using var conn = new NpgsqlConnection(connectionString);
        await conn.OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        if (request.Mode == RepairMode.DryRun)
            await EnterReadOnlyAsync(conn, tx, ct);

        await AssertRestrictedIdentityAsync(conn, tx, ct);

        await using (var context = new NpgsqlCommand(
            "SELECT set_config('app.current_organization_id', @org, true)", conn, tx))
        {
            context.Parameters.AddWithValue("org", request.OrganizationId.ToString());
            await context.ExecuteNonQueryAsync(ct);
        }

        var state = await ReadAsync(conn, tx, request, forUpdate: request.Mode == RepairMode.Repair, ct);
        if (state is null)
        {
            await tx.RollbackAsync(ct);
            return new RepairResult
            {
                Outcome = RepairOutcome.NotFound,
                Reason = "No connector with that id exists in that organization.",
                ConnectorId = request.ConnectorId,
                OrganizationId = request.OrganizationId,
                RequestedCount = request.EventTypes.Count,
            };
        }

        var decision = RepairPlanner.Evaluate(request, state, classifier, providers);
        if (request.Mode == RepairMode.DryRun || decision.Result.Outcome != RepairOutcome.Eligible)
        {
            await tx.RollbackAsync(ct);
            return decision.Result;
        }

        int affected;
        await using (var update = new NpgsqlCommand(@"
            UPDATE connectors
               SET event_type_definitions = @declaration::jsonb
             WHERE id = @id
               AND organization_id = @org
               AND source_system = @source
               AND event_type_definitions = @observed::jsonb
               AND configuration_revision = @revision
               AND verified_configuration_revision = @revision
               AND pending_secret_mutation_id IS NULL
               AND configuration_schema_version = @schema
               AND (" + LatestSnapshotSql + @") IS NOT DISTINCT FROM @snapshot", conn, tx))
        {
            update.Parameters.AddWithValue("declaration", NpgsqlDbType.Text, decision.NewDeclarationJson!);
            update.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, request.ConnectorId);
            update.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, request.OrganizationId);
            update.Parameters.AddWithValue("source", NpgsqlDbType.Text, state.SourceSystem);
            update.Parameters.AddWithValue("observed", NpgsqlDbType.Text, state.DeclarationJson!);
            update.Parameters.AddWithValue("revision", NpgsqlDbType.Bigint, request.Expected.ConfigurationRevision!.Value);
            update.Parameters.AddWithValue("schema", NpgsqlDbType.Integer, decision.SchemaVersion);
            update.Parameters.Add(new NpgsqlParameter("snapshot", NpgsqlDbType.Uuid)
            {
                Value = request.Expected.DiscoverySnapshotId is { } snapshot ? snapshot : DBNull.Value,
            });
            affected = await update.ExecuteNonQueryAsync(ct);
        }

        if (affected != 1)
        {
            await tx.RollbackAsync(ct);
            return decision.Result with
            {
                Outcome = RepairOutcome.Refused,
                Reason = "The connector changed state while the repair was deciding; nothing was written.",
            };
        }

        // The written value must be exactly what the preflight will accept.
        await using (var reread = new NpgsqlCommand(
            "SELECT event_type_definitions::text FROM connectors WHERE id = @id AND organization_id = @org", conn, tx))
        {
            reread.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, request.ConnectorId);
            reread.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, request.OrganizationId);
            var written = await reread.ExecuteScalarAsync(ct) as string;
            if (classifier.Classify(state.SourceSystem, written).Status != DeclarationStatus.Valid)
                throw new RepairConfigurationException("The repaired declaration does not classify VALID; the repair has been rolled back.");
        }

        await WriteAuditAsync(conn, tx, request, state, decision, ct);
        await tx.CommitAsync(ct);

        return decision.Result with
        {
            Outcome = RepairOutcome.Repaired,
            Reason = "The declaration was repaired and audited.",
            CurrentStatus = DeclarationStatus.Valid.ToWireName(),
        };
    }

    /// <summary>The latest discovery snapshot of ANY kind (Odoo-specific or generic) for the connector.</summary>
    private const string LatestSnapshotSql = @"
        SELECT s.snapshot_id FROM (
            SELECT snapshot_id, discovered_at FROM odoo_discovery_snapshots
             WHERE organization_id = @org AND connector_id = @id
            UNION ALL
            SELECT snapshot_id, discovered_at FROM connector_discovery_snapshots
             WHERE organization_id = @org AND connector_id = @id
        ) s ORDER BY s.discovered_at DESC, s.snapshot_id DESC LIMIT 1";

    private static async Task EnterReadOnlyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", conn, tx))
            await readOnly.ExecuteNonQueryAsync(ct);
        await using var check = new NpgsqlCommand("SELECT current_setting('transaction_read_only')", conn, tx);
        if (await check.ExecuteScalarAsync(ct) as string != "on")
            throw new RepairConfigurationException("The dry-run transaction is not read only; refusing to read.");
    }

    private static async Task AssertRestrictedIdentityAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(@"
            SELECT session_user::text, current_user::text, s.rolsuper, s.rolbypassrls, c.rolsuper, c.rolbypassrls
              FROM pg_roles s, pg_roles c
             WHERE s.rolname = session_user AND c.rolname = current_user", conn, tx);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            throw new RepairConfigurationException("The database identity could not be verified.");
        var refusal = RepairPlanner.IdentityRefusal(
            reader.GetString(0), reader.GetString(1),
            reader.GetBoolean(2), reader.GetBoolean(3), reader.GetBoolean(4), reader.GetBoolean(5));
        if (refusal is not null)
            throw new RepairConfigurationException(refusal);
    }

    private static async Task<ConnectorRepairState?> ReadAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, RepairRequest request, bool forUpdate, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(@"
            SELECT c.source_system,
                   c.event_type_definitions::text,
                   c.configuration_schema_version,
                   c.configuration_revision,
                   c.verified_configuration_revision,
                   c.pending_secret_mutation_id,
                   (c.ues_mapping ? @legacyKey) AS has_legacy_snapshot,
                   (" + LatestSnapshotSql + @") AS latest_snapshot
              FROM connectors c
             WHERE c.id = @id AND c.organization_id = @org" + (forUpdate ? " FOR UPDATE OF c" : ""), conn, tx);
        cmd.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, request.ConnectorId);
        cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, request.OrganizationId);
        cmd.Parameters.AddWithValue("legacyKey", NpgsqlDbType.Text, ReservedConnectorMetadataKeys.OdooConfig);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new ConnectorRepairState
        {
            SourceSystem = reader.GetString(0),
            DeclarationJson = reader.IsDBNull(1) ? null : reader.GetString(1),
            ConfigurationSchemaVersion = reader.IsDBNull(2) ? null : reader.GetInt32(2),
            ConfigurationRevision = reader.GetInt64(3),
            VerifiedConfigurationRevision = reader.IsDBNull(4) ? null : reader.GetInt64(4),
            PendingSecretMutationId = reader.IsDBNull(5) ? null : reader.GetGuid(5),
            HasLegacySnapshot = reader.GetBoolean(6),
            LatestDiscoverySnapshotId = reader.IsDBNull(7) ? null : reader.GetGuid(7),
        };
    }

    /// <summary>
    /// The mandatory record, through the existing audit_log infrastructure — no new table, no grant.
    /// SAFE FACTS ONLY: server-owned catalog identifiers, hashes, revisions and the snapshot id; never a
    /// credential reference, configuration value or the prior declaration's text.
    /// </summary>
    private static async Task WriteAuditAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, RepairRequest request,
        ConnectorRepairState state, RepairPlanner.Decision decision, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO audit_log (organization_id, actor_user_id, action, resource_type, resource_id, changes)
            VALUES (@org, @actor, @action, 'connector', @resource, @changes::jsonb)", conn, tx);
        cmd.Parameters.AddWithValue("org", NpgsqlDbType.Uuid, request.OrganizationId);
        cmd.Parameters.Add(new NpgsqlParameter("actor", NpgsqlDbType.Uuid)
        {
            Value = request.ActorUserId is { } actor ? actor : DBNull.Value,
        });
        cmd.Parameters.AddWithValue("action", NpgsqlDbType.Text, AuditAction);
        cmd.Parameters.AddWithValue("resource", NpgsqlDbType.Text, request.ConnectorId.ToString());
        cmd.Parameters.AddWithValue("changes", NpgsqlDbType.Text, JsonSerializer.Serialize(new
        {
            source_system = state.SourceSystem,
            previous_status = decision.Result.CurrentStatus,
            previous_declaration_sha256 = decision.Result.CurrentDeclarationSha256,
            declared_event_types = decision.Result.RequestedEventTypes,
            discovery_snapshot_id = state.LatestDiscoverySnapshotId?.ToString(),
            configuration_revision = state.ConfigurationRevision,
            ownership_state = decision.Result.OwnershipState,
            request_id = Guid.NewGuid().ToString(),
        }));

        // FAIL CLOSED on the ROW COUNT, not merely the absence of an exception: a rule or trigger that
        // swallows the insert returns zero rows without throwing, and a repair must not outlive its record.
        var written = await cmd.ExecuteNonQueryAsync(ct);
        if (written != 1)
            throw new RepairConfigurationException(
                "The mandatory repair audit row was not written; the repair has been rolled back.");
    }
}
