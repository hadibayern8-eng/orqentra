using System.Globalization;
using Npgsql;
using NpgsqlTypes;

namespace OrqentraApi.Connectors.Scheduling;

/// <summary>One fleet candidate: the identity pair and NOTHING else. Both values come only from the scheduler's own read.</summary>
public readonly record struct SchedulerCandidate(Guid OrganizationId, Guid ConnectorId);

/// <summary>The outcome of proving the scheduler identity: verified, or one closed <see cref="SchedulerReasons"/> code.</summary>
public readonly record struct SchedulerVerification(bool Verified, string? Reason)
{
    public static SchedulerVerification Ok() => new(true, null);
    public static SchedulerVerification Refused(string reason) => new(false, SchedulerReasons.Sanitize(reason));
}

/// <summary>
/// The scheduler's PRIVILEGED fleet authority: the dedicated <c>orqentra_scheduler</c> data source. It can do exactly
/// three things — prove its own posture, take the leader lock, and (as leader) list candidate identities.
/// </summary>
public interface ISchedulerFleetAuthority : IAsyncDisposable
{
    Task<SchedulerVerification> VerifyAsync(CancellationToken ct);

    /// <summary>The leadership for ONE tick on ONE connection, or null when another instance leads.</summary>
    Task<ISchedulerLeadership?> TryAcquireLeadershipAsync(CancellationToken ct);
}

/// <summary>
/// ONE TICK'S LEADERSHIP: one open scheduler connection holding the session-level leader lock from acquisition until
/// <see cref="IAsyncDisposable.DisposeAsync"/> — which unlocks and physically closes it (the data source does not pool,
/// so a lock can never survive on a returned connection).
/// </summary>
public interface ISchedulerLeadership : IAsyncDisposable
{
    /// <summary>The SI-1 posture, re-proven on THIS connection before it enumerates.</summary>
    Task<SchedulerVerification> VerifyAsync(CancellationToken ct);

    /// <summary>Enabled Odoo candidates, ordered by (organization_id, id). Throws on any failure — never an empty fleet.</summary>
    Task<IReadOnlyList<SchedulerCandidate>> EnumerateOdooCandidatesAsync(CancellationToken ct);

    /// <summary>Throws unless THIS session still holds the leader lock. Called before every candidate is started.</summary>
    Task EnsureLeadershipHeldAsync(CancellationToken ct);
}

/// <summary>The result of building the authority from configuration: an authority, or a closed refusal.</summary>
public sealed record SchedulerAuthorityCreation(ISchedulerFleetAuthority? Authority, string? Reason)
{
    public static SchedulerAuthorityCreation Refused(string reason) => new(null, SchedulerReasons.Sanitize(reason));
}

/// <summary>
/// THE DEDICATED SCHEDULER DATA SOURCE (Connector Scheduler Identity, SI-3).
///
/// NOT IN THE CONTAINER. <c>OdooSchedulerService</c> builds it from <c>ConnectionStrings:Scheduler</c> only after it has
/// seen <c>Odoo:PollingEnabled = true</c>, and owns its lifetime. No controller, request service, repository or
/// readiness probe can resolve it, so the request graph cannot reach the cross-tenant read even by accident.
///
/// THE IDENTITY IS CHECKED THREE TIMES, FAIL CLOSED, WITH NO FALLBACK: the configured username must be the literal
/// <c>orqentra_scheduler</c> (before anything connects); the session must report <c>session_user = current_user =
/// orqentra_scheduler</c>; and the exact SI-1 posture must read back as <see cref="SchedulerDatabaseContract.ExpectedPosture"/>
/// — at startup AND at the start of every leader tick, on the tick's own connection.
///
/// AUTHORITY ENDS AT THE IDENTITY PAIR. Nothing here reads configuration, credentials, declarations, health or any
/// other table; the role cannot, and the statements do not ask.
/// </summary>
public sealed class PostgresSchedulerFleetAuthority : ISchedulerFleetAuthority
{
    private readonly NpgsqlDataSource _dataSource;

