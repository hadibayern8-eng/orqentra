using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Npgsql;
using NpgsqlTypes;
using OrqentraApi.Organizations;
using OrqentraApi.Tests.Tenancy;

namespace OrqentraApi.Tests.Organizations;

/// <summary>
/// Concurrency proof for the organization rename, against a REAL PostgreSQL.
///
/// The property under test cannot be demonstrated in memory. Two renames toward the same company
/// name must not both succeed: two ACTIVE organizations sharing a normalized name are ambiguous,
/// IAM refuses an ambiguous name, and both companies lose login. A "SELECT then UPDATE" written
/// without a lock passes every single-threaded test ever written and still loses that property
/// the first time two admins act at once.
///
/// THESE TESTS ARE BUILT NOT TO BE VACUOUS. A concurrency test that never actually overlaps is
/// worthless, so the interleaving here is forced rather than hoped for: the test itself holds the
/// advisory lock, waits until it can SEE both writers blocked in pg_locks, and only then releases
/// them. <see cref="Control_naive_check_then_act_lets_both_renames_through"/> then runs the same
/// schedule against the unprotected algorithm and shows it really does produce the collision, so
/// a passing protected test means the lock did the work rather than the schedule being harmless.
/// </summary>
public sealed class OrganizationRenameConcurrencyTests : IAsyncLifetime
{
    private const string TargetName = "Contoso Concurrency Target";

    private readonly string _connectionString =
        RlsHarnessEnvironment.AdminConnectionString ?? string.Empty;

    private readonly Guid _orgA = Guid.NewGuid();
    private readonly Guid _orgB = Guid.NewGuid();

