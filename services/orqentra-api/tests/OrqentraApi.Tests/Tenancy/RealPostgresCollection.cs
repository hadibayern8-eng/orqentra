namespace OrqentraApi.Tests.Tenancy;

/// <summary>
/// Serialises every suite that runs against the REAL PostgreSQL harness.
///
/// WHY THIS IS NEEDED, AND WHY THE SUITES ARE NOT AT FAULT
///
/// xUnit runs test CLASSES in parallel. Each real-PostgreSQL suite owns distinct tenant and
/// connector UUIDs, so their ROWS never collide — but they share one physical database, and their
/// fixtures interleave in ways that produce failures having nothing to do with the behaviour under
/// test:
///
///   * every fixture seeds its organizations by copying a plan_id from whatever organization
///     already exists (<c>SELECT o.plan_id FROM organizations o LIMIT 1</c>). If another suite's
///     cleanup empties that table at the wrong instant, the INSERT ... SELECT matches no rows, the
///     organization is silently not created, and the connector insert then fails on
///     <c>connectors_organization_id_fkey</c>.
///   * a cleanup running concurrently with another suite's seed produces spurious
///     <c>connectors_pkey</c> duplicates on retry paths.
///
/// Both surfaced only once a fifth real-PostgreSQL suite was added, and both vanish when each suite
/// is run alone — which is the signature of a harness problem, not a defect. Serialising is the
/// honest fix: these suites are not independent, because the database is not.
///
/// Parallelism is preserved everywhere else in the test project; only this collection is
/// serialised, and only because it has to be.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RealPostgresCollection
{
    public const string Name = "RealPostgres";
}