    private PostgresSchedulerFleetAuthority(NpgsqlDataSource dataSource) => _dataSource = dataSource;

    /// <summary>
    /// Builds the authority from <c>ConnectionStrings:Scheduler</c>, or refuses with a closed reason. Never opens a
    /// connection, never falls back to <c>ConnectionStrings:Postgres</c> or any other identity, never logs the value.
    /// </summary>
    public static SchedulerAuthorityCreation Create(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return Create(configuration.GetConnectionString(SchedulerDatabaseContract.ConnectionStringName));
    }

    public static SchedulerAuthorityCreation Create(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            return SchedulerAuthorityCreation.Refused(SchedulerReasons.NotConfigured);

        NpgsqlConnectionStringBuilder builder;
        try { builder = new NpgsqlConnectionStringBuilder(connectionString); }
        catch (ArgumentException) { return SchedulerAuthorityCreation.Refused(SchedulerReasons.NotConfigured); }

        if (!string.Equals(builder.Username, SchedulerDatabaseContract.Role, StringComparison.Ordinal))
            return SchedulerAuthorityCreation.Refused(SchedulerReasons.WrongIdentity);

        // NO POOL: every scheduler connection is physically closed when released, so the session-level leader lock
        // cannot outlive its tick on a pooled connection, and nothing is shared with any other identity's pool.
        builder.Pooling = false;
        builder.ApplicationName = "orqentra-scheduler";
        return new SchedulerAuthorityCreation(
            new PostgresSchedulerFleetAuthority(new NpgsqlDataSourceBuilder(builder.ConnectionString).Build()), null);
    }

    public async Task<SchedulerVerification> VerifyAsync(CancellationToken ct)
    {
        NpgsqlConnection conn;
        try { conn = await _dataSource.OpenConnectionAsync(ct); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return SchedulerVerification.Refused(ConnectFailureReason(ex)); }

        await using (conn)
            return await VerifyOnAsync(conn, ct);
    }

    public async Task<ISchedulerLeadership?> TryAcquireLeadershipAsync(CancellationToken ct)
    {
        var conn = await _dataSource.OpenConnectionAsync(ct);
        try
        {
            await using var cmd = new NpgsqlCommand(SchedulerDatabaseContract.TryLeaderLockSql, conn);
            AddLockKey(cmd);
            var acquired = (bool)(await cmd.ExecuteScalarAsync(ct))!;
            if (!acquired)
            {
                await conn.DisposeAsync();
                return null;
            }
            return new PostgresSchedulerLeadership(conn);
        }
        catch
        {
            await conn.DisposeAsync();
            throw;
        }
    }

    public ValueTask DisposeAsync() => _dataSource.DisposeAsync();

    internal static void AddLockKey(NpgsqlCommand cmd)
    {
        cmd.Parameters.AddWithValue("ns", NpgsqlDbType.Integer, SchedulerDatabaseContract.LeaderLockNamespace);
        cmd.Parameters.AddWithValue("key", NpgsqlDbType.Integer, SchedulerDatabaseContract.OdooLeaderLockKey);
    }

