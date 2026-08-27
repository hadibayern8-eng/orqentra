using FluentAssertions;
using Npgsql;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// THE LOGIN POSTURE OF THE HARNESS ITSELF.
///
/// Every other real-PostgreSQL test in this project asserts what the database DOES. This one asserts
/// WHO IS ASKING, because every one of those results is conditional on it.
///
/// WHY current_user IS NOT ENOUGH
///
/// A privileged login can become the restricted role with <c>SET ROLE orqentra_api</c> or the
/// equivalent <c>options=-c role=orqentra_api</c> startup parameter. That genuinely applies RLS —
/// <c>current_user</c> becomes <c>orqentra_api</c>, policies and GRANTs are evaluated against it, and
/// a suite run that way passes honestly. What it does NOT reproduce is the RUNTIME LOGIN POSTURE:
/// the session underneath is still a superuser, one <c>RESET ROLE</c> away from bypassing everything,
/// and the credential that opened it is not the one the API deploys with.
///
/// So the assertion is on <c>session_user</c> as well as <c>current_user</c>. A SET-ROLE session has
/// <c>session_user = orqentra_dev</c> and fails here, which is precisely the substitution this test
/// exists to refuse. It is the reason the D4-B RLS gate could not be closed by the earlier run.
///
/// HARNESS-ONLY. Nothing in production depends on this file; it constrains how the harness is
/// allowed to connect, not how the application behaves.
/// </summary>
[Collection(RealPostgresCollection.Name)]
public sealed class RlsLoginPostureTests(Xunit.Abstractions.ITestOutputHelper output)
{
    private const string ExpectedLogin = "orqentra_api";
    private const string ExpectedDatabaseToken = "rls_test";

    /// <summary>
    /// The API connection must be AUTHENTICATED as the restricted role, not merely wearing it.
    ///
    /// If this fails with session_user naming a privileged login, the run used SET ROLE (or the
    /// options=-c role= startup parameter) on a privileged session. Every other RLS result in that
    /// run still describes real policy behaviour, but none of them describes the runtime posture.
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task TheApiConnection_IsAuthenticatedAsTheRestrictedRole_NotMerelyWearingIt()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT session_user, current_user, current_database()";

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();

        var sessionUser = reader.GetString(0);
        var currentUser = reader.GetString(1);
        var database = reader.GetString(2);

        output.WriteLine($"POSTURE api.session_user={sessionUser}");
        output.WriteLine($"POSTURE api.current_user={currentUser}");
        output.WriteLine($"POSTURE api.database={database}");

        sessionUser.Should().Be(ExpectedLogin,
            "the harness must LOG IN as the restricted role. A privileged session wearing it via " +
            "SET ROLE proves RLS semantics but not the runtime authentication posture, and is one " +
            "RESET ROLE away from bypassing every policy asserted in this suite");

        currentUser.Should().Be(ExpectedLogin,
            "and it must not have switched to anything else after connecting");

        database.Should().Contain(ExpectedDatabaseToken,
            "the harness seeds and deletes fixtures, so it must never run against the ordinary " +
            "development database");
    }

    /// <summary>
    /// The four attributes that would let the login escape or subvert what the other suites assert.
    ///
    /// SUPERUSER and BYPASSRLS are the direct ones. CREATEROLE and CREATEDB are here because either
    /// is an indirect route to the same place: a role that can mint roles can mint a BYPASSRLS one,
    /// and a role that can create databases can create one outside the harness guard.
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task TheApiLogin_HasNoneOfThePrivilegeAttributes()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        // Keyed on session_user, deliberately: the attributes that matter are the LOGIN's, and a
        // SET-ROLE session would otherwise report the assumed role's attributes and look clean.
        cmd.CommandText = @"
            SELECT r.rolsuper, r.rolbypassrls, r.rolcreaterole, r.rolcreatedb
              FROM pg_roles r
             WHERE r.rolname = session_user";

        await using var reader = await cmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue("the session login must exist in pg_roles");

        output.WriteLine($"POSTURE api.rolsuper={reader.GetBoolean(0)}");
        output.WriteLine($"POSTURE api.rolbypassrls={reader.GetBoolean(1)}");
        output.WriteLine($"POSTURE api.rolcreaterole={reader.GetBoolean(2)}");
        output.WriteLine($"POSTURE api.rolcreatedb={reader.GetBoolean(3)}");

        reader.GetBoolean(0).Should().BeFalse("rolsuper");
        reader.GetBoolean(1).Should().BeFalse("rolbypassrls");
        reader.GetBoolean(2).Should().BeFalse("rolcreaterole - it could mint a BYPASSRLS role");
        reader.GetBoolean(3).Should().BeFalse("rolcreatedb - it could create a database outside the guard");
    }

    /// <summary>
    /// The ADMIN harness connection is a SEPARATE, privileged identity, and that separation is the
    /// point: it exists to seed and clean fixtures, and no RLS assertion may run through it.
    ///
    /// Asserting the two are different logins is what stops the harness quietly collapsing into one
    /// connection — at which point every isolation result would be measuring the superuser.
    /// </summary>
    [RequiresBothRlsConnectionsFact]
    public async Task TheAdminHarnessConnection_IsADistinctPrivilegedIdentity()
    {
        await using var api = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await api.OpenAsync();
        await using var apiCmd = api.CreateCommand();
        apiCmd.CommandText = "SELECT session_user";
        var apiLogin = (string)(await apiCmd.ExecuteScalarAsync())!;

        await using var admin = new NpgsqlConnection(RlsHarnessEnvironment.AdminConnectionString);
        await admin.OpenAsync();
        await using var adminCmd = admin.CreateCommand();
        adminCmd.CommandText = "SELECT session_user, current_database()";
        await using var reader = await adminCmd.ExecuteReaderAsync();
        (await reader.ReadAsync()).Should().BeTrue();
        var adminLogin = reader.GetString(0);
        var adminDatabase = reader.GetString(1);

        output.WriteLine($"POSTURE api.session_user={apiLogin}");
        output.WriteLine($"POSTURE admin.session_user={adminLogin}");
        output.WriteLine($"POSTURE admin.database={adminDatabase}");

        apiLogin.Should().Be(ExpectedLogin);
        adminLogin.Should().NotBe(apiLogin,
            "fixture setup and RLS assertion must not share one identity; if they did, every " +
            "isolation result would be describing the privileged connection");

        adminDatabase.Should().Contain(ExpectedDatabaseToken,
            "the admin connection targets the same disposable database, never the development one");
    }

    /// <summary>
    /// A control for the two tests above: the restricted login must genuinely be unable to do
    /// something a privileged one can, so "no privilege attributes" is not merely a catalog reading.
    /// </summary>
    [RequiresRlsTestDatabaseFact]
    public async Task TheApiLogin_CannotCreateARole()
    {
        await using var conn = new NpgsqlConnection(RlsHarnessEnvironment.ApiConnectionString);
        await conn.OpenAsync();

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "CREATE ROLE orqentra_posture_probe_should_never_exist";

        var act = async () => await cmd.ExecuteNonQueryAsync();

        (await act.Should().ThrowAsync<PostgresException>(
                "a login with no CREATEROLE must be refused by the server, not merely reported as " +
                "unprivileged by pg_roles"))
            .Which.SqlState.Should().Be("42501", "permission denied");
    }
}
