using Npgsql;

namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// A <see cref="FactAttribute"/> that runs only when a disposable RLS test database and the
/// orqentra_api connection are configured via environment variables. Otherwise the test is
/// reported as Skipped with a clear reason. Used instead of <c>Assert.Skip</c> (unavailable in
/// xUnit 2.5.x) and without adding any new test package.
/// </summary>
public sealed class RequiresRlsTestDatabaseFactAttribute : FactAttribute
{
    public RequiresRlsTestDatabaseFactAttribute()
    {
        var reason = RlsHarnessEnvironment.ApiSkipReason;
        if (reason is not null)
            Skip = reason;
    }
}

/// <summary>
/// A <see cref="FactAttribute"/> that runs only when BOTH the orqentra_api and admin/seed
/// connection strings are configured and both clearly identify a disposable RLS test database.
/// Used for cross-tenant isolation fixture tests that seed and clean up data via the admin
/// connection.
/// </summary>
public sealed class RequiresBothRlsConnectionsFactAttribute : FactAttribute
{
    public RequiresBothRlsConnectionsFactAttribute()
    {
        var reason = RlsHarnessEnvironment.ApiSkipReason
                  ?? RlsHarnessEnvironment.AdminSkipReason;
        if (reason is not null)
            Skip = reason;
    }
}

/// <summary>
/// Reads the real-RLS harness connection settings from environment variables only.
/// Never returns, logs, or echoes the connection-string values themselves.
/// </summary>
internal static class RlsHarnessEnvironment
{
    private const string ApiVar   = "ORQENTRA_RLS_TEST_API_CONNSTRING";
    private const string AdminVar = "ORQENTRA_RLS_TEST_ADMIN_CONNSTRING";

    // A disposable RLS test database name must contain this token and must never be the dev DB.
    private const string RequiredDbToken = "rls_test";
    private const string ForbiddenDbName = "orqentra";

    public static string? ApiConnectionString   => Environment.GetEnvironmentVariable(ApiVar);
    public static string? AdminConnectionString => Environment.GetEnvironmentVariable(AdminVar);

    /// <summary>Null when the API connection is usable; otherwise a human-readable skip reason.</summary>
    public static string? ApiSkipReason => ComputeSkipReason(ApiVar);

    /// <summary>Null when the admin connection is usable; otherwise a human-readable skip reason.</summary>
    public static string? AdminSkipReason => ComputeSkipReason(AdminVar);

    private static string? ComputeSkipReason(string varName)
    {
        var value = Environment.GetEnvironmentVariable(varName);
        if (string.IsNullOrWhiteSpace(value))
            return $"{varName} is not set — real-RLS harness skipped.";

        string? db;
        try
        {
            db = new NpgsqlConnectionStringBuilder(value).Database;
        }
        catch
        {
            return $"{varName} is not a valid connection string — real-RLS harness skipped.";
        }

        if (string.IsNullOrWhiteSpace(db))
            return $"{varName} does not specify a database — real-RLS harness skipped.";

        if (string.Equals(db, ForbiddenDbName, StringComparison.OrdinalIgnoreCase))
            return $"Refusing to run the real-RLS harness against the ordinary development database ({varName}).";

        if (db.IndexOf(RequiredDbToken, StringComparison.OrdinalIgnoreCase) < 0)
            return $"Target database '{db}' is not a disposable RLS test database " +
                   $"(name must contain '{RequiredDbToken}') — {varName} skipped.";

        return null;
    }
}
