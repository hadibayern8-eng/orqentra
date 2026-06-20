using FluentAssertions;
using Microsoft.Extensions.Configuration;
using OrqentraApi.Connectors;

namespace OrqentraApi.Tests.Connectors;

/// <summary>
/// Verifies the unconditional fence on cross-tenant connector enumeration.
///
/// The real PostgreSQL repository must reject <c>ListAllEnabledBySourceSystemAsync</c>
/// regardless of configuration, current DB user, or environment, because that path previously
/// required a BYPASSRLS role and is unsafe under the non-superuser orqentra_api runtime role.
/// The in-memory fake is intentionally left untouched (it is used by scheduler unit tests).
/// </summary>
public sealed class SchedulerFenceTests
{
    private static PostgresConnectorRepository BuildRepository()
    {
        // Configuration is irrelevant: the fence rejects before any database access.
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = "Host=127.0.0.1;Port=5433;Database=x;Username=x;Password=x",
            })
            .Build();

        return new PostgresConnectorRepository(config);
    }

    [Fact]
    public async Task ListAllEnabledBySourceSystem_AlwaysRejects()
    {
        var repo = BuildRepository();

        Func<Task> act = () => repo.ListAllEnabledBySourceSystemAsync("odoo");

        (await act.Should().ThrowAsync<NotSupportedException>())
            .WithMessage("*deferred pending a dedicated scheduler service/identity*");
    }

    [Fact]
    public async Task ListAllEnabledBySourceSystem_RejectsForAnySourceSystem()
    {
        var repo = BuildRepository();

        Func<Task> act = () => repo.ListAllEnabledBySourceSystemAsync("anything-else");

        await act.Should().ThrowAsync<NotSupportedException>();
    }
}
