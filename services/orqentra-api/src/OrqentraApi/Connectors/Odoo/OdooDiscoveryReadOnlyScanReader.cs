using System.Text.Json;
using Npgsql;
using NpgsqlTypes;

namespace OrqentraApi.Connectors.Odoo;

/// <summary>
/// RUNTIME EVENT-TYPE H1d — the Odoo discovery read a FLEET COVERAGE PREFLIGHT gives
/// <see cref="OdooCurrentPlanCoverageSource"/> instead of <see cref="PostgresOdooDiscoveryRepository"/>.
///
/// <para>
/// ONE SNAPSHOT. It reads through the caller's connection and transaction — the preflight's single
/// <c>REPEATABLE READ READ ONLY</c> scan — so every connector's declaration, configuration and latest discovery
/// snapshot are one database instant. The production repository opens its own connection per call, which would split
/// the scan across many instants.
/// </para>
///
/// <para>
/// THE SAME "LATEST", THE SAME PLAN. The row is chosen by <see cref="PostgresOdooDiscoveryRepository.LatestSnapshotFilter"/>
/// (shared, not copied) and the plan is still derived by <see cref="OdooSyncPlan.FromSnapshot"/> in the production
/// plan source. Only the snapshot's identity, status and, per discovered model, the three keys the plan reads —
/// <c>model</c>, <c>accessible</c>, <c>sync_enabled_recommended</c> — are loaded, exactly as stored (an absent key
/// stays absent), and deserialized with the production options. Field lists, warnings, modules and every other
/// discovery detail never leave the database.
/// </para>
///
/// <para>
/// READ ONLY BY CONSTRUCTION: <see cref="SaveSnapshotAsync"/> refuses, and the caller's transaction is read only.
/// No tenant context is set: the explicit organization and connector predicates bind the row.
/// </para>
/// </summary>
public sealed class OdooDiscoveryReadOnlyScanReader(NpgsqlConnection connection, NpgsqlTransaction transaction)
    : IOdooDiscoveryRepository
{
    /// <summary>The latest snapshot's identity, status and the plan inputs only. Pinned by a guard test.</summary>
    public const string LatestPlanInputsSql = @"
            SELECT s.snapshot_id, s.status, s.discovered_at,
                   jsonb_build_object('domains', COALESCE((
                       SELECT jsonb_agg(jsonb_build_object('models', COALESCE((
                                  SELECT jsonb_agg((SELECT COALESCE(jsonb_object_agg(e.key, e.value), '{}'::jsonb)
                                                      FROM jsonb_each(m.value) e
                                                     WHERE e.key IN ('model', 'accessible', 'sync_enabled_recommended'))
                                                   ORDER BY m.ordinality)
                                    FROM jsonb_array_elements(d.value -> 'models') WITH ORDINALITY m), '[]'::jsonb))
                              ORDER BY d.ordinality)
                         FROM jsonb_array_elements(s.sync_plan -> 'domains') WITH ORDINALITY d), '[]'::jsonb))::text AS plan_inputs
              FROM odoo_discovery_snapshots s" + PostgresOdooDiscoveryRepository.LatestSnapshotFilter;

    public Task<Guid> SaveSnapshotAsync(OdooDiscoverySnapshot snapshot, CancellationToken ct = default)
        => throw new InvalidOperationException("The read-only coverage scan never writes a discovery snapshot.");

    public async Task<OdooDiscoverySnapshot?> GetLatestSnapshotAsync(
        string organizationId, Guid connectorId, CancellationToken ct = default)
    {
        if (!Guid.TryParse(organizationId, out var orgGuid))
            return null;

        await using var cmd = new NpgsqlCommand(LatestPlanInputsSql, connection, transaction);
        cmd.Parameters.AddWithValue("@org_id", NpgsqlDbType.Uuid, orgGuid);
        cmd.Parameters.AddWithValue("@connector_id", NpgsqlDbType.Uuid, connectorId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;

        return new OdooDiscoverySnapshot
        {
            SnapshotId     = reader.GetGuid(0),
            OrganizationId = orgGuid.ToString(),
            ConnectorId    = connectorId.ToString(),
            Status         = reader.GetString(1),
            DiscoveredAt   = reader.GetFieldValue<DateTimeOffset>(2),
            SyncPlan       = JsonSerializer.Deserialize<OdooSyncPlanResponse>(
                                 reader.GetString(3), PostgresOdooDiscoveryRepository.JsonOpts)
                             ?? new OdooSyncPlanResponse(),
        };
    }
}