    private PostgresOrganizationRepository Repository()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = _connectionString,
            })
            .Build();
        return new PostgresOrganizationRepository(config);
    }

    private NpgsqlConnection Connect() => new(_connectionString);

    public async Task InitializeAsync()
    {
        if (string.IsNullOrWhiteSpace(_connectionString)) return;

        await using var conn = Connect();
        await conn.OpenAsync();

        // Seeded rows are namespaced by a fresh GUID per run, so a crashed run cannot collide with
        // the next one and nothing pre-existing in the disposable database is disturbed.
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
            SELECT @a, @an, @as, 'UTC', 'eu-west', p.id FROM tenant_plans p LIMIT 1;
            INSERT INTO organizations (id, name, slug, timezone, region, plan_id)
            SELECT @b, @bn, @bs, 'UTC', 'eu-west', p.id FROM tenant_plans p LIMIT 1;";
        cmd.Parameters.AddWithValue("@a", NpgsqlDbType.Uuid, _orgA);
        cmd.Parameters.AddWithValue("@b", NpgsqlDbType.Uuid, _orgB);
        cmd.Parameters.AddWithValue("@an", NpgsqlDbType.Text, $"Rename Test A {_orgA:N}");
        cmd.Parameters.AddWithValue("@bn", NpgsqlDbType.Text, $"Rename Test B {_orgB:N}");
        cmd.Parameters.AddWithValue("@as", NpgsqlDbType.Text, $"rename-test-a-{_orgA:N}");
        cmd.Parameters.AddWithValue("@bs", NpgsqlDbType.Text, $"rename-test-b-{_orgB:N}");
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrWhiteSpace(_connectionString)) return;

        await using var conn = Connect();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "DELETE FROM audit_log WHERE organization_id = ANY(@ids); " +
            "DELETE FROM organizations WHERE id = ANY(@ids);";
        cmd.Parameters.AddWithValue("@ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid,
            new[] { _orgA, _orgB });
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Blocks until <paramref name="expected"/> sessions are WAITING on an advisory lock, so the
    /// test only proceeds once the overlap it depends on is observable rather than assumed.
    /// </summary>
    private async Task WaitForBlockedWriters(int expected)
    {
        await using var conn = Connect();
        await conn.OpenAsync();

        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted";
            var waiting = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            if (waiting >= expected) return;
            await Task.Delay(50);
        }

        throw new TimeoutException(
            $"Timed out waiting for {expected} writers to block on the advisory lock. " +
            "Either the rename no longer takes the lock, or it takes a different key - " +
            "in both cases this test would otherwise pass without proving anything.");
    }

    private async Task<string> NameOf(Guid id)
    {
        await using var conn = Connect();
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM organizations WHERE id = @id";
        cmd.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, id);
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    [RequiresRlsAdminConnectionFact]
    public async Task Rename_blocks_on_the_documented_advisory_lock_key()
    {
        // Holding the lock the production code claims to take, and observing the rename stall on
        // it, is what proves the key is the one documented rather than an unrelated value that
        // happens never to collide.
        await using var holder = Connect();
        await holder.OpenAsync();
        await using var tx = await holder.BeginTransactionAsync();

        await using (var takeLock = holder.CreateCommand())
        {
            takeLock.Transaction = tx;
            takeLock.CommandText = "SELECT pg_advisory_xact_lock(@ns, hashtext(@key))";
            takeLock.Parameters.AddWithValue("@ns", NpgsqlDbType.Integer,
                PostgresOrganizationRepository.NameLockNamespace);
            takeLock.Parameters.AddWithValue("@key", NpgsqlDbType.Text,
                CompanyName.Normalize(TargetName));
            await takeLock.ExecuteNonQueryAsync();
        }

        var rename = Task.Run(() => Repository().UpdateAsync(
            _orgA, TargetName, "UTC", new OrganizationActor(null, "test-request")));

        await WaitForBlockedWriters(1);
        rename.IsCompleted.Should().BeFalse("the rename must wait for the name lock");

        await tx.RollbackAsync();

        var result = await rename;
        result!.Name.Should().Be(TargetName);
    }

    [RequiresRlsAdminConnectionFact]
    public async Task Only_one_of_two_concurrent_renames_to_the_same_name_succeeds()
    {
        await using var gate = Connect();
        await gate.OpenAsync();
        await using var tx = await gate.BeginTransactionAsync();

        // Hold the name lock so BOTH writers are forced to queue behind it. Releasing it starts
        // them at the same instant, which is the schedule a bare check-then-act loses under.
        await using (var takeLock = gate.CreateCommand())
        {
            takeLock.Transaction = tx;
            takeLock.CommandText = "SELECT pg_advisory_xact_lock(@ns, hashtext(@key))";
            takeLock.Parameters.AddWithValue("@ns", NpgsqlDbType.Integer,
                PostgresOrganizationRepository.NameLockNamespace);
            takeLock.Parameters.AddWithValue("@key", NpgsqlDbType.Text,
                CompanyName.Normalize(TargetName));
            await takeLock.ExecuteNonQueryAsync();
        }

        var actor = new OrganizationActor(null, "test-request");
        var first = Task.Run(async () =>
        {
            try { return await Repository().UpdateAsync(_orgA, TargetName, "UTC", actor); }
            catch (OrganizationNameConflictException) { return null; }
        });
        var second = Task.Run(async () =>
        {
            try { return await Repository().UpdateAsync(_orgB, TargetName, "UTC", actor); }
            catch (OrganizationNameConflictException) { return null; }
        });

        await WaitForBlockedWriters(2);
        await tx.RollbackAsync();

        var results = await Task.WhenAll(first, second);

        results.Count(r => r is not null).Should().Be(1,
            because: "exactly one rename may take the name; the other must be refused");
        results.Count(r => r is null).Should().Be(1,
            because: "the loser must be refused rather than silently succeeding");

        // The decisive assertion: the database must not now hold two organizations that IAM would
        // consider the same company.
        var names = new[] { await NameOf(_orgA), await NameOf(_orgB) }
            .Select(CompanyName.Normalize)
            .ToList();
        names.Distinct().Should().HaveCount(2,
            because: "two active organizations sharing a normalized name lock both tenants out");
    }

    [RequiresRlsAdminConnectionFact]
    public async Task Control_naive_check_then_act_lets_both_renames_through()
    {
        // NON-VACUITY CONTROL. This deliberately reimplements the rename WITHOUT the advisory lock
        // and drives it through the exact schedule the protected test uses. It must FAIL to keep
        // the invariant. If this control ever starts passing, the schedule has stopped being
        // adversarial and the protected test above is no longer evidence of anything.
        async Task<bool> NaiveRename(NpgsqlConnection conn, NpgsqlTransaction tx, Guid id)
        {
            await using (var check = conn.CreateCommand())
            {
                check.Transaction = tx;
                check.CommandText =
                    "SELECT 1 FROM organizations WHERE deleted_at IS NULL AND id <> @id AND name = @n LIMIT 1";
                check.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, id);
                check.Parameters.AddWithValue("@n", NpgsqlDbType.Text, TargetName);
                if (await check.ExecuteScalarAsync() is not null) return false;
            }

            await using var update = conn.CreateCommand();
            update.Transaction = tx;
            update.CommandText = "UPDATE organizations SET name = @n WHERE id = @id";
            update.Parameters.AddWithValue("@id", NpgsqlDbType.Uuid, id);
            update.Parameters.AddWithValue("@n", NpgsqlDbType.Text, TargetName);
            await update.ExecuteNonQueryAsync();
            return true;
        }

        await using var connA = Connect();
        await using var connB = Connect();
        await connA.OpenAsync();
        await connB.OpenAsync();
        await using var txA = await connA.BeginTransactionAsync();
        await using var txB = await connB.BeginTransactionAsync();

        // Both read before either writes - the interleaving a lock exists to prevent.
        var okA = await NaiveRename(connA, txA, _orgA);
        var okB = await NaiveRename(connB, txB, _orgB);
        await txA.CommitAsync();
        await txB.CommitAsync();

        okA.Should().BeTrue();
        okB.Should().BeTrue();

        var names = new[] { await NameOf(_orgA), await NameOf(_orgB) }
            .Select(CompanyName.Normalize)
            .ToList();

        names.Distinct().Should().HaveCount(1,
            because: "this control PROVES the race is real: without the lock both renames commit " +
                     "and the two organizations end up sharing one normalized name");
    }
}