    /// <summary>Identity, exact posture and the real four-column read, on the given scheduler connection.</summary>
    internal static async Task<SchedulerVerification> VerifyOnAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        try
        {
            await using (var who = new NpgsqlCommand(SchedulerDatabaseContract.IdentitySql, conn))
            await using (var r = await who.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)
                    || !string.Equals(r.GetString(0), SchedulerDatabaseContract.Role, StringComparison.Ordinal)
                    || !string.Equals(r.GetString(1), SchedulerDatabaseContract.Role, StringComparison.Ordinal))
                    return SchedulerVerification.Refused(SchedulerReasons.WrongIdentity);
            }

            await using (var posture = new NpgsqlCommand(SchedulerDatabaseContract.PostureSql, conn))
            await using (var r = await posture.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct) || RenderRow(r) != SchedulerDatabaseContract.ExpectedPosture)
                    return SchedulerVerification.Refused(SchedulerReasons.PostureMismatch);
            }

            await using (var probe = new NpgsqlCommand(SchedulerDatabaseContract.FourColumnProbeSql, conn))
                await probe.ExecuteScalarAsync(ct);

            return SchedulerVerification.Ok();
        }
        catch (PostgresException)
        {
            // A refused grant, a missing table or any other server-side refusal: the posture is not what SI-1 approved.
            return SchedulerVerification.Refused(SchedulerReasons.PostureMismatch);
        }
        catch (NpgsqlException)
        {
            return SchedulerVerification.Refused(SchedulerReasons.Unreachable);
        }
    }

    /// <summary>The SI-2 tool's psql -At rendering: booleans t/f, NULL empty, values pipe-separated.</summary>
    internal static string RenderRow(NpgsqlDataReader r)
    {
        var parts = new string[r.FieldCount];
        for (var i = 0; i < r.FieldCount; i++)
        {
            parts[i] = r.IsDBNull(i) ? "" : r.GetValue(i) switch
            {
                bool b => b ? "t" : "f",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                var v => v.ToString() ?? "",
            };
        }
        return string.Join('|', parts);
    }

    private static string ConnectFailureReason(Exception ex) =>
        ex is PostgresException { SqlState: "28P01" or "28000" } ? SchedulerReasons.AuthFailed : SchedulerReasons.Unreachable;
}

/// <summary>See <see cref="ISchedulerLeadership"/>. Holds its connection — and therefore the lock — until disposed.</summary>
internal sealed class PostgresSchedulerLeadership(NpgsqlConnection connection) : ISchedulerLeadership
{
    public Task<SchedulerVerification> VerifyAsync(CancellationToken ct) =>
        PostgresSchedulerFleetAuthority.VerifyOnAsync(connection, ct);

    public async Task<IReadOnlyList<SchedulerCandidate>> EnumerateOdooCandidatesAsync(CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(SchedulerDatabaseContract.FleetCandidatesSql, connection);
        // The server-owned constant, bound as a parameter — never caller input, never a connector value.
        cmd.Parameters.AddWithValue("source_system", NpgsqlDbType.Text, SchedulerDatabaseContract.OdooSourceSystem);

        var candidates = new List<SchedulerCandidate>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var organizationId = reader.GetGuid(0);
            var connectorId = reader.GetGuid(1);
            // A non-UUID or empty identity is corruption, never routed: the whole enumeration fails.
            if (organizationId == Guid.Empty || connectorId == Guid.Empty)
                throw new InvalidDataException("The scheduler fleet read returned an empty identity.");
            candidates.Add(new SchedulerCandidate(organizationId, connectorId));
        }
        return candidates;
    }

    public async Task EnsureLeadershipHeldAsync(CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(SchedulerDatabaseContract.LeaderHeldSql, connection);
        PostgresSchedulerFleetAuthority.AddLockKey(cmd);
        if (!(bool)(await cmd.ExecuteScalarAsync(ct))!)
            throw new SchedulerLeadershipLostException();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (connection.State == System.Data.ConnectionState.Open)
            {
                await using var cmd = new NpgsqlCommand(SchedulerDatabaseContract.LeaderUnlockSql, connection);
                PostgresSchedulerFleetAuthority.AddLockKey(cmd);
                await cmd.ExecuteScalarAsync(CancellationToken.None);
            }
        }
        catch (Exception)
        {
            // Closing the (unpooled) connection below ends the session, and with it the lock.
        }
        finally
        {
            await connection.DisposeAsync();
        }
    }
}

/// <summary>The tick's session no longer holds the leader lock. The tick stops; no further candidate starts.</summary>
public sealed class SchedulerLeadershipLostException() : Exception("The scheduler leader lock is no longer held by this session.");
